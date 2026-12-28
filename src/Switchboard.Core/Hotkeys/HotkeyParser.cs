using System.Globalization;
using Switchboard.Abstractions;

namespace Switchboard.Core.Hotkeys;

/// <summary>
/// Parses human-friendly and Linux evdev hotkey strings into <see cref="HotkeySpec"/> values.
/// </summary>
public static class HotkeyParser {
  private static readonly HashSet<string> _genericModifierTokens = new(
      StringComparer.OrdinalIgnoreCase) {
    "ctrl",
    "control",
    "shift",
    "alt",
    "super",
    "meta",
    "win",
    "windows",
  };

  private static readonly Dictionary<string, ModifierMask> _modifierTokens = new(
      StringComparer.OrdinalIgnoreCase) {
    ["ctrl"] = ModifierMask.Ctrl,
    ["control"] = ModifierMask.Ctrl,
    ["leftctrl"] = ModifierMask.Ctrl,
    ["rightctrl"] = ModifierMask.Ctrl,
    ["lctrl"] = ModifierMask.Ctrl,
    ["rctrl"] = ModifierMask.Ctrl,
    ["key_leftctrl"] = ModifierMask.Ctrl,
    ["key_rightctrl"] = ModifierMask.Ctrl,

    ["shift"] = ModifierMask.Shift,
    ["leftshift"] = ModifierMask.Shift,
    ["rightshift"] = ModifierMask.Shift,
    ["lshift"] = ModifierMask.Shift,
    ["rshift"] = ModifierMask.Shift,
    ["key_leftshift"] = ModifierMask.Shift,
    ["key_rightshift"] = ModifierMask.Shift,

    ["alt"] = ModifierMask.Alt,
    ["leftalt"] = ModifierMask.Alt,
    ["rightalt"] = ModifierMask.Alt,
    ["lalt"] = ModifierMask.Alt,
    ["ralt"] = ModifierMask.Alt,
    ["altgr"] = ModifierMask.Alt,
    ["key_leftalt"] = ModifierMask.Alt,
    ["key_rightalt"] = ModifierMask.Alt,

    ["super"] = ModifierMask.Meta,
    ["meta"] = ModifierMask.Meta,
    ["win"] = ModifierMask.Meta,
    ["windows"] = ModifierMask.Meta,
    ["leftmeta"] = ModifierMask.Meta,
    ["rightmeta"] = ModifierMask.Meta,
    ["lmeta"] = ModifierMask.Meta,
    ["rmeta"] = ModifierMask.Meta,
    ["leftwin"] = ModifierMask.Meta,
    ["rightwin"] = ModifierMask.Meta,
    ["lwin"] = ModifierMask.Meta,
    ["rwin"] = ModifierMask.Meta,
    ["leftsuper"] = ModifierMask.Meta,
    ["rightsuper"] = ModifierMask.Meta,
    ["lsuper"] = ModifierMask.Meta,
    ["rsuper"] = ModifierMask.Meta,
    ["key_leftmeta"] = ModifierMask.Meta,
    ["key_rightmeta"] = ModifierMask.Meta,
  };

  private static readonly Dictionary<string, KeyCode> _keyAliases = CreateKeyAliasMap();

  /// <summary>
  /// Attempts to parse <paramref name="expression"/> into a <see cref="HotkeySpec"/>.
  /// </summary>
  public static bool TryParse(string expression, out HotkeySpec spec, out string? error) {
    spec = default;

    if (string.IsNullOrWhiteSpace(expression)) {
      error = "Hotkey expression cannot be empty.";
      return false;
    }

    string[] rawTokens = expression.Split('+');
    ModifierMask modifiers = ModifierMask.None;

    for (int i = 0; i < rawTokens.Length - 1; i++) {
      string token = rawTokens[i].Trim();
      if (token.Length == 0) {
        error = "Empty modifier token in hotkey expression.";
        return false;
      }

      if (!_modifierTokens.TryGetValue(token, out ModifierMask mod)) {
        error = $"Unknown modifier token '{token}' in hotkey expression.";
        return false;
      }

      modifiers |= mod;
    }

    string finalToken = rawTokens[^1].Trim();
    if (finalToken.Length == 0) {
      error = "Missing trigger key after '+' in hotkey expression.";
      return false;
    }

    if (_genericModifierTokens.Contains(finalToken)) {
      error =
          $"Generic modifier '{finalToken}' cannot be the final trigger key; " +
          "use a specific key (such as RightCtrl) or add a non-modifier key.";
      return false;
    }

    if (!TryResolveKeyCode(finalToken, out KeyCode key)) {
      error = $"Unknown key token '{finalToken}'.";
      return false;
    }

    spec = new HotkeySpec(modifiers, key);
    error = null;
    return true;
  }

  /// <summary>
  /// Parses <paramref name="expression"/> or throws <see cref="FormatException"/> on failure.
  /// </summary>
  public static HotkeySpec Parse(string expression) {
    if (!TryParse(expression, out HotkeySpec spec, out string? error)) {
      throw new FormatException(error ?? $"Invalid hotkey expression '{expression}'.");
    }

    return spec;
  }

  private static bool TryResolveKeyCode(string token, out KeyCode key) {
    if (_keyAliases.TryGetValue(token, out key)) {
      return true;
    }

    if (token.Length > 0 && !char.IsDigit(token[0]) && token[0] != '-' &&
        Enum.TryParse(token, ignoreCase: true, out key) &&
        key != KeyCode.None &&
        Enum.IsDefined(key)) {
      return true;
    }

    key = KeyCode.None;
    return false;
  }

  private static Dictionary<string, KeyCode> CreateKeyAliasMap() {
    Dictionary<string, KeyCode> map = new(StringComparer.OrdinalIgnoreCase);

    // Letters
    for (char c = 'A'; c <= 'Z'; c++) {
      KeyCode letterKey = Enum.Parse<KeyCode>(c.ToString());
      map[$"KEY_{c}"] = letterKey;
    }

    // Digits
    for (int d = 0; d <= 9; d++) {
      KeyCode digitKey = Enum.Parse<KeyCode>($"D{d}");
      map[d.ToString(CultureInfo.InvariantCulture)] = digitKey;
      map[$"KEY_{d}"] = digitKey;
    }

    // Function keys
    for (int f = 1; f <= 24; f++) {
      KeyCode fnKey = Enum.Parse<KeyCode>($"F{f}");
      map[$"KEY_F{f}"] = fnKey;
    }

    // Specific modifiers
    map["lctrl"] = KeyCode.LeftCtrl;
    map["key_leftctrl"] = KeyCode.LeftCtrl;
    map["rctrl"] = KeyCode.RightCtrl;
    map["key_rightctrl"] = KeyCode.RightCtrl;
    map["lshift"] = KeyCode.LeftShift;
    map["key_leftshift"] = KeyCode.LeftShift;
    map["rshift"] = KeyCode.RightShift;
    map["key_rightshift"] = KeyCode.RightShift;
    map["lalt"] = KeyCode.LeftAlt;
    map["key_leftalt"] = KeyCode.LeftAlt;
    map["ralt"] = KeyCode.RightAlt;
    map["altgr"] = KeyCode.RightAlt;
    map["key_rightalt"] = KeyCode.RightAlt;
    map["lmeta"] = KeyCode.LeftMeta;
    map["lwin"] = KeyCode.LeftMeta;
    map["lsuper"] = KeyCode.LeftMeta;
    map["leftwin"] = KeyCode.LeftMeta;
    map["leftsuper"] = KeyCode.LeftMeta;
    map["key_leftmeta"] = KeyCode.LeftMeta;
    map["rmeta"] = KeyCode.RightMeta;
    map["rwin"] = KeyCode.RightMeta;
    map["rsuper"] = KeyCode.RightMeta;
    map["rightwin"] = KeyCode.RightMeta;
    map["rightsuper"] = KeyCode.RightMeta;
    map["key_rightmeta"] = KeyCode.RightMeta;

    // Navigation & control
    map["esc"] = KeyCode.Escape;
    map["key_esc"] = KeyCode.Escape;
    map["key_tab"] = KeyCode.Tab;
    map["caps"] = KeyCode.CapsLock;
    map["key_capslock"] = KeyCode.CapsLock;
    map["return"] = KeyCode.Enter;
    map["ret"] = KeyCode.Enter;
    map["key_enter"] = KeyCode.Enter;
    map["spacebar"] = KeyCode.Space;
    map["key_space"] = KeyCode.Space;
    map["bs"] = KeyCode.Backspace;
    map["key_backspace"] = KeyCode.Backspace;
    map["ins"] = KeyCode.Insert;
    map["key_insert"] = KeyCode.Insert;
    map["del"] = KeyCode.Delete;
    map["key_delete"] = KeyCode.Delete;
    map["key_home"] = KeyCode.Home;
    map["key_end"] = KeyCode.End;
    map["pgup"] = KeyCode.PageUp;
    map["key_pageup"] = KeyCode.PageUp;
    map["pgdn"] = KeyCode.PageDown;
    map["pgdown"] = KeyCode.PageDown;
    map["key_pagedown"] = KeyCode.PageDown;
    map["key_up"] = KeyCode.Up;
    map["key_down"] = KeyCode.Down;
    map["key_left"] = KeyCode.Left;
    map["key_right"] = KeyCode.Right;
    map["prtsc"] = KeyCode.PrintScreen;
    map["sysrq"] = KeyCode.PrintScreen;
    map["key_sysrq"] = KeyCode.PrintScreen;
    map["key_print"] = KeyCode.PrintScreen;
    map["scrlk"] = KeyCode.ScrollLock;
    map["key_scrolllock"] = KeyCode.ScrollLock;
    map["break"] = KeyCode.Pause;
    map["key_pause"] = KeyCode.Pause;
    map["apps"] = KeyCode.Menu;
    map["contextmenu"] = KeyCode.Menu;
    map["key_menu"] = KeyCode.Menu;

    // Punctuation
    map["backquote"] = KeyCode.Grave;
    map["tilde"] = KeyCode.Grave;
    map["backtick"] = KeyCode.Grave;
    map["`"] = KeyCode.Grave;
    map["~"] = KeyCode.Grave;
    map["key_grave"] = KeyCode.Grave;
    map["-"] = KeyCode.Minus;
    map["key_minus"] = KeyCode.Minus;
    map["equals"] = KeyCode.Equal;
    map["="] = KeyCode.Equal;
    map["key_equal"] = KeyCode.Equal;
    map["["] = KeyCode.LeftBracket;
    map["key_leftbrace"] = KeyCode.LeftBracket;
    map["]"] = KeyCode.RightBracket;
    map["key_rightbrace"] = KeyCode.RightBracket;
    map["\\"] = KeyCode.Backslash;
    map["key_backslash"] = KeyCode.Backslash;
    map[";"] = KeyCode.Semicolon;
    map["key_semicolon"] = KeyCode.Semicolon;
    map["quote"] = KeyCode.Apostrophe;
    map["'"] = KeyCode.Apostrophe;
    map["key_apostrophe"] = KeyCode.Apostrophe;
    map[","] = KeyCode.Comma;
    map["key_comma"] = KeyCode.Comma;
    map["dot"] = KeyCode.Period;
    map["."] = KeyCode.Period;
    map["key_dot"] = KeyCode.Period;
    map["/"] = KeyCode.Slash;
    map["key_slash"] = KeyCode.Slash;

    // Numpad
    map["key_numlock"] = KeyCode.NumLock;
    for (int d = 0; d <= 9; d++) {
      KeyCode npKey = Enum.Parse<KeyCode>($"Numpad{d}");
      map[$"kp{d}"] = npKey;
      map[$"key_kp{d}"] = npKey;
    }

    map["kpdivide"] = KeyCode.NumpadDivide;
    map["key_kpslash"] = KeyCode.NumpadDivide;
    map["kpmultiply"] = KeyCode.NumpadMultiply;
    map["key_kpasterisk"] = KeyCode.NumpadMultiply;
    map["kpsubtract"] = KeyCode.NumpadSubtract;
    map["key_kpminus"] = KeyCode.NumpadSubtract;
    map["kpadd"] = KeyCode.NumpadAdd;
    map["key_kpplus"] = KeyCode.NumpadAdd;
    map["kpenter"] = KeyCode.NumpadEnter;
    map["key_kpenter"] = KeyCode.NumpadEnter;
    map["kpdecimal"] = KeyCode.NumpadDecimal;
    map["key_kpdot"] = KeyCode.NumpadDecimal;

    // Media / Audio
    map["key_mute"] = KeyCode.Mute;
    map["voldown"] = KeyCode.VolumeDown;
    map["key_volumedown"] = KeyCode.VolumeDown;
    map["volup"] = KeyCode.VolumeUp;
    map["key_volumeup"] = KeyCode.VolumeUp;
    map["playpause"] = KeyCode.MediaPlayPause;
    map["key_playpause"] = KeyCode.MediaPlayPause;
    map["key_stopcd"] = KeyCode.MediaStop;
    map["nexttrack"] = KeyCode.MediaNext;
    map["key_nextsong"] = KeyCode.MediaNext;
    map["prevtrack"] = KeyCode.MediaPrevious;
    map["previoustrack"] = KeyCode.MediaPrevious;
    map["key_previoussong"] = KeyCode.MediaPrevious;
    map["key_micmute"] = KeyCode.MicMute;

    // Mouse buttons
    map["mouse1"] = KeyCode.MouseLeft;
    map["lmb"] = KeyCode.MouseLeft;
    map["btn_left"] = KeyCode.MouseLeft;
    map["mouse2"] = KeyCode.MouseRight;
    map["rmb"] = KeyCode.MouseRight;
    map["btn_right"] = KeyCode.MouseRight;
    map["mouse3"] = KeyCode.MouseMiddle;
    map["mmb"] = KeyCode.MouseMiddle;
    map["btn_middle"] = KeyCode.MouseMiddle;
    map["mouse4"] = KeyCode.MouseSide;
    map["btn_side"] = KeyCode.MouseSide;
    map["mouse5"] = KeyCode.MouseExtra;
    map["btn_extra"] = KeyCode.MouseExtra;
    map["btn_forward"] = KeyCode.MouseForward;
    map["btn_back"] = KeyCode.MouseBack;
    map["btn_task"] = KeyCode.MouseTask;

    return map;
  }
}
