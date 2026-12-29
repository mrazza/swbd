using Microsoft.Extensions.Logging;

namespace Switchboard.Input.Linux;

/// <summary>Source-generated structured log messages for Linux evdev input handling.</summary>
internal static partial class Log {
  /// <summary>Logs a failure to open an evdev device node.</summary>
  [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to open {Path}: errno={Errno}")]
  public static partial void FailedToOpenDevice(ILogger logger, string path, int errno);

  /// <summary>Logs a failure to register the inotify descriptor with epoll.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "epoll_ctl(ADD, inotify) failed (errno={Errno}); hotplug detection disabled.")]
  public static partial void EpollAddInotifyFailed(ILogger logger, int errno);

  /// <summary>Logs a failure to add an inotify watch on the input directory.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "inotify_add_watch({InputDirectory}) failed (errno={Errno}); " +
                "hotplug detection disabled.")]
  public static partial void InotifyAddWatchFailed(
      ILogger logger,
      string inputDirectory,
      int errno);

  /// <summary>Logs a failure to initialize inotify for device hotplug detection.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "inotify_init1 failed (errno={Errno}); hotplug detection disabled.")]
  public static partial void InotifyInitFailed(ILogger logger, int errno);

  /// <summary>Logs an unexpected <c>epoll_wait</c> failure in the input event loop.</summary>
  [LoggerMessage(Level = LogLevel.Error, Message = "epoll_wait failed with errno={Errno}.")]
  public static partial void EpollWaitFailed(ILogger logger, int errno);

  /// <summary>Logs a failure to add an evdev device descriptor to epoll.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "epoll_ctl(ADD, {Path}) failed (errno={Errno}).")]
  public static partial void EpollAddDeviceFailed(ILogger logger, string path, int errno);

  /// <summary>Logs that an evdev device is now actively monitored.</summary>
  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Monitoring '{DeviceName}' ({DevicePath})")]
  public static partial void MonitoringDevice(
      ILogger logger,
      string deviceName,
      string devicePath);

  /// <summary>Logs an error reading pending events from the inotify descriptor.</summary>
  [LoggerMessage(Level = LogLevel.Warning, Message = "inotify read failed: errno={Errno}")]
  public static partial void InotifyReadFailed(ILogger logger, int errno);

  /// <summary>Logs that a monitored evdev device has been disconnected.</summary>
  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Disconnected '{DeviceName}' ({DevicePath})")]
  public static partial void DisconnectedDevice(
      ILogger logger,
      string deviceName,
      string devicePath);

  /// <summary>Logs a warning when no evdev devices are accessible due to permissions.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "No accessible /dev/input/event* devices ({PermissionDeniedCount} permission " +
                "denied). Add your user to the 'input' group (e.g. 'sudo usermod -aG input " +
                "$USER') and re-login.")]
  public static partial void NoAccessibleDevices(ILogger logger, int permissionDeniedCount);

  /// <summary>Logs a warning when some evdev devices were skipped due to permissions.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Skipped {PermissionDeniedCount} /dev/input/event* device(s) due to permission " +
                "denied (only {AccessibleCount} accessible). Add your user to the 'input' group " +
                "(e.g. 'sudo usermod -aG input $USER') and re-login.")]
  public static partial void SkippedPermissionDeniedDevices(
      ILogger logger,
      int permissionDeniedCount,
      int accessibleCount);

  /// <summary>Logs that a uinput grab is proceeding even though keys are still held.</summary>
  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Proceeding with uinput grab on '{DeviceName}' while keys remain held.")]
  public static partial void ProceedingWithUinputGrabWhileHeld(ILogger logger, string deviceName);

  /// <summary>Logs a failure to open <c>/dev/uinput</c> when setting up key swallowing.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Cannot open {UinputPath} (errno={Errno}) for swallowing on '{DeviceName}'; " +
                "falling back to passive monitoring. Install udev rule " +
                "'99-switchboard-uinput.rules' (KERNEL==\"uinput\", MODE=\"0660\", " +
                "GROUP=\"input\") and ensure user is in the 'input' group.")]
  public static partial void CannotOpenUinput(
      ILogger logger,
      string uinputPath,
      int errno,
      string deviceName);

  /// <summary>Logs a failure to clone capabilities from an evdev device to uinput.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to clone capabilities for '{DeviceName}' on {UinputPath}; " +
                "falling back to passive monitoring.")]
  public static partial void CloneCapabilitiesFailed(
      ILogger logger,
      string deviceName,
      string uinputPath);

  /// <summary>Logs a <c>UI_DEV_SETUP</c> ioctl failure when creating a uinput mirror.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "UI_DEV_SETUP failed for '{DeviceName}' (errno={Errno}); " +
                "falling back to passive monitoring.")]
  public static partial void UiDevSetupFailed(ILogger logger, string deviceName, int errno);

  /// <summary>Logs a <c>UI_DEV_CREATE</c> ioctl failure when creating a uinput mirror.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "UI_DEV_CREATE failed for '{DeviceName}' (errno={Errno}); " +
                "falling back to passive monitoring.")]
  public static partial void UiDevCreateFailed(ILogger logger, string deviceName, int errno);

  /// <summary>Logs an <c>EVIOCGRAB</c> ioctl failure and fallback to passive monitoring.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "EVIOCGRAB failed for '{DeviceName}' ({DevicePath}, errno={Errno}); " +
                "rolling back virtual device and falling back to passive monitoring.")]
  public static partial void EviocGrabFailed(
      ILogger logger,
      string deviceName,
      string devicePath,
      int errno);

  /// <summary>Logs successful creation of a uinput mirror and grab of the source device.</summary>
  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Created uinput mirror and grabbed '{DeviceName}' ({DevicePath}).")]
  public static partial void CreatedUinputMirror(
      ILogger logger,
      string deviceName,
      string devicePath);

  /// <summary>Logs a write error while forwarding events to a virtual uinput device.</summary>
  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "uinput write failed for '{DeviceName}': errno={Errno}")]
  public static partial void UinputWriteFailed(ILogger logger, string deviceName, int errno);
}
