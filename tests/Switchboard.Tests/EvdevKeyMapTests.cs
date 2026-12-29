using Switchboard.Abstractions;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

public sealed class EvdevKeyMapTests {
  [Theory]
  [InlineData((ushort)1, KeyCode.Escape, "KEY_ESC")]
  [InlineData((ushort)29, KeyCode.LeftCtrl, "KEY_LEFTCTRL")]
  [InlineData((ushort)30, KeyCode.A, "KEY_A")]
  [InlineData((ushort)42, KeyCode.LeftShift, "KEY_LEFTSHIFT")]
  [InlineData((ushort)50, KeyCode.M, "KEY_M")]
  [InlineData((ushort)54, KeyCode.RightShift, "KEY_RIGHTSHIFT")]
  [InlineData((ushort)56, KeyCode.LeftAlt, "KEY_LEFTALT")]
  [InlineData((ushort)57, KeyCode.Space, "KEY_SPACE")]
  [InlineData((ushort)97, KeyCode.RightCtrl, "KEY_RIGHTCTRL")]
  [InlineData((ushort)99, KeyCode.PrintScreen, "KEY_SYSRQ")]
  [InlineData((ushort)100, KeyCode.RightAlt, "KEY_RIGHTALT")]
  [InlineData((ushort)125, KeyCode.LeftMeta, "KEY_LEFTMETA")]
  [InlineData((ushort)126, KeyCode.RightMeta, "KEY_RIGHTMETA")]
  [InlineData((ushort)183, KeyCode.F13, "KEY_F13")]
  [InlineData((ushort)184, KeyCode.F14, "KEY_F14")]
  [InlineData((ushort)194, KeyCode.F24, "KEY_F24")]
  [InlineData((ushort)248, KeyCode.MicMute, "KEY_MICMUTE")]
  [InlineData((ushort)0x110, KeyCode.MouseLeft, "BTN_LEFT")]
  [InlineData((ushort)0x111, KeyCode.MouseRight, "BTN_RIGHT")]
  [InlineData((ushort)0x112, KeyCode.MouseMiddle, "BTN_MIDDLE")]
  [InlineData((ushort)0x113, KeyCode.MouseSide, "BTN_SIDE")]
  [InlineData((ushort)0x114, KeyCode.MouseExtra, "BTN_EXTRA")]
  [InlineData((ushort)0x115, KeyCode.MouseForward, "BTN_FORWARD")]
  [InlineData((ushort)0x116, KeyCode.MouseBack, "BTN_BACK")]
  [InlineData((ushort)0x117, KeyCode.MouseTask, "BTN_TASK")]
  public void LinuxEventCodesMapBidirectionally(
      ushort evdevCode,
      KeyCode expectedKey,
      string expectedName) {
    Assert.True(EvdevKeyMap.TryToKeyCode(evdevCode, out KeyCode actualKey));
    Assert.Equal(expectedKey, actualKey);

    Assert.True(EvdevKeyMap.TryToEvdevCode(expectedKey, out ushort actualCode));
    Assert.Equal(evdevCode, actualCode);

    Assert.True(EvdevKeyMap.TryGetEvdevName(evdevCode, out string actualName));
    Assert.Equal(expectedName, actualName);

    Assert.True(EvdevKeyMap.TryParseEvdevName(expectedName, out KeyCode parsedKey));
    Assert.Equal(expectedKey, parsedKey);
  }

  [Fact]
  public void KeyPrintAliasMapsToPrintScreenWhileReverseIsSysRq() {
    Assert.True(EvdevKeyMap.TryToKeyCode(210, out KeyCode fromPrint));
    Assert.Equal(KeyCode.PrintScreen, fromPrint);
    Assert.True(EvdevKeyMap.TryParseEvdevName("KEY_PRINT", out KeyCode parsedPrint));
    Assert.Equal(KeyCode.PrintScreen, parsedPrint);
    Assert.True(EvdevKeyMap.TryGetEvdevName(210, out string printName));
    Assert.Equal("KEY_PRINT", printName);

    Assert.True(EvdevKeyMap.TryToEvdevCode(KeyCode.PrintScreen, out ushort canonical));
    Assert.Equal((ushort)99, canonical);
  }

  [Fact]
  public void AllDefinedKeyCodesRoundTripThroughEvdevCodesAndNames() {
    foreach (KeyCode key in Enum.GetValues<KeyCode>()) {
      if (key == KeyCode.None) {
        Assert.False(EvdevKeyMap.TryToEvdevCode(key, out ushort noneCode));
        Assert.Equal((ushort)0, noneCode);
        continue;
      }

      Assert.True(
          EvdevKeyMap.TryToEvdevCode(key, out ushort evdevCode),
          $"Missing evdev mapping for {key}");
      Assert.True(EvdevKeyMap.TryToKeyCode(evdevCode, out KeyCode roundTripped));
      Assert.Equal(key, roundTripped);

      Assert.True(EvdevKeyMap.TryGetEvdevName(evdevCode, out string evdevName));
      Assert.True(EvdevKeyMap.TryParseEvdevName(evdevName, out KeyCode fromName));
      Assert.Equal(key, fromName);
    }
  }

  [Fact]
  public void UnmappedAndOutOfRangeValuesReturnFalse() {
    Assert.False(EvdevKeyMap.TryToKeyCode(0, out KeyCode unmappedKey));
    Assert.Equal(KeyCode.None, unmappedKey);
    Assert.False(EvdevKeyMap.TryToKeyCode(0x2ff, out KeyCode unmappedHighKey));
    Assert.Equal(KeyCode.None, unmappedHighKey);
    Assert.False(EvdevKeyMap.TryToKeyCode(0x300, out KeyCode outOfRangeKey));
    Assert.Equal(KeyCode.None, outOfRangeKey);
    Assert.False(EvdevKeyMap.TryToKeyCode(ushort.MaxValue, out KeyCode maxKey));
    Assert.Equal(KeyCode.None, maxKey);

    Assert.False(EvdevKeyMap.TryToEvdevCode((KeyCode)(-1), out ushort negCode));
    Assert.Equal((ushort)0, negCode);
    Assert.False(EvdevKeyMap.TryToEvdevCode((KeyCode)9999, out ushort largeCode));
    Assert.Equal((ushort)0, largeCode);

    Assert.False(EvdevKeyMap.TryGetEvdevName(0, out string unmappedName));
    Assert.Equal(string.Empty, unmappedName);
    Assert.False(EvdevKeyMap.TryGetEvdevName(0x300, out string outOfRangeName));
    Assert.Equal(string.Empty, outOfRangeName);

    Assert.False(EvdevKeyMap.TryParseEvdevName(null!, out KeyCode nullParsed));
    Assert.Equal(KeyCode.None, nullParsed);
    Assert.False(EvdevKeyMap.TryParseEvdevName("", out KeyCode emptyParsed));
    Assert.Equal(KeyCode.None, emptyParsed);
    Assert.False(EvdevKeyMap.TryParseEvdevName("   ", out KeyCode wsParsed));
    Assert.Equal(KeyCode.None, wsParsed);
    Assert.False(EvdevKeyMap.TryParseEvdevName("KEY_DOES_NOT_EXIST", out KeyCode unknownParsed));
    Assert.Equal(KeyCode.None, unknownParsed);

    Assert.True(EvdevKeyMap.TryParseEvdevName("  key_a  ", out KeyCode trimmedParsed));
    Assert.Equal(KeyCode.A, trimmedParsed);
  }

  [Theory]
  [InlineData("Switchboard Virtual Logitech G502", true)]
  [InlineData("Switchboard Virtual ", true)]
  [InlineData("Logitech G502", false)]
  [InlineData("Switchboard Virtual", false)]
  [InlineData("switchboard virtual Keyboard", false)]
  [InlineData("", false)]
  [InlineData(null, false)]
  public void IsVirtualSwitchboardDeviceMatchesExactPrefix(
      string? deviceName,
      bool expectedVirtual) {
    Assert.Equal(expectedVirtual, EvdevKeyMap.IsVirtualSwitchboardDevice(deviceName));
  }
}
