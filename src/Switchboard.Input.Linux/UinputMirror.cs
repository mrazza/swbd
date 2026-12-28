using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Input.Linux;

internal sealed unsafe class UinputMirror : IDisposable {
  private const string _uinputPath = "/dev/uinput";
  private const int _keyReleasePollTimeoutMs = 500;
  private const int _keyReleasePollIntervalMs = 10;

  private readonly EvdevDevice _device;
  private readonly ILogger _logger;
  private readonly List<NativeMethods.InputEventNative> _frameBuffer = [];
  private int _uinputFd;
  private bool _disposed;

  private UinputMirror(EvdevDevice device, int uinputFd, ILogger logger) {
    _device = device;
    _uinputFd = uinputFd;
    _logger = logger;
  }

  public static bool MatchesAnyRule(EvdevDevice device, IReadOnlyList<SwallowRule> rules) {
    for (int i = 0; i < rules.Count; i++) {
      SwallowRule rule = rules[i];
      if (device.HasKey(rule.Key) && device.MatchesFilter(rule.DeviceFilter)) {
        return true;
      }
    }

    return false;
  }

  public static UinputMirror? TryCreate(EvdevDevice device, ILogger? logger) {
    ILogger resolvedLogger = logger ?? NullLogger.Instance;
    if (!WaitForHeldKeysRelease(device.Fd)) {
      Log.ProceedingWithUinputGrabWhileHeld(resolvedLogger, device.Name);
    }

    int uinputFd = NativeMethods.Open(
        _uinputPath,
        NativeMethods.OpenWriteOnly | NativeMethods.OpenNonBlock | NativeMethods.OpenCloExec);

    if (uinputFd < 0) {
      int errno = Marshal.GetLastPInvokeError();
      Log.CannotOpenUinput(resolvedLogger, _uinputPath, errno, device.Name);
      return null;
    }

    bool deviceCreated = false;
    try {
      if (!CloneCapabilities(device.Fd, uinputFd)) {
        Log.CloneCapabilitiesFailed(resolvedLogger, device.Name, _uinputPath);
        NativeMethods.Close(uinputFd);
        return null;
      }

      NativeMethods.UinputSetup setup = default;
      setup.Id = device.InputId;
      setup.FfEffectsMax = 0;
      WriteTruncatedUtf8Name(
          EvdevKeyMap.VirtualDevicePrefix + device.Name,
          setup.Name,
          NativeMethods.UinputMaxNameSize);

      if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiDevSetup, &setup) < 0) {
        int errno = Marshal.GetLastPInvokeError();
        Log.UiDevSetupFailed(resolvedLogger, device.Name, errno);
        NativeMethods.Close(uinputFd);
        return null;
      }

      if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiDevCreate, (nuint)0) < 0) {
        int errno = Marshal.GetLastPInvokeError();
        Log.UiDevCreateFailed(resolvedLogger, device.Name, errno);
        NativeMethods.Close(uinputFd);
        return null;
      }

      deviceCreated = true;

      if (NativeMethods.Ioctl(device.Fd, NativeMethods.EviocGrab, (nuint)1) < 0) {
        int errno = Marshal.GetLastPInvokeError();
        Log.EviocGrabFailed(resolvedLogger, device.Name, device.Path, errno);
        _ = NativeMethods.Ioctl(uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
        NativeMethods.Close(uinputFd);
        return null;
      }

      Log.CreatedUinputMirror(resolvedLogger, device.Name, device.Path);
      return new UinputMirror(device, uinputFd, resolvedLogger);
    } catch {
      if (deviceCreated) {
        _ = NativeMethods.Ioctl(uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
      }

      NativeMethods.Close(uinputFd);
      throw;
    }
  }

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

  public void Dispose() {
    if (_disposed) {
      return;
    }

    _disposed = true;

    if (_device.Fd >= 0) {
      _ = NativeMethods.Ioctl(_device.Fd, NativeMethods.EviocGrab, (nuint)0);
    }

    if (_uinputFd >= 0) {
      _ = NativeMethods.Ioctl(_uinputFd, NativeMethods.UiDevDestroy, (nuint)0);
      _ = NativeMethods.Close(_uinputFd);
      _uinputFd = -1;
    }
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
          if (lastMscScanIndex >= 0 && !dropFlags[lastMscScanIndex]) {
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
    if (_uinputFd < 0 || events.IsEmpty) {
      return;
    }

    int totalBytes = events.Length * sizeof(NativeMethods.InputEventNative);
    fixed (NativeMethods.InputEventNative* pEvents = events) {
      byte* ptr = (byte*)pEvents;
      int offset = 0;
      while (offset < totalBytes) {
        nint written = NativeMethods.Write(_uinputFd, ptr + offset, (nuint)(totalBytes - offset));
        if (written > 0) {
          offset += (int)written;
          continue;
        }

        if (written < 0) {
          int errno = Marshal.GetLastPInvokeError();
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
  }

  private static bool WaitForHeldKeysRelease(int deviceFd) {
    const int keyBytes = (NativeMethods.KeyCnt + 7) / 8;
    Span<byte> keyState = stackalloc byte[keyBytes];
    int maxIterations = _keyReleasePollTimeoutMs / _keyReleasePollIntervalMs;

    for (int attempt = 0; attempt <= maxIterations; attempt++) {
      keyState.Clear();
      fixed (byte* pKeyState = keyState) {
        if (NativeMethods.Ioctl(
                deviceFd,
                NativeMethods.EviocGkey((uint)keyState.Length),
                pKeyState) < 0) {
          return false;
        }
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
        Thread.Sleep(_keyReleasePollIntervalMs);
      }
    }

    return false;
  }

  private static bool CloneCapabilities(int srcFd, int uinputFd) {
    Span<byte> evBits = stackalloc byte[(NativeMethods.EvMax / 8) + 1];
    evBits.Clear();
    fixed (byte* pEvBits = evBits) {
      if (NativeMethods.Ioctl(
              srcFd,
              NativeMethods.EviocGbit(0, (uint)evBits.Length),
              pEvBits) < 0) {
        return false;
      }
    }

    // Deliberately omit EV_REP so the kernel does not run a second autorepeat timer on top of
    // forwarded physical EV_KEY value=2 repeat events. Also omit EV_FF.
    if (!CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvKey,
            NativeMethods.KeyCnt,
            NativeMethods.UiSetKeyBit) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvRel,
            NativeMethods.RelCnt,
            NativeMethods.UiSetRelBit) ||
        !CloneAbsAxisBits(srcFd, uinputFd, evBits) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvMsc,
            NativeMethods.MscCnt,
            NativeMethods.UiSetMscBit) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvSw,
            NativeMethods.SwCnt,
            NativeMethods.UiSetSwBit) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvLed,
            NativeMethods.LedCnt,
            NativeMethods.UiSetLedBit) ||
        !CloneEventBits(
            srcFd,
            uinputFd,
            evBits,
            NativeMethods.EvSnd,
            NativeMethods.SndCnt,
            NativeMethods.UiSetSndBit)) {
      return false;
    }

    Span<byte> propBits = stackalloc byte[(NativeMethods.InputPropCnt + 7) / 8];
    propBits.Clear();
    fixed (byte* pPropBits = propBits) {
      if (NativeMethods.Ioctl(
              srcFd,
              NativeMethods.EviocGprop((uint)propBits.Length),
              pPropBits) >= 0) {
        for (int prop = 0; prop < NativeMethods.InputPropCnt; prop++) {
          if (EvdevDevice.TestBit(propBits, prop) &&
              NativeMethods.Ioctl(uinputFd, NativeMethods.UiSetPropBit, (nuint)prop) < 0) {
            return false;
          }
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
      nuint uiSetBitIoctl) {
    if (!EvdevDevice.TestBit(evBits, evType)) {
      return true;
    }

    if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiSetEvBit, evType) < 0) {
      return false;
    }

    Span<byte> bits = stackalloc byte[(maxCount + 7) / 8];
    bits.Clear();
    fixed (byte* pBits = bits) {
      if (NativeMethods.Ioctl(
              srcFd,
              NativeMethods.EviocGbit(evType, (uint)bits.Length),
              pBits) < 0) {
        return false;
      }
    }

    for (int code = 0; code < maxCount; code++) {
      if (EvdevDevice.TestBit(bits, code) &&
          NativeMethods.Ioctl(uinputFd, uiSetBitIoctl, (nuint)code) < 0) {
        return false;
      }
    }

    return true;
  }

  private static bool CloneAbsAxisBits(int srcFd, int uinputFd, ReadOnlySpan<byte> evBits) {
    if (!EvdevDevice.TestBit(evBits, NativeMethods.EvAbs)) {
      return true;
    }

    if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiSetEvBit, NativeMethods.EvAbs) < 0) {
      return false;
    }

    Span<byte> absBits = stackalloc byte[(NativeMethods.AbsCnt + 7) / 8];
    absBits.Clear();
    fixed (byte* pAbsBits = absBits) {
      if (NativeMethods.Ioctl(
              srcFd,
              NativeMethods.EviocGbit(NativeMethods.EvAbs, (uint)absBits.Length),
              pAbsBits) < 0) {
        return false;
      }
    }

    for (int absCode = 0; absCode < NativeMethods.AbsCnt; absCode++) {
      if (!EvdevDevice.TestBit(absBits, absCode)) {
        continue;
      }

      if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiSetAbsBit, (nuint)absCode) < 0) {
        return false;
      }

      NativeMethods.InputAbsInfo absInfo = default;
      if (NativeMethods.Ioctl(srcFd, NativeMethods.EviocGabs((uint)absCode), &absInfo) < 0) {
        continue;
      }

      NativeMethods.UinputAbsSetup absSetup = new() {
        Code = (ushort)absCode,
        Reserved = 0,
        AbsInfo = absInfo,
      };
      if (NativeMethods.Ioctl(uinputFd, NativeMethods.UiAbsSetup, &absSetup) < 0) {
        return false;
      }
    }

    return true;
  }

  private static void WriteTruncatedUtf8Name(string name, byte* dest, int maxBufferBytes) {
    int maxTextBytes = maxBufferBytes - 1;
    byte[] utf8 = Encoding.UTF8.GetBytes(name);
    int length = Math.Min(utf8.Length, maxTextBytes);

    if (utf8.Length > maxTextBytes) {
      while (length > 0 && (utf8[length] & 0xC0) == 0x80) {
        length--;
      }
    }

    for (int i = 0; i < length; i++) {
      dest[i] = utf8[i];
    }

    dest[length] = 0;
  }
}
