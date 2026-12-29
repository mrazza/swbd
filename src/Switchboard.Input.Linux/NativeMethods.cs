using System.Runtime.InteropServices;

namespace Switchboard.Input.Linux;

/// <summary>
/// Linux libc P/Invoke declarations, ioctl constants, and native structs for evdev and uinput.
/// </summary>
internal static unsafe partial class NativeMethods {
  /// <summary>Native Linux <c>struct input_event</c> layout for 64-bit platforms.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct InputEventNative {
    /// <summary>Event timestamp seconds component.</summary>
    public long Seconds;

    /// <summary>Event timestamp microseconds component.</summary>
    public long Microseconds;

    /// <summary>Input event type (<c>EV_*</c>).</summary>
    public ushort Type;

    /// <summary>Input event code (for example, <c>KEY_*</c> or <c>SYN_*</c>).</summary>
    public ushort Code;

    /// <summary>Input event value.</summary>
    public int Value;
  }

  /// <summary>Native Linux <c>struct input_id</c> identifying an input device.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct InputId {
    /// <summary>Bus type constant (<c>BUS_*</c>).</summary>
    public ushort BusType;

    /// <summary>Hardware vendor identifier.</summary>
    public ushort Vendor;

    /// <summary>Hardware product identifier.</summary>
    public ushort Product;

    /// <summary>Hardware version number.</summary>
    public ushort Version;
  }

  /// <summary>Native Linux <c>struct input_absinfo</c> describing an absolute axis.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct InputAbsInfo {
    /// <summary>Latest reported value for the axis.</summary>
    public int Value;

    /// <summary>Minimum value for the axis.</summary>
    public int Minimum;

    /// <summary>Maximum value for the axis.</summary>
    public int Maximum;

    /// <summary>Noise filtering fuzz threshold.</summary>
    public int Fuzz;

    /// <summary>Center deadzone flat threshold.</summary>
    public int Flat;

    /// <summary>Resolution in units per millimeter or radian.</summary>
    public int Resolution;
  }

  /// <summary>Native Linux <c>struct uinput_setup</c> used with <c>UI_DEV_SETUP</c>.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct UinputSetup {
    /// <summary>Hardware identity copied to the virtual device.</summary>
    public InputId Id;

    /// <summary>NUL-terminated UTF-8 virtual device name buffer.</summary>
    public fixed byte Name[UinputMaxNameSize];

    /// <summary>Maximum number of force-feedback effects supported.</summary>
    public uint FfEffectsMax;
  }

  /// <summary>Native Linux <c>struct uinput_abs_setup</c> used with <c>UI_ABS_SETUP</c>.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct UinputAbsSetup {
    /// <summary>Absolute axis code (<c>ABS_*</c>).</summary>
    public ushort Code;

    /// <summary>Reserved padding field; must be zero.</summary>
    public ushort Reserved;

    /// <summary>Axis range and resolution parameters.</summary>
    public InputAbsInfo AbsInfo;
  }

  /// <summary>Packed <c>struct epoll_event</c> layout for x86-64 Linux.</summary>
  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  public struct EpollEventX64 {
    /// <summary>Bitmask of epoll event flags.</summary>
    public uint Events;

    /// <summary>User data associated with the watched descriptor.</summary>
    public ulong Data;
  }

  /// <summary>Naturally aligned <c>struct epoll_event</c> layout for ARM64 Linux.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct EpollEventArm64 {
    /// <summary>Bitmask of epoll event flags.</summary>
    public uint Events;

    /// <summary>User data associated with the watched descriptor.</summary>
    public ulong Data;
  }

  /// <summary>Fixed-size header of Linux <c>struct inotify_event</c>.</summary>
  [StructLayout(LayoutKind.Sequential)]
  public struct InotifyEventHeader {
    /// <summary>Watch descriptor that triggered the event.</summary>
    public int Wd;

    /// <summary>Bitmask describing the filesystem event.</summary>
    public uint Mask;

    /// <summary>Cookie associating related rename events.</summary>
    public uint Cookie;

    /// <summary>Byte length of the optional trailing filename, including NUL padding.</summary>
    public uint Len;
  }

  /// <summary>Architecture-independent representation of a returned epoll event.</summary>
  /// <param name="Events">Bitmask of triggered epoll event flags.</param>
  /// <param name="Data">User data token registered with the descriptor.</param>
  public readonly record struct EpollEventItem(uint Events, ulong Data);

  /// <summary>Delegate matching raw native <c>epoll_ctl</c> invocation for testing.</summary>
  public delegate int EpollCtlRawDelegate(int epfd, int op, int fd, nint ev);

  /// <summary>Delegate matching raw native <c>epoll_wait</c> invocation for testing.</summary>
  public delegate int EpollWaitRawDelegate(int epfd, nint events, int maxEvents, int timeout);

  /// <summary>Linux <c>O_RDONLY</c> open flag.</summary>
  public const int OpenReadOnly = 0;

  /// <summary>Linux <c>O_WRONLY</c> open flag.</summary>
  public const int OpenWriteOnly = 1;

  /// <summary>Linux <c>O_NONBLOCK</c> open flag.</summary>
  public const int OpenNonBlock = 0x800;

  /// <summary>Linux <c>O_CLOEXEC</c> open flag.</summary>
  public const int OpenCloExec = 0x80000;

  /// <summary>Linux <c>EPOLL_CLOEXEC</c> flag for <c>epoll_create1</c>.</summary>
  public const int EpollCloExec = 0x80000;

  /// <summary>Linux <c>EPOLL_CTL_ADD</c> operation code.</summary>
  public const int EpollCtlAdd = 1;

  /// <summary>Linux <c>EPOLL_CTL_DEL</c> operation code.</summary>
  public const int EpollCtlDel = 2;

  /// <summary>Linux <c>EPOLLIN</c> readable event flag.</summary>
  public const uint EpollIn = 0x1;

  /// <summary>Linux <c>EPOLLERR</c> error event flag.</summary>
  public const uint EpollErr = 0x8;

  /// <summary>Linux <c>EPOLLHUP</c> hang-up event flag.</summary>
  public const uint EpollHup = 0x10;

  /// <summary>Linux <c>EPOLLRDHUP</c> peer half-close event flag.</summary>
  public const uint EpollRdHup = 0x2000;

  /// <summary>Linux <c>IN_NONBLOCK</c> flag for <c>inotify_init1</c>.</summary>
  public const int InNonBlock = 0x800;

  /// <summary>Linux <c>IN_CLOEXEC</c> flag for <c>inotify_init1</c>.</summary>
  public const int InCloExec = 0x80000;

  /// <summary>Linux <c>IN_ATTRIB</c> inotify watch mask.</summary>
  public const uint InAttrib = 0x4;

  /// <summary>Linux <c>IN_CREATE</c> inotify watch mask.</summary>
  public const uint InCreate = 0x100;

  /// <summary>Linux <c>IN_DELETE</c> inotify watch mask.</summary>
  public const uint InDelete = 0x200;

  /// <summary>Linux <c>EFD_NONBLOCK</c> flag for <c>eventfd</c>.</summary>
  public const int EfdNonBlock = 0x800;

  /// <summary>Linux <c>EFD_CLOEXEC</c> flag for <c>eventfd</c>.</summary>
  public const int EfdCloExec = 0x80000;

  /// <summary>Linux <c>EPERM</c> error code (operation not permitted).</summary>
  public const int ErrnoEperm = 1;

  /// <summary>Linux <c>ENOENT</c> error code (no such file or directory).</summary>
  public const int ErrnoEnoent = 2;

  /// <summary>Linux <c>EINTR</c> error code (interrupted system call).</summary>
  public const int ErrnoEintr = 4;

  /// <summary>Linux <c>EBADF</c> error code (bad file descriptor).</summary>
  public const int ErrnoEbadf = 9;

  /// <summary>Linux <c>EAGAIN</c> error code (resource temporarily unavailable).</summary>
  public const int ErrnoEagain = 11;

  /// <summary>Linux <c>EACCES</c> error code (permission denied).</summary>
  public const int ErrnoEacces = 13;

  /// <summary>Linux <c>EBUSY</c> error code (device or resource busy).</summary>
  public const int ErrnoEbusy = 16;

  /// <summary>Linux <c>ENODEV</c> error code (no such device).</summary>
  public const int ErrnoEnodev = 19;

  /// <summary>Linux <c>EV_SYN</c> synchronization event type.</summary>
  public const ushort EvSyn = 0;

  /// <summary>Linux <c>EV_KEY</c> key and button event type.</summary>
  public const ushort EvKey = 1;

  /// <summary>Linux <c>EV_REL</c> relative axis event type.</summary>
  public const ushort EvRel = 2;

  /// <summary>Linux <c>EV_ABS</c> absolute axis event type.</summary>
  public const ushort EvAbs = 3;

  /// <summary>Linux <c>EV_MSC</c> miscellaneous event type.</summary>
  public const ushort EvMsc = 4;

  /// <summary>Linux <c>EV_SW</c> binary switch event type.</summary>
  public const ushort EvSw = 5;

  /// <summary>Linux <c>EV_LED</c> LED state event type.</summary>
  public const ushort EvLed = 17;

  /// <summary>Linux <c>EV_SND</c> sound event type.</summary>
  public const ushort EvSnd = 18;

  /// <summary>Linux <c>EV_REP</c> autorepeat event type.</summary>
  public const ushort EvRep = 20;

  /// <summary>Linux <c>EV_FF</c> force-feedback event type.</summary>
  public const ushort EvFf = 21;

  /// <summary>Linux <c>EV_MAX</c> maximum event type value.</summary>
  public const ushort EvMax = 31;

  /// <summary>Linux <c>SYN_REPORT</c> frame separator code.</summary>
  public const ushort SynReport = 0;

  /// <summary>Linux <c>SYN_DROPPED</c> buffer overrun marker code.</summary>
  public const ushort SynDropped = 3;

  /// <summary>Linux <c>MSC_SCAN</c> hardware scancode event code.</summary>
  public const ushort MscScan = 4;

  /// <summary>Linux <c>KEY_MAX</c> maximum key code value.</summary>
  public const int KeyMax = 0x2ff;

  /// <summary>Linux <c>KEY_CNT</c> total number of key codes.</summary>
  public const int KeyCnt = KeyMax + 1;

  /// <summary>Linux <c>REL_MAX</c> maximum relative axis code.</summary>
  public const int RelMax = 0x0f;

  /// <summary>Linux <c>REL_CNT</c> total number of relative axis codes.</summary>
  public const int RelCnt = RelMax + 1;

  /// <summary>Linux <c>ABS_MAX</c> maximum absolute axis code.</summary>
  public const int AbsMax = 0x3f;

  /// <summary>Linux <c>ABS_CNT</c> total number of absolute axis codes.</summary>
  public const int AbsCnt = AbsMax + 1;

  /// <summary>Linux <c>MSC_MAX</c> maximum miscellaneous event code.</summary>
  public const int MscMax = 0x07;

  /// <summary>Linux <c>MSC_CNT</c> total number of miscellaneous event codes.</summary>
  public const int MscCnt = MscMax + 1;

  /// <summary>Linux <c>SW_MAX</c> maximum switch event code.</summary>
  public const int SwMax = 0x11;

  /// <summary>Linux <c>SW_CNT</c> total number of switch event codes.</summary>
  public const int SwCnt = SwMax + 1;

  /// <summary>Linux <c>LED_MAX</c> maximum LED code.</summary>
  public const int LedMax = 0x0f;

  /// <summary>Linux <c>LED_CNT</c> total number of LED codes.</summary>
  public const int LedCnt = LedMax + 1;

  /// <summary>Linux <c>SND_MAX</c> maximum sound code.</summary>
  public const int SndMax = 0x07;

  /// <summary>Linux <c>SND_CNT</c> total number of sound codes.</summary>
  public const int SndCnt = SndMax + 1;

  /// <summary>Linux <c>INPUT_PROP_MAX</c> maximum input property code.</summary>
  public const int InputPropMax = 0x1f;

  /// <summary>Linux <c>INPUT_PROP_CNT</c> total number of input property codes.</summary>
  public const int InputPropCnt = InputPropMax + 1;

  /// <summary>Linux <c>UINPUT_MAX_NAME_SIZE</c> maximum virtual device name buffer size.</summary>
  public const int UinputMaxNameSize = 80;

  /// <summary>Linux <c>EVIOCGID</c> ioctl code to query a device's <c>input_id</c>.</summary>
  public const nuint EviocGid = 0x80084502u;

  /// <summary>Linux <c>EVIOCGRAB</c> ioctl code to grab or release exclusive access.</summary>
  public const nuint EviocGrab = 0x40044590u;

  /// <summary>Linux <c>UI_DEV_CREATE</c> ioctl code to create a configured uinput device.</summary>
  public const nuint UiDevCreate = 0x00005501u;

  /// <summary>Linux <c>UI_DEV_DESTROY</c> ioctl code to destroy a uinput device.</summary>
  public const nuint UiDevDestroy = 0x00005502u;

  /// <summary>Linux <c>UI_DEV_SETUP</c> ioctl code to configure uinput device metadata.</summary>
  public const nuint UiDevSetup = 0x405c5503u;

  /// <summary>Linux <c>UI_ABS_SETUP</c> ioctl code to configure a uinput absolute axis.</summary>
  public const nuint UiAbsSetup = 0x401c5504u;

  /// <summary>Linux <c>UI_SET_EVBIT</c> ioctl code to enable an event type on uinput.</summary>
  public const nuint UiSetEvBit = 0x40045564u;

  /// <summary>Linux <c>UI_SET_KEYBIT</c> ioctl code to enable a key code on uinput.</summary>
  public const nuint UiSetKeyBit = 0x40045565u;

  /// <summary>Linux <c>UI_SET_RELBIT</c> ioctl code to enable a relative axis on uinput.</summary>
  public const nuint UiSetRelBit = 0x40045566u;

  /// <summary>Linux <c>UI_SET_ABSBIT</c> ioctl code to enable an absolute axis on uinput.</summary>
  public const nuint UiSetAbsBit = 0x40045567u;

  /// <summary>Linux <c>UI_SET_MSCBIT</c> ioctl code to enable a misc code on uinput.</summary>
  public const nuint UiSetMscBit = 0x40045568u;

  /// <summary>Linux <c>UI_SET_LEDBIT</c> ioctl code to enable an LED code on uinput.</summary>
  public const nuint UiSetLedBit = 0x40045569u;

  /// <summary>Linux <c>UI_SET_SNDBIT</c> ioctl code to enable a sound code on uinput.</summary>
  public const nuint UiSetSndBit = 0x4004556au;

  /// <summary>Linux <c>UI_SET_SWBIT</c> ioctl code to enable a switch code on uinput.</summary>
  public const nuint UiSetSwBit = 0x4004556du;

  /// <summary>Linux <c>UI_SET_PROPBIT</c> ioctl code to enable a uinput property.</summary>
  public const nuint UiSetPropBit = 0x4004556eu;

  /// <summary>Builds the <c>EVIOCGNAME(len)</c> ioctl code to read a device name.</summary>
  public static nuint EviocGname(uint len) => 0x80004506u | ((len & 0x3FFFu) << 16);

  /// <summary>Builds the <c>EVIOCGPROP(len)</c> ioctl code to read input properties.</summary>
  public static nuint EviocGprop(uint len) => 0x80004509u | ((len & 0x3FFFu) << 16);

  /// <summary>Builds the <c>EVIOCGKEY(len)</c> ioctl code to read currently pressed keys.</summary>
  public static nuint EviocGkey(uint len) => 0x80004518u | ((len & 0x3FFFu) << 16);

  /// <summary>Builds <c>EVIOCGBIT(evType, len)</c> to query event capability bits.</summary>
  public static nuint EviocGbit(uint evType, uint len) =>
      0x80004500u | ((len & 0x3FFFu) << 16) | (0x20u + evType);

  /// <summary>Builds the <c>EVIOCGABS(absAxis)</c> ioctl code to read absolute axis info.</summary>
  public static nuint EviocGabs(uint absAxis) => 0x80184540u + absAxis;

  /// <summary>Invokes libc <c>open(2)</c>.</summary>
  [LibraryImport(
      "libc",
      EntryPoint = "open",
      SetLastError = true,
      StringMarshalling = StringMarshalling.Utf8)]
  public static partial int Open(string pathName, int flags);

  /// <summary>Invokes libc <c>close(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
  public static partial int Close(int fd);

  /// <summary>Invokes libc <c>read(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
  public static partial nint Read(int fd, void* buf, nuint count);

  /// <summary>Invokes libc <c>write(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
  public static partial nint Write(int fd, void* buf, nuint count);

  /// <summary>Invokes libc <c>ioctl(2)</c> with a pointer argument.</summary>
  [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
  public static partial int Ioctl(int fd, nuint request, void* arg);

  /// <summary>Invokes libc <c>ioctl(2)</c> with an integer argument.</summary>
  [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
  public static partial int Ioctl(int fd, nuint request, nuint arg);

  /// <summary>Invokes libc <c>epoll_create1(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "epoll_create1", SetLastError = true)]
  public static partial int EpollCreate1(int flags);

  /// <summary>Invokes raw libc <c>epoll_ctl(2)</c> with an arch-specific event pointer.</summary>
  [LibraryImport("libc", EntryPoint = "epoll_ctl", SetLastError = true)]
  public static partial int EpollCtlRaw(int epfd, int op, int fd, void* ev);

  /// <summary>Invokes raw libc <c>epoll_wait(2)</c> into an arch-specific event buffer.</summary>
  [LibraryImport("libc", EntryPoint = "epoll_wait", SetLastError = true)]
  public static partial int EpollWaitRaw(
      int epfd,
      void* events,
      int maxEvents,
      int timeout);

  /// <summary>Invokes libc <c>inotify_init1(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "inotify_init1", SetLastError = true)]
  public static partial int InotifyInit1(int flags);

  /// <summary>Invokes libc <c>inotify_add_watch(2)</c>.</summary>
  [LibraryImport(
      "libc",
      EntryPoint = "inotify_add_watch",
      SetLastError = true,
      StringMarshalling = StringMarshalling.Utf8)]
  public static partial int InotifyAddWatch(int fd, string pathName, uint mask);

  /// <summary>Invokes libc <c>eventfd(2)</c>.</summary>
  [LibraryImport("libc", EntryPoint = "eventfd", SetLastError = true)]
  public static partial int EventFd(uint initVal, int flags);

  /// <summary>
  /// Calls <c>epoll_ctl(2)</c> using the <c>epoll_event</c> struct layout for the current CPU
  /// architecture.
  /// </summary>
  public static int EpollCtl(int epfd, int op, int fd, uint events, ulong data) =>
      EpollCtl(
          epfd,
          op,
          fd,
          events,
          data,
          RuntimeInformation.ProcessArchitecture,
          static (e, o, f, p) => EpollCtlRaw(e, o, f, (void*)p));

  /// <summary>
  /// Calls <paramref name="epollCtlRaw"/> using the <c>epoll_event</c> layout for
  /// <paramref name="architecture"/>.
  /// </summary>
  public static int EpollCtl(
      int epfd,
      int op,
      int fd,
      uint events,
      ulong data,
      Architecture architecture,
      EpollCtlRawDelegate epollCtlRaw) {
    if (architecture == Architecture.Arm64) {
      EpollEventArm64 ev = new() {
        Events = events,
        Data = data,
      };
      return epollCtlRaw(epfd, op, fd, op == EpollCtlDel ? 0 : (nint)(&ev));
    }

    EpollEventX64 evX64 = new() {
      Events = events,
      Data = data,
    };
    return epollCtlRaw(epfd, op, fd, op == EpollCtlDel ? 0 : (nint)(&evX64));
  }

  /// <summary>
  /// Calls <c>epoll_wait(2)</c> using the <c>epoll_event</c> struct layout for the current CPU
  /// architecture.
  /// </summary>
  public static int EpollWait(int epfd, Span<EpollEventItem> results, int timeout) =>
      EpollWait(
          epfd,
          results,
          timeout,
          RuntimeInformation.ProcessArchitecture,
          static (e, p, m, t) => EpollWaitRaw(e, (void*)p, m, t));

  /// <summary>
  /// Calls <paramref name="epollWaitRaw"/> using the <c>epoll_event</c> layout for
  /// <paramref name="architecture"/> and copies results into <paramref name="results"/>.
  /// </summary>
  public static int EpollWait(
      int epfd,
      Span<EpollEventItem> results,
      int timeout,
      Architecture architecture,
      EpollWaitRawDelegate epollWaitRaw) {
    if (results.IsEmpty) {
      return 0;
    }

    if (architecture == Architecture.Arm64) {
      EpollEventArm64* nativeEvents = stackalloc EpollEventArm64[results.Length];
      int count = epollWaitRaw(epfd, (nint)nativeEvents, results.Length, timeout);
      for (int i = 0; i < count; i++) {
        results[i] = new EpollEventItem(nativeEvents[i].Events, nativeEvents[i].Data);
      }

      return count;
    }

    EpollEventX64* nativeX64Events = stackalloc EpollEventX64[results.Length];
    int x64Count = epollWaitRaw(epfd, (nint)nativeX64Events, results.Length, timeout);
    for (int i = 0; i < x64Count; i++) {
      results[i] = new EpollEventItem(nativeX64Events[i].Events, nativeX64Events[i].Data);
    }

    return x64Count;
  }
}
