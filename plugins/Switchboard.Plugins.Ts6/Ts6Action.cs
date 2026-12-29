namespace Switchboard.Plugins.Ts6;

/// <summary>
/// Supported actions for the TeamSpeak 6 Remote Apps plugin.
/// </summary>
internal enum Ts6Action : byte {
  /// <summary>Holds a virtual TS6 button down while pressed and releases it on release.</summary>
  Button = 0,

  /// <summary>Presses a virtual TS6 button and releases it after a short delay.</summary>
  Tap = 1,
}
