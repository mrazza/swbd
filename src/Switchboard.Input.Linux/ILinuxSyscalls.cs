namespace Switchboard.Input.Linux;

/// <summary>
/// Internal seam over Linux libc syscalls for hermetic testing.
/// </summary>
internal interface ILinuxSyscalls {
  public int Open(string pathName, int flags);

  public int Close(int fd);

  public nint Read(int fd, Span<byte> buffer);

  public nint Write(int fd, ReadOnlySpan<byte> buffer);

  public int Ioctl(int fd, nuint request, Span<byte> buffer);

  public int Ioctl(int fd, nuint request, nuint arg);

  public int EpollCreate1(int flags);

  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data);

  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout);

  public int InotifyInit1(int flags);

  public int InotifyAddWatch(int fd, string pathName, uint mask);

  public int EventFd(uint initVal, int flags);

  public int GetLastError();
}
