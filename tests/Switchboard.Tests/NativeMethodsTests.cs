using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Switchboard.Input.Linux;

namespace Switchboard.Tests;

public sealed class NativeMethodsTests {
  [Fact]
  public void IoctlEncodingHelpersMatchLinuxEvdevAbi() {
    Assert.Equal((nuint)0x81004506u, NativeMethods.EviocGname(256));
    Assert.Equal((nuint)0x80044509u, NativeMethods.EviocGprop(4));
    Assert.Equal((nuint)0x80604518u, NativeMethods.EviocGkey(96));
    Assert.Equal((nuint)0x80044520u, NativeMethods.EviocGbit(0, 4));
    Assert.Equal((nuint)0x80604521u, NativeMethods.EviocGbit(NativeMethods.EvKey, 96));
    Assert.Equal((nuint)0x80184540u, NativeMethods.EviocGabs(0));
    Assert.Equal((nuint)0x80184545u, NativeMethods.EviocGabs(5));
  }

  [Fact]
  public void EpollCtlMarshalsBothX64AndArm64StructsAndNullForDel() {
    // X64 ADD passes packed 12-byte struct.
    NativeMethods.EpollEventX64 capturedX64 = default;
    int x64Add = NativeMethods.EpollCtl(
        10,
        NativeMethods.EpollCtlAdd,
        20,
        NativeMethods.EpollIn,
        0x1122334455667788UL,
        Architecture.X64,
        (epfd, op, fd, evPtr) => {
          Assert.Equal(10, epfd);
          Assert.Equal(NativeMethods.EpollCtlAdd, op);
          Assert.Equal(20, fd);
          Assert.NotEqual(0, evPtr);
          capturedX64 = Marshal.PtrToStructure<NativeMethods.EpollEventX64>(evPtr);
          return 0;
        });
    Assert.Equal(0, x64Add);
    Assert.Equal(NativeMethods.EpollIn, capturedX64.Events);
    Assert.Equal(0x1122334455667788UL, capturedX64.Data);

    // X64 DEL passes null pointer.
    int x64Del = NativeMethods.EpollCtl(
        10,
        NativeMethods.EpollCtlDel,
        20,
        0,
        0,
        Architecture.X64,
        (_, op, _, evPtr) => {
          Assert.Equal(NativeMethods.EpollCtlDel, op);
          Assert.Equal(0, evPtr);
          return 0;
        });
    Assert.Equal(0, x64Del);

    // Arm64 ADD passes aligned 16-byte struct.
    NativeMethods.EpollEventArm64 capturedArm64 = default;
    int armAdd = NativeMethods.EpollCtl(
        11,
        NativeMethods.EpollCtlAdd,
        21,
        NativeMethods.EpollRdHup,
        0xAABBCCDDEEFF0011UL,
        Architecture.Arm64,
        (epfd, op, fd, evPtr) => {
          Assert.Equal(11, epfd);
          Assert.Equal(NativeMethods.EpollCtlAdd, op);
          Assert.Equal(21, fd);
          Assert.NotEqual(0, evPtr);
          capturedArm64 = Marshal.PtrToStructure<NativeMethods.EpollEventArm64>(evPtr);
          return 0;
        });
    Assert.Equal(0, armAdd);
    Assert.Equal(NativeMethods.EpollRdHup, capturedArm64.Events);
    Assert.Equal(0xAABBCCDDEEFF0011UL, capturedArm64.Data);

    // Arm64 DEL passes null pointer.
    int armDel = NativeMethods.EpollCtl(
        11,
        NativeMethods.EpollCtlDel,
        21,
        0,
        0,
        Architecture.Arm64,
        (_, op, _, evPtr) => {
          Assert.Equal(NativeMethods.EpollCtlDel, op);
          Assert.Equal(0, evPtr);
          return 0;
        });
    Assert.Equal(0, armDel);
  }

  [Fact]
  public void EpollWaitHandlesEmptySpanAndBothX64AndArm64Layouts() {
    // Empty span returns 0 immediately without calling raw delegate.
    int emptyCount = NativeMethods.EpollWait(
        1,
        Span<NativeMethods.EpollEventItem>.Empty,
        0,
        Architecture.X64,
        (_, _, _, _) => throw new InvalidOperationException("Should not be called"));
    Assert.Equal(0, emptyCount);

    // X64 populates events and handles count == 0.
    Span<NativeMethods.EpollEventItem> x64Out = stackalloc NativeMethods.EpollEventItem[2];
    int x64Zero = NativeMethods.EpollWait(
        1,
        x64Out,
        0,
        Architecture.X64,
        (_, _, _, _) => 0);
    Assert.Equal(0, x64Zero);

    int x64Size = Marshal.SizeOf<NativeMethods.EpollEventX64>();
    Assert.Equal(12, x64Size);
    int x64Count = NativeMethods.EpollWait(
        1,
        x64Out,
        5,
        Architecture.X64,
        (_, ptr, max, _) => {
          Assert.Equal(2, max);
          Marshal.StructureToPtr(
              new NativeMethods.EpollEventX64 { Events = NativeMethods.EpollIn, Data = 42 },
              ptr,
              fDeleteOld: false);
          Marshal.StructureToPtr(
              new NativeMethods.EpollEventX64 { Events = NativeMethods.EpollHup, Data = 99 },
              ptr + x64Size,
              fDeleteOld: false);
          return 2;
        });
    Assert.Equal(2, x64Count);
    Assert.Equal(new NativeMethods.EpollEventItem(NativeMethods.EpollIn, 42), x64Out[0]);
    Assert.Equal(new NativeMethods.EpollEventItem(NativeMethods.EpollHup, 99), x64Out[1]);

    // Arm64 populates events and handles count == 0.
    Span<NativeMethods.EpollEventItem> armOut = stackalloc NativeMethods.EpollEventItem[2];
    int armZero = NativeMethods.EpollWait(
        1,
        armOut,
        0,
        Architecture.Arm64,
        (_, _, _, _) => 0);
    Assert.Equal(0, armZero);

    int armSize = Marshal.SizeOf<NativeMethods.EpollEventArm64>();
    Assert.Equal(16, armSize);
    int armCount = NativeMethods.EpollWait(
        1,
        armOut,
        5,
        Architecture.Arm64,
        (_, ptr, max, _) => {
          Assert.Equal(2, max);
          Marshal.StructureToPtr(
              new NativeMethods.EpollEventArm64 { Events = NativeMethods.EpollIn, Data = 7 },
              ptr,
              fDeleteOld: false);
          Marshal.StructureToPtr(
              new NativeMethods.EpollEventArm64 { Events = NativeMethods.EpollErr, Data = 8 },
              ptr + armSize,
              fDeleteOld: false);
          return 2;
        });
    Assert.Equal(2, armCount);
    Assert.Equal(new NativeMethods.EpollEventItem(NativeMethods.EpollIn, 7), armOut[0]);
    Assert.Equal(new NativeMethods.EpollEventItem(NativeMethods.EpollErr, 8), armOut[1]);
  }

  [Fact]
  public void LinuxSyscallsInstanceExecutesRealKernelPrimitivesHermetically() {
    LinuxSyscalls syscalls = LinuxSyscalls.Instance;

    // 1. Epoll + eventfd round-trip (pure in-memory kernel fds, no /dev/* devices).
    int epfd = syscalls.EpollCreate1(NativeMethods.EpollCloExec);
    Assert.True(epfd >= 0);
    int efd = syscalls.EventFd(0, NativeMethods.EfdNonBlock | NativeMethods.EfdCloExec);
    Assert.True(efd >= 0);

    try {
      Assert.Equal(
          0,
          syscalls.EpollCtl(epfd, NativeMethods.EpollCtlAdd, efd, NativeMethods.EpollIn, 12345UL));

      ulong one = 1;
      nint written = syscalls.Write(
          efd,
          MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref one, 1)));
      Assert.Equal(sizeof(ulong), (int)written);

      Span<NativeMethods.EpollEventItem> events = stackalloc NativeMethods.EpollEventItem[4];
      int ready = syscalls.EpollWait(epfd, events, 100);
      Assert.Equal(1, ready);
      Assert.Equal(12345UL, events[0].Data);

      ulong drained = 0;
      nint read = syscalls.Read(
          efd,
          MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref drained, 1)));
      Assert.Equal(sizeof(ulong), (int)read);
      Assert.Equal(1UL, drained);

      Assert.Equal(0, syscalls.EpollCtl(epfd, NativeMethods.EpollCtlDel, efd, 0, 0));
    } finally {
      _ = syscalls.Close(efd);
      _ = syscalls.Close(epfd);
    }

    // 2. Inotify + open/read/FileExists/ReadAllText on temp directory.
    using TempDirectoryScope temp = new("linux-syscalls");
    int inotifyFd = syscalls.InotifyInit1(NativeMethods.InNonBlock | NativeMethods.InCloExec);
    Assert.True(inotifyFd >= 0);
    try {
      int wd = syscalls.InotifyAddWatch(inotifyFd, temp.Path, NativeMethods.InCreate);
      Assert.True(wd >= 0);
    } finally {
      _ = syscalls.Close(inotifyFd);
    }

    string filePath = temp.Combine("sample.txt");
    File.WriteAllText(filePath, "hello");
    Assert.True(syscalls.FileExists(filePath));
    Assert.Equal("hello", syscalls.ReadAllText(filePath));

    int fd = syscalls.Open(filePath, NativeMethods.OpenReadOnly | NativeMethods.OpenCloExec);
    Assert.True(fd >= 0);
    try {
      Span<byte> buf = stackalloc byte[16];
      nint bytesRead = syscalls.Read(fd, buf);
      Assert.Equal(5, (int)bytesRead);
      Assert.Equal("hello", Encoding.UTF8.GetString(buf[..5]));
    } finally {
      _ = syscalls.Close(fd);
    }

    // 3. Ioctl on invalid fd (-1) returns -1 with EBADF (exercises both overloads + GetLastError).
    Span<byte> dummy = stackalloc byte[8];
    Assert.Equal(-1, syscalls.Ioctl(-1, NativeMethods.EviocGid, dummy));
    Assert.Equal(NativeMethods.ErrnoEbadf, syscalls.GetLastError());

    Assert.Equal(-1, syscalls.Ioctl(-1, NativeMethods.EviocGrab, (nuint)0));
    Assert.Equal(NativeMethods.ErrnoEbadf, syscalls.GetLastError());

    // 4. Sleep(0) executes immediately.
    syscalls.Sleep(0);
  }

  [Fact]
  public void AllLoggerMessagesExecuteForBothEnabledAndDisabledLoggers() {
    CapturingLogger enabled = new();
    ILogger disabled = NullLogger.Instance;

    InvokeAllLogs(enabled);
    InvokeAllLogs(disabled);

    Assert.Equal(19, enabled.Entries.Count);
  }

  private static void InvokeAllLogs(ILogger logger) {
    Log.FailedToOpenDevice(logger, "/dev/input/event0", 16);
    Log.EpollAddInotifyFailed(logger, 1);
    Log.InotifyAddWatchFailed(logger, "/dev/input", 13);
    Log.InotifyInitFailed(logger, 24);
    Log.EpollWaitFailed(logger, 9);
    Log.EpollAddDeviceFailed(logger, "/dev/input/event0", 1);
    Log.MonitoringDevice(logger, "Keyboard", "/dev/input/event0");
    Log.InotifyReadFailed(logger, 9);
    Log.DisconnectedDevice(logger, "Keyboard", "/dev/input/event0");
    Log.NoAccessibleDevices(logger, 3);
    Log.SkippedPermissionDeniedDevices(logger, 2, 1);
    Log.ProceedingWithUinputGrabWhileHeld(logger, "Keyboard");
    Log.CannotOpenUinput(logger, "/dev/uinput", 13, "Keyboard");
    Log.CloneCapabilitiesFailed(logger, "Keyboard", "/dev/uinput");
    Log.UiDevSetupFailed(logger, "Keyboard", 22);
    Log.UiDevCreateFailed(logger, "Keyboard", 22);
    Log.EviocGrabFailed(logger, "Keyboard", "/dev/input/event0", 16);
    Log.CreatedUinputMirror(logger, "Keyboard", "/dev/input/event0");
    Log.UinputWriteFailed(logger, "Keyboard", 19);
  }
}
