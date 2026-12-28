using System.Numerics;
using Switchboard.Abstractions;
using Switchboard.Core.Config;

namespace Switchboard.Core.Hotkeys;

/// <summary>
/// Evaluates global input events against configured hotkey bindings and modifier state.
/// </summary>
public sealed class HotkeyEngine {
  private sealed record CompiledBinding(
      BindingConfig Config,
      HotkeySpec Spec,
      TriggerMode Trigger,
      int ModifierCount);

  private readonly Lock _lock = new();
  private readonly List<CompiledBinding> _bindings;
  private readonly Dictionary<string, HashSet<KeyCode>> _pressedModifiersByDevice = new(
      StringComparer.Ordinal);
  private readonly Dictionary<(string DeviceId, KeyCode Key, string BindingId), CompiledBinding>
      _activeHoldBindings = [];
  private readonly Dictionary<(string DeviceId, KeyCode Key, string BindingId), CompiledBinding>
      _armedReleaseBindings = [];
  private readonly HashSet<(string DeviceId, KeyCode Key)> _swallowedKeys = [];

  /// <summary>
  /// Initializes a new <see cref="HotkeyEngine"/> compiled from <paramref name="bindings"/>.
  /// </summary>
  public HotkeyEngine(IReadOnlyList<BindingConfig> bindings) {
    ArgumentNullException.ThrowIfNull(bindings);

    _bindings = new List<CompiledBinding>(bindings.Count);
    foreach (BindingConfig binding in bindings) {
      HotkeySpec spec = HotkeyParser.Parse(binding.Hotkey);
      if (binding.Trigger is not (TriggerMode.Hold or TriggerMode.Press or TriggerMode.Release)) {
        throw new FormatException(
            $"Invalid trigger '{binding.Trigger}'. Expected 'hold', 'press', or 'release'.");
      }

      int modifierCount = BitOperations.PopCount((uint)spec.Modifiers);
      _bindings.Add(new CompiledBinding(binding, spec, binding.Trigger, modifierCount));
    }
  }

  /// <summary>
  /// Processes a single input event, invoking <paramref name="onInvocation"/> for each matched
  /// binding and returning whether the input event should be swallowed.
  /// </summary>
  public bool ProcessEvent(in InputEvent ev, Action<DispatchedAction> onInvocation) {
    ArgumentNullException.ThrowIfNull(onInvocation);

    List<DispatchedAction>? pending = null;
    bool shouldSwallow = false;

    lock (_lock) {
      switch (ev.Type) {
        case KeyEventType.Press:
          shouldSwallow = ProcessPress(in ev, ref pending);
          break;

        case KeyEventType.Repeat:
          shouldSwallow = _swallowedKeys.Contains((ev.DeviceId, ev.Key));
          break;

        case KeyEventType.Release:
          shouldSwallow = ProcessRelease(in ev, ref pending);
          break;
      }
    }

    if (pending is not null) {
      foreach (DispatchedAction action in pending) {
        onInvocation(action);
      }
    }

    return shouldSwallow;
  }

  /// <summary>
  /// Emits release invocations for all active hold bindings and clears tracked state.
  /// </summary>
  public void ReleaseAllActive(Action<DispatchedAction> onInvocation) {
    ArgumentNullException.ThrowIfNull(onInvocation);

    List<DispatchedAction>? pending = null;

    lock (_lock) {
      if (_activeHoldBindings.Count > 0) {
        pending = new List<DispatchedAction>(_activeHoldBindings.Count);
        foreach (KeyValuePair<(string DeviceId, KeyCode Key, string BindingId), CompiledBinding>
                     entry in _activeHoldBindings) {
          CompiledBinding binding = entry.Value;
          pending.Add(new DispatchedAction(
              binding.Config.Plugin,
              new ActionInvocation(
                  binding.Config.Id,
                  binding.Config.Action,
                  TriggerPhase.Released,
                  binding.Config.Params,
                  entry.Key.Key,
                  ModifierMask.None)));
        }
      }

      _activeHoldBindings.Clear();
      _armedReleaseBindings.Clear();
      _swallowedKeys.Clear();
      _pressedModifiersByDevice.Clear();
    }

    if (pending is not null) {
      foreach (DispatchedAction action in pending) {
        onInvocation(action);
      }
    }
  }

  /// <summary>
  /// Returns deduplicated swallow rules for all bindings configured with swallowing enabled.
  /// </summary>
  public IReadOnlyList<SwallowRule> GetSwallowRules() {
    List<SwallowRule> rules = [];
    HashSet<SwallowRule> seen = [];

    foreach (CompiledBinding binding in _bindings) {
      if (!binding.Config.Swallow) {
        continue;
      }

      SwallowRule rule = new(binding.Spec.Key, binding.Config.Device);
      if (seen.Add(rule)) {
        rules.Add(rule);
      }
    }

    return rules;
  }

  private bool ProcessPress(in InputEvent ev, ref List<DispatchedAction>? pending) {
    if (IsModifierKey(ev.Key)) {
      if (!_pressedModifiersByDevice.TryGetValue(ev.DeviceId, out HashSet<KeyCode>? deviceMods)) {
        deviceMods = [];
        _pressedModifiersByDevice[ev.DeviceId] = deviceMods;
      }

      deviceMods.Add(ev.Key);
    }

    ModifierMask currentMask = GetCombinedModifierMask();

    List<CompiledBinding>? chordMatches = null;
    List<CompiledBinding>? plainMatches = null;
    int maxChordModifiers = 0;

    foreach (CompiledBinding binding in _bindings) {
      if (binding.Spec.Key != ev.Key) {
        continue;
      }

      if ((currentMask & binding.Spec.Modifiers) != binding.Spec.Modifiers) {
        continue;
      }

      if (!DeviceMatches(binding.Config.Device, in ev)) {
        continue;
      }

      if (binding.Spec.Modifiers != ModifierMask.None) {
        chordMatches ??= [];
        chordMatches.Add(binding);
        if (binding.ModifierCount > maxChordModifiers) {
          maxChordModifiers = binding.ModifierCount;
        }
      } else {
        plainMatches ??= [];
        plainMatches.Add(binding);
      }
    }

    bool shouldSwallow = false;

    if (chordMatches is not null) {
      foreach (CompiledBinding binding in chordMatches) {
        if (binding.ModifierCount == maxChordModifiers) {
          ApplyMatchedPress(binding, in ev, currentMask, ref shouldSwallow, ref pending);
        }
      }
    } else if (plainMatches is not null) {
      foreach (CompiledBinding binding in plainMatches) {
        ApplyMatchedPress(binding, in ev, currentMask, ref shouldSwallow, ref pending);
      }
    }

    return shouldSwallow;
  }

  private void ApplyMatchedPress(
      CompiledBinding binding,
      in InputEvent ev,
      ModifierMask currentMask,
      ref bool shouldSwallow,
      ref List<DispatchedAction>? pending) {
    if (binding.Config.Swallow) {
      shouldSwallow = true;
      _swallowedKeys.Add((ev.DeviceId, ev.Key));
    }

    if (binding.Trigger is TriggerMode.Hold or TriggerMode.Press) {
      pending ??= [];
      pending.Add(new DispatchedAction(
          binding.Config.Plugin,
          new ActionInvocation(
              binding.Config.Id,
              binding.Config.Action,
              TriggerPhase.Pressed,
              binding.Config.Params,
              ev.Key,
              currentMask)));
    }

    if (binding.Trigger == TriggerMode.Hold) {
      _activeHoldBindings[(ev.DeviceId, ev.Key, binding.Config.Id)] = binding;
    } else if (binding.Trigger == TriggerMode.Release) {
      _armedReleaseBindings[(ev.DeviceId, ev.Key, binding.Config.Id)] = binding;
    }
  }

  private bool ProcessRelease(in InputEvent ev, ref List<DispatchedAction>? pending) {
    bool shouldSwallow = _swallowedKeys.Remove((ev.DeviceId, ev.Key));
    ModifierMask currentMask = GetCombinedModifierMask();

    ReleaseMatchingBindings(_activeHoldBindings, in ev, currentMask, ref pending);
    ReleaseMatchingBindings(_armedReleaseBindings, in ev, currentMask, ref pending);

    if (IsModifierKey(ev.Key) &&
        _pressedModifiersByDevice.TryGetValue(ev.DeviceId, out HashSet<KeyCode>? deviceMods)) {
      deviceMods.Remove(ev.Key);
      if (deviceMods.Count == 0) {
        _pressedModifiersByDevice.Remove(ev.DeviceId);
      }
    }

    return shouldSwallow;
  }

  private static void ReleaseMatchingBindings(
      Dictionary<(string DeviceId, KeyCode Key, string BindingId), CompiledBinding> activeMap,
      in InputEvent ev,
      ModifierMask currentMask,
      ref List<DispatchedAction>? pending) {
    if (activeMap.Count == 0) {
      return;
    }

    List<(string DeviceId, KeyCode Key, string BindingId)>? keysToRemove = null;

    foreach (KeyValuePair<(string DeviceId, KeyCode Key, string BindingId), CompiledBinding> entry
                 in activeMap) {
      if (entry.Key.Key == ev.Key &&
          string.Equals(entry.Key.DeviceId, ev.DeviceId, StringComparison.Ordinal)) {
        keysToRemove ??= [];
        keysToRemove.Add(entry.Key);

        CompiledBinding binding = entry.Value;
        pending ??= [];
        pending.Add(new DispatchedAction(
            binding.Config.Plugin,
            new ActionInvocation(
                binding.Config.Id,
                binding.Config.Action,
                TriggerPhase.Released,
                binding.Config.Params,
                ev.Key,
                currentMask)));
      }
    }

    if (keysToRemove is not null) {
      foreach ((string DeviceId, KeyCode Key, string BindingId) key in keysToRemove) {
        activeMap.Remove(key);
      }
    }
  }

  private ModifierMask GetCombinedModifierMask() {
    ModifierMask mask = ModifierMask.None;
    foreach (HashSet<KeyCode> deviceMods in _pressedModifiersByDevice.Values) {
      foreach (KeyCode key in deviceMods) {
        mask |= KeyToModifierMask(key);
      }
    }

    return mask;
  }

  private static bool DeviceMatches(string? filter, in InputEvent ev) {
    if (string.IsNullOrWhiteSpace(filter)) {
      return true;
    }

    return ev.DeviceId.Equals(filter, StringComparison.OrdinalIgnoreCase) ||
           ev.DeviceName.Contains(filter, StringComparison.OrdinalIgnoreCase);
  }

  private static bool IsModifierKey(KeyCode key) {
    return key is KeyCode.LeftCtrl or KeyCode.RightCtrl
        or KeyCode.LeftShift or KeyCode.RightShift
        or KeyCode.LeftAlt or KeyCode.RightAlt
        or KeyCode.LeftMeta or KeyCode.RightMeta;
  }

  private static ModifierMask KeyToModifierMask(KeyCode key) {
    return key switch {
      KeyCode.LeftCtrl or KeyCode.RightCtrl => ModifierMask.Ctrl,
      KeyCode.LeftShift or KeyCode.RightShift => ModifierMask.Shift,
      KeyCode.LeftAlt or KeyCode.RightAlt => ModifierMask.Alt,
      KeyCode.LeftMeta or KeyCode.RightMeta => ModifierMask.Meta,
      _ => ModifierMask.None,
    };
  }
}
