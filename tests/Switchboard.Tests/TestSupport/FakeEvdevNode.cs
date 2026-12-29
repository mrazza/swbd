using Switchboard.Input.Linux;

namespace Switchboard.Tests;

internal sealed class FakeEvdevNode {
  public string Path { get; init; } = "/dev/input/event0";

  public int? OpenError { get; set; }

  public string? DeviceName { get; set; } = "Fake Keyboard";

  public byte[]? RawNameBytes { get; set; }

  public int? NameIoctlReturnLength { get; set; }

  public bool FailInputIdIoctl { get; set; }

  public NativeMethods.InputId InputId { get; set; } = new() {
    BusType = 3,
    Vendor = 0x1234,
    Product = 0x5678,
    Version = 1,
  };

  public byte[] EvBits { get; } = new byte[(NativeMethods.EvMax / 8) + 1];

  public byte[] KeyBits { get; } = new byte[(NativeMethods.KeyCnt + 7) / 8];

  public byte[] RelBits { get; } = new byte[(NativeMethods.RelCnt + 7) / 8];

  public byte[] AbsBits { get; } = new byte[(NativeMethods.AbsCnt + 7) / 8];

  public byte[] MscBits { get; } = new byte[(NativeMethods.MscCnt + 7) / 8];

  public byte[] SwBits { get; } = new byte[(NativeMethods.SwCnt + 7) / 8];

  public byte[] LedBits { get; } = new byte[(NativeMethods.LedCnt + 7) / 8];

  public byte[] SndBits { get; } = new byte[(NativeMethods.SndCnt + 7) / 8];

  public byte[] PropBits { get; } = new byte[(NativeMethods.InputPropCnt + 7) / 8];

  public Dictionary<int, NativeMethods.InputAbsInfo> AbsInfos { get; } = [];

  public HashSet<int> FailGabsAxes { get; } = [];

  public bool FailPropIoctl { get; set; }

  public HashSet<nuint> FailIoctlRequests { get; } = [];

  public HashSet<nuint> FailIoctlRequestsOnSecondCall { get; } = [];

  public Dictionary<nuint, int> IoctlCallCounts { get; } = [];

  public Func<nuint, Exception?>? IoctlExceptionFactory { get; set; }

  public Queue<byte[]?> KeyStatePolls { get; } = new();

  public bool FailKeyStateIoctl { get; set; }

  public int? GrabError { get; set; }

  public Exception? GrabException { get; set; }

  public Queue<Func<byte[]?, nint>> ReadActions { get; } = new();

  public List<nuint> GrabCalls { get; } = [];

  public int AssignedFd { get; set; } = -1;

  public bool Closed { get; set; }

  public FakeEvdevNode SetEvBit(ushort evType) {
    SetBit(EvBits, evType);
    return this;
  }

  public FakeEvdevNode SetKeyBit(int code) {
    SetEvBit(NativeMethods.EvKey);
    SetBit(KeyBits, code);
    return this;
  }

  public FakeEvdevNode SetRelBit(int code) {
    SetEvBit(NativeMethods.EvRel);
    SetBit(RelBits, code);
    return this;
  }

  public FakeEvdevNode SetAbsBit(int axis, NativeMethods.InputAbsInfo? info = null) {
    SetEvBit(NativeMethods.EvAbs);
    SetBit(AbsBits, axis);
    if (info.HasValue) {
      AbsInfos[axis] = info.Value;
    }

    return this;
  }

  public FakeEvdevNode SetMscBit(int code) {
    SetEvBit(NativeMethods.EvMsc);
    SetBit(MscBits, code);
    return this;
  }

  public FakeEvdevNode SetSwBit(int code) {
    SetEvBit(NativeMethods.EvSw);
    SetBit(SwBits, code);
    return this;
  }

  public FakeEvdevNode SetLedBit(int code) {
    SetEvBit(NativeMethods.EvLed);
    SetBit(LedBits, code);
    return this;
  }

  public FakeEvdevNode SetSndBit(int code) {
    SetEvBit(NativeMethods.EvSnd);
    SetBit(SndBits, code);
    return this;
  }

  public FakeEvdevNode SetPropBit(int prop) {
    SetBit(PropBits, prop);
    return this;
  }

  public static void SetBit(byte[] bits, int bitIndex) {
    bits[bitIndex >> 3] |= (byte)(1 << (bitIndex & 7));
  }
}
