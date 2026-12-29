using System.Runtime.InteropServices;

namespace Switchboard.Input.Linux;

/// <summary>
/// Linux libc P/Invoke declarations, ioctl constants, and native structs for evdev and uinput.
/// </summary>
internal static unsafe partial class NativeMethods {
  [StructLayout(LayoutKind.Sequential)]
  public struct InputEventNative {
    public long Seconds;
    public long Microseconds;
    public ushort Type;
    public ushort Code;
    public int Value;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct InputId {
    public ushort BusType;
    public ushort Vendor;
    public ushort Product;
    public ushort Version;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct InputAbsInfo {
    public int Value;
    public int Minimum;
    public int Maximum;
    public int Fuzz;
    public int Flat;
    public int Resolution;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct UinputSetup {
    public InputId Id;
    public fixed byte Name[UinputMaxNameSize];
    public uint FfEffectsMax;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct UinputAbsSetup {
    public ushort Code;
    public ushort Reserved;
    public InputAbsInfo AbsInfo;
  }

  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  public struct EpollEventX64 {
    public uint Events;
    public ulong Data;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct EpollEventArm64 {
    public uint Events;
    public ulong Data;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct InotifyEventHeader {
    public int Wd;
    public uint Mask;
    public uint Cookie;
    public uint Len;
  }

  public readonly record struct EpollEventItem(uint Events, ulong Data);

  public delegate int EpollCtlRawDelegate(int epfd, int op, int fd, nint ev);

  public delegate int EpollWaitRawDelegate(int epfd, nint events, int maxEvents, int timeout);

  public const int OpenReadOnly = 0;
  public const int OpenWriteOnly = 1;
  public const int OpenNonBlock = 0x800;
  public const int OpenCloExec = 0x80000;

  public const int EpollCloExec = 0x80000;
  public const int EpollCtlAdd = 1;
  public const int EpollCtlDel = 2;
  public const uint EpollIn = 0x1;
  public const uint EpollErr = 0x8;
  public const uint EpollHup = 0x10;
  public const uint EpollRdHup = 0x2000;

  public const int InNonBlock = 0x800;
  public const int InCloExec = 0x80000;
  public const uint InAttrib = 0x4;
  public const uint InCreate = 0x100;
  public const uint InDelete = 0x200;

  public const int EfdNonBlock = 0x800;
  public const int EfdCloExec = 0x80000;

  public const int ErrnoEperm = 1;
  public const int ErrnoEnoent = 2;
  public const int ErrnoEintr = 4;
  public const int ErrnoEbadf = 9;
  public const int ErrnoEagain = 11;
  public const int ErrnoEacces = 13;
  public const int ErrnoEbusy = 16;
  public const int ErrnoEnodev = 19;

  public const ushort EvSyn = 0;
  public const ushort EvKey = 1;
  public const ushort EvRel = 2;
  public const ushort EvAbs = 3;
  public const ushort EvMsc = 4;
  public const ushort EvSw = 5;
  public const ushort EvLed = 17;
  public const ushort EvSnd = 18;
  public const ushort EvRep = 20;
  public const ushort EvFf = 21;
  public const ushort EvMax = 31;

  public const ushort SynReport = 0;
  public const ushort SynDropped = 3;
  public const ushort MscScan = 4;

  public const int KeyMax = 0x2ff;
  public const int KeyCnt = KeyMax + 1;
  public const int RelMax = 0x0f;
  public const int RelCnt = RelMax + 1;
  public const int AbsMax = 0x3f;
  public const int AbsCnt = AbsMax + 1;
  public const int MscMax = 0x07;
  public const int MscCnt = MscMax + 1;
  public const int SwMax = 0x11;
  public const int SwCnt = SwMax + 1;
  public const int LedMax = 0x0f;
  public const int LedCnt = LedMax + 1;
  public const int SndMax = 0x07;
  public const int SndCnt = SndMax + 1;
  public const int InputPropMax = 0x1f;
  public const int InputPropCnt = InputPropMax + 1;

  public const int UinputMaxNameSize = 80;

  public const nuint EviocGid = 0x80084502u;
  public const nuint EviocGrab = 0x40044590u;

  public const nuint UiDevCreate = 0x00005501u;
  public const nuint UiDevDestroy = 0x00005502u;
  public const nuint UiDevSetup = 0x405c5503u;
  public const nuint UiAbsSetup = 0x401c5504u;
  public const nuint UiSetEvBit = 0x40045564u;
  public const nuint UiSetKeyBit = 0x40045565u;
  public const nuint UiSetRelBit = 0x40045566u;
  public const nuint UiSetAbsBit = 0x40045567u;
  public const nuint UiSetMscBit = 0x40045568u;
  public const nuint UiSetLedBit = 0x40045569u;
  public const nuint UiSetSndBit = 0x4004556au;
  public const nuint UiSetSwBit = 0x4004556du;
  public const nuint UiSetPropBit = 0x4004556eu;

  public static nuint EviocGname(uint len) => 0x80004506u | ((len & 0x3FFFu) << 16);

  public static nuint EviocGprop(uint len) => 0x80004509u | ((len & 0x3FFFu) << 16);

  public static nuint EviocGkey(uint len) => 0x80004518u | ((len & 0x3FFFu) << 16);

  public static nuint EviocGbit(uint evType, uint len) =>
      0x80004500u | ((len & 0x3FFFu) << 16) | (0x20u + evType);

  public static nuint EviocGabs(uint absAxis) => 0x80184540u + absAxis;

  [LibraryImport(
      "libc",
      EntryPoint = "open",
      SetLastError = true,
      StringMarshalling = StringMarshalling.Utf8)]
  public static partial int Open(string pathName, int flags);

  [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
  public static partial int Close(int fd);

  [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
  public static partial nint Read(int fd, void* buf, nuint count);

  [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
  public static partial nint Write(int fd, void* buf, nuint count);

  [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
  public static partial int Ioctl(int fd, nuint request, void* arg);

  [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
  public static partial int Ioctl(int fd, nuint request, nuint arg);

  [LibraryImport("libc", EntryPoint = "epoll_create1", SetLastError = true)]
  public static partial int EpollCreate1(int flags);

  [LibraryImport("libc", EntryPoint = "epoll_ctl", SetLastError = true)]
  public static partial int EpollCtlRaw(int epfd, int op, int fd, void* ev);

  [LibraryImport("libc", EntryPoint = "epoll_wait", SetLastError = true)]
  public static partial int EpollWaitRaw(
      int epfd,
      void* events,
      int maxEvents,
      int timeout);

  [LibraryImport("libc", EntryPoint = "inotify_init1", SetLastError = true)]
  public static partial int InotifyInit1(int flags);

  [LibraryImport(
      "libc",
      EntryPoint = "inotify_add_watch",
      SetLastError = true,
      StringMarshalling = StringMarshalling.Utf8)]
  public static partial int InotifyAddWatch(int fd, string pathName, uint mask);

  [LibraryImport("libc", EntryPoint = "eventfd", SetLastError = true)]
  public static partial int EventFd(uint initVal, int flags);

  public static int EpollCtl(int epfd, int op, int fd, uint events, ulong data) =>
      EpollCtl(
          epfd,
          op,
          fd,
          events,
          data,
          RuntimeInformation.ProcessArchitecture,
          static (e, o, f, p) => EpollCtlRaw(e, o, f, (void*)p));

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

  public static int EpollWait(int epfd, Span<EpollEventItem> results, int timeout) =>
      EpollWait(
          epfd,
          results,
          timeout,
          RuntimeInformation.ProcessArchitecture,
          static (e, p, m, t) => EpollWaitRaw(e, (void*)p, m, t));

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
