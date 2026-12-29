using System.Text;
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
  public void TryParseSysfsBitmapTruncatesWordsExceedingDestinationLength() {
    byte[] smallBuffer = new byte[4];
    bool ok = EvdevDevice.TryParseSysfsBitmap("ff 0102030405060708", smallBuffer, bitsPerWord: 64);

    Assert.True(ok);
    Assert.Equal((byte)0x08, smallBuffer[0]);
    Assert.Equal((byte)0x07, smallBuffer[1]);
    Assert.Equal((byte)0x06, smallBuffer[2]);
    Assert.Equal((byte)0x05, smallBuffer[3]);
  }

  [Fact]
  public void TryParseSysfsBitmapRejectsInvalidInput() {
    byte[] buffer = new byte[16];
    Assert.False(EvdevDevice.TryParseSysfsBitmap("", buffer, bitsPerWord: 64));
    Assert.False(EvdevDevice.TryParseSysfsBitmap("not-hex", buffer, bitsPerWord: 64));
    Assert.False(EvdevDevice.TryParseSysfsBitmap("1", buffer, bitsPerWord: 16));
  }

  [Fact]
  public void TestBitHandlesNegativeAndOutOfRangeIndices() {
    byte[] bits = [0b0000_0101];
    Assert.False(EvdevDevice.TestBit(bits, -1));
    Assert.False(EvdevDevice.TestBit(bits, 8));
    Assert.True(EvdevDevice.TestBit(bits, 0));
    Assert.False(EvdevDevice.TestBit(bits, 1));
    Assert.True(EvdevDevice.TestBit(bits, 2));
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
  public void TryReadInaccessibleInfoUsesDefaultBitsPerWordAndSupportsKeyboard() {
    using var temp = new TempDirectoryScope("evdev-sysfs-kbd");
    CreateSysfsDevice(temp, "event1", "Test Keyboard", ev: "3", key: "40000000");

    InputDeviceInfo? info = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event1",
        temp.Path,
        bitsPerWord: null);

    Assert.NotNull(info);
    Assert.True(info.HasKeyboardKeys);
    Assert.False(info.HasMouseButtons);
    Assert.Contains(KeyCode.A, info.SupportedKeys);
  }

  [Fact]
  public void TryReadInaccessibleInfoSkipsNonKeyVirtualAndEmptyKeyDevices() {
    using var temp = new TempDirectoryScope("evdev-sysfs-skip");
    CreateSysfsDevice(temp, "event13", "Generic HDMI Audio Output", ev: "21", key: "0");
    CreateSysfsDevice(
        temp,
        "event20",
        $"{EvdevKeyMap.VirtualDevicePrefix}Keyboard",
        ev: "3",
        key: "40000000");
    CreateSysfsDevice(temp, "event21", "Power Button Only", ev: "3", key: "0");

    Assert.Null(
        EvdevDevice.TryReadInaccessibleInfo("/dev/input/event13", temp.Path, bitsPerWord: 64));
    Assert.Null(
        EvdevDevice.TryReadInaccessibleInfo("/dev/input/event20", temp.Path, bitsPerWord: 64));
    Assert.Null(
        EvdevDevice.TryReadInaccessibleInfo("/dev/input/event21", temp.Path, bitsPerWord: 64));
  }

  [Fact]
  public void TryReadInaccessibleInfoFallsBackOnMissingWhitespaceCorruptOrUnreadableSysfs() {
    using var temp = new TempDirectoryScope("evdev-sysfs-fallback");

    InputDeviceInfo? missing = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event9",
        temp.Path,
        bitsPerWord: 64);
    Assert.NotNull(missing);
    Assert.False(missing.IsAccessible);
    Assert.Equal("Unknown Device", missing.Name);
    Assert.Empty(missing.SupportedKeys);

    // Name is whitespace-only, ev exists, key missing.
    CreateSysfsDevice(temp, "event10", "   ", ev: "3", key: "40000000");
    File.Delete(temp.Combine("event10", "device", "capabilities", "key"));
    InputDeviceInfo? missingKey = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event10",
        temp.Path,
        bitsPerWord: 64);
    Assert.NotNull(missingKey);
    Assert.Equal("Unknown Device", missingKey.Name);
    Assert.Empty(missingKey.SupportedKeys);

    // Invalid ev bitmap.
    CreateSysfsDevice(temp, "event11", "Bad Ev", ev: "zzzz", key: "40000000");
    InputDeviceInfo? badEv = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event11",
        temp.Path,
        bitsPerWord: 64);
    Assert.NotNull(badEv);
    Assert.Equal("Bad Ev", badEv.Name);
    Assert.Empty(badEv.SupportedKeys);

    // Valid ev, invalid key bitmap.
    CreateSysfsDevice(temp, "event12", "Bad Key", ev: "3", key: "zzzz");
    InputDeviceInfo? badKey = EvdevDevice.TryReadInaccessibleInfo(
        "/dev/input/event12",
        temp.Path,
        bitsPerWord: 64);
    Assert.NotNull(badKey);
    Assert.Equal("Bad Key", badKey.Name);
    Assert.Empty(badKey.SupportedKeys);

    // Locked sysfs file triggers IOException.
    CreateSysfsDevice(temp, "event13", "Locked Device", ev: "3", key: "40000000");
    string lockedNamePath = temp.Combine("event13", "device", "name");
    using (FileStream _ = new(
        lockedNamePath,
        FileMode.Open,
        FileAccess.ReadWrite,
        FileShare.None)) {
      InputDeviceInfo? ioFallback = EvdevDevice.TryReadInaccessibleInfo(
          "/dev/input/event13",
          temp.Path,
          bitsPerWord: 64);
      Assert.NotNull(ioFallback);
      Assert.Equal("Unknown Device", ioFallback.Name);
    }

    // Unreadable sysfs file triggers UnauthorizedAccessException.
    if (OperatingSystem.IsLinux()) {
      CreateSysfsDevice(temp, "event14", "No Access Device", ev: "3", key: "40000000");
      string unreadableNamePath = temp.Combine("event14", "device", "name");
      File.SetUnixFileMode(unreadableNamePath, UnixFileMode.None);
      try {
        InputDeviceInfo? authFallback = EvdevDevice.TryReadInaccessibleInfo(
            "/dev/input/event14",
            temp.Path,
            bitsPerWord: 64);
        Assert.NotNull(authFallback);
        Assert.Equal("Unknown Device", authFallback.Name);
      } finally {
        File.SetUnixFileMode(
            unreadableNamePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite);
      }
    }
  }

  [Fact]
  public void TryOpenHandlesOpenErrorsAndLogging() {
    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = "/dev/input/event0",
      OpenError = NativeMethods.ErrnoEacces,
    });
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event0", logger, out bool denied0, syscalls));
    Assert.True(denied0);
    Assert.Empty(logger.Entries);

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = "/dev/input/event1",
      OpenError = NativeMethods.ErrnoEperm,
    });
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event1", logger, out bool denied1, syscalls));
    Assert.True(denied1);
    Assert.Empty(logger.Entries);

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = "/dev/input/event2",
      OpenError = NativeMethods.ErrnoEnoent,
    });
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event2", logger, out bool denied2, syscalls));
    Assert.False(denied2);
    Assert.Empty(logger.Entries);

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = "/dev/input/event3",
      OpenError = NativeMethods.ErrnoEnodev,
    });
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event3", logger, out bool denied3, syscalls));
    Assert.False(denied3);
    Assert.Empty(logger.Entries);

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = "/dev/input/event4",
      OpenError = NativeMethods.ErrnoEbusy,
    });
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event4", logger, out bool denied4, syscalls));
    Assert.False(denied4);
    Assert.Single(logger.Entries);
    Assert.Contains("errno=16", logger.Entries.First().Message, StringComparison.Ordinal);

    // Null logger fallback on non-ENOENT error.
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event4", logger: null, out bool denied5, syscalls));
    Assert.False(denied5);
  }

  [Fact]
  public void TryOpenHandlesDeviceNameVariantsAndInputIdFailure() {
    FakeLinuxSyscalls syscalls = new();

    // Virtual device skipped and closed.
    FakeEvdevNode virtualNode = new FakeEvdevNode {
      Path = "/dev/input/event0",
      DeviceName = $"{EvdevKeyMap.VirtualDevicePrefix}Kbd",
    }.SetKeyBit(30);
    syscalls.RegisterDevice(virtualNode);
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls));
    Assert.True(virtualNode.Closed);

    // Negative EVIOCGNAME length -> "Unknown Device" and failed EVIOCGID -> default InputId.
    FakeEvdevNode unnamedNode = new FakeEvdevNode {
      Path = "/dev/input/event1",
      NameIoctlReturnLength = -1,
      FailInputIdIoctl = true,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(unnamedNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event1", null, out _, syscalls)) {
      Assert.NotNull(dev);
      Assert.Equal("Unknown Device", dev.Name);
      Assert.Equal(default, dev.InputId);
    }

    // Leading NUL byte -> "Unknown Device".
    FakeEvdevNode nulNameNode = new FakeEvdevNode {
      Path = "/dev/input/event2",
      RawNameBytes = [0, (byte)'A'],
      NameIoctlReturnLength = 2,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(nulNameNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event2", null, out _, syscalls)) {
      Assert.NotNull(dev);
      Assert.Equal("Unknown Device", dev.Name);
    }

    // Full 256-byte name with no NUL terminator.
    byte[] full256 = Encoding.UTF8.GetBytes(new string('X', 256));
    FakeEvdevNode noNulNode = new FakeEvdevNode {
      Path = "/dev/input/event3",
      RawNameBytes = full256,
      NameIoctlReturnLength = 300,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(noNulNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event3", null, out _, syscalls)) {
      Assert.NotNull(dev);
      Assert.Equal(new string('X', 256), dev.Name);
    }
  }

  [Fact]
  public void TryOpenHandlesCapabilityIoctlFailuresFilteringAndExceptions() {
    FakeLinuxSyscalls syscalls = new();

    // EVIOCGBIT(0) fails.
    FakeEvdevNode failEvBits = new FakeEvdevNode {
      Path = "/dev/input/event0",
    }.SetKeyBit(30);
    failEvBits.FailIoctlRequests.Add(NativeMethods.EviocGbit(0, (uint)failEvBits.EvBits.Length));
    syscalls.RegisterDevice(failEvBits);
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls));
    Assert.True(failEvBits.Closed);

    // No EV_KEY bit set.
    FakeEvdevNode noEvKey = new FakeEvdevNode {
      Path = "/dev/input/event1",
    }.SetRelBit(0);
    syscalls.RegisterDevice(noEvKey);
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event1", null, out _, syscalls));
    Assert.True(noEvKey.Closed);

    // EVIOCGBIT(EV_KEY) fails.
    FakeEvdevNode failKeyBits = new FakeEvdevNode {
      Path = "/dev/input/event2",
    }.SetKeyBit(30);
    failKeyBits.FailIoctlRequests.Add(
        NativeMethods.EviocGbit(NativeMethods.EvKey, (uint)failKeyBits.KeyBits.Length));
    syscalls.RegisterDevice(failKeyBits);
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event2", null, out _, syscalls));
    Assert.True(failKeyBits.Closed);

    // EV_KEY set, but only code 0 and 0x120 (neither keyboard nor mouse button).
    FakeEvdevNode neitherKbdNorMouse = new FakeEvdevNode {
      Path = "/dev/input/event3",
    }.SetKeyBit(0).SetKeyBit(0x120);
    syscalls.RegisterDevice(neitherKbdNorMouse);
    Assert.Null(EvdevDevice.TryOpen("/dev/input/event3", null, out _, syscalls));
    Assert.True(neitherKbdNorMouse.Closed);

    // Exception during ioctl closes fd and rethrows.
    FakeEvdevNode throwingNode = new FakeEvdevNode {
      Path = "/dev/input/event4",
      IoctlExceptionFactory = _ => new InvalidOperationException("boom"),
    }.SetKeyBit(30);
    syscalls.RegisterDevice(throwingNode);
    Assert.Throws<InvalidOperationException>(
        () => EvdevDevice.TryOpen("/dev/input/event4", null, out _, syscalls));
    Assert.True(throwingNode.Closed);
  }

  [Fact]
  public void OpenedDeviceSupportsClassificationFilteringKeyTrackingAndDispose() {
    FakeLinuxSyscalls syscalls = new();

    // Device with keyboard key (A=30), unmapped keyboard code (101), mouse button (BTN_LEFT=0x110).
    FakeEvdevNode comboNode = new FakeEvdevNode {
      Path = "/dev/input/event5",
      DeviceName = "Combo Board",
      InputId = new NativeMethods.InputId {
        BusType = 3,
        Vendor = 0x1111,
        Product = 0x2222,
        Version = 0x0100,
      },
    }.SetKeyBit(30).SetKeyBit(101).SetKeyBit(0x110);
    syscalls.RegisterDevice(comboNode);

    var device = EvdevDevice.TryOpen("/dev/input/event5", null, out bool denied, syscalls);
    Assert.NotNull(device);
    Assert.False(denied);
    Assert.Equal("/dev/input/event5", device.Id);
    Assert.Equal("/dev/input/event5", device.Path);
    Assert.Equal("Combo Board", device.Name);
    Assert.Equal(comboNode.InputId, device.InputId);
    Assert.True(device.HasKeyboardKeys);
    Assert.True(device.HasMouseButtons);
    Assert.True(device.HasKey(KeyCode.A));
    Assert.True(device.HasKey(KeyCode.MouseLeft));
    Assert.False(device.HasKey(KeyCode.B));
    Assert.Equal(2, device.SupportedKeys.Count);

    Assert.True(device.MatchesFilter(null));
    Assert.True(device.MatchesFilter("/DEV/INPUT/EVENT5"));
    Assert.True(device.MatchesFilter("combo"));
    Assert.False(device.MatchesFilter("other"));

    // Key state tracking and draining.
    Assert.Empty(device.DrainPressedKeys());
    device.TrackKeyState(KeyCode.None, KeyEventType.Press);
    Assert.Empty(device.DrainPressedKeys());

    device.TrackKeyState(KeyCode.A, KeyEventType.Press);
    device.TrackKeyState(KeyCode.A, KeyEventType.Repeat);
    device.TrackKeyState(KeyCode.MouseLeft, KeyEventType.Press);
    device.TrackKeyState(KeyCode.A, KeyEventType.Release);

    List<KeyCode> drained = device.DrainPressedKeys();
    Assert.Single(drained);
    Assert.Equal(KeyCode.MouseLeft, drained[0]);
    Assert.Empty(device.DrainPressedKeys());

    InputDeviceInfo info = device.ToDeviceInfo();
    Assert.True(info.IsAccessible);
    Assert.Equal("Combo Board", info.Name);
    Assert.True(info.HasKeyboardKeys);
    Assert.True(info.HasMouseButtons);

    // Attach mirror and verify Dispose cleans up both mirror and fd and is idempotent.
    var mirror = UinputMirror.TryCreate(device, null, syscalls);
    Assert.NotNull(mirror);
    device.Mirror = mirror;

    device.Dispose();
    Assert.Equal(-1, device.Fd);
    Assert.Null(device.Mirror);
    Assert.True(comboNode.Closed);

    // Second Dispose is a no-op.
    device.Dispose();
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
