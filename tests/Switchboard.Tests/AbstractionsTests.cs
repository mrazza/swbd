using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Abstractions;

namespace Switchboard.Tests;

public sealed class AbstractionsTests {
  [Fact]
  public void ActionInvocationStoresAllFields() {
    var parameters = JsonElement.Parse("""{"button":"ptt"}""");
    var invocation = new ActionInvocation(
        "ptt-1",
        "button",
        TriggerPhase.Pressed,
        parameters,
        KeyCode.MouseSide,
        ModifierMask.Ctrl | ModifierMask.Shift);

    Assert.Equal("ptt-1", invocation.BindingId);
    Assert.Equal("button", invocation.Action);
    Assert.Equal(TriggerPhase.Pressed, invocation.Phase);
    Assert.Equal(parameters, invocation.Parameters);
    Assert.Equal(KeyCode.MouseSide, invocation.TriggerKey);
    Assert.Equal(ModifierMask.Ctrl | ModifierMask.Shift, invocation.ActiveModifiers);
  }

  [Fact]
  public void InputDeviceInfoStoresAllFieldsAndDefaultAccessibility() {
    IReadOnlySet<KeyCode> keys = new HashSet<KeyCode>([KeyCode.A, KeyCode.MouseSide]);
    var accessible = new InputDeviceInfo(
        "/dev/input/event0",
        "Test Keyboard",
        "/dev/input/event0",
        true,
        false,
        keys);

    Assert.Equal("/dev/input/event0", accessible.Id);
    Assert.Equal("Test Keyboard", accessible.Name);
    Assert.Equal("/dev/input/event0", accessible.Path);
    Assert.True(accessible.HasKeyboardKeys);
    Assert.False(accessible.HasMouseButtons);
    Assert.Same(keys, accessible.SupportedKeys);
    Assert.True(accessible.IsAccessible);

    var inaccessible = new InputDeviceInfo(
        "/dev/input/event1",
        "Locked Mouse",
        "/dev/input/event1",
        false,
        true,
        keys,
        IsAccessible: false);
    Assert.False(inaccessible.IsAccessible);
    Assert.Equal("Locked Mouse", inaccessible.Name);
  }

  [Fact]
  public void InputEventStoresAllFields() {
    var ev = new InputEvent(
        KeyCode.F13,
        KeyEventType.Press,
        "/dev/input/event2",
        "Mock Keyboard",
        123456789L);

    Assert.Equal(KeyCode.F13, ev.Key);
    Assert.Equal(KeyEventType.Press, ev.Type);
    Assert.Equal("/dev/input/event2", ev.DeviceId);
    Assert.Equal("Mock Keyboard", ev.DeviceName);
    Assert.Equal(123456789L, ev.TimestampMicroseconds);
  }

  [Fact]
  public void PluginContextStoresAllFields() {
    var context = new PluginContext(
        "synthetic",
        "/tmp/state/synthetic",
        "/tmp/config",
        NullLogger.Instance);

    Assert.Equal("synthetic", context.PluginId);
    Assert.Equal("/tmp/state/synthetic", context.StateDirectory);
    Assert.Equal("/tmp/config", context.ConfigDirectory);
    Assert.Same(NullLogger.Instance, context.Logger);
  }

  [Fact]
  public void SwallowRuleStoresKeyAndDeviceFilter() {
    var rule = new SwallowRule(KeyCode.F14, "Logitech");

    Assert.Equal(KeyCode.F14, rule.Key);
    Assert.Equal("Logitech", rule.DeviceFilter);
    Assert.Equal(new SwallowRule(KeyCode.F14, "Logitech"), rule);
  }
}
