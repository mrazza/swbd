using System.Collections.Frozen;
using Switchboard.Abstractions;

namespace Switchboard.Input.Linux;

/// <summary>
/// Maps Linux <c>input-event-codes.h</c> codes and names bidirectionally to <see cref="KeyCode"/>.
/// </summary>
public static class EvdevKeyMap {
  /// <summary>Name prefix applied to Switchboard's own virtual uinput mirror devices.</summary>
  public const string VirtualDevicePrefix = "Switchboard Virtual ";

  private const int _maxEvdevTableSize = NativeMethods.KeyCnt;
  private const int _maxKeyCodeValue = (int)KeyCode.MouseTask + 1;

  private static readonly KeyCode[] _evdevToKeyCode = new KeyCode[_maxEvdevTableSize];
  private static readonly string?[] _evdevToName = new string?[_maxEvdevTableSize];
  private static readonly ushort[] _keyCodeToEvdev = new ushort[_maxKeyCodeValue];
  private static readonly FrozenDictionary<string, KeyCode> _nameToKeyCode = BuildMappings();

  /// <summary>
  /// Returns whether <paramref name="deviceName"/> belongs to a Switchboard virtual mirror device.
  /// </summary>
  public static bool IsVirtualSwitchboardDevice(string? deviceName) =>
      !string.IsNullOrEmpty(deviceName) &&
      deviceName.StartsWith(VirtualDevicePrefix, StringComparison.Ordinal);

  /// <summary>
  /// Translates a Linux evdev key/button code into a <see cref="KeyCode"/>.
  /// </summary>
  public static bool TryToKeyCode(ushort evdevCode, out KeyCode key) {
    if (evdevCode < _evdevToKeyCode.Length) {
      KeyCode mapped = _evdevToKeyCode[evdevCode];
      if (mapped != KeyCode.None) {
        key = mapped;
        return true;
      }
    }

    key = KeyCode.None;
    return false;
  }

  /// <summary>
  /// Translates a <see cref="KeyCode"/> into its canonical Linux evdev code.
  /// </summary>
  public static bool TryToEvdevCode(KeyCode key, out ushort evdevCode) {
    int index = (int)key;
    if ((uint)index < (uint)_keyCodeToEvdev.Length && key != KeyCode.None) {
      ushort mapped = _keyCodeToEvdev[index];
      if (mapped != 0) {
        evdevCode = mapped;
        return true;
      }
    }

    evdevCode = 0;
    return false;
  }

  /// <summary>
  /// Looks up the Linux <c>KEY_*</c> or <c>BTN_*</c> name for <paramref name="evdevCode"/>.
  /// </summary>
  public static bool TryGetEvdevName(ushort evdevCode, out string name) {
    if (evdevCode < _evdevToName.Length) {
      string? mapped = _evdevToName[evdevCode];
      if (mapped is not null) {
        name = mapped;
        return true;
      }
    }

    name = string.Empty;
    return false;
  }

  /// <summary>
  /// Parses a Linux <c>KEY_*</c> or <c>BTN_*</c> constant name into a <see cref="KeyCode"/>.
  /// </summary>
  public static bool TryParseEvdevName(string name, out KeyCode key) {
    if (string.IsNullOrWhiteSpace(name)) {
      key = KeyCode.None;
      return false;
    }

    return _nameToKeyCode.TryGetValue(name.Trim(), out key);
  }

  private static FrozenDictionary<string, KeyCode> BuildMappings() {
    Dictionary<string, KeyCode> byName = new(StringComparer.OrdinalIgnoreCase);

    void Register(ushort evdevCode, KeyCode key, string evdevName) {
      _evdevToKeyCode[evdevCode] = key;
      _evdevToName[evdevCode] = evdevName;
      _keyCodeToEvdev[(int)key] = evdevCode;
      byName[evdevName] = key;
    }

    void RegisterAlias(ushort evdevCode, KeyCode key, string evdevName) {
      _evdevToKeyCode[evdevCode] = key;
      _evdevToName[evdevCode] = evdevName;
      byName[evdevName] = key;
    }

    // Navigation & control
    Register(1, KeyCode.Escape, "KEY_ESC");
    Register(14, KeyCode.Backspace, "KEY_BACKSPACE");
    Register(15, KeyCode.Tab, "KEY_TAB");
    Register(28, KeyCode.Enter, "KEY_ENTER");
    Register(57, KeyCode.Space, "KEY_SPACE");
    Register(58, KeyCode.CapsLock, "KEY_CAPSLOCK");
    Register(70, KeyCode.ScrollLock, "KEY_SCROLLLOCK");
    Register(99, KeyCode.PrintScreen, "KEY_SYSRQ");
    RegisterAlias(210, KeyCode.PrintScreen, "KEY_PRINT");
    Register(102, KeyCode.Home, "KEY_HOME");
    Register(103, KeyCode.Up, "KEY_UP");
    Register(104, KeyCode.PageUp, "KEY_PAGEUP");
    Register(105, KeyCode.Left, "KEY_LEFT");
    Register(106, KeyCode.Right, "KEY_RIGHT");
    Register(107, KeyCode.End, "KEY_END");
    Register(108, KeyCode.Down, "KEY_DOWN");
    Register(109, KeyCode.PageDown, "KEY_PAGEDOWN");
    Register(110, KeyCode.Insert, "KEY_INSERT");
    Register(111, KeyCode.Delete, "KEY_DELETE");
    Register(119, KeyCode.Pause, "KEY_PAUSE");
    Register(139, KeyCode.Menu, "KEY_MENU");

    // Digits
    Register(2, KeyCode.D1, "KEY_1");
    Register(3, KeyCode.D2, "KEY_2");
    Register(4, KeyCode.D3, "KEY_3");
    Register(5, KeyCode.D4, "KEY_4");
    Register(6, KeyCode.D5, "KEY_5");
    Register(7, KeyCode.D6, "KEY_6");
    Register(8, KeyCode.D7, "KEY_7");
    Register(9, KeyCode.D8, "KEY_8");
    Register(10, KeyCode.D9, "KEY_9");
    Register(11, KeyCode.D0, "KEY_0");

    // Letters (QWERTY order in input-event-codes.h)
    Register(16, KeyCode.Q, "KEY_Q");
    Register(17, KeyCode.W, "KEY_W");
    Register(18, KeyCode.E, "KEY_E");
    Register(19, KeyCode.R, "KEY_R");
    Register(20, KeyCode.T, "KEY_T");
    Register(21, KeyCode.Y, "KEY_Y");
    Register(22, KeyCode.U, "KEY_U");
    Register(23, KeyCode.I, "KEY_I");
    Register(24, KeyCode.O, "KEY_O");
    Register(25, KeyCode.P, "KEY_P");
    Register(30, KeyCode.A, "KEY_A");
    Register(31, KeyCode.S, "KEY_S");
    Register(32, KeyCode.D, "KEY_D");
    Register(33, KeyCode.F, "KEY_F");
    Register(34, KeyCode.G, "KEY_G");
    Register(35, KeyCode.H, "KEY_H");
    Register(36, KeyCode.J, "KEY_J");
    Register(37, KeyCode.K, "KEY_K");
    Register(38, KeyCode.L, "KEY_L");
    Register(44, KeyCode.Z, "KEY_Z");
    Register(45, KeyCode.X, "KEY_X");
    Register(46, KeyCode.C, "KEY_C");
    Register(47, KeyCode.V, "KEY_V");
    Register(48, KeyCode.B, "KEY_B");
    Register(49, KeyCode.N, "KEY_N");
    Register(50, KeyCode.M, "KEY_M");

    // Punctuation
    Register(12, KeyCode.Minus, "KEY_MINUS");
    Register(13, KeyCode.Equal, "KEY_EQUAL");
    Register(26, KeyCode.LeftBracket, "KEY_LEFTBRACE");
    Register(27, KeyCode.RightBracket, "KEY_RIGHTBRACE");
    Register(39, KeyCode.Semicolon, "KEY_SEMICOLON");
    Register(40, KeyCode.Apostrophe, "KEY_APOSTROPHE");
    Register(41, KeyCode.Grave, "KEY_GRAVE");
    Register(43, KeyCode.Backslash, "KEY_BACKSLASH");
    Register(51, KeyCode.Comma, "KEY_COMMA");
    Register(52, KeyCode.Period, "KEY_DOT");
    Register(53, KeyCode.Slash, "KEY_SLASH");

    // Modifiers
    Register(29, KeyCode.LeftCtrl, "KEY_LEFTCTRL");
    Register(42, KeyCode.LeftShift, "KEY_LEFTSHIFT");
    Register(54, KeyCode.RightShift, "KEY_RIGHTSHIFT");
    Register(56, KeyCode.LeftAlt, "KEY_LEFTALT");
    Register(97, KeyCode.RightCtrl, "KEY_RIGHTCTRL");
    Register(100, KeyCode.RightAlt, "KEY_RIGHTALT");
    Register(125, KeyCode.LeftMeta, "KEY_LEFTMETA");
    Register(126, KeyCode.RightMeta, "KEY_RIGHTMETA");

    // Function keys
    Register(59, KeyCode.F1, "KEY_F1");
    Register(60, KeyCode.F2, "KEY_F2");
    Register(61, KeyCode.F3, "KEY_F3");
    Register(62, KeyCode.F4, "KEY_F4");
    Register(63, KeyCode.F5, "KEY_F5");
    Register(64, KeyCode.F6, "KEY_F6");
    Register(65, KeyCode.F7, "KEY_F7");
    Register(66, KeyCode.F8, "KEY_F8");
    Register(67, KeyCode.F9, "KEY_F9");
    Register(68, KeyCode.F10, "KEY_F10");
    Register(87, KeyCode.F11, "KEY_F11");
    Register(88, KeyCode.F12, "KEY_F12");
    Register(183, KeyCode.F13, "KEY_F13");
    Register(184, KeyCode.F14, "KEY_F14");
    Register(185, KeyCode.F15, "KEY_F15");
    Register(186, KeyCode.F16, "KEY_F16");
    Register(187, KeyCode.F17, "KEY_F17");
    Register(188, KeyCode.F18, "KEY_F18");
    Register(189, KeyCode.F19, "KEY_F19");
    Register(190, KeyCode.F20, "KEY_F20");
    Register(191, KeyCode.F21, "KEY_F21");
    Register(192, KeyCode.F22, "KEY_F22");
    Register(193, KeyCode.F23, "KEY_F23");
    Register(194, KeyCode.F24, "KEY_F24");

    // Numpad
    Register(55, KeyCode.NumpadMultiply, "KEY_KPASTERISK");
    Register(69, KeyCode.NumLock, "KEY_NUMLOCK");
    Register(71, KeyCode.Numpad7, "KEY_KP7");
    Register(72, KeyCode.Numpad8, "KEY_KP8");
    Register(73, KeyCode.Numpad9, "KEY_KP9");
    Register(74, KeyCode.NumpadSubtract, "KEY_KPMINUS");
    Register(75, KeyCode.Numpad4, "KEY_KP4");
    Register(76, KeyCode.Numpad5, "KEY_KP5");
    Register(77, KeyCode.Numpad6, "KEY_KP6");
    Register(78, KeyCode.NumpadAdd, "KEY_KPPLUS");
    Register(79, KeyCode.Numpad1, "KEY_KP1");
    Register(80, KeyCode.Numpad2, "KEY_KP2");
    Register(81, KeyCode.Numpad3, "KEY_KP3");
    Register(82, KeyCode.Numpad0, "KEY_KP0");
    Register(83, KeyCode.NumpadDecimal, "KEY_KPDOT");
    Register(96, KeyCode.NumpadEnter, "KEY_KPENTER");
    Register(98, KeyCode.NumpadDivide, "KEY_KPSLASH");

    // Media / Audio
    Register(113, KeyCode.Mute, "KEY_MUTE");
    Register(114, KeyCode.VolumeDown, "KEY_VOLUMEDOWN");
    Register(115, KeyCode.VolumeUp, "KEY_VOLUMEUP");
    Register(163, KeyCode.MediaNext, "KEY_NEXTSONG");
    Register(164, KeyCode.MediaPlayPause, "KEY_PLAYPAUSE");
    Register(165, KeyCode.MediaPrevious, "KEY_PREVIOUSSONG");
    Register(166, KeyCode.MediaStop, "KEY_STOPCD");
    Register(248, KeyCode.MicMute, "KEY_MICMUTE");

    // Mouse buttons
    Register(0x110, KeyCode.MouseLeft, "BTN_LEFT");
    Register(0x111, KeyCode.MouseRight, "BTN_RIGHT");
    Register(0x112, KeyCode.MouseMiddle, "BTN_MIDDLE");
    Register(0x113, KeyCode.MouseSide, "BTN_SIDE");
    Register(0x114, KeyCode.MouseExtra, "BTN_EXTRA");
    Register(0x115, KeyCode.MouseForward, "BTN_FORWARD");
    Register(0x116, KeyCode.MouseBack, "BTN_BACK");
    Register(0x117, KeyCode.MouseTask, "BTN_TASK");

    return byName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
  }
}
