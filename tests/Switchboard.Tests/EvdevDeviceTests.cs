using Switchboard.Abstractions;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

public sealed class EvdevDeviceTests {
  [Fact]
  public void TryParseSysfsBitmapDecodes64BitMouseCapabilityWords() {
    byte[] keyBits = new byte[(NativeMethods.KeyCnt + 7) / 8];
    bool ok = EvdevDevice.TryParseSysfsBitmap("1f0000 0 0 0 0", keyBits, bitsPerWord: 64);

    Assert.True(ok);
    Assert.True(EvdevDevice.TestBit(keyBits, 0x110));
    Assert.True(EvdevDevice.TestBit(keyBits, 0x111));
    Assert.True(EvdevDevice.TestBit(keyBits, 0x112));
    Assert.True(EvdevDevice.TestBit(keyBits, 0x113));
    Assert.True(EvdevDevice.TestBit(keyBits, 0x114));
    Assert.False(EvdevDevice.TestBit(keyBits, 0x115));
    Assert.False(EvdevDevice.TestBit(keyBits, 30));
  }

  [Fact]
  public void TryParseSysfsBitmapDecodes32BitWords() {
    byte[] keyBits = new byte[(NativeMethods.KeyCnt + 7) / 8];
    bool ok = EvdevDevice.TryParseSysfsBitmap("40000000", keyBits, bitsPerWord: 32);

    Assert.True(ok);
    Assert.True(EvdevDevice.TestBit(keyBits, 30));
    Assert.False(EvdevDevice.TestBit(keyBits, 31));
  }

  [Fact]
  public void TryParseSysfsBitmapRejectsInvalidInput() {
    byte[] buffer = new byte[16];
    Assert.False(EvdevDevice.TryParseSysfsBitmap("", buffer, bitsPerWord: 64));
    Assert.False(EvdevDevice.TryParseSysfsBitmap("not-hex", buffer, bitsPerWord: 64));
    Assert.False(EvdevDevice.TryParseSysfsBitmap("1", buffer, bitsPerWord: 16));
  }

  [Fact]
  public void TryReadInaccessibleInfoReturnsInaccessibleMouseFromSysfs() {
    using var temp = new TempDirectoryScope("evdev-sysfs");
    CreateSysfsDevice(temp, "event4", "Test Gaming Mouse", ev: "17", key: "1f0000 0 0 0 0");

    InputDeviceInfo? info = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event4",
        temp.Path,
        bitsPerWord: 64);

    Assert.NotNull(info);
    Assert.False(info.IsAccessible);
    Assert.Equal("/dev/input/event4", info.Path);
    Assert.Equal("Test Gaming Mouse", info.Name);
    Assert.False(info.HasKeyboardKeys);
    Assert.True(info.HasMouseButtons);
    Assert.Equal(5, info.SupportedKeys.Count);
    Assert.Contains(KeyCode.MouseLeft, info.SupportedKeys);
    Assert.Contains(KeyCode.MouseSide, info.SupportedKeys);
    Assert.Contains(KeyCode.MouseExtra, info.SupportedKeys);
  }

  [Fact]
  public void TryReadInaccessibleInfoSkipsNonKeyAndVirtualDevices() {
    using var temp = new TempDirectoryScope("evdev-sysfs-skip");
    CreateSysfsDevice(temp, "event13", "Generic HDMI Audio Output", ev: "21", key: "0");
    CreateSysfsDevice(
        temp,
        "event20",
        $"{EvdevKeyMap.VirtualDevicePrefix}Keyboard",
        ev: "3",
        key: "40000000");

    Assert.Null(
        EvdevDevice.TryReadInaccessibleInfo("/dev/input/event13", temp.Path, bitsPerWord: 64));
    Assert.Null(
        EvdevDevice.TryReadInaccessibleInfo("/dev/input/event20", temp.Path, bitsPerWord: 64));
  }

  [Fact]
  public void TryReadInaccessibleInfoFallsBackWhenSysfsUnavailable() {
    using var temp = new TempDirectoryScope("evdev-sysfs-missing");

    InputDeviceInfo? info = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event9",
        temp.Path,
        bitsPerWord: 64);

    Assert.NotNull(info);
    Assert.False(info.IsAccessible);
    Assert.Equal("/dev/input/event9", info.Path);
    Assert.Equal("Unknown Device", info.Name);
    Assert.False(info.HasKeyboardKeys);
    Assert.False(info.HasMouseButtons);
    Assert.Empty(info.SupportedKeys);
  }

  private static void CreateSysfsDevice(
      TempDirectoryScope temp,
      string eventName,
      string deviceName,
      string ev,
      string key) {
    string capsDir = temp.Combine(eventName, "device", "capabilities");
    Directory.CreateDirectory(capsDir);
    File.WriteAllText(temp.Combine(eventName, "device", "name"), $"{deviceName}\n");
    File.WriteAllText(Path.Combine(capsDir, "ev"), $"{ev}\n");
    File.WriteAllText(Path.Combine(capsDir, "key"), $"{key}\n");
  }
}
