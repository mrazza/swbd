using System.Runtime.InteropServices;

namespace Switchboard.Input.Linux;

/// <summary>
/// Production <see cref="ILinuxSyscalls"/> implementation backed by libc P/Invoke calls.
/// </summary>
internal sealed unsafe class LinuxSyscalls : ILinuxSyscalls {
  /// <summary>Singleton <see cref="LinuxSyscalls"/> instance.</summary>
  public static readonly LinuxSyscalls Instance = new();

  private LinuxSyscalls() {
  }

  /// <inheritdoc />
  public int Open(string pathName, int flags) => NativeMethods.Open(pathName, flags);

  /// <inheritdoc />
  public int Close(int fd) => NativeMethods.Close(fd);

  /// <inheritdoc />
  public nint Read(int fd, Span<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Read(fd, bufferPtr, (nuint)buffer.Length);
    }
  }

  /// <inheritdoc />
  public nint Write(int fd, ReadOnlySpan<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Write(fd, bufferPtr, (nuint)buffer.Length);
    }
  }

  /// <inheritdoc />
  public int Ioctl(int fd, nuint request, Span<byte> buffer) {
    fixed (byte* bufferPtr = buffer) {
      return NativeMethods.Ioctl(fd, request, bufferPtr);
    }
  }

  /// <inheritdoc />
  public int Ioctl(int fd, nuint request, nuint arg) => NativeMethods.Ioctl(fd, request, arg);

  /// <inheritdoc />
  public int EpollCreate1(int flags) => NativeMethods.EpollCreate1(flags);

  /// <inheritdoc />
  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data) =>
      NativeMethods.EpollCtl(epfd, op, fd, events, data);

  /// <inheritdoc />
  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout) =>
      NativeMethods.EpollWait(epfd, results, timeout);

  /// <inheritdoc />
  public int InotifyInit1(int flags) => NativeMethods.InotifyInit1(flags);

  /// <inheritdoc />
  public int InotifyAddWatch(int fd, string pathName, uint mask) =>
      NativeMethods.InotifyAddWatch(fd, pathName, mask);

  /// <inheritdoc />
  public int EventFd(uint initVal, int flags) => NativeMethods.EventFd(initVal, flags);

  /// <inheritdoc />
  public int GetLastError() => Marshal.GetLastPInvokeError();
}
