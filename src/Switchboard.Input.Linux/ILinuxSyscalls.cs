namespace Switchboard.Input.Linux;

/// <summary>
/// Internal seam over Linux libc syscalls for hermetic testing.
/// </summary>
internal interface ILinuxSyscalls {
  /// <summary>Opens a file descriptor via libc <c>open(2)</c>.</summary>
  public int Open(string pathName, int flags);

  /// <summary>Closes a file descriptor via libc <c>close(2)</c>.</summary>
  public int Close(int fd);

  /// <summary>Reads bytes from a file descriptor via libc <c>read(2)</c>.</summary>
  public nint Read(int fd, Span<byte> buffer);

  /// <summary>Writes bytes to a file descriptor via libc <c>write(2)</c>.</summary>
  public nint Write(int fd, ReadOnlySpan<byte> buffer);

  /// <summary>Issues a buffer-backed <c>ioctl(2)</c> request on a file descriptor.</summary>
  public int Ioctl(int fd, nuint request, Span<byte> buffer);

  /// <summary>Issues an integer-argument <c>ioctl(2)</c> request on a file descriptor.</summary>
  public int Ioctl(int fd, nuint request, nuint arg);

  /// <summary>Creates an epoll instance via libc <c>epoll_create1(2)</c>.</summary>
  public int EpollCreate1(int flags);

  /// <summary>Adds, modifies, or removes a descriptor in an epoll instance.</summary>
  public int EpollCtl(int epfd, int op, int fd, uint events, ulong data);

  /// <summary>Waits for ready events on an epoll instance.</summary>
  public int EpollWait(int epfd, Span<NativeMethods.EpollEventItem> results, int timeout);

  /// <summary>Creates an inotify instance via libc <c>inotify_init1(2)</c>.</summary>
  public int InotifyInit1(int flags);

  /// <summary>Adds a filesystem watch via libc <c>inotify_add_watch(2)</c>.</summary>
  public int InotifyAddWatch(int fd, string pathName, uint mask);

  /// <summary>Creates an eventfd object via libc <c>eventfd(2)</c>.</summary>
  public int EventFd(uint initVal, int flags);

  /// <summary>Returns the last native <c>errno</c> value recorded by a syscall.</summary>
  public int GetLastError();
}
