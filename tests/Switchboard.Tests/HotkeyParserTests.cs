using Switchboard.Abstractions;
using Switchboard.Core.Hotkeys;

namespace Switchboard.Tests;

public sealed class HotkeyParserTests {
  [Theory]
  [InlineData("A", ModifierMask.None, KeyCode.A)]
  [InlineData("F13", ModifierMask.None, KeyCode.F13)]
  [InlineData("Space", ModifierMask.None, KeyCode.Space)]
  [InlineData("Escape", ModifierMask.None, KeyCode.Escape)]
  [InlineData("Esc", ModifierMask.None, KeyCode.Escape)]
  [InlineData("Return", ModifierMask.None, KeyCode.Enter)]
  [InlineData("Del", ModifierMask.None, KeyCode.Delete)]
  [InlineData("PgUp", ModifierMask.None, KeyCode.PageUp)]
  [InlineData("PgDn", ModifierMask.None, KeyCode.PageDown)]
  [InlineData("Backquote", ModifierMask.None, KeyCode.Grave)]
  [InlineData("Tilde", ModifierMask.None, KeyCode.Grave)]
  [InlineData("0", ModifierMask.None, KeyCode.D0)]
  [InlineData("9", ModifierMask.None, KeyCode.D9)]
  [InlineData("D5", ModifierMask.None, KeyCode.D5)]
  public void TryParseResolvesFriendlyKeyNames(
      string expression,
      ModifierMask expectedModifiers,
      KeyCode expectedKey) {
    bool parsed = HotkeyParser.TryParse(expression, out HotkeySpec spec, out string? error);

    Assert.True(parsed, error);
    Assert.Null(error);
    Assert.Equal(expectedModifiers, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("Mouse1", KeyCode.MouseLeft)]
  [InlineData("BTN_LEFT", KeyCode.MouseLeft)]
  [InlineData("Mouse2", KeyCode.MouseRight)]
  [InlineData("BTN_RIGHT", KeyCode.MouseRight)]
  [InlineData("Mouse3", KeyCode.MouseMiddle)]
  [InlineData("BTN_MIDDLE", KeyCode.MouseMiddle)]
  [InlineData("Mouse4", KeyCode.MouseSide)]
  [InlineData("BTN_SIDE", KeyCode.MouseSide)]
  [InlineData("Mouse5", KeyCode.MouseExtra)]
  [InlineData("BTN_EXTRA", KeyCode.MouseExtra)]
  [InlineData("BTN_FORWARD", KeyCode.MouseForward)]
  [InlineData("BTN_BACK", KeyCode.MouseBack)]
  [InlineData("BTN_TASK", KeyCode.MouseTask)]
  public void TryParseResolvesMouseAliasesAndEvdevButtons(
      string expression,
      KeyCode expectedKey) {
    bool parsed = HotkeyParser.TryParse(expression, out HotkeySpec spec, out string? error);

    Assert.True(parsed, error);
    Assert.Equal(ModifierMask.None, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("KEY_F13", KeyCode.F13)]
  [InlineData("KEY_RIGHTCTRL", KeyCode.RightCtrl)]
  [InlineData("KEY_GRAVE", KeyCode.Grave)]
  [InlineData("KEY_SYSRQ", KeyCode.PrintScreen)]
  [InlineData("KEY_PRINT", KeyCode.PrintScreen)]
  [InlineData("KEY_A", KeyCode.A)]
  [InlineData("KEY_1", KeyCode.D1)]
  [InlineData("KEY_MICMUTE", KeyCode.MicMute)]
  public void TryParseResolvesLinuxEvdevNames(string expression, KeyCode expectedKey) {
    bool parsed = HotkeyParser.TryParse(expression, out HotkeySpec spec, out string? error);

    Assert.True(parsed, error);
    Assert.Equal(ModifierMask.None, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("Ctrl+Shift+M", ModifierMask.Ctrl | ModifierMask.Shift, KeyCode.M)]
  [InlineData("Super+Alt+Space", ModifierMask.Meta | ModifierMask.Alt, KeyCode.Space)]
  [InlineData("Win+Ctrl+F12", ModifierMask.Meta | ModifierMask.Ctrl, KeyCode.F12)]
  [InlineData("Control+Mouse4", ModifierMask.Ctrl, KeyCode.MouseSide)]
  [InlineData(
      "Meta + Shift + BTN_EXTRA",
      ModifierMask.Meta | ModifierMask.Shift,
      KeyCode.MouseExtra)]
  [InlineData(
      "Ctrl+Shift+Alt+Super+F24",
      ModifierMask.Ctrl | ModifierMask.Shift | ModifierMask.Alt | ModifierMask.Meta,
      KeyCode.F24)]
  public void TryParseResolvesModifierChords(
      string expression,
      ModifierMask expectedModifiers,
      KeyCode expectedKey) {
    bool parsed = HotkeyParser.TryParse(expression, out HotkeySpec spec, out string? error);

    Assert.True(parsed, error);
    Assert.Equal(expectedModifiers, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("RightCtrl", KeyCode.RightCtrl)]
  [InlineData("LeftCtrl", KeyCode.LeftCtrl)]
  [InlineData("RightShift", KeyCode.RightShift)]
  [InlineData("AltGr", KeyCode.RightAlt)]
  [InlineData("LeftMeta", KeyCode.LeftMeta)]
  [InlineData("KEY_RIGHTCTRL", KeyCode.RightCtrl)]
  public void TryParseAllowsSpecificModifierAsSingleKeyTrigger(
      string expression,
      KeyCode expectedKey) {
    bool parsed = HotkeyParser.TryParse(expression, out HotkeySpec spec, out string? error);

    Assert.True(parsed, error);
    Assert.Equal(ModifierMask.None, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("ctrl+shift+m", ModifierMask.Ctrl | ModifierMask.Shift, KeyCode.M)]
  [InlineData("MOUSE4", ModifierMask.None, KeyCode.MouseSide)]
  [InlineData("btn_side", ModifierMask.None, KeyCode.MouseSide)]
  [InlineData("key_f13", ModifierMask.None, KeyCode.F13)]
  [InlineData("sUpEr+aLt+sPaCe", ModifierMask.Meta | ModifierMask.Alt, KeyCode.Space)]
  public void TryParseIsCaseInsensitive(
      string expression,
      ModifierMask expectedModifiers,
      KeyCode expectedKey) {
    HotkeySpec spec = HotkeyParser.Parse(expression);

    Assert.Equal(expectedModifiers, spec.Modifiers);
    Assert.Equal(expectedKey, spec.Key);
  }

  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData("Ctrl")]
  [InlineData("Control")]
  [InlineData("Shift")]
  [InlineData("Alt")]
  [InlineData("Super")]
  [InlineData("Meta")]
  [InlineData("Win")]
  [InlineData("Windows")]
  [InlineData("Ctrl+Shift")]
  [InlineData("Ctrl+")]
  [InlineData("+M")]
  [InlineData("Ctrl++M")]
  [InlineData("NotAModifier+M")]
  [InlineData("Ctrl+NotAKey")]
  [InlineData("None")]
  [InlineData("Mouse4+M")]
  [InlineData("999")]
  [InlineData("-1")]
  public void TryParseRejectsInvalidSyntaxAndGenericModifierFinalTokens(string expression) {
    bool parsed = HotkeyParser.TryParse(expression, out _, out string? error);

    Assert.False(parsed);
    Assert.False(string.IsNullOrWhiteSpace(error));
    Assert.Throws<FormatException>(() => HotkeyParser.Parse(expression));
  }
}
