using System.Text;
using Switchboard.Abstractions;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

public sealed class UinputMirrorTests {
  [Fact]
  public void MatchesAnyRuleChecksKeyAndDeviceFilter() {
    FakeLinuxSyscalls syscalls = new();
    FakeEvdevNode node = new FakeEvdevNode {
      Path = "/dev/input/event0",
      DeviceName = "Logitech Keyboard",
    }.SetKeyBit(30);
    syscalls.RegisterDevice(node);

    using var device = EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls);
    Assert.NotNull(device);

    Assert.False(UinputMirror.MatchesAnyRule(device, []));
    Assert.False(UinputMirror.MatchesAnyRule(device, [new SwallowRule(KeyCode.B, null)]));
    Assert.False(UinputMirror.MatchesAnyRule(device, [new SwallowRule(KeyCode.A, "Mouse")]));
    Assert.True(UinputMirror.MatchesAnyRule(device, [new SwallowRule(KeyCode.A, "Logitech")]));
    Assert.True(UinputMirror.MatchesAnyRule(device, [new SwallowRule(KeyCode.A, null)]));
  }

  [Fact]
  public void TryCreateClonesAllCapabilitiesOmitsRepAndFfAndHandlesHeldKeyPolling() {
    FakeLinuxSyscalls syscalls = new();
    FakeEvdevNode node = new FakeEvdevNode {
      Path = "/dev/input/event0",
      DeviceName = "Full Device",
    }
        .SetKeyBit(30)
        .SetRelBit(0)
        .SetAbsBit(0, new NativeMethods.InputAbsInfo {
          Value = 10,
          Minimum = 0,
          Maximum = 1000,
          Fuzz = 1,
          Flat = 2,
          Resolution = 100,
        })
        .SetAbsBit(1)
        .SetMscBit(NativeMethods.MscScan)
        .SetSwBit(0)
        .SetLedBit(0)
        .SetSndBit(0)
        .SetPropBit(0)
        .SetEvBit(NativeMethods.EvRep)
        .SetEvBit(NativeMethods.EvFf);

    // Axis 1 fails EVIOCGABS (should skip UiAbsSetup for axis 1 and continue).
    node.FailGabsAxes.Add(1);

    // Simulate a held key on poll 0 and poll 1, then released on poll 2.
    byte[] held = new byte[(NativeMethods.KeyCnt + 7) / 8];
    held[3] = 0x40;
    node.KeyStatePolls.Enqueue(held);
    node.KeyStatePolls.Enqueue(held);
    node.KeyStatePolls.Enqueue(new byte[held.Length]);

    syscalls.RegisterDevice(node);
    CapturingLogger logger = new();

    using var device = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
    Assert.NotNull(device);

    using var mirror = UinputMirror.TryCreate(device, logger, syscalls);
    Assert.NotNull(mirror);

    // Slept twice waiting for held key to release, then succeeded without held-key warning.
    Assert.Equal(2, syscalls.SleepCalls.Count);
    Assert.DoesNotContain(
        logger.Entries,
        e => e.Message.Contains("keys remain held", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Created uinput mirror", StringComparison.Ordinal));

    // EV_REP and EV_FF must not be registered.
    Assert.DoesNotContain(
        syscalls.RecordedUinputIoctls,
        x => x.Request == NativeMethods.UiSetEvBit && x.Arg == NativeMethods.EvRep);
    Assert.DoesNotContain(
        syscalls.RecordedUinputIoctls,
        x => x.Request == NativeMethods.UiSetEvBit && x.Arg == NativeMethods.EvFf);

    // Axis 0 had UiAbsSetup, axis 1 skipped UiAbsSetup.
    Assert.Single(syscalls.RecordedUinputAbsSetups);
    Assert.Equal((ushort)0, syscalls.RecordedUinputAbsSetups[0].Code);
    Assert.Equal(1000, syscalls.RecordedUinputAbsSetups[0].AbsInfo.Maximum);

    Assert.Contains(
        syscalls.RecordedUinputIoctls,
        x => x.Request == NativeMethods.UiSetPropBit && x.Arg == 0);
    Assert.Contains((nuint)1, node.GrabCalls);

    // Verify name setup.
    Assert.Single(syscalls.RecordedUinputSetupBytes);
    Assert.Equal(
        $"{EvdevKeyMap.VirtualDevicePrefix}Full Device",
        FakeLinuxSyscalls.DecodeSetupName(syscalls.RecordedUinputSetupBytes[0]));
  }

  [Fact]
  public void TryCreateProceedsWhenKeysRemainHeldOrEviocGkeyFailsOrPropIoctlFails() {
    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    // Case 1: Key stays held past timeout (51 polls, 50 sleeps).
    FakeEvdevNode stuckNode = new FakeEvdevNode {
      Path = "/dev/input/event0",
      DeviceName = "Stuck Board",
      FailPropIoctl = true,
    }.SetKeyBit(30);
    byte[] held = new byte[(NativeMethods.KeyCnt + 7) / 8];
    held[0] = 0x02;
    for (int i = 0; i < 60; i++) {
      stuckNode.KeyStatePolls.Enqueue(held);
    }

    syscalls.RegisterDevice(stuckNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls)) {
      Assert.NotNull(dev);
      using var mirror = UinputMirror.TryCreate(dev, logger, syscalls);
      Assert.NotNull(mirror);
      Assert.Equal(50, syscalls.SleepCalls.Count);
      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("keys remain held", StringComparison.Ordinal));
    }

    // Case 2: EVIOCGKEY fails immediately (null logger).
    FakeEvdevNode failGkeyNode = new FakeEvdevNode {
      Path = "/dev/input/event1",
      DeviceName = "No Gkey",
      FailKeyStateIoctl = true,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(failGkeyNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event1", null, out _, syscalls)) {
      Assert.NotNull(dev);
      using var mirror = UinputMirror.TryCreate(dev, logger: null, syscalls);
      Assert.NotNull(mirror);
    }
  }

  [Fact]
  public void TryCreateTruncatesLongAsciiAndMultiByteUtf8DeviceNamesCleanly() {
    FakeLinuxSyscalls syscalls = new();

    // Long ASCII name (> 79 bytes after prefix).
    string longAscii = new('A', 100);
    FakeEvdevNode asciiNode = new FakeEvdevNode {
      Path = "/dev/input/event0",
      DeviceName = longAscii,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(asciiNode);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls)) {
      Assert.NotNull(dev);
      using var mirror = UinputMirror.TryCreate(dev, null, syscalls);
      Assert.NotNull(mirror);
      string name = FakeLinuxSyscalls.DecodeSetupName(syscalls.RecordedUinputSetupBytes[^1]);
      Assert.Equal(79, Encoding.UTF8.GetByteCount(name));
    }

    // Multi-byte UTF-8 name where byte index 79 lands inside a 3-byte char ('€' = E2 82 AC).
    // "Switchboard Virtual " is 20 bytes; + 58 'a' = 78 bytes; + '€' = bytes 78, 79, 80.
    // Truncation must back up to 78 bytes so no partial UTF-8 sequence is emitted.
    string utf8Name = new string('a', 58) + "€€";
    FakeEvdevNode utf8Node = new FakeEvdevNode {
      Path = "/dev/input/event1",
      DeviceName = utf8Name,
    }.SetKeyBit(30);
    syscalls.RegisterDevice(utf8Node);
    using (var dev = EvdevDevice.TryOpen("/dev/input/event1", null, out _, syscalls)) {
      Assert.NotNull(dev);
      using var mirror = UinputMirror.TryCreate(dev, null, syscalls);
      Assert.NotNull(mirror);
      string name = FakeLinuxSyscalls.DecodeSetupName(syscalls.RecordedUinputSetupBytes[^1]);
      Assert.Equal(78, Encoding.UTF8.GetByteCount(name));
      Assert.Equal($"{EvdevKeyMap.VirtualDevicePrefix}{new string('a', 58)}", name);
    }

    // Direct test of GetUtf8TruncationLength when all leading bytes are continuation bytes.
    Assert.Equal(0, UinputMirror.GetUtf8TruncationLength([0x80, 0x80, 0x80], 2));
  }

  [Fact]
  public void TryCreateHandlesOpenSetupCreateGrabFailuresAndExceptions() {
    // Open /dev/uinput fails.
    {
      FakeLinuxSyscalls syscalls = new() { UinputOpenError = NativeMethods.ErrnoEacces };
      CapturingLogger logger = new();
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Null(UinputMirror.TryCreate(dev, logger, syscalls));
      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("Cannot open /dev/uinput", StringComparison.Ordinal));
    }

    // UI_DEV_SETUP fails.
    {
      FakeLinuxSyscalls syscalls = new();
      syscalls.FailUinputIoctlRequests.Add(NativeMethods.UiDevSetup);
      CapturingLogger logger = new();
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Null(UinputMirror.TryCreate(dev, logger, syscalls));
      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("UI_DEV_SETUP failed", StringComparison.Ordinal));
    }

    // UI_DEV_CREATE fails.
    {
      FakeLinuxSyscalls syscalls = new();
      syscalls.FailUinputIoctlRequests.Add(NativeMethods.UiDevCreate);
      CapturingLogger logger = new();
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Null(UinputMirror.TryCreate(dev, logger, syscalls));
      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("UI_DEV_CREATE failed", StringComparison.Ordinal));
    }

    // EVIOCGRAB fails -> rolls back with UI_DEV_DESTROY and closes uinput.
    {
      FakeLinuxSyscalls syscalls = new();
      CapturingLogger logger = new();
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      node.GrabError = NativeMethods.ErrnoEbusy;
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Null(UinputMirror.TryCreate(dev, logger, syscalls));
      Assert.Contains(
          logger.Entries,
          e => e.Message.Contains("EVIOCGRAB failed", StringComparison.Ordinal));
      Assert.Contains(
          syscalls.RecordedUinputIoctls,
          x => x.Request == NativeMethods.UiDevDestroy);
    }

    // Exception BEFORE UI_DEV_CREATE -> closes uinput without UI_DEV_DESTROY.
    {
      FakeLinuxSyscalls syscalls = new() {
        UinputIoctlExceptionFactory = req =>
            req == NativeMethods.UiDevSetup ? new InvalidOperationException("setup boom") : null,
      };
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Throws<InvalidOperationException>(() => UinputMirror.TryCreate(dev, null, syscalls));
      Assert.DoesNotContain(
          syscalls.RecordedUinputIoctls,
          x => x.Request == NativeMethods.UiDevDestroy);
    }

    // Exception AFTER UI_DEV_CREATE (during EVIOCGRAB) -> destroys and closes uinput.
    {
      FakeLinuxSyscalls syscalls = new();
      FakeEvdevNode node = CreateFullNode("/dev/input/event0");
      node.GrabException = new InvalidOperationException("grab boom");
      syscalls.RegisterDevice(node);
      using var dev = EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls);
      Assert.NotNull(dev);
      Assert.Throws<InvalidOperationException>(() => UinputMirror.TryCreate(dev, null, syscalls));
      Assert.Contains(
          syscalls.RecordedUinputIoctls,
          x => x.Request == NativeMethods.UiDevDestroy);
    }
  }

  [Fact]
  public void CloneCapabilitiesFailsCleanlyAtEveryStep() {
    // 1. EVIOCGBIT(0) fails on second call (first call is TryOpen, second is CloneCapabilities).
    AssertCloneFails(
        (node, _) => node.FailIoctlRequestsOnSecondCall.Add(
            NativeMethods.EviocGbit(0, (uint)node.EvBits.Length)));

    // 2. Each of EvKey, EvRel, EvAbs, EvMsc, EvSw, EvLed, EvSnd failing UiSetEvBit.
    ushort[] evTypes = [
      NativeMethods.EvKey,
      NativeMethods.EvRel,
      NativeMethods.EvAbs,
      NativeMethods.EvMsc,
      NativeMethods.EvSw,
      NativeMethods.EvLed,
      NativeMethods.EvSnd,
    ];
    foreach (ushort evType in evTypes) {
      AssertCloneFails(
          (_, syscalls) => syscalls.FailUinputIoctlArgs.Add((NativeMethods.UiSetEvBit, evType)));
    }

    // 3. EVIOCGBIT(evType) fails during CloneCapabilities for each type.
    AssertCloneFails(
        (node, _) => node.FailIoctlRequestsOnSecondCall.Add(
            NativeMethods.EviocGbit(NativeMethods.EvKey, (uint)node.KeyBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvRel, (uint)node.RelBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvAbs, (uint)node.AbsBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvMsc, (uint)node.MscBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvSw, (uint)node.SwBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvLed, (uint)node.LedBits.Length)));
    AssertCloneFails(
        (node, _) => node.FailIoctlRequests.Add(
            NativeMethods.EviocGbit(NativeMethods.EvSnd, (uint)node.SndBits.Length)));

    // 4. Individual UI_SET_*BIT and UI_ABS_SETUP and UI_SET_PROPBIT failures.
    nuint[] setBitIoctls = [
      NativeMethods.UiSetKeyBit,
      NativeMethods.UiSetRelBit,
      NativeMethods.UiSetAbsBit,
      NativeMethods.UiAbsSetup,
      NativeMethods.UiSetMscBit,
      NativeMethods.UiSetSwBit,
      NativeMethods.UiSetLedBit,
      NativeMethods.UiSetSndBit,
      NativeMethods.UiSetPropBit,
    ];
    foreach (nuint req in setBitIoctls) {
      AssertCloneFails((_, syscalls) => syscalls.FailUinputIoctlRequests.Add(req));
    }
  }

  [Fact]
  public void ProcessNativeEventHandlesSwallowingMscScanSynDroppedLargeFramesAndPassThrough() {
    FakeLinuxSyscalls syscalls = new();
    FakeEvdevNode node = CreateFullNode("/dev/input/event0");
    syscalls.RegisterDevice(node);

    using var dev = EvdevDevice.TryOpen("/dev/input/event0", null, out _, syscalls);
    Assert.NotNull(dev);
    using var mirror = UinputMirror.TryCreate(dev, null, syscalls);
    Assert.NotNull(mirror);

    List<InputEvent> observed = [];
    bool Handler(in InputEvent e) {
      observed.Add(e);
      return e.Key == KeyCode.A;
    }

    // Empty SYN_REPORT does nothing.
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0),
        Handler);
    Assert.Empty(syscalls.GetWrittenUinputEvents());

    // Swallowed key with preceding MSC_SCAN -> entire frame dropped (keptCount == 0).
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvMsc, NativeMethods.MscScan, 0x1e),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 1),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0),
        Handler);
    Assert.Empty(syscalls.GetWrittenUinputEvents());
    Assert.Single(observed);
    Assert.Equal(KeyCode.A, observed[0].Key);

    // Swallowed key WITHOUT preceding MSC_SCAN, plus a non-MSC_SCAN EV_MSC,
    // an invalid EV_KEY value (3), an unmapped EV_KEY code (0x200), a non-report EV_SYN (code 1),
    // and a non-swallowed key (B=48).
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvMsc, 0, 123),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 0),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 48, 3),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 0x200, 1),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, 1, 0),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 48, 1),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0),
        Handler);

    List<NativeMethods.InputEventNative> written = syscalls.GetWrittenUinputEvents();
    // 5 kept events (EV_MSC(0), EV_KEY(48,val=3), EV_KEY(0x200), EV_SYN(1), EV_KEY(48,val=1)) + SYN_REPORT = 6.
    Assert.Equal(6, written.Count);
    Assert.Equal(NativeMethods.EvSyn, written[^1].Type);
    Assert.Equal(NativeMethods.SynReport, written[^1].Code);

    // SYN_DROPPED discards buffered events and immediately writes [SYN_DROPPED].
    syscalls.WrittenUinputBytes.Clear();
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvRel, 0, 5),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        Handler);
    written = syscalls.GetWrittenUinputEvents();
    Assert.Single(written);
    Assert.Equal(NativeMethods.EvSyn, written[0].Type);
    Assert.Equal(NativeMethods.SynDropped, written[0].Code);

    // Large frame (> 64 events) with 1 swallowed key -> count == 65 (>64 heap dropFlags),
    // totalToWrite == 65 (<=65 stackalloc outgoing).
    syscalls.WrittenUinputBytes.Clear();
    for (int i = 0; i < 64; i++) {
      mirror.ProcessNativeEvent(
          FakeLinuxSyscalls.MakeEvent(NativeMethods.EvRel, 0, i),
          Handler);
    }

    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 1),
        Handler);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0),
        Handler);
    Assert.Equal(65, syscalls.GetWrittenUinputEvents().Count);

    // Large frame (> 64 events) with 0 swallowed keys -> totalToWrite == 66 (>65 heap outgoing).
    syscalls.WrittenUinputBytes.Clear();
    for (int i = 0; i < 65; i++) {
      mirror.ProcessNativeEvent(
          FakeLinuxSyscalls.MakeEvent(NativeMethods.EvRel, 0, i),
          Handler);
    }

    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0),
        Handler);
    Assert.Equal(66, syscalls.GetWrittenUinputEvents().Count);
  }

  [Fact]
  public void WriteEventsHandlesPartialWritesEintrEagainZeroAndErrorsAndDisposedState() {
    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();
    FakeEvdevNode node = CreateFullNode("/dev/input/event0");
    syscalls.RegisterDevice(node);

    using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
    Assert.NotNull(dev);
    var mirror = UinputMirror.TryCreate(dev, logger, syscalls);
    Assert.NotNull(mirror);

    static bool PassThrough(in InputEvent _) => false;

    // 1. Partial write -> EINTR -> rest of write.
    syscalls.EnqueueUinputWriteResult(buf => {
      syscalls.WrittenUinputBytes.AddRange(buf[..4]);
      return 4;
    });
    syscalls.EnqueueUinputWriteResult(_ => {
      syscalls.SetLastError(NativeMethods.ErrnoEintr);
      return -1;
    });
    syscalls.EnqueueUinputWriteResult(buf => {
      syscalls.WrittenUinputBytes.AddRange(buf);
      return buf.Length;
    });
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        PassThrough);
    Assert.Single(syscalls.GetWrittenUinputEvents());

    // 2. EAGAIN stops without logging.
    syscalls.EnqueueUinputWriteResult(_ => {
      syscalls.SetLastError(NativeMethods.ErrnoEagain);
      return -1;
    });
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        PassThrough);
    Assert.DoesNotContain(
        logger.Entries,
        e => e.Message.Contains("uinput write failed", StringComparison.Ordinal));

    // 3. Zero-byte write stops without logging.
    syscalls.EnqueueUinputWriteResult(_ => 0);
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        PassThrough);
    Assert.DoesNotContain(
        logger.Entries,
        e => e.Message.Contains("uinput write failed", StringComparison.Ordinal));

    // 4. Other errno logs UinputWriteFailed.
    syscalls.EnqueueUinputWriteResult(_ => {
      syscalls.SetLastError(NativeMethods.ErrnoEnodev);
      return -1;
    });
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        PassThrough);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("uinput write failed", StringComparison.Ordinal));

    // 5. Dispose mirror after device is already disposed -> skips EVIOCGRAB(0), still destroys.
    dev.Dispose();
    int grabCallsBefore = node.GrabCalls.Count;
    mirror.Dispose();
    Assert.Equal(grabCallsBefore, node.GrabCalls.Count);
    Assert.Contains(
        syscalls.RecordedUinputIoctls,
        x => x.Request == NativeMethods.UiDevDestroy);

    // 6. Writing after mirror is disposed returns early (_uinputFd < 0).
    int bytesBefore = syscalls.WrittenUinputBytes.Count;
    mirror.ProcessNativeEvent(
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynDropped, 0),
        PassThrough);
    Assert.Equal(bytesBefore, syscalls.WrittenUinputBytes.Count);

    // 7. Second dispose is a no-op.
    mirror.Dispose();
  }

  private static FakeEvdevNode CreateFullNode(string path) =>
      new FakeEvdevNode {
        Path = path,
        DeviceName = "Test Device",
      }
          .SetKeyBit(30)
          .SetRelBit(0)
          .SetAbsBit(0)
          .SetMscBit(NativeMethods.MscScan)
          .SetSwBit(0)
          .SetLedBit(0)
          .SetSndBit(0)
          .SetPropBit(0);

  private static void AssertCloneFails(Action<FakeEvdevNode, FakeLinuxSyscalls> configureFailure) {
    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();
    FakeEvdevNode node = CreateFullNode("/dev/input/event0");
    configureFailure(node, syscalls);
    syscalls.RegisterDevice(node);

    using var dev = EvdevDevice.TryOpen("/dev/input/event0", logger, out _, syscalls);
    Assert.NotNull(dev);
    Assert.Null(UinputMirror.TryCreate(dev, logger, syscalls));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Failed to clone capabilities", StringComparison.Ordinal));
  }
}
