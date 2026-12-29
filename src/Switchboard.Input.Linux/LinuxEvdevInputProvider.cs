using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Input.Linux;

/// <summary>
/// Linux <c>evdev</c> input provider using a single <c>epoll_wait</c> loop, <c>inotify</c>
/// hotplugging, and optional <c>EVIOCGRAB</c> + <c>/dev/uinput</c> mirroring.
/// </summary>
public sealed class LinuxEvdevInputProvider : IInputProvider {
  private const string _defaultInputDirectory = "/dev/input";
  private const ulong _wakeEventToken = ulong.MaxValue;
  private const ulong _inotifyEventToken = ulong.MaxValue - 1;

  private readonly ILogger _logger;
  private readonly ILinuxSyscalls _syscalls;
  private readonly string _inputDirectory;
  private readonly string _sysfsInputRoot;

  /// <summary>
  /// Initializes a new <see cref="LinuxEvdevInputProvider"/> with an optional logger.
  /// </summary>
  public LinuxEvdevInputProvider(ILogger? logger = null)
      : this(
          logger,
          LinuxSyscalls.Instance,
          _defaultInputDirectory,
          EvdevDevice.DefaultSysfsInputRoot) {
  }

  /// <summary>
  /// Initializes a new <see cref="LinuxEvdevInputProvider"/> with custom syscall and path seams.
  /// </summary>
  internal LinuxEvdevInputProvider(
      ILogger? logger,
      ILinuxSyscalls syscalls,
      string inputDirectory,
      string sysfsInputRoot) {
    _logger = logger ?? NullLogger.Instance;
    _syscalls = syscalls;
    _inputDirectory = inputDirectory;
    _sysfsInputRoot = sysfsInputRoot;
  }

  /// <inheritdoc />
  public IReadOnlyList<InputDeviceInfo> EnumerateDevices() {
    List<InputDeviceInfo> devices = [];
    int accessibleCount = 0;
    int permissionDeniedCount = 0;

    foreach (string path in GetSortedEventDevicePaths()) {
      using var device = EvdevDevice.TryOpen(path, _logger, out bool permissionDenied, _syscalls);
      if (device is not null) {
        devices.Add(device.ToDeviceInfo());
        accessibleCount++;
        continue;
      }

      if (permissionDenied) {
        InputDeviceInfo? inaccessible = EvdevDevice.TryReadInaccessibleInfo(
            path,
            _sysfsInputRoot);
        if (inaccessible is not null) {
          devices.Add(inaccessible);
          permissionDeniedCount++;
        }
      }
    }

    LogPermissionDeniedWarning(accessibleCount, permissionDeniedCount);
    return devices;
  }

  /// <inheritdoc />
  public Task RunAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    ArgumentNullException.ThrowIfNull(swallowRules);
    ArgumentNullException.ThrowIfNull(onEvent);
    cancellationToken.ThrowIfCancellationRequested();

    return Task.Factory.StartNew(
        () => RunLoop(swallowRules, onEvent, cancellationToken),
        CancellationToken.None,
        TaskCreationOptions.LongRunning,
        TaskScheduler.Default);
  }

  /// <inheritdoc />
  public ValueTask DisposeAsync() => ValueTask.CompletedTask;

  private void RunLoop(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    int epfd = _syscalls.EpollCreate1(NativeMethods.EpollCloExec);
    if (epfd < 0) {
      throw new Win32Exception(_syscalls.GetLastError(), "epoll_create1 failed.");
    }

    int inotifyFd = -1;
    int wakeFd = -1;
    CancellationTokenRegistration cancelRegistration = default;
    Dictionary<int, EvdevDevice> devicesByFd = [];
    Dictionary<string, EvdevDevice> devicesByPath = new(StringComparer.Ordinal);

    try {
      wakeFd = _syscalls.EventFd(
          0,
          NativeMethods.EfdNonBlock | NativeMethods.EfdCloExec);
      if (wakeFd < 0) {
        throw new Win32Exception(_syscalls.GetLastError(), "eventfd failed.");
      }

      if (_syscalls.EpollCtl(
              epfd,
              NativeMethods.EpollCtlAdd,
              wakeFd,
              NativeMethods.EpollIn,
              _wakeEventToken) < 0) {
        throw new Win32Exception(
            _syscalls.GetLastError(),
            "epoll_ctl(ADD, eventfd) failed.");
      }

      cancelRegistration = cancellationToken.Register(() => SignalWake(wakeFd));

      inotifyFd = _syscalls.InotifyInit1(
          NativeMethods.InNonBlock | NativeMethods.InCloExec);
      if (inotifyFd >= 0) {
        int wd = _syscalls.InotifyAddWatch(
            inotifyFd,
            _inputDirectory,
            NativeMethods.InCreate | NativeMethods.InAttrib | NativeMethods.InDelete);
        if (wd >= 0) {
          if (_syscalls.EpollCtl(
                  epfd,
                  NativeMethods.EpollCtlAdd,
                  inotifyFd,
                  NativeMethods.EpollIn,
                  _inotifyEventToken) < 0) {
            Log.EpollAddInotifyFailed(_logger, _syscalls.GetLastError());
            _syscalls.Close(inotifyFd);
            inotifyFd = -1;
          }
        } else {
          Log.InotifyAddWatchFailed(_logger, _inputDirectory, _syscalls.GetLastError());
          _syscalls.Close(inotifyFd);
          inotifyFd = -1;
        }
      } else {
        Log.InotifyInitFailed(_logger, _syscalls.GetLastError());
      }

      int permissionDeniedCount = 0;
      foreach (string path in GetSortedEventDevicePaths()) {
        if (TryAddDevice(
                path,
                epfd,
                swallowRules,
                devicesByFd,
                devicesByPath,
                out bool permissionDenied)) {
          continue;
        }

        if (permissionDenied &&
            EvdevDevice.TryReadInaccessibleInfo(path, _sysfsInputRoot) is not null) {
          permissionDeniedCount++;
        }
      }

      LogPermissionDeniedWarning(devicesByFd.Count, permissionDeniedCount);

      Span<NativeMethods.EpollEventItem> events = stackalloc NativeMethods.EpollEventItem[32];
      while (!cancellationToken.IsCancellationRequested) {
        int ready = _syscalls.EpollWait(epfd, events, -1);
        if (ready < 0) {
          int errno = _syscalls.GetLastError();
          if (errno == NativeMethods.ErrnoEintr) {
            continue;
          }

          Log.EpollWaitFailed(_logger, errno);
          break;
        }

        for (int i = 0; i < ready; i++) {
          ulong token = events[i].Data;
          uint evMask = events[i].Events;

          if (token == _wakeEventToken) {
            DrainEventFd(wakeFd);
            if (cancellationToken.IsCancellationRequested) {
              break;
            }

            continue;
          }

          if (token == _inotifyEventToken) {
            ProcessInotifyEvents(
                inotifyFd,
                epfd,
                swallowRules,
                devicesByFd,
                devicesByPath,
                onEvent);
            continue;
          }

          int fd = (int)(uint)token;
          if (!devicesByFd.TryGetValue(fd, out EvdevDevice? device)) {
            continue;
          }

          bool disconnected = ReadDeviceEvents(device, onEvent);
          if (disconnected ||
              (evMask & (NativeMethods.EpollErr | NativeMethods.EpollHup)) != 0) {
            RemoveAndSynthesizeRelease(
                device,
                epfd,
                devicesByFd,
                devicesByPath,
                onEvent);
          }
        }
      }
    } finally {
      cancelRegistration.Dispose();

      foreach (EvdevDevice device in devicesByFd.Values) {
        device.Dispose();
      }

      devicesByFd.Clear();
      devicesByPath.Clear();

      if (inotifyFd >= 0) {
        _syscalls.Close(inotifyFd);
      }

      if (wakeFd >= 0) {
        _syscalls.Close(wakeFd);
      }

      _syscalls.Close(epfd);
    }
  }

  private bool TryAddDevice(
      string path,
      int epfd,
      IReadOnlyList<SwallowRule> swallowRules,
      Dictionary<int, EvdevDevice> devicesByFd,
      Dictionary<string, EvdevDevice> devicesByPath,
      out bool permissionDenied) {
    permissionDenied = false;
    if (devicesByPath.ContainsKey(path)) {
      return true;
    }

    var device = EvdevDevice.TryOpen(path, _logger, out permissionDenied, _syscalls);
    if (device is null) {
      return false;
    }

    if (UinputMirror.MatchesAnyRule(device, swallowRules)) {
      device.Mirror = UinputMirror.TryCreate(device, _logger, _syscalls);
    }

    if (_syscalls.EpollCtl(
            epfd,
            NativeMethods.EpollCtlAdd,
            device.Fd,
            NativeMethods.EpollIn | NativeMethods.EpollRdHup,
            (ulong)(uint)device.Fd) < 0) {
      Log.EpollAddDeviceFailed(_logger, path, _syscalls.GetLastError());
      device.Dispose();
      return false;
    }

    devicesByFd[device.Fd] = device;
    devicesByPath[device.Path] = device;
    Log.MonitoringDevice(_logger, device.Name, device.Path);
    return true;
  }

  private void ProcessInotifyEvents(
      int inotifyFd,
      int epfd,
      IReadOnlyList<SwallowRule> swallowRules,
      Dictionary<int, EvdevDevice> devicesByFd,
      Dictionary<string, EvdevDevice> devicesByPath,
      InputEventHandler onEvent) {
    Span<byte> buffer = stackalloc byte[4096];
    int headerSize = Marshal.SizeOf<NativeMethods.InotifyEventHeader>();

    nint bytesRead;
    while ((bytesRead = _syscalls.Read(inotifyFd, buffer)) != 0) {
      if (bytesRead < 0) {
        int errno = _syscalls.GetLastError();
        if (errno == NativeMethods.ErrnoEintr) {
          continue;
        }

        if (errno != NativeMethods.ErrnoEagain) {
          Log.InotifyReadFailed(_logger, errno);
        }

        return;
      }

      int offset = 0;
      int total = (int)bytesRead;
      while (offset + headerSize <= total) {
        NativeMethods.InotifyEventHeader header =
            MemoryMarshal.Read<NativeMethods.InotifyEventHeader>(buffer[offset..]);

        int nextOffset = offset + headerSize + (int)header.Len;
        if (nextOffset > total) {
          break;
        }

        if (header.Len > 0) {
          ReadOnlySpan<byte> nameSpan = buffer.Slice(offset + headerSize, (int)header.Len);
          int nulIndex = nameSpan.IndexOf((byte)0);
          int nameByteCount = nulIndex >= 0 ? nulIndex : nameSpan.Length;
          if (nameByteCount > 0) {
            string fileName = Encoding.UTF8.GetString(nameSpan[..nameByteCount]);
            if (TryParseEventNodeNumber(fileName, out _)) {
              string fullPath = Path.Combine(_inputDirectory, fileName);
              if ((header.Mask & NativeMethods.InDelete) != 0) {
                if (devicesByPath.TryGetValue(fullPath, out EvdevDevice? removed)) {
                  RemoveAndSynthesizeRelease(
                      removed,
                      epfd,
                      devicesByFd,
                      devicesByPath,
                      onEvent);
                }
              } else if ((header.Mask & (NativeMethods.InCreate | NativeMethods.InAttrib)) != 0) {
                _ = TryAddDevice(
                    fullPath,
                    epfd,
                    swallowRules,
                    devicesByFd,
                    devicesByPath,
                    out _);
              }
            }
          }
        }

        offset = nextOffset;
      }
    }
  }

  private bool ReadDeviceEvents(EvdevDevice device, InputEventHandler onEvent) {
    Span<NativeMethods.InputEventNative> events = stackalloc NativeMethods.InputEventNative[64];
    int eventSize = Marshal.SizeOf<NativeMethods.InputEventNative>();
    Span<byte> eventBytes = MemoryMarshal.AsBytes(events);

    while (true) {
      nint bytesRead = _syscalls.Read(device.Fd, eventBytes);

      if (bytesRead < 0) {
        int errno = _syscalls.GetLastError();
        if (errno == NativeMethods.ErrnoEintr) {
          continue;
        }

        if (errno == NativeMethods.ErrnoEagain) {
          return false;
        }

        return errno == NativeMethods.ErrnoEnodev;
      }

      if (bytesRead == 0) {
        return true;
      }

      int count = (int)bytesRead / eventSize;
      for (int i = 0; i < count; i++) {
        NativeMethods.InputEventNative ev = events[i];
        if (device.Mirror is not null) {
          device.Mirror.ProcessNativeEvent(in ev, onEvent);
          continue;
        }

        if (ev.Type == NativeMethods.EvKey &&
            ev.Value is 0 or 1 or 2 &&
            EvdevKeyMap.TryToKeyCode(ev.Code, out KeyCode keyCode)) {
          var eventType = (KeyEventType)ev.Value;
          device.TrackKeyState(keyCode, eventType);

          long timestampUs = (ev.Seconds * 1_000_000L) + ev.Microseconds;
          InputEvent inputEvent = new(keyCode, eventType, device.Id, device.Name, timestampUs);
          _ = onEvent(in inputEvent);
        }
      }
    }
  }

  private void RemoveAndSynthesizeRelease(
      EvdevDevice device,
      int epfd,
      Dictionary<int, EvdevDevice> devicesByFd,
      Dictionary<string, EvdevDevice> devicesByPath,
      InputEventHandler onEvent) {
    _ = _syscalls.EpollCtl(epfd, NativeMethods.EpollCtlDel, device.Fd, 0, 0);
    devicesByFd.Remove(device.Fd);
    devicesByPath.Remove(device.Path);

    List<KeyCode> pressedKeys = device.DrainPressedKeys();
    if (pressedKeys.Count > 0) {
      long timestampUs = Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency;
      for (int i = 0; i < pressedKeys.Count; i++) {
        InputEvent releaseEvent = new(
            pressedKeys[i],
            KeyEventType.Release,
            device.Id,
            device.Name,
            timestampUs);
        _ = onEvent(in releaseEvent);
      }
    }

    Log.DisconnectedDevice(_logger, device.Name, device.Path);
    device.Dispose();
  }

  private void LogPermissionDeniedWarning(int accessibleCount, int permissionDeniedCount) {
    if (permissionDeniedCount <= 0) {
      return;
    }

    if (accessibleCount == 0) {
      Log.NoAccessibleDevices(_logger, permissionDeniedCount);
      return;
    }

    Log.SkippedPermissionDeniedDevices(_logger, permissionDeniedCount, accessibleCount);
  }

  private void SignalWake(int wakeFd) {
    ulong value = 1;
    ReadOnlySpan<byte> bytes =
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
    _ = _syscalls.Write(wakeFd, bytes);
  }

  private void DrainEventFd(int wakeFd) {
    ulong value = 0;
    Span<byte> buffer = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref value, 1));
    while (_syscalls.Read(wakeFd, buffer) > 0) {
    }
  }

  private static bool TryParseEventNodeNumber(string fileName, out int number) {
    if (fileName.StartsWith("event", StringComparison.Ordinal) && fileName.Length > 5) {
      return int.TryParse(fileName.AsSpan(5), out number);
    }

    number = 0;
    return false;
  }

  private List<string> GetSortedEventDevicePaths() {
    if (!Directory.Exists(_inputDirectory)) {
      return [];
    }

    List<(int Number, string Path)> entries = [];
    foreach (string path in Directory.EnumerateFiles(_inputDirectory, "event*")) {
      string name = Path.GetFileName(path);
      if (TryParseEventNodeNumber(name, out int number)) {
        entries.Add((number, path));
      }
    }

    entries.Sort((a, b) => a.Number.CompareTo(b.Number));
    List<string> paths = new(entries.Count);
    for (int i = 0; i < entries.Count; i++) {
      paths.Add(entries[i].Path);
    }

    return paths;
  }
}
