using Switchboard.Abstractions;
using Switchboard.Core.Config;
using Switchboard.Core.Hotkeys;

namespace Switchboard.Tests;

public sealed class HotkeyEngineTests {
  [Fact]
  public void HoldTriggerEmitsPressedAndReleased() {
    var engine = new HotkeyEngine([Binding("ptt", "Mouse4", trigger: TriggerMode.Hold)]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Release), actions.Add);

    Assert.Equal(2, actions.Count);
    Assert.Equal(TriggerPhase.Pressed, actions[0].Invocation.Phase);
    Assert.Equal(KeyCode.MouseSide, actions[0].Invocation.TriggerKey);
    Assert.Equal(TriggerPhase.Released, actions[1].Invocation.Phase);
    Assert.Equal("ptt", actions[1].Invocation.BindingId);
  }

  [Fact]
  public void PressTriggerEmitsOnlyPressed() {
    var engine = new HotkeyEngine([Binding("mute", "F13", trigger: TriggerMode.Press)]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Release), actions.Add);

    DispatchedAction single = Assert.Single(actions);
    Assert.Equal(TriggerPhase.Pressed, single.Invocation.Phase);
    Assert.Equal("mute", single.Invocation.BindingId);
  }

  [Fact]
  public void ReleaseTriggerEmitsOnlyOnReleaseAfterMatchingPress() {
    var engine = new HotkeyEngine([Binding("rel", "F14", trigger: TriggerMode.Release)]);
    List<DispatchedAction> actions = [];

    // Stray release without prior press should not fire.
    engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Release), actions.Add);
    Assert.Empty(actions);

    engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Press), actions.Add);
    Assert.Empty(actions);

    engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Release), actions.Add);
    DispatchedAction single = Assert.Single(actions);
    Assert.Equal(TriggerPhase.Released, single.Invocation.Phase);
    Assert.Equal("rel", single.Invocation.BindingId);
  }

  [Fact]
  public void MultiDeviceModifierTrackingCombinesKeyboardAndMouse() {
    var engine = new HotkeyEngine([
      Binding("chord-mouse", "Ctrl+Mouse4", trigger: TriggerMode.Hold),
    ]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(
        Event(KeyCode.LeftCtrl, KeyEventType.Press, "/dev/input/event1", "Keyboard"),
        actions.Add);
    engine.ProcessEvent(
        Event(KeyCode.MouseSide, KeyEventType.Press, "/dev/input/event2", "Mouse"),
        actions.Add);
    engine.ProcessEvent(
        Event(KeyCode.MouseSide, KeyEventType.Release, "/dev/input/event2", "Mouse"),
        actions.Add);
    engine.ProcessEvent(
        Event(KeyCode.LeftCtrl, KeyEventType.Release, "/dev/input/event1", "Keyboard"),
        actions.Add);

    Assert.Equal(2, actions.Count);
    Assert.Equal(TriggerPhase.Pressed, actions[0].Invocation.Phase);
    Assert.Equal(ModifierMask.Ctrl, actions[0].Invocation.ActiveModifiers);
    Assert.Equal(TriggerPhase.Released, actions[1].Invocation.Phase);
  }

  [Fact]
  public void ReleasingModifierBeforeTriggerKeyStillEmitsHoldRelease() {
    var engine = new HotkeyEngine([Binding("chord-hold", "Ctrl+M", trigger: TriggerMode.Hold)]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.M, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Release), actions.Add);
    engine.ProcessEvent(Event(KeyCode.M, KeyEventType.Release), actions.Add);

    Assert.Equal(2, actions.Count);
    Assert.Equal(TriggerPhase.Pressed, actions[0].Invocation.Phase);
    Assert.Equal(TriggerPhase.Released, actions[1].Invocation.Phase);
  }

  [Fact]
  public void RepeatEventsAreSuppressedAndPreserveSwallowState() {
    var engine = new HotkeyEngine([
      Binding("swallowed-hold", "F13", trigger: TriggerMode.Hold, swallow: true),
      Binding("unswallowed-press", "F14", trigger: TriggerMode.Press, swallow: false),
    ]);
    List<DispatchedAction> actions = [];

    Assert.True(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Press), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Repeat), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Repeat), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Release), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Repeat), actions.Add));

    Assert.False(engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Press), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Repeat), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Release), actions.Add));

    Assert.Equal(3, actions.Count);
    Assert.Equal(TriggerPhase.Pressed, actions[0].Invocation.Phase);
    Assert.Equal(TriggerPhase.Released, actions[1].Invocation.Phase);
    Assert.Equal("unswallowed-press", actions[2].Invocation.BindingId);
  }

  [Fact]
  public void ChordSpecificityPrefersMostSpecificChordAndAllowsSingleKeyWithUnrelatedMods() {
    var engine = new HotkeyEngine([
      Binding("plain-ptt", "Mouse4", trigger: TriggerMode.Hold),
      Binding("ctrl-ptt", "Ctrl+Mouse4", trigger: TriggerMode.Press),
      Binding("ctrl-shift-ptt", "Ctrl+Shift+Mouse4", trigger: TriggerMode.Press),
    ]);
    List<DispatchedAction> actions = [];

    // Holding unrelated Shift still matches single-key Mouse4.
    engine.ProcessEvent(Event(KeyCode.LeftShift, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Release), actions.Add);
    Assert.Equal(2, actions.Count);
    Assert.All(actions, a => Assert.Equal("plain-ptt", a.Invocation.BindingId));

    // Adding Ctrl with Shift held prefers Ctrl+Shift+Mouse4 over Ctrl+Mouse4 and Mouse4.
    actions.Clear();
    engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Release), actions.Add);
    DispatchedAction mostSpecific = Assert.Single(actions);
    Assert.Equal("ctrl-shift-ptt", mostSpecific.Invocation.BindingId);

    // Releasing Shift leaves Ctrl held, selecting Ctrl+Mouse4 over plain Mouse4.
    actions.Clear();
    engine.ProcessEvent(Event(KeyCode.LeftShift, KeyEventType.Release), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Release), actions.Add);
    DispatchedAction ctrlOnly = Assert.Single(actions);
    Assert.Equal("ctrl-ptt", ctrlOnly.Invocation.BindingId);
  }

  [Fact]
  public void ModifierKeysInChordAreNeverSwallowedUnlessExplicitlyTargeted() {
    var engine = new HotkeyEngine([
      Binding("chord", "Ctrl+Shift+M", trigger: TriggerMode.Press, swallow: true),
      Binding("mod-trigger", "RightCtrl", trigger: TriggerMode.Hold, swallow: true),
    ]);
    List<DispatchedAction> actions = [];

    Assert.False(engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Press), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.LeftShift, KeyEventType.Press), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.M, KeyEventType.Press), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.M, KeyEventType.Release), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.LeftShift, KeyEventType.Release), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Release), actions.Add));

    // Explicit modifier trigger key IS swallowed.
    Assert.True(engine.ProcessEvent(Event(KeyCode.RightCtrl, KeyEventType.Press), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.RightCtrl, KeyEventType.Repeat), actions.Add));
    Assert.True(engine.ProcessEvent(Event(KeyCode.RightCtrl, KeyEventType.Release), actions.Add));

    Assert.Equal(3, actions.Count);
    Assert.Equal("chord", actions[0].Invocation.BindingId);
    Assert.Equal("mod-trigger", actions[1].Invocation.BindingId);
    Assert.Equal(TriggerPhase.Pressed, actions[1].Invocation.Phase);
    Assert.Equal("mod-trigger", actions[2].Invocation.BindingId);
    Assert.Equal(TriggerPhase.Released, actions[2].Invocation.Phase);
  }

  [Fact]
  public void DeviceFilterMatchesByDeviceIdOrNameSubstring() {
    var engine = new HotkeyEngine([
      Binding("by-id", "F13", trigger: TriggerMode.Press, device: "/dev/input/event5"),
      Binding("by-name", "F14", trigger: TriggerMode.Press, device: "logitech"),
    ]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(
        Event(KeyCode.F13, KeyEventType.Press, "/dev/input/event9", "Other"),
        actions.Add);
    engine.ProcessEvent(
        Event(KeyCode.F13, KeyEventType.Press, "/DEV/INPUT/EVENT5", "Other"),
        actions.Add);
    engine.ProcessEvent(
        Event(KeyCode.F14, KeyEventType.Press, "/dev/input/event3", "Logitech G502"),
        actions.Add);

    Assert.Equal(2, actions.Count);
    Assert.Equal("by-id", actions[0].Invocation.BindingId);
    Assert.Equal("by-name", actions[1].Invocation.BindingId);
  }

  [Fact]
  public void ReleaseAllActiveFlushesActiveHoldBindingsAndClearsState() {
    var engine = new HotkeyEngine([
      Binding("hold-1", "Mouse4", trigger: TriggerMode.Hold, swallow: true),
      Binding("hold-2", "Ctrl+F13", trigger: TriggerMode.Hold, swallow: true),
      Binding("rel-1", "F14", trigger: TriggerMode.Release),
    ]);
    List<DispatchedAction> actions = [];

    engine.ProcessEvent(Event(KeyCode.LeftCtrl, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Press), actions.Add);
    engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Press), actions.Add);
    actions.Clear();

    engine.ReleaseAllActive(actions.Add);

    Assert.Equal(2, actions.Count);
    Assert.All(actions, a => Assert.Equal(TriggerPhase.Released, a.Invocation.Phase));
    Assert.Contains(actions, a => a.Invocation.BindingId == "hold-1");
    Assert.Contains(actions, a => a.Invocation.BindingId == "hold-2");

    // Subsequent release/repeat events after ReleaseAllActive should not re-fire or swallow.
    actions.Clear();
    Assert.False(engine.ProcessEvent(Event(KeyCode.MouseSide, KeyEventType.Release), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Repeat), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F14, KeyEventType.Release), actions.Add));
    Assert.Empty(actions);
  }

  [Fact]
  public void GetSwallowRulesDeduplicatesAndExcludesNonSwallowedBindings() {
    var engine = new HotkeyEngine([
      Binding("a", "Mouse4", swallow: true),
      Binding("b", "Ctrl+Mouse4", swallow: true),
      Binding("c", "Mouse4", swallow: true, device: "Logitech"),
      Binding("d", "F13", swallow: false),
    ]);

    IReadOnlyList<SwallowRule> rules = engine.GetSwallowRules();

    Assert.Equal(2, rules.Count);
    Assert.Contains(new SwallowRule(KeyCode.MouseSide, null), rules);
    Assert.Contains(new SwallowRule(KeyCode.MouseSide, "Logitech"), rules);
  }

  [Fact]
  public void ConstructorRejectsInvalidTriggerAndNullBindings() {
    Assert.Throws<ArgumentNullException>(() => new HotkeyEngine(null!));
    Assert.Throws<FormatException>(
        () => new HotkeyEngine([Binding("bad", "F13", trigger: TriggerMode.Invalid)]));
  }

  [Fact]
  public void AllModifierKeysLeftAndRightMapToCombinedMaskAndReleaseCleanly() {
    var engine = new HotkeyEngine([
      Binding("all-mods", "Ctrl+Shift+Alt+Meta+F13", trigger: TriggerMode.Press),
    ]);
    List<DispatchedAction> actions = [];

    KeyCode[] modifiers = [
      KeyCode.RightCtrl,
      KeyCode.RightShift,
      KeyCode.LeftAlt,
      KeyCode.RightAlt,
      KeyCode.LeftMeta,
      KeyCode.RightMeta,
    ];

    foreach (KeyCode mod in modifiers) {
      engine.ProcessEvent(Event(mod, KeyEventType.Press), actions.Add);
    }

    engine.ProcessEvent(Event(KeyCode.F13, KeyEventType.Press), actions.Add);
    DispatchedAction dispatched = Assert.Single(actions);
    Assert.Equal(
        ModifierMask.Ctrl | ModifierMask.Shift | ModifierMask.Alt | ModifierMask.Meta,
        dispatched.Invocation.ActiveModifiers);

    foreach (KeyCode mod in modifiers) {
      engine.ProcessEvent(Event(mod, KeyEventType.Release), actions.Add);
    }

    // Releasing an untracked modifier and passing an unknown KeyEventType are harmless no-ops.
    Assert.False(engine.ProcessEvent(Event(KeyCode.LeftAlt, KeyEventType.Release), actions.Add));
    Assert.False(engine.ProcessEvent(Event(KeyCode.F13, (KeyEventType)99), actions.Add));

    // ReleaseAllActive with no active bindings is also a clean no-op.
    actions.Clear();
    engine.ReleaseAllActive(actions.Add);
    Assert.Empty(actions);
  }

  private static BindingConfig Binding(
      string id,
      string hotkey,
      TriggerMode trigger = TriggerMode.Press,
      bool swallow = false,
      string? device = null,
      string plugin = "ts6",
      string action = "button") =>
      new() {
        Id = id,
        Hotkey = hotkey,
        Trigger = trigger,
        Swallow = swallow,
        Device = device,
        Plugin = plugin,
        Action = action,
      };

  private static InputEvent Event(
      KeyCode key,
      KeyEventType type,
      string deviceId = "/dev/input/event0",
      string deviceName = "Test Keyboard",
      long timestampUs = 1000) =>
      new(key, type, deviceId, deviceName, timestampUs);
}
