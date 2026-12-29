using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Input.Linux;

internal sealed class EvdevDevice : IDisposable {
  public const string DefaultSysfsInputRoot = "/sys/class/input";
  private static readonly HashSet<KeyCode> _emptyKeys = [];

  private readonly HashSet<KeyCode> _supportedKeys;
  private readonly HashSet<KeyCode> _pressedKeys = [];
  private readonly ILinuxSyscalls _syscalls;

  public int Fd => _fd;

  public string Id => Path;

  public string Path { get; }

  public string Name { get; }

  public NativeMethods.InputId InputId { get; }

  public bool HasKeyboardKeys { get; }

  public bool HasMouseButtons { get; }

  public IReadOnlySet<KeyCode> SupportedKeys => _supportedKeys;

  public UinputMirror? Mirror { get; set; }

  private int _fd;
  private bool _disposed;

  private EvdevDevice(
      int fd,
      string path,
      string name,
      NativeMethods.InputId inputId,
      bool hasKeyboardKeys,
      bool hasMouseButtons,
      HashSet<KeyCode> supportedKeys,
      ILinuxSyscalls syscalls) {
    _fd = fd;
    Path = path;
    Name = name;
    InputId = inputId;
    HasKeyboardKeys = hasKeyboardKeys;
    HasMouseButtons = hasMouseButtons;
    _supportedKeys = supportedKeys;
    _syscalls = syscalls;
  }

  public static EvdevDevice? TryOpen(
      string path,
      ILogger? logger,
      out bool permissionDenied,
      ILinuxSyscalls syscalls) {
    permissionDenied = false;
    int fd = syscalls.Open(
        path,
        NativeMethods.OpenReadOnly | NativeMethods.OpenNonBlock | NativeMethods.OpenCloExec);

    if (fd < 0) {
      int errno = syscalls.GetLastError();
      if (errno is NativeMethods.ErrnoEacces or NativeMethods.ErrnoEperm) {
        permissionDenied = true;
      } else if (errno != NativeMethods.ErrnoEnoent && errno != NativeMethods.ErrnoEnodev) {
        Log.FailedToOpenDevice(logger ?? NullLogger.Instance, path, errno);
      }

      return null;
    }

    try {
      string name = ReadDeviceName(fd, syscalls);
      if (EvdevKeyMap.IsVirtualSwitchboardDevice(name)) {
        syscalls.Close(fd);
        return null;
      }

      NativeMethods.InputId inputId = ReadInputId(fd, syscalls);

      Span<byte> evBits = stackalloc byte[(NativeMethods.EvMax / 8) + 1];
      evBits.Clear();
      if (syscalls.Ioctl(
              fd,
              NativeMethods.EviocGbit(0, (uint)evBits.Length),
              evBits) < 0) {
        syscalls.Close(fd);
        return null;
      }

      if (!TestBit(evBits, NativeMethods.EvKey)) {
        syscalls.Close(fd);
        return null;
      }

      const int keyBytes = (NativeMethods.KeyCnt + 7) / 8;
      Span<byte> keyBits = stackalloc byte[keyBytes];
      keyBits.Clear();
      if (syscalls.Ioctl(
              fd,
              NativeMethods.EviocGbit(NativeMethods.EvKey, (uint)keyBits.Length),
              keyBits) < 0) {
        syscalls.Close(fd);
        return null;
      }

      HashSet<KeyCode> supportedKeys = ClassifyKeyBits(
          keyBits,
          out bool hasKeyboardKeys,
          out bool hasMouseButtons);

      if (!hasKeyboardKeys && !hasMouseButtons) {
        syscalls.Close(fd);
        return null;
      }

      return new EvdevDevice(
          fd,
          path,
          name,
          inputId,
          hasKeyboardKeys,
          hasMouseButtons,
          supportedKeys,
          syscalls);
    } catch {
      syscalls.Close(fd);
      throw;
    }
  }

  public static InputDeviceInfo? TryReadInaccessibleInfo(
      string path,
      string sysfsInputRoot = DefaultSysfsInputRoot,
      int? bitsPerWord = null,
      ILinuxSyscalls? syscalls = null) {
    ILinuxSyscalls resolvedSyscalls = syscalls ?? LinuxSyscalls.Instance;
    string eventName = System.IO.Path.GetFileName(path);
    string deviceDir = System.IO.Path.Combine(sysfsInputRoot, eventName, "device");

    string name = TryReadTrimmedFile(
        System.IO.Path.Combine(deviceDir, "name"),
        resolvedSyscalls) ?? "Unknown Device";
    if (EvdevKeyMap.IsVirtualSwitchboardDevice(name)) {
      return null;
    }

    int wordBits = bitsPerWord ?? (IntPtr.Size * 8);
    string? evText = TryReadTrimmedFile(
        System.IO.Path.Combine(deviceDir, "capabilities", "ev"),
        resolvedSyscalls);
    string? keyText = TryReadTrimmedFile(
        System.IO.Path.Combine(deviceDir, "capabilities", "key"),
        resolvedSyscalls);

    if (evText is not null && keyText is not null) {
      Span<byte> evBits = stackalloc byte[(NativeMethods.EvMax / 8) + 1];
      const int keyBytes = (NativeMethods.KeyCnt + 7) / 8;
      Span<byte> keyBits = stackalloc byte[keyBytes];

      if (TryParseSysfsBitmap(evText, evBits, wordBits) &&
          TryParseSysfsBitmap(keyText, keyBits, wordBits)) {
        if (!TestBit(evBits, NativeMethods.EvKey)) {
          return null;
        }

        HashSet<KeyCode> supportedKeys = ClassifyKeyBits(
            keyBits,
            out bool hasKeyboardKeys,
            out bool hasMouseButtons);

        if (!hasKeyboardKeys && !hasMouseButtons) {
          return null;
        }

        return new InputDeviceInfo(
            path,
            name,
            path,
            hasKeyboardKeys,
            hasMouseButtons,
            supportedKeys,
            IsAccessible: false);
      }
    }

    return new InputDeviceInfo(
        path,
        name,
        path,
        HasKeyboardKeys: false,
        HasMouseButtons: false,
        _emptyKeys,
        IsAccessible: false);
  }

  public static bool TryParseSysfsBitmap(
      string text,
      Span<byte> destination,
      int bitsPerWord) {
    destination.Clear();
    if (bitsPerWord is not (32 or 64)) {
      return false;
    }

    string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    if (words.Length == 0) {
      return false;
    }

    int bytesPerWord = bitsPerWord / 8;
    for (int i = 0; i < words.Length; i++) {
      string word = words[words.Length - 1 - i];
      if (!ulong.TryParse(
              word,
              NumberStyles.AllowHexSpecifier,
              CultureInfo.InvariantCulture,
              out ulong value)) {
        return false;
      }

      int byteOffset = i * bytesPerWord;
      for (int b = 0; b < bytesPerWord; b++) {
        int index = byteOffset + b;
        if (index >= destination.Length) {
          break;
        }

        destination[index] = (byte)((value >> (b * 8)) & 0xFF);
      }
    }

    return true;
  }

  public bool HasKey(KeyCode key) => _supportedKeys.Contains(key);

  public bool MatchesFilter(string? deviceFilter) =>
      deviceFilter is null ||
      Path.Equals(deviceFilter, StringComparison.OrdinalIgnoreCase) ||
      Name.Contains(deviceFilter, StringComparison.OrdinalIgnoreCase);

  public void TrackKeyState(KeyCode key, KeyEventType type) {
    if (key == KeyCode.None) {
      return;
    }

    if (type == KeyEventType.Press) {
      _pressedKeys.Add(key);
    } else if (type == KeyEventType.Release) {
      _pressedKeys.Remove(key);
    }
  }

  public List<KeyCode> DrainPressedKeys() {
    if (_pressedKeys.Count == 0) {
      return [];
    }

    List<KeyCode> pressed = [.. _pressedKeys];
    _pressedKeys.Clear();
    return pressed;
  }

  public InputDeviceInfo ToDeviceInfo() =>
      new(Id, Name, Path, HasKeyboardKeys, HasMouseButtons, _supportedKeys);

  public static bool TestBit(ReadOnlySpan<byte> bits, int bitIndex) {
    int byteIndex = bitIndex >> 3;
    if ((uint)byteIndex >= (uint)bits.Length) {
      return false;
    }

    return (bits[byteIndex] & (1 << (bitIndex & 7))) != 0;
  }

  public void Dispose() {
    if (_disposed) {
      return;
    }

    _disposed = true;
    Mirror?.Dispose();
    Mirror = null;

    _syscalls.Close(_fd);
    _fd = -1;
  }

  private static HashSet<KeyCode> ClassifyKeyBits(
      ReadOnlySpan<byte> keyBits,
      out bool hasKeyboardKeys,
      out bool hasMouseButtons) {
    HashSet<KeyCode> supportedKeys = [];
    hasKeyboardKeys = false;
    hasMouseButtons = false;

    for (int code = 0; code < NativeMethods.KeyCnt; code++) {
      if (!TestBit(keyBits, code)) {
        continue;
      }

      if (code >= 0x110 && code <= 0x117) {
        hasMouseButtons = true;
      } else if (code >= 1 && code < 0x100) {
        hasKeyboardKeys = true;
      }

      if (EvdevKeyMap.TryToKeyCode((ushort)code, out KeyCode keyCode)) {
        supportedKeys.Add(keyCode);
      }
    }

    return supportedKeys;
  }

  private static string? TryReadTrimmedFile(string filePath, ILinuxSyscalls syscalls) {
    try {
      if (!syscalls.FileExists(filePath)) {
        return null;
      }

      string text = syscalls.ReadAllText(filePath).Trim();
      return text.Length > 0 ? text : null;
    } catch (IOException) {
      return null;
    } catch (UnauthorizedAccessException) {
      return null;
    }
  }

  private static string ReadDeviceName(int fd, ILinuxSyscalls syscalls) {
    Span<byte> buffer = stackalloc byte[256];
    buffer.Clear();
    int length = syscalls.Ioctl(
        fd,
        NativeMethods.EviocGname((uint)buffer.Length),
        buffer);
    if (length <= 0) {
      return "Unknown Device";
    }

    int nulIndex = buffer.IndexOf((byte)0);
    int byteCount = nulIndex >= 0 ? nulIndex : Math.Min(length, buffer.Length);
    return byteCount > 0 ? Encoding.UTF8.GetString(buffer[..byteCount]) : "Unknown Device";
  }

  private static NativeMethods.InputId ReadInputId(int fd, ILinuxSyscalls syscalls) {
    NativeMethods.InputId id = default;
    if (syscalls.Ioctl(
            fd,
            NativeMethods.EviocGid,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref id, 1))) < 0) {
      return default;
    }

    return id;
  }
}
