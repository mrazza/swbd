using System.Runtime.InteropServices;
using System.Text;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

internal sealed class FakeEvdevNode {
  public string Path { get; init; } = "/dev/input/event0";

  public int? OpenError { get; set; }

  public string? DeviceName { get; set; } = "Fake Keyboard";

  public byte[]? RawNameBytes { get; set; }

  public int? NameIoctlReturnLength { get; set; }

  public bool FailInputIdIoctl { get; set; }

  public NativeMethods.InputId InputId { get; set; } = new() {
    Bustype = 3,
    Vendor = 0x1234,
    Product = 0x5678,
    Version = 1,
  };

  public byte[] EvBits { get; } = new byte[(NativeMethods.EvMax / 8) + 1];

  public byte[] KeyBits { get; } = new byte[(NativeMethods.KeyCnt + 7) / 8];

  public byte[] RelBits { get; } = new byte[(NativeMethods.RelCnt + 7) / 8];

  public byte[] AbsBits { get; } = new byte[(NativeMethods.AbsCnt + 7) / 8];

  public byte[] MscBits { get; } = new byte[(NativeMethods.MscCnt + 7) / 8];

  public byte[] SwBits { get; } = new byte[(NativeMethods.SwCnt + 7) / 8];

  public byte[] LedBits { get; } = new byte[(NativeMethods.LedCnt + 7) / 8];

  public byte[] SndBits { get; } = new byte[(NativeMethods.SndCnt + 7) / 8];

  public byte[] PropBits { get; } = new byte[(NativeMethods.InputPropCnt + 7) / 8];

  public Dictionary<int, NativeMethods.InputAbsInfo> AbsInfos { get; } = [];

  public HashSet<int> FailGabsAxes { get; } = [];

  public bool FailPropIoctl { get; set; }

  public HashSet<nuint> FailIoctlRequests { get; } = [];

  public HashSet<nuint> FailIoctlRequestsOnSecondCall { get; } = [];

  public Dictionary<nuint, int> IoctlCallCounts { get; } = [];

  public Func<nuint, Exception?>? IoctlExceptionFactory { get; set; }

  public Queue<byte[]?> KeyStatePolls { get; } = new();

  public bool FailKeyStateIoctl { get; set; }

  public int? GrabError { get; set; }

  public Exception? GrabException { get; set; }

  public Queue<Func<byte[]?, nint>> ReadActions { get; } = new();

  public List<nuint> GrabCalls { get; } = [];

  public int AssignedFd { get; set; } = -1;

  public bool Closed { get; set; }

  public FakeEvdevNode SetEvBit(ushort evType) {
    SetBit(EvBits, evType);
    return this;
  }

  public FakeEvdevNode SetKeyBit(int code) {
    SetEvBit(NativeMethods.EvKey);
    SetBit(KeyBits, code);
    return this;
  }

  public FakeEvdevNode SetRelBit(int code) {
    SetEvBit(NativeMethods.EvRel);
    SetBit(RelBits, code);
    return this;
  }

  public FakeEvdevNode SetAbsBit(int axis, NativeMethods.InputAbsInfo? info = null) {
    SetEvBit(NativeMethods.EvAbs);
    SetBit(AbsBits, axis);
    if (info.HasValue) {
      AbsInfos[axis] = info.Value;
    }

    return this;
  }

  public FakeEvdevNode SetMscBit(int code) {
    SetEvBit(NativeMethods.EvMsc);
    SetBit(MscBits, code);
    return this;
  }

  public FakeEvdevNode SetSwBit(int code) {
    SetEvBit(NativeMethods.EvSw);
    SetBit(SwBits, code);
    return this;
  }

  public FakeEvdevNode SetLedBit(int code) {
    SetEvBit(NativeMethods.EvLed);
    SetBit(LedBits, code);
    return this;
  }

  public FakeEvdevNode SetSndBit(int code) {
    SetEvBit(NativeMethods.EvSnd);
    SetBit(SndBits, code);
    return this;
  }

  public FakeEvdevNode SetPropBit(int prop) {
    SetBit(PropBits, prop);
    return this;
  }

  public static void SetBit(byte[] bits, int bitIndex) {
    bits[bitIndex >> 3] |= (byte)(1 << (bitIndex & 7));
  }
}

internal delegate nint FakeWriteHandler(ReadOnlySpan<byte> buffer);

internal delegate nint FakeReadHandler(Span<byte> buffer);

internal delegate int FakeEpollWaitHandler(Span<NativeMethods.EpollEventItem> results);

internal sealed class FakeLinuxSyscalls : ILinuxSyscalls {
  private int _nextFd = 100;
  private int _lastError;

  private readonly Dictionary<string, FakeEvdevNode> _nodesByPath = new(StringComparer.Ordinal);
  private readonly Dictionary<int, FakeEvdevNode> _nodesByFd = [];
  private readonly HashSet<int> _uinputFds = [];
  private readonly HashSet<int> _closedFds = [];
  private readonly Dictionary<int, (int Op, uint Events, ulong Data)> _epollTracked = [];

  private readonly Queue<FakeEpollWaitHandler> _epollQueue = new();
  private readonly object _epollLock = new();
  private readonly Queue<FakeReadHandler> _inotifyReads = new();
  private readonly Queue<FakeWriteHandler> _uinputWrites = new();
  private readonly Queue<Func<nint>> _wakeReads = new();

  private readonly object _lock = new();

  public int EpollFd { get; private set; } = -1;

  public int WakeFd { get; private set; } = -1;

  public int InotifyFd { get; private set; } = -1;

  public int? EpollCreateError { get; set; }

  public int? EventFdError { get; set; }

  public int? InotifyInitError { get; set; }

  public int? InotifyAddWatchError { get; set; }

  public int? EpollAddWakeError { get; set; }

  public int? EpollAddInotifyError { get; set; }

  public Dictionary<string, int> EpollAddDeviceErrors { get; } = new(StringComparer.Ordinal);

  public int? UinputOpenError { get; set; }

  public HashSet<(nuint Request, nuint Arg)> FailUinputIoctlArgs { get; } = [];

  public HashSet<nuint> FailUinputIoctlRequests { get; } = [];

  public Dictionary<nuint, int> UinputIoctlErrors { get; } = [];

  public Func<nuint, Exception?>? UinputIoctlExceptionFactory { get; set; }

  public List<(nuint Request, nuint Arg)> RecordedUinputIoctls { get; } = [];

  public List<byte[]> RecordedUinputSetupBytes { get; } = [];

  public List<NativeMethods.UinputAbsSetup> RecordedUinputAbsSetups { get; } = [];

  public List<byte> WrittenUinputBytes { get; } = [];

  public List<int> SleepCalls { get; } = [];

  public int WakeSignalCount { get; private set; }

  public bool AutoEnqueueWakeOnSignal { get; set; } = true;

  public Func<string, bool>? FileExistsOverride { get; set; }

  public Func<string, string>? ReadAllTextOverride { get; set; }

  public IReadOnlySet<int> ClosedFds => _closedFds;

  public void SetLastError(int errno) {
    lock (_lock) {
      _lastError = errno;
    }
  }

  public void RegisterDevice(FakeEvdevNode node) {
    lock (_lock) {
      _nodesByPath[node.Path] = node;
    }
  }

  public void EnqueueEpollBatch(params NativeMethods.EpollEventItem[] items) {
    EnqueueEpollCallback(results => {
      int count = Math.Min(items.Length, results.Length);
      for (int i = 0; i < count; i++) {
        results[i] = items[i];
      }

      return count;
    });
  }

  public void EnqueueEpollError(int errno) {
    EnqueueEpollCallback(_ => {
      _lastError = errno;
      return -1;
    });
  }

  public void EnqueueEpollCallback(FakeEpollWaitHandler callback) {
    lock (_epollLock) {
      _epollQueue.Enqueue(callback);
      Monitor.Pulse(_epollLock);
    }
  }

  public void EnqueueInotifyBytes(byte[] payload) {
    lock (_lock) {
      _inotifyReads.Enqueue(buf => {
        int toCopy = Math.Min(payload.Length, buf.Length);
        payload.AsSpan(0, toCopy).CopyTo(buf);
        return toCopy;
      });
    }
  }

  public void EnqueueInotifyError(int errno) {
    lock (_lock) {
      _inotifyReads.Enqueue(_ => {
        _lastError = errno;
        return -1;
      });
    }
  }

  public void EnqueueInotifyEof() {
    lock (_lock) {
      _inotifyReads.Enqueue(_ => 0);
    }
  }

  public void EnqueueDeviceEvents(
      FakeEvdevNode node,
      params NativeMethods.InputEventNative[] events) {
    byte[] bytes = MemoryMarshal.AsBytes(events.AsSpan()).ToArray();
    EnqueueDeviceRawRead(node, bytes);
  }

  public void EnqueueDeviceRawRead(FakeEvdevNode node, byte[] bytes) {
    lock (_lock) {
      node.ReadActions.Enqueue(dst => {
        if (dst is not null) {
          Array.Copy(bytes, dst, Math.Min(bytes.Length, dst.Length));
        }

        return bytes.Length;
      });
    }
  }

  public void EnqueueDeviceReadError(FakeEvdevNode node, int errno) {
    lock (_lock) {
      node.ReadActions.Enqueue(_ => {
        _lastError = errno;
        return -1;
      });
    }
  }

  public void EnqueueDeviceReadEof(FakeEvdevNode node) {
    lock (_lock) {
      node.ReadActions.Enqueue(_ => 0);
    }
  }

  public void EnqueueUinputWriteResult(FakeWriteHandler action) {
    lock (_lock) {
      _uinputWrites.Enqueue(action);
    }
  }

  public void EnqueueWakeRead(nint result, int errno = 0) {
    lock (_lock) {
      _wakeReads.Enqueue(() => {
        if (result < 0) {
          _lastError = errno;
        }

        return result;
      });
    }
  }

  public List<NativeMethods.InputEventNative> GetWrittenUinputEvents() {
    lock (_lock) {
      byte[] raw = [.. WrittenUinputBytes];
      ReadOnlySpan<NativeMethods.InputEventNative> span =
          MemoryMarshal.Cast<byte, NativeMethods.InputEventNative>(raw);
      return [.. span];
    }
  }

  public static string DecodeSetupName(byte[] setupBytes) {
    int idSize = Marshal.SizeOf<NativeMethods.InputId>();
    ReadOnlySpan<byte> nameSlice = setupBytes.AsSpan(idSize, NativeMethods.UinputMaxNameSize);
    int nul = nameSlice.IndexOf((byte)0);
    int len = nul >= 0 ? nul : nameSlice.Length;
    return Encoding.UTF8.GetString(nameSlice[..len]);
  }

  public static byte[] BuildInotifyPayload(
      params (uint Mask, string? Name, bool IncludeNul, uint? ExplicitLen)[] entries) {
    using MemoryStream ms = new();
    int headerSize = Marshal.SizeOf<NativeMethods.InotifyEventHeader>();
    byte[] headerBytes = new byte[headerSize];
    foreach ((uint mask, string? name, bool includeNul, uint? explicitLen) in entries) {
      byte[] nameBytes = name is null
          ? []
          : includeNul
              ? [.. Encoding.UTF8.GetBytes(name), 0]
              : Encoding.UTF8.GetBytes(name);
      uint len = explicitLen ?? (uint)nameBytes.Length;

      NativeMethods.InotifyEventHeader header = new() {
        Wd = 1,
        Mask = mask,
        Cookie = 0,
        Len = len,
      };
      MemoryMarshal.Write(headerBytes, in header);
      ms.Write(headerBytes, 0, headerBytes.Length);
      if (nameBytes.Length > 0) {
        ms.Write(nameBytes, 0, nameBytes.Length);
      }
    }

    return ms.ToArray();
  }

  public static NativeMethods.InputEventNative MakeEvent(
      ushort type,
      ushort code,
      int value,
      long seconds = 1,
      long microseconds = 500) =>
      new() {
        Seconds = seconds,
        Microseconds = microseconds,
        Type = type,
        Code = code,
        Value = value,
      };

  public int Open(string pathname, int flags) {
    lock (_lock) {
      if (pathname == "/dev/uinput") {
        if (UinputOpenError.HasValue) {
          _lastError = UinputOpenError.Value;
          return -1;
        }

        int ufd = _nextFd++;
        _uinputFds.Add(ufd);
        return ufd;
      }

      if (!_nodesByPath.TryGetValue(pathname, out FakeEvdevNode? node)) {
        _lastError = NativeMethods.ErrnoEnoent;
        return -1;
      }

      if (node.OpenError.HasValue) {
        _lastError = node.OpenError.Value;
        return -1;
      }

      int fd = _nextFd++;
      node.AssignedFd = fd;
      node.Closed = false;
      _nodesByFd[fd] = node;
      return fd;
    }
  }

  public int Close(int fd) {
    lock (_lock) {
      _closedFds.Add(fd);
      if (_nodesByFd.TryGetValue(fd, out FakeEvdevNode? node)) {
        node.Closed = true;
      }

      return 0;
    }
  }

  public nint Read(int fd, Span<byte> buffer) {
    lock (_lock) {
      if (fd == WakeFd) {
        if (_wakeReads.Count > 0) {
          return _wakeReads.Dequeue()();
        }

        _lastError = NativeMethods.ErrnoEagain;
        return -1;
      }

      if (fd == InotifyFd) {
        if (_inotifyReads.Count > 0) {
          return _inotifyReads.Dequeue()(buffer);
        }

        _lastError = NativeMethods.ErrnoEagain;
        return -1;
      }

      if (_nodesByFd.TryGetValue(fd, out FakeEvdevNode? node)) {
        if (node.ReadActions.Count == 0) {
          _lastError = NativeMethods.ErrnoEagain;
          return -1;
        }

        byte[] temp = new byte[buffer.Length];
        nint res = node.ReadActions.Dequeue()(temp);
        if (res > 0) {
          int toCopy = Math.Min((int)res, buffer.Length);
          temp.AsSpan(0, toCopy).CopyTo(buffer);
          return toCopy;
        }

        return res;
      }

      _lastError = NativeMethods.ErrnoEbadf;
      return -1;
    }
  }

  public nint Write(int fd, ReadOnlySpan<byte> buffer) {
    bool shouldWake = false;
    lock (_lock) {
      if (fd == WakeFd) {
        WakeSignalCount++;
        _wakeReads.Enqueue(() => sizeof(ulong));
        shouldWake = AutoEnqueueWakeOnSignal;
        if (!shouldWake) {
          return buffer.Length;
        }
      } else if (_uinputFds.Contains(fd)) {
        if (_uinputWrites.Count > 0) {
          return _uinputWrites.Dequeue()(buffer);
        }

        WrittenUinputBytes.AddRange(buffer);
        return buffer.Length;
      } else {
        _lastError = NativeMethods.ErrnoEbadf;
        return -1;
      }
    }

    if (shouldWake) {
      EnqueueEpollBatch(new NativeMethods.EpollEventItem(NativeMethods.EpollIn, ulong.MaxValue));
    }

    return buffer.Length;
  }

  public int Ioctl(int fd, nuint request, Span<byte> buffer) {
    lock (_lock) {
      if (_uinputFds.Contains(fd)) {
        Exception? uex = UinputIoctlExceptionFactory?.Invoke(request);
        if (uex is not null) {
          throw uex;
        }

        if (FailUinputIoctlRequests.Contains(request)) {
          _lastError = UinputIoctlErrors.TryGetValue(request, out int err)
              ? err
              : NativeMethods.ErrnoEbusy;
          return -1;
        }

        if (request == NativeMethods.UiDevSetup) {
          RecordedUinputSetupBytes.Add(buffer.ToArray());
          return 0;
        }

        if (request == NativeMethods.UiAbsSetup) {
          RecordedUinputAbsSetups.Add(MemoryMarshal.Read<NativeMethods.UinputAbsSetup>(buffer));
          return 0;
        }

        return 0;
      }

      if (!_nodesByFd.TryGetValue(fd, out FakeEvdevNode? node)) {
        _lastError = NativeMethods.ErrnoEbadf;
        return -1;
      }

      Exception? ex = node.IoctlExceptionFactory?.Invoke(request);
      if (ex is not null) {
        throw ex;
      }

      int callNumber = node.IoctlCallCounts.TryGetValue(request, out int prev) ? prev + 1 : 1;
      node.IoctlCallCounts[request] = callNumber;

      if (node.FailIoctlRequests.Contains(request) ||
          (callNumber >= 2 && node.FailIoctlRequestsOnSecondCall.Contains(request))) {
        _lastError = NativeMethods.ErrnoEbusy;
        return -1;
      }

      if (request == NativeMethods.EviocGname(256)) {
        if (node.NameIoctlReturnLength.HasValue && node.NameIoctlReturnLength.Value <= 0) {
          return node.NameIoctlReturnLength.Value;
        }

        byte[] nameBytes;
        if (node.RawNameBytes is not null) {
          nameBytes = node.RawNameBytes;
        } else if (node.DeviceName is not null) {
          nameBytes = [.. Encoding.UTF8.GetBytes(node.DeviceName), 0];
        } else {
          return -1;
        }

        int copyLen = Math.Min(nameBytes.Length, buffer.Length);
        nameBytes.AsSpan(0, copyLen).CopyTo(buffer);
        return node.NameIoctlReturnLength ?? copyLen;
      }

      if ((ulong)request == (ulong)NativeMethods.EviocGid) {
        if (node.FailInputIdIoctl) {
          return -1;
        }

        NativeMethods.InputId id = node.InputId;
        MemoryMarshal.Write(buffer, in id);
        return 0;
      }

      if (request == NativeMethods.EviocGkey((uint)((NativeMethods.KeyCnt + 7) / 8))) {
        if (node.FailKeyStateIoctl) {
          return -1;
        }

        if (node.KeyStatePolls.Count > 0) {
          byte[]? pollBits = node.KeyStatePolls.Dequeue();
          if (pollBits is not null) {
            int len = Math.Min(pollBits.Length, buffer.Length);
            pollBits.AsSpan(0, len).CopyTo(buffer);
          }
        }

        return 0;
      }

      if (request == NativeMethods.EviocGbit(0, (uint)node.EvBits.Length)) {
        node.EvBits.AsSpan().CopyTo(buffer);
        return node.EvBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvKey, (uint)node.KeyBits.Length)) {
        node.KeyBits.AsSpan().CopyTo(buffer);
        return node.KeyBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvRel, (uint)node.RelBits.Length)) {
        node.RelBits.AsSpan().CopyTo(buffer);
        return node.RelBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvAbs, (uint)node.AbsBits.Length)) {
        node.AbsBits.AsSpan().CopyTo(buffer);
        return node.AbsBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvMsc, (uint)node.MscBits.Length)) {
        node.MscBits.AsSpan().CopyTo(buffer);
        return node.MscBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvSw, (uint)node.SwBits.Length)) {
        node.SwBits.AsSpan().CopyTo(buffer);
        return node.SwBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvLed, (uint)node.LedBits.Length)) {
        node.LedBits.AsSpan().CopyTo(buffer);
        return node.LedBits.Length;
      }

      if (request == NativeMethods.EviocGbit(NativeMethods.EvSnd, (uint)node.SndBits.Length)) {
        node.SndBits.AsSpan().CopyTo(buffer);
        return node.SndBits.Length;
      }

      if (request == NativeMethods.EviocGprop((uint)node.PropBits.Length)) {
        if (node.FailPropIoctl) {
          return -1;
        }

        node.PropBits.AsSpan().CopyTo(buffer);
        return node.PropBits.Length;
      }

      for (int axis = 0; axis < NativeMethods.AbsCnt; axis++) {
        if (request == NativeMethods.EviocGabs((uint)axis)) {
          if (node.FailGabsAxes.Contains(axis)) {
            return -1;
          }

          NativeMethods.InputAbsInfo info =
              node.AbsInfos.TryGetValue(axis, out NativeMethods.InputAbsInfo found)
                  ? found
                  : default;
          MemoryMarshal.Write(buffer, in info);
          return 0;
        }
      }

      return -1;
    }
  }

  public int Ioctl(int fd, nuint request, nuint arg) {
    lock (_lock) {
      if (_uinputFds.Contains(fd)) {
        Exception? uex = UinputIoctlExceptionFactory?.Invoke(request);
        if (uex is not null) {
          throw uex;
        }

        RecordedUinputIoctls.Add((request, arg));

        if (FailUinputIoctlRequests.Contains(request) ||
            FailUinputIoctlArgs.Contains((request, arg))) {
          _lastError = UinputIoctlErrors.TryGetValue(request, out int err)
              ? err
              : NativeMethods.ErrnoEbusy;
          return -1;
        }

        return 0;
      }

      if (_nodesByFd.TryGetValue(fd, out FakeEvdevNode? node) &&
          request == NativeMethods.EviocGrab) {
        if (arg == 1 && node.GrabException is not null) {
          throw node.GrabException;
        }

        node.GrabCalls.Add(arg);
        if (arg == 1 && node.GrabError.HasValue) {
          _lastError = node.GrabError.Value;
          return -1;
        }

        return 0;
      }

      _lastError = NativeMethods.ErrnoEbadf;
      return -1;
    }
  }

  public int EpollCreate1(int flags) {
    lock (_lock) {
      if (EpollCreateError.HasValue) {
        _lastError = EpollCreateError.Value;
        return -1;
      }

      EpollFd = _nextFd++;
      return EpollFd;
    }
  }

  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data) {
    lock (_lock) {
      if (op == NativeMethods.EpollCtlAdd) {
        if (fd == WakeFd && EpollAddWakeError.HasValue) {
          _lastError = EpollAddWakeError.Value;
          return -1;
        }

        if (fd == InotifyFd && EpollAddInotifyError.HasValue) {
          _lastError = EpollAddInotifyError.Value;
          return -1;
        }

        if (_nodesByFd.TryGetValue(fd, out FakeEvdevNode? node) &&
            EpollAddDeviceErrors.TryGetValue(node.Path, out int err)) {
          _lastError = err;
          return -1;
        }

        _epollTracked[fd] = (op, events, data);
        return 0;
      }

      _epollTracked.Remove(fd);
      return 0;
    }
  }

  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout) {
    FakeEpollWaitHandler callback;
    lock (_epollLock) {
      while (_epollQueue.Count == 0) {
        Monitor.Wait(_epollLock);
      }

      callback = _epollQueue.Dequeue();
    }

    return callback(results);
  }

  public int InotifyInit1(int flags) {
    lock (_lock) {
      if (InotifyInitError.HasValue) {
        _lastError = InotifyInitError.Value;
        return -1;
      }

      InotifyFd = _nextFd++;
      return InotifyFd;
    }
  }

  public int InotifyAddWatch(int fd, string pathname, uint mask) {
    lock (_lock) {
      if (InotifyAddWatchError.HasValue) {
        _lastError = InotifyAddWatchError.Value;
        return -1;
      }

      return 1;
    }
  }

  public int EventFd(uint initval, int flags) {
    lock (_lock) {
      if (EventFdError.HasValue) {
        _lastError = EventFdError.Value;
        return -1;
      }

      WakeFd = _nextFd++;
      return WakeFd;
    }
  }

  public int GetLastError() {
    lock (_lock) {
      return _lastError;
    }
  }

  public bool FileExists(string path) =>
      FileExistsOverride is not null ? FileExistsOverride(path) : File.Exists(path);

  public string ReadAllText(string path) =>
      ReadAllTextOverride is not null ? ReadAllTextOverride(path) : File.ReadAllText(path);

  public void Sleep(int milliseconds) {
    lock (_lock) {
      SleepCalls.Add(milliseconds);
    }
  }
}
