using System.ComponentModel;
using Switchboard.Abstractions;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

public sealed class LinuxEvdevInputProviderTests {
  [Fact]
  public async Task PublicConstructorAndDisposeAsyncWorkHermetically() {
    await using LinuxEvdevInputProvider defaultProvider = new();
    await using LinuxEvdevInputProvider loggedProvider = new(new CapturingLogger());
    await defaultProvider.DisposeAsync();
    await loggedProvider.DisposeAsync();
  }

  [Fact]
  public void EnumerateDevicesHandlesMissingDirectorySortingPermissionsAndWarnings() {
    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    // Missing input directory returns empty.
    string missingDir = Path.Combine(Path.GetTempPath(), $"swbd-missing-{Guid.NewGuid():N}");
    LinuxEvdevInputProvider missingProvider = new(logger, syscalls, missingDir, missingDir);
    Assert.Empty(missingProvider.EnumerateDevices());
    Assert.Empty(logger.Entries);

    using TempDirectoryScope inputDir = new("evdev-in");
    using TempDirectoryScope sysfsDir = new("evdev-sys");

    // Non-event and malformed files should be ignored; event10, event2, event0 sorted numerically.
    File.WriteAllText(inputDir.Combine("mice"), "");
    File.WriteAllText(inputDir.Combine("event"), "");
    File.WriteAllText(inputDir.Combine("eventabc"), "");
    File.WriteAllText(inputDir.Combine("event10"), "");
    File.WriteAllText(inputDir.Combine("event2"), "");
    File.WriteAllText(inputDir.Combine("event0"), "");
    File.WriteAllText(inputDir.Combine("event3"), "");
    File.WriteAllText(inputDir.Combine("event4"), "");

    // Case 1: Only permission-denied devices (triggers NoAccessibleDevices warning).
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event0"),
      OpenError = NativeMethods.ErrnoEacces,
    });
    // Virtual device under sysfs -> TryReadInaccessibleInfo returns null (skipped).
    CreateSysfsDevice(sysfsDir, "event0", $"{EvdevKeyMap.VirtualDevicePrefix}Kbd", "3", "40000000");

    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event2"),
      OpenError = NativeMethods.ErrnoEperm,
    });
    CreateSysfsDevice(sysfsDir, "event2", "Denied Keyboard", "3", "40000000");

    // Non-permission-denied open failure (ENOENT) -> skipped.
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event3"),
      OpenError = NativeMethods.ErrnoEnoent,
    });
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event4"),
      OpenError = NativeMethods.ErrnoEnoent,
    });
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event10"),
      OpenError = NativeMethods.ErrnoEnoent,
    });

    LinuxEvdevInputProvider provider = new(logger, syscalls, inputDir.Path, sysfsDir.Path);
    IReadOnlyList<InputDeviceInfo> deniedOnly = provider.EnumerateDevices();
    Assert.Single(deniedOnly);
    Assert.False(deniedOnly[0].IsAccessible);
    Assert.Equal("Denied Keyboard", deniedOnly[0].Name);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("No accessible /dev/input/event* devices", StringComparison.Ordinal));

    // Case 2: Mix of accessible and denied devices (triggers SkippedPermissionDeniedDevices).
    logger.Entries.Clear();
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event10"),
      DeviceName = "Keyboard Ten",
    }.SetKeyBit(30));
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event3"),
      DeviceName = "Keyboard Three",
    }.SetKeyBit(31));

    IReadOnlyList<InputDeviceInfo> mixed = provider.EnumerateDevices();
    Assert.Equal(3, mixed.Count);
    Assert.Equal(inputDir.Combine("event2"), mixed[0].Path);
    Assert.Equal(inputDir.Combine("event3"), mixed[1].Path);
    Assert.Equal(inputDir.Combine("event10"), mixed[2].Path);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("due to permission denied", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunAsyncValidatesArgumentsAndPreCanceledToken() {
    FakeLinuxSyscalls syscalls = new();
    LinuxEvdevInputProvider provider = new(null, syscalls, "/nonexistent", "/nonexistent");

    await Assert.ThrowsAsync<ArgumentNullException>(
        () => provider.RunAsync(null!, static (in InputEvent _) => false, CancellationToken.None));
    await Assert.ThrowsAsync<ArgumentNullException>(
        () => provider.RunAsync([], null!, CancellationToken.None));

    using CancellationTokenSource cts = new();
    cts.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(
        () => provider.RunAsync([], static (in InputEvent _) => false, cts.Token));
  }

  [Fact]
  public async Task RunAsyncThrowsWin32ExceptionOnCoreInitFailures() {
    // 1. epoll_create1 fails.
    {
      FakeLinuxSyscalls syscalls = new() { EpollCreateError = NativeMethods.ErrnoEperm };
      LinuxEvdevInputProvider provider = new(null, syscalls, "/nonexistent", "/nonexistent");
      await Assert.ThrowsAsync<Win32Exception>(
          () => provider.RunAsync([], static (in InputEvent _) => false, CancellationToken.None));
    }

    // 2. eventfd fails (epfd is closed).
    {
      FakeLinuxSyscalls syscalls = new() { EventFdError = NativeMethods.ErrnoEperm };
      LinuxEvdevInputProvider provider = new(null, syscalls, "/nonexistent", "/nonexistent");
      await Assert.ThrowsAsync<Win32Exception>(
          () => provider.RunAsync([], static (in InputEvent _) => false, CancellationToken.None));
      Assert.Contains(syscalls.EpollFd, syscalls.ClosedFds);
    }

    // 3. epoll_ctl(ADD, wakeFd) fails (wakeFd and epfd are closed).
    {
      FakeLinuxSyscalls syscalls = new() { EpollAddWakeError = NativeMethods.ErrnoEperm };
      LinuxEvdevInputProvider provider = new(null, syscalls, "/nonexistent", "/nonexistent");
      await Assert.ThrowsAsync<Win32Exception>(
          () => provider.RunAsync([], static (in InputEvent _) => false, CancellationToken.None));
      Assert.Contains(syscalls.WakeFd, syscalls.ClosedFds);
      Assert.Contains(syscalls.EpollFd, syscalls.ClosedFds);
    }
  }

  [Fact]
  public async Task RunAsyncDegradesGracefullyWhenInotifySetupFails() {
    // 1. inotify_init1 fails.
    await AssertInotifyDegradation(
        syscalls => syscalls.InotifyInitError = NativeMethods.ErrnoEperm,
        "inotify_init1 failed");

    // 2. inotify_add_watch fails.
    await AssertInotifyDegradation(
        syscalls => syscalls.InotifyAddWatchError = NativeMethods.ErrnoEacces,
        "inotify_add_watch");

    // 3. epoll_ctl(ADD, inotifyFd) fails.
    await AssertInotifyDegradation(
        syscalls => syscalls.EpollAddInotifyError = NativeMethods.ErrnoEperm,
        "epoll_ctl(ADD, inotify) failed");
  }

  [Fact]
  public async Task RunAsyncProcessesEventsSwallowingErrorsWakeupsAndDisconnects() {
    using TempDirectoryScope inputDir = new("evdev-run-in");
    using TempDirectoryScope sysfsDir = new("evdev-run-sys");

    File.WriteAllText(inputDir.Combine("event0"), "");
    File.WriteAllText(inputDir.Combine("event1"), "");
    File.WriteAllText(inputDir.Combine("event2"), "");
    File.WriteAllText(inputDir.Combine("event3"), "");
    File.WriteAllText(inputDir.Combine("event4"), "");
    File.WriteAllText(inputDir.Combine("event5"), "");

    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    // event0: passive keyboard (no swallow rule match).
    FakeEvdevNode passiveKbd = new FakeEvdevNode {
      Path = inputDir.Combine("event0"),
      DeviceName = "Passive Keyboard",
    }.SetKeyBit(30); // KeyCode.A
    syscalls.RegisterDevice(passiveKbd);

    // event1: mirrored keyboard (matches swallow rule for KeyCode.B).
    FakeEvdevNode mirroredKbd = new FakeEvdevNode {
      Path = inputDir.Combine("event1"),
      DeviceName = "Mirrored Keyboard",
    }.SetKeyBit(48); // KeyCode.B
    syscalls.RegisterDevice(mirroredKbd);

    // event2: epoll_ctl(ADD) fails -> disposed and logged.
    FakeEvdevNode epollFailDev = new FakeEvdevNode {
      Path = inputDir.Combine("event2"),
      DeviceName = "Epoll Fail Keyboard",
    }.SetKeyBit(30);
    syscalls.RegisterDevice(epollFailDev);
    syscalls.EpollAddDeviceErrors[epollFailDev.Path] = NativeMethods.ErrnoEperm;

    // event3: permission denied with readable sysfs -> counted.
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event3"),
      OpenError = NativeMethods.ErrnoEacces,
    });
    CreateSysfsDevice(sysfsDir, "event3", "Denied Mouse", "17", "1f0000 0 0 0 0");

    // event4: permission denied with virtual sysfs -> ignored.
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event4"),
      OpenError = NativeMethods.ErrnoEacces,
    });
    CreateSysfsDevice(sysfsDir, "event4", $"{EvdevKeyMap.VirtualDevicePrefix}X", "3", "40000000");

    // event5: non-permission-denied open failure -> ignored.
    syscalls.RegisterDevice(new FakeEvdevNode {
      Path = inputDir.Combine("event5"),
      OpenError = NativeMethods.ErrnoEnoent,
    });

    List<InputEvent> received = [];
    bool OnEvent(in InputEvent e) {
      received.Add(e);
      return e.Key == KeyCode.B;
    }

    using CancellationTokenSource cts = new();
    ManualResetEventSlim allBatchesDone = new(false);

    // Prepare passiveKbd reads:
    // Batch 1: EINTR -> valid events (Press A, Repeat A, invalid val 3, unmapped code, EV_SYN) -> EAGAIN.
    syscalls.EnqueueDeviceReadError(passiveKbd, NativeMethods.ErrnoEintr);
    syscalls.EnqueueDeviceEvents(
        passiveKbd,
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 1, 2, 100),
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 2, 2, 200),
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 30, 3, 2, 250),
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 0x200, 1, 2, 260),
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0, 2, 300));
    // Batch 2: non-ENODEV error (EIO=5) -> does not disconnect.
    syscalls.EnqueueDeviceReadError(passiveKbd, 5);
    // Batch 3: ENODEV -> disconnects & synthesizes Release for held KeyCode.A!
    syscalls.EnqueueDeviceReadError(passiveKbd, NativeMethods.ErrnoEnodev);

    // Prepare mirroredKbd reads:
    // Batch 1: Press B (swallowed) + SYN_REPORT -> EAGAIN.
    syscalls.EnqueueDeviceEvents(
        mirroredKbd,
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvKey, 48, 1),
        FakeLinuxSyscalls.MakeEvent(NativeMethods.EvSyn, NativeMethods.SynReport, 0));

    // Enqueue epoll sequence:
    // 1. EpollWait EINTR (retry).
    syscalls.EnqueueEpollError(NativeMethods.ErrnoEintr);
    // 2. Spurious wake event (not canceled yet) -> drains eventfd and continues.
    syscalls.EnqueueWakeRead(sizeof(ulong));
    syscalls.EnqueueEpollBatch(
        new NativeMethods.EpollEventItem(NativeMethods.EpollIn, ulong.MaxValue));
    // 3. Stale/unknown fd token -> ignored, plus passiveKbd batch 1 + mirroredKbd batch 1.
    syscalls.EnqueueEpollCallback(results => {
      results[0] = new NativeMethods.EpollEventItem(NativeMethods.EpollIn, 99999);
      results[1] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollIn,
          (ulong)(uint)passiveKbd.AssignedFd);
      results[2] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollIn,
          (ulong)(uint)mirroredKbd.AssignedFd);
      return 3;
    });
    // 4. passiveKbd EIO (non-disconnect) then ENODEV (disconnect + synthetic release).
    syscalls.EnqueueEpollCallback(results => {
      results[0] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollIn,
          (ulong)(uint)passiveKbd.AssignedFd);
      return 1;
    });
    syscalls.EnqueueEpollCallback(results => {
      results[0] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollIn,
          (ulong)(uint)passiveKbd.AssignedFd);
      return 1;
    });
    // 5. Signal completion and wait for cancel wake.
    syscalls.EnqueueEpollCallback(_ => {
      allBatchesDone.Set();
      syscalls.SetLastError(NativeMethods.ErrnoEintr);
      return -1;
    });

    LinuxEvdevInputProvider provider = new(logger, syscalls, inputDir.Path, sysfsDir.Path);
    Task runTask = provider.RunAsync([new SwallowRule(KeyCode.B, null)], OnEvent, cts.Token);

    Assert.True(allBatchesDone.Wait(TimeSpan.FromSeconds(5)));
    cts.Cancel();
    await runTask.WaitAsync(TimeSpan.FromSeconds(5));

    // Verify passiveKbd events: Press A, Repeat A, synthetic Release A.
    Assert.Contains(received, e => e.Key == KeyCode.A && e.Type == KeyEventType.Press && e.TimestampMicroseconds == 2_000_100);
    Assert.Contains(received, e => e.Key == KeyCode.A && e.Type == KeyEventType.Repeat);
    Assert.Contains(received, e => e.Key == KeyCode.A && e.Type == KeyEventType.Release);
    // Verify mirroredKbd received KeyCode.B and swallowed it (nothing written to uinput).
    Assert.Contains(received, e => e.Key == KeyCode.B && e.Type == KeyEventType.Press);
    Assert.Empty(syscalls.GetWrittenUinputEvents());

    // Verify cleanup in finally disposed remaining mirroredKbd.
    Assert.True(epollFailDev.Closed);
    Assert.True(passiveKbd.Closed);
    Assert.True(mirroredKbd.Closed);
    Assert.Contains(syscalls.InotifyFd, syscalls.ClosedFds);
    Assert.Contains(syscalls.WakeFd, syscalls.ClosedFds);
    Assert.Contains(syscalls.EpollFd, syscalls.ClosedFds);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("epoll_ctl(ADD,", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunAsyncHandlesEpollWaitFatalErrorEofAndEpollHupDisconnects() {
    using TempDirectoryScope inputDir = new("evdev-eof-in");
    using TempDirectoryScope sysfsDir = new("evdev-eof-sys");

    File.WriteAllText(inputDir.Combine("event0"), "");
    File.WriteAllText(inputDir.Combine("event1"), "");

    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    FakeEvdevNode eofDev = new FakeEvdevNode {
      Path = inputDir.Combine("event0"),
      DeviceName = "EOF Device",
    }.SetKeyBit(30);
    syscalls.RegisterDevice(eofDev);
    syscalls.EnqueueDeviceReadEof(eofDev);

    FakeEvdevNode hupDev = new FakeEvdevNode {
      Path = inputDir.Combine("event1"),
      DeviceName = "HUP Device",
    }.SetKeyBit(31);
    syscalls.RegisterDevice(hupDev);

    // 1. eofDev returns 0 bytes (EOF) -> disconnected with 0 pressed keys.
    syscalls.EnqueueEpollCallback(results => {
      results[0] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollIn,
          (ulong)(uint)eofDev.AssignedFd);
      return 1;
    });
    // 2. hupDev returns EAGAIN on read, but EPOLLHUP mask is set -> disconnected.
    syscalls.EnqueueEpollCallback(results => {
      results[0] = new NativeMethods.EpollEventItem(
          NativeMethods.EpollHup,
          (ulong)(uint)hupDev.AssignedFd);
      return 1;
    });
    // 3. Fatal epoll_wait error (EBADF) -> logs EpollWaitFailed and exits loop cleanly.
    syscalls.EnqueueEpollError(NativeMethods.ErrnoEbadf);

    LinuxEvdevInputProvider provider = new(logger, syscalls, inputDir.Path, sysfsDir.Path);
    await provider.RunAsync([], static (in InputEvent _) => false, CancellationToken.None)
        .WaitAsync(TimeSpan.FromSeconds(5));

    Assert.True(eofDev.Closed);
    Assert.True(hupDev.Closed);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("epoll_wait failed", StringComparison.Ordinal));
  }

  [Fact]
  public async Task RunAsyncProcessesInotifyHotplugCreateAttribDeleteErrorsAndEdgePayloads() {
    using TempDirectoryScope inputDir = new("evdev-hotplug-in");
    using TempDirectoryScope sysfsDir = new("evdev-hotplug-sys");

    FakeLinuxSyscalls syscalls = new();
    CapturingLogger logger = new();

    FakeEvdevNode hotplugDev = new FakeEvdevNode {
      Path = inputDir.Combine("event7"),
      DeviceName = "Hotplug Keyboard",
    }.SetKeyBit(30);
    syscalls.RegisterDevice(hotplugDev);

    FakeEvdevNode noNulDev = new FakeEvdevNode {
      Path = inputDir.Combine("event8"),
      DeviceName = "NoNul Keyboard",
    }.SetKeyBit(31);
    syscalls.RegisterDevice(noNulDev);

    // Batch 1: EINTR -> rich payload covering:
    // - header.Len == 0 (skipped)
    // - all-NUL name (nameByteCount == 0, skipped)
    // - non-event filename "mice" (skipped)
    // - IN_CREATE for event7 (added!)
    // - IN_ATTRIB for event7 (already in devicesByPath -> duplicate early return)
    // - IN_CREATE for event8 WITHOUT trailing NUL (nulIndex < 0 -> parsed full slice!)
    // - unrecognized mask (0x1) for event7 (ignored)
    // - IN_DELETE for unknown event99 (not in devicesByPath -> ignored)
    // - IN_DELETE for event7 (removed!)
    // - truncated trailing entry (nextOffset > total -> breaks loop)
    byte[] payload = FakeLinuxSyscalls.BuildInotifyPayload(
        (NativeMethods.InCreate, null, false, 0),
        (NativeMethods.InCreate, "", true, 1),
        (NativeMethods.InCreate, "mice", true, null),
        (NativeMethods.InCreate, "event7", true, null),
        (NativeMethods.InAttrib, "event7", true, null),
        (NativeMethods.InCreate, "event8", false, null),
        (0x1u, "event7", true, null),
        (NativeMethods.InDelete, "event99", true, null),
        (NativeMethods.InDelete, "event7", true, null),
        (NativeMethods.InCreate, "ev", false, 100));

    syscalls.EnqueueInotifyError(NativeMethods.ErrnoEintr);
    syscalls.EnqueueInotifyBytes(payload);
    // Next read on inotify returns EAGAIN (default when queue empty) -> breaks cleanly.

    // Trigger inotify batch 1.
    syscalls.EnqueueEpollBatch(
        new NativeMethods.EpollEventItem(NativeMethods.EpollIn, ulong.MaxValue - 1));

    // Trigger inotify batch 2: EOF (0 bytes).
    syscalls.EnqueueEpollCallback(results => {
      syscalls.EnqueueInotifyEof();
      results[0] = new NativeMethods.EpollEventItem(NativeMethods.EpollIn, ulong.MaxValue - 1);
      return 1;
    });

    // Trigger inotify batch 3: non-EAGAIN error -> logs InotifyReadFailed.
    syscalls.EnqueueEpollCallback(results => {
      syscalls.EnqueueInotifyError(NativeMethods.ErrnoEbadf);
      results[0] = new NativeMethods.EpollEventItem(NativeMethods.EpollIn, ulong.MaxValue - 1);
      return 1;
    });

    // Exit cleanly via epoll error.
    syscalls.EnqueueEpollError(NativeMethods.ErrnoEbadf);

    LinuxEvdevInputProvider provider = new(logger, syscalls, inputDir.Path, sysfsDir.Path);
    await provider.RunAsync([], static (in InputEvent _) => false, CancellationToken.None)
        .WaitAsync(TimeSpan.FromSeconds(5));

    Assert.True(hotplugDev.Closed);
    Assert.True(noNulDev.Closed);
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Monitoring 'Hotplug Keyboard'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Monitoring 'NoNul Keyboard'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("Disconnected 'Hotplug Keyboard'", StringComparison.Ordinal));
    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains("inotify read failed", StringComparison.Ordinal));
  }

  private static async Task AssertInotifyDegradation(
      Action<FakeLinuxSyscalls> configureFailure,
      string expectedLogFragment) {
    FakeLinuxSyscalls syscalls = new();
    configureFailure(syscalls);
    CapturingLogger logger = new();

    using CancellationTokenSource cts = new();
    ManualResetEventSlim enteredWait = new(false);
    syscalls.EnqueueEpollCallback(_ => {
      enteredWait.Set();
      syscalls.SetLastError(NativeMethods.ErrnoEintr);
      return -1;
    });

    LinuxEvdevInputProvider provider = new(logger, syscalls, "/nonexistent", "/nonexistent");
    Task runTask = provider.RunAsync([], static (in InputEvent _) => false, cts.Token);

    Assert.True(enteredWait.Wait(TimeSpan.FromSeconds(5)));
    cts.Cancel();
    await runTask.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Contains(
        logger.Entries,
        e => e.Message.Contains(expectedLogFragment, StringComparison.Ordinal));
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
