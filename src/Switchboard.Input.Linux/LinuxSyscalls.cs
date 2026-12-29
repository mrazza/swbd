using System.Runtime.InteropServices;

namespace Switchboard.Input.Linux;

internal sealed unsafe class LinuxSyscalls : ILinuxSyscalls {
  public static readonly LinuxSyscalls Instance = new();

  private LinuxSyscalls() {
  }

  public int Open(string pathName, int flags) => NativeMethods.Open(pathName, flags);

  public int Close(int fd) => NativeMethods.Close(fd);

  public nint Read(int fd, Span<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Read(fd, bufferPtr, (nuint)buffer.Length);
    }
  }

  public nint Write(int fd, ReadOnlySpan<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Write(fd, bufferPtr, (nuint)buffer.Length);
    }
  }

  public int Ioctl(int fd, nuint request, Span<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Ioctl(fd, request, bufferPtr);
    }
  }

  public int Ioctl(int fd, nuint request, nuint arg) => NativeMethods.Ioctl(fd, request, arg);

  public int EpollCreate1(int flags) => NativeMethods.EpollCreate1(flags);

  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data) =>
      NativeMethods.EpollCtl(epfd, op, fd, events, data);

  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout) =>
      NativeMethods.EpollWait(epfd, results, timeout);

  public int InotifyInit1(int flags) => NativeMethods.InotifyInit1(flags);

  public int InotifyAddWatch(int fd, string pathName, uint mask) =>
      NativeMethods.InotifyAddWatch(fd, pathName, mask);

  public int EventFd(uint initVal, int flags) => NativeMethods.EventFd(initVal, flags);

  public int GetLastError() => Marshal.GetLastPInvokeError();
}
