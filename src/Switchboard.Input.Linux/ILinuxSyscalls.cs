using System.Runtime.InteropServices;

namespace Switchboard.Input.Linux;

/// <summary>
/// Internal seam over Linux libc syscalls, sysfs file reads, and thread sleep for hermetic testing.
/// </summary>
internal interface ILinuxSyscalls {
  public int Open(string pathname, int flags);

  public int Close(int fd);

  public nint Read(int fd, Span<byte> buffer);

  public nint Write(int fd, ReadOnlySpan<byte> buffer);

  public int Ioctl(int fd, nuint request, Span<byte> buffer);

  public int Ioctl(int fd, nuint request, nuint arg);

  public int EpollCreate1(int flags);

  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data);

  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout);

  public int InotifyInit1(int flags);

  public int InotifyAddWatch(int fd, string pathname, uint mask);

  public int EventFd(uint initval, int flags);

  public int GetLastError();

  public bool FileExists(string path);

  public string ReadAllText(string path);

  public void Sleep(int milliseconds);
}

internal sealed unsafe class LinuxSyscalls : ILinuxSyscalls {
  public static readonly LinuxSyscalls Instance = new();

  private LinuxSyscalls() {
  }

  public int Open(string pathname, int flags) => NativeMethods.Open(pathname, flags);

  public int Close(int fd) => NativeMethods.Close(fd);

  public nint Read(int fd, Span<byte> buffer) {
    fixed (byte* pBuf = buffer) {
      return NativeMethods.Read(fd, pBuf, (nuint)buffer.Length);
    }
  }

  public nint Write(int fd, ReadOnlySpan<byte> buffer) {
    fixed (byte* pBuf = buffer) {
      return NativeMethods.Write(fd, pBuf, (nuint)buffer.Length);
    }
  }

  public int Ioctl(int fd, nuint request, Span<byte> buffer) {
    fixed (byte* pBuf = buffer) {
      return NativeMethods.Ioctl(fd, request, pBuf);
    }
  }

  public int Ioctl(int fd, nuint request, nuint arg) => NativeMethods.Ioctl(fd, request, arg);

  public int EpollCreate1(int flags) => NativeMethods.EpollCreate1(flags);

  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data) =>
      NativeMethods.EpollCtl(epfd, op, fd, events, data);

  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout) =>
      NativeMethods.EpollWait(epfd, results, timeout);

  public int InotifyInit1(int flags) => NativeMethods.InotifyInit1(flags);

  public int InotifyAddWatch(int fd, string pathname, uint mask) =>
      NativeMethods.InotifyAddWatch(fd, pathname, mask);

  public int EventFd(uint initval, int flags) => NativeMethods.EventFd(initval, flags);

  public int GetLastError() => Marshal.GetLastPInvokeError();

  public bool FileExists(string path) => File.Exists(path);

  public string ReadAllText(string path) => File.ReadAllText(path);

  public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
}
