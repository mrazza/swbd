using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Input.Linux;

/// <summary>
/// Grabs an evdev device and mirrors non-swallowed input frames through a virtual uinput device.
/// </summary>
internal sealed unsafe class UinputMirror : IDisposable {
  private const string _uinputPath = "/dev/uinput";
  private const int _keyReleasePollTimeoutMs = 500;
  private const int _keyReleasePollIntervalMs = 10;

  private readonly EvdevDevice _device;
  private readonly ILogger _logger;
  private readonly ILinuxSyscalls _syscalls;
  private readonly List<NativeMethods.InputEventNative> _frameBuffer = [];
  private int _uinputFd;
  private bool _disposed;

  private UinputMirror(
      EvdevDevice device,
      int uinputFd,
      ILogger logger,
      ILinuxSyscalls syscalls) {
    _device = device;
    _uinputFd = uinputFd;
    _logger = logger;
    _syscalls = syscalls;
  }

  /// <summary>
  /// Returns whether <paramref name="device"/> matches any rule in <paramref name="rules"/>.
  /// </summary>
  public static bool MatchesAnyRule(EvdevDevice device, IReadOnlyList<SwallowRule> rules) {
    for (int i = 0; i < rules.Count; i++) {
      SwallowRule rule = rules[i];
      if (device.HasKey(rule.Key) && device.MatchesFilter(rule.DeviceFilter)) {
        return true;
      }
    }

    return false;
  }

  /// <summary>
  /// Creates a virtual uinput mirror and grabs <paramref name="device"/>, returning
  /// <see langword="null"/> on failure.
  /// </summary>
  public static UinputMirror? TryCreate(
      EvdevDevice device,
      ILogger? logger,
      ILinuxSyscalls syscalls,
      int keyReleasePollIntervalMs = _keyReleasePollIntervalMs) {
    ILogger resolvedLogger = logger ?? NullLogger.Instance;
    if (!WaitForHeldKeysRelease(device.Fd, syscalls, keyReleasePollIntervalMs)) {
      Log.ProceedingWithUinputGrabWhileHeld(resolvedLogger, device.Name);
    }

    int uinputFd = syscalls.Open(
        _uinputPath,
        NativeMethods.OpenWriteOnly | NativeMethods.OpenNonBlock | NativeMethods.OpenCloExec);

    if (uinputFd < 0) {
      int errno = syscalls.GetLastError();
      Log.CannotOpenUinput(resolvedLogger, _uinputPath, errno, device.Name);
      return null;
    }

    bool deviceCreated = false;
    try {
      if (!CloneCapabilities(device.Fd, uinputFd, syscalls)) {
        Log.CloneCapabilitiesFailed(resolvedLogger, device.Name, _uinputPath);
        syscalls.Close(uinputFd);
        return null;
      }

      NativeMethods.UinputSetup setup = default;
      setup.Id = device.InputId;
      setup.FfEffectsMax = 0;
      WriteTruncatedUtf8Name(
          EvdevKeyMap.VirtualDevicePrefix + device.Name,
          setup.Name,
          NativeMethods.UinputMaxNameSize);

      if (syscalls.Ioctl(
              uinputFd,
              NativeMethods.UiDevSetup,
              MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref setup, 1))) < 0) {
        int errno = syscalls.GetLastError();
        Log.UiDevSetupFailed(resolvedLogger, device.Name, errno);
        syscalls.Close(uinputFd);
        return null;
      }

      if (syscalls.Ioctl(uinputFd, NativeMethods.UiDevCreate, (nuint)0) < 0) {
        int errno = syscalls.GetLastError();
        Log.UiDevCreateFailed(resolvedLogger, device.Name, errno);
        syscalls.Close(uinputFd);
        return null;
      }

      deviceCreated = true;

      if (syscalls.Ioctl(device.Fd, NativeMethods.EviocGrab, (nuint)1) < 0) {
        int errno = syscalls.GetLastError();
        Log.EviocGrabFailed(resolvedLogger, device.Name, device.Path, errno);
        _ = syscalls.Ioctl(uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
        syscalls.Close(uinputFd);
        return null;
      }

      Log.CreatedUinputMirror(resolvedLogger, device.Name, device.Path);
      return new UinputMirror(device, uinputFd, resolvedLogger, syscalls);
    } catch {
      if (deviceCreated) {
        _ = syscalls.Ioctl(uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
      }

      syscalls.Close(uinputFd);
      throw;
    }
  }

  /// <summary>
  /// Buffers a native evdev event and flushes or forwards frames on sync boundaries.
  /// </summary>
  public void ProcessNativeEvent(
      in NativeMethods.InputEventNative ev,
      InputEventHandler onEvent) {
    if (ev.Type == NativeMethods.EvSyn) {
      if (ev.Code == NativeMethods.SynDropped) {
        _frameBuffer.Clear();
        WriteEvents([ev]);
        return;
      }

      if (ev.Code == NativeMethods.SynReport) {
        FlushFrame(ev, onEvent);
        return;
      }
    }

    _frameBuffer.Add(ev);
  }

  /// <inheritdoc />
  public void Dispose() {
    if (_disposed) {
      return;
    }

    _disposed = true;

    if (_device.Fd >= 0) {
      _ = _syscalls.Ioctl(_device.Fd, NativeMethods.EviocGrab, (nuint)0);
    }

    _ = _syscalls.Ioctl(_uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
    _ = _syscalls.Close(_uinputFd);
    _uinputFd = -1;
  }

  /// <summary>
  /// Computes the largest byte length within <paramref name="maxTextBytes"/> that ends on a valid
  /// UTF-8 code point boundary.
  /// </summary>
  internal static int GetUtf8TruncationLength(ReadOnlySpan<byte> utf8, int maxTextBytes) {
    int length = Math.Min(utf8.Length, maxTextBytes);

    if (utf8.Length > maxTextBytes) {
      while (length > 0 && (utf8[length] & 0xC0) == 0x80) {
        length--;
      }
    }

    return length;
  }

  private void FlushFrame(
      in NativeMethods.InputEventNative synEvent,
      InputEventHandler onEvent) {
    int count = _frameBuffer.Count;
    if (count == 0) {
      return;
    }

    bool[]? rentedDropFlags = count <= 64 ? null : new bool[count];
    Span<bool> dropFlags = rentedDropFlags is not null
        ? rentedDropFlags
        : stackalloc bool[count];
    dropFlags.Clear();

    int lastMscScanIndex = -1;
    int keptCount = count;

    for (int i = 0; i < count; i++) {
      NativeMethods.InputEventNative item = _frameBuffer[i];
      if (item.Type == NativeMethods.EvMsc && item.Code == NativeMethods.MscScan) {
        lastMscScanIndex = i;
        continue;
      }

      if (item.Type == NativeMethods.EvKey &&
          item.Value is 0 or 1 or 2 &&
          EvdevKeyMap.TryToKeyCode(item.Code, out KeyCode keyCode)) {
        var eventType = (KeyEventType)item.Value;
        _device.TrackKeyState(keyCode, eventType);

        long timestampUs = (item.Seconds * 1_000_000L) + item.Microseconds;
        InputEvent inputEvent = new(keyCode, eventType, _device.Id, _device.Name, timestampUs);
        bool swallow = onEvent(in inputEvent);
        if (swallow) {
          dropFlags[i] = true;
          keptCount--;
          if (lastMscScanIndex >= 0) {
            dropFlags[lastMscScanIndex] = true;
            keptCount--;
          }
        }
      }

      lastMscScanIndex = -1;
    }

    if (keptCount > 0) {
      int totalToWrite = keptCount + 1;
      NativeMethods.InputEventNative[]? rentedOut = totalToWrite <= 65
          ? null
          : new NativeMethods.InputEventNative[totalToWrite];
      Span<NativeMethods.InputEventNative> outgoing = rentedOut is not null
          ? rentedOut
          : stackalloc NativeMethods.InputEventNative[totalToWrite];

      int writeIndex = 0;
      for (int i = 0; i < count; i++) {
        if (!dropFlags[i]) {
          outgoing[writeIndex++] = _frameBuffer[i];
        }
      }

      outgoing[writeIndex] = synEvent;
      WriteEvents(outgoing);
    }

    _frameBuffer.Clear();
  }

  private void WriteEvents(ReadOnlySpan<NativeMethods.InputEventNative> events) {
    if (_uinputFd < 0) {
      return;
    }

    ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(events);
    int offset = 0;
    while (offset < bytes.Length) {
      nint written = _syscalls.Write(_uinputFd, bytes[offset..]);
      if (written > 0) {
        offset += (int)written;
        continue;
      }

      if (written < 0) {
        int errno = _syscalls.GetLastError();
        if (errno == NativeMethods.ErrnoEintr) {
          continue;
        }

        if (errno != NativeMethods.ErrnoEagain) {
          Log.UinputWriteFailed(_logger, _device.Name, errno);
        }
      }

      break;
    }
  }

  private static bool WaitForHeldKeysRelease(
      int deviceFd,
      ILinuxSyscalls syscalls,
      int keyReleasePollIntervalMs) {
    const int keyBytes = (NativeMethods.KeyCnt + 7) / 8;
    Span<byte> keyState = stackalloc byte[keyBytes];
    const int maxIterations = _keyReleasePollTimeoutMs / _keyReleasePollIntervalMs;

    for (int attempt = 0; attempt <= maxIterations; attempt++) {
      keyState.Clear();
      if (syscalls.Ioctl(
              deviceFd,
              NativeMethods.EviocGkey((uint)keyState.Length),
              keyState) < 0) {
        return false;
      }

      bool anyPressed = false;
      for (int i = 0; i < keyState.Length; i++) {
        if (keyState[i] != 0) {
          anyPressed = true;
          break;
        }
      }

      if (!anyPressed) {
        return true;
      }

      if (attempt < maxIterations) {
        Thread.Sleep(keyReleasePollIntervalMs);
      }
    }

    return false;
  }

  private static bool CloneCapabilities(int srcFd, int uinputFd, ILinuxSyscalls syscalls) {
    Span<byte> evBits = stackalloc byte[(NativeMethods.EvMax / 8) + 1];
    evBits.Clear();
    if (syscalls.Ioctl(
            srcFd,
            NativeMethods.EviocGbit(0, (uint)evBits.Length),
            evBits) < 0) {
      return false;
    }

    // Deliberately omit EV_REP so the kernel does not run a second autorepeat timer on top of
    // forwarded physical EV_KEY value=2 repeat events. Also omit EV_FF.
    if (!CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvKey,
            NativeMethods.KeyCnt,
            NativeMethods.UiSetKeyBit,
            syscalls) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvRel,
            NativeMethods.RelCnt,
            NativeMethods.UiSetRelBit,
            syscalls) ||
        !CloneAbsAxisBits(srcFd, uinputFd, evBits, syscalls) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvMsc,
            NativeMethods.MscCnt,
            NativeMethods.UiSetMscBit,
            syscalls) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvSw,
            NativeMethods.SwCnt,
            NativeMethods.UiSetSwBit,
            syscalls) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvLed,
            NativeMethods.LedCnt,
            NativeMethods.UiSetLedBit,
            syscalls) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvSnd,
            NativeMethods.SndCnt,
            NativeMethods.UiSetSndBit,
            syscalls)) {
      return false;
    }

    Span<byte> propBits = stackalloc byte[(NativeMethods.InputPropCnt + 7) / 8];
    propBits.Clear();
    if (syscalls.Ioctl(
            srcFd,
            NativeMethods.EviocGprop((uint)propBits.Length),
            propBits) >= 0) {
      for (int prop = 0; prop < NativeMethods.InputPropCnt; prop++) {
        if (EvdevDevice.TestBit(propBits, prop) &&
            syscalls.Ioctl(uinputFd, NativeMethods.UiSetPropBit, (nuint)prop) < 0) {
          return false;
        }
      }
    }

    return true;
  }

  private static bool CloneEventBits(
      int srcFd,
      int uinputFd,
      ReadOnlySpan<byte> evBits,
      ushort evType,
      int maxCount,
      nuint uiSetBitIoctl,
      ILinuxSyscalls syscalls) {
    if (!EvdevDevice.TestBit(evBits, evType)) {
      return true;
    }

    if (syscalls.Ioctl(uinputFd, NativeMethods.UiSetEvBit, evType) < 0) {
      return false;
    }

    Span<byte> bits = stackalloc byte[(maxCount + 7) / 8];
    bits.Clear();
    if (syscalls.Ioctl(
            srcFd,
            NativeMethods.EviocGbit(evType, (uint)bits.Length),
            bits) < 0) {
      return false;
    }

    for (int code = 0; code < maxCount; code++) {
      if (EvdevDevice.TestBit(bits, code) &&
          syscalls.Ioctl(uinputFd, uiSetBitIoctl, (nuint)code) < 0) {
        return false;
      }
    }

    return true;
  }

  private static bool CloneAbsAxisBits(
      int srcFd,
      int uinputFd,
      ReadOnlySpan<byte> evBits,
      ILinuxSyscalls syscalls) {
    if (!EvdevDevice.TestBit(evBits, NativeMethods.EvAbs)) {
      return true;
    }

    if (syscalls.Ioctl(uinputFd, NativeMethods.UiSetEvBit, NativeMethods.EvAbs) < 0) {
      return false;
    }

    Span<byte> absBits = stackalloc byte[(NativeMethods.AbsCnt + 7) / 8];
    absBits.Clear();
    if (syscalls.Ioctl(
            srcFd,
            NativeMethods.EviocGbit(NativeMethods.EvAbs, (uint)absBits.Length),
            absBits) < 0) {
      return false;
    }

    for (int absCode = 0; absCode < NativeMethods.AbsCnt; absCode++) {
      if (!EvdevDevice.TestBit(absBits, absCode)) {
        continue;
      }

      if (syscalls.Ioctl(uinputFd, NativeMethods.UiSetAbsBit, (nuint)absCode) < 0) {
        return false;
      }

      NativeMethods.InputAbsInfo absInfo = default;
      if (syscalls.Ioctl(
              srcFd,
              NativeMethods.EviocGabs((uint)absCode),
              MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref absInfo, 1))) < 0) {
        continue;
      }

      NativeMethods.UinputAbsSetup absSetup = new() {
        Code = (ushort)absCode,
        Reserved = 0,
        AbsInfo = absInfo,
      };
      if (syscalls.Ioctl(
              uinputFd,
              NativeMethods.UiAbsSetup,
              MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref absSetup, 1))) < 0) {
        return false;
      }
    }

    return true;
  }

  private static void WriteTruncatedUtf8Name(string name, byte* dest, int maxBufferBytes) {
    byte[] utf8 = Encoding.UTF8.GetBytes(name);
    int length = GetUtf8TruncationLength(utf8, maxBufferBytes - 1);

    for (int i = 0; i < length; i++) {
      dest[i] = utf8[i];
    }

    dest[length] = 0;
  }
}
