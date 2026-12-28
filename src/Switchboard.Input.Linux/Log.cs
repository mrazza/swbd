using Microsoft.Extensions.Logging;

namespace Switchboard.Input.Linux;

internal static partial class Log {
  [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to open {Path}: errno={Errno}")]
  public static partial void FailedToOpenDevice(ILogger logger, string path, int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "epoll_ctl(ADD, inotify) failed (errno={Errno}); hotplug detection disabled.")]
  public static partial void EpollAddInotifyFailed(ILogger logger, int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "inotify_add_watch({InputDirectory}) failed (errno={Errno}); " +
                "hotplug detection disabled.")]
  public static partial void InotifyAddWatchFailed(
      ILogger logger,
      string inputDirectory,
      int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "inotify_init1 failed (errno={Errno}); hotplug detection disabled.")]
  public static partial void InotifyInitFailed(ILogger logger, int errno);

  [LoggerMessage(Level = LogLevel.Error, Message = "epoll_wait failed with errno={Errno}.")]
  public static partial void EpollWaitFailed(ILogger logger, int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "epoll_ctl(ADD, {Path}) failed (errno={Errno}).")]
  public static partial void EpollAddDeviceFailed(ILogger logger, string path, int errno);

  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Monitoring '{DeviceName}' ({DevicePath})")]
  public static partial void MonitoringDevice(
      ILogger logger,
      string deviceName,
      string devicePath);

  [LoggerMessage(Level = LogLevel.Warning, Message = "inotify read failed: errno={Errno}")]
  public static partial void InotifyReadFailed(ILogger logger, int errno);

  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Disconnected '{DeviceName}' ({DevicePath})")]
  public static partial void DisconnectedDevice(
      ILogger logger,
      string deviceName,
      string devicePath);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "No accessible /dev/input/event* devices ({PermissionDeniedCount} permission " +
                "denied). Add your user to the 'input' group (e.g. 'sudo usermod -aG input " +
                "$USER') and re-login.")]
  public static partial void NoAccessibleDevices(ILogger logger, int permissionDeniedCount);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Skipped {PermissionDeniedCount} /dev/input/event* device(s) due to permission " +
                "denied (only {AccessibleCount} accessible). Add your user to the 'input' group " +
                "(e.g. 'sudo usermod -aG input $USER') and re-login.")]
  public static partial void SkippedPermissionDeniedDevices(
      ILogger logger,
      int permissionDeniedCount,
      int accessibleCount);

  [LoggerMessage(
      Level = LogLevel.Debug,
      Message = "Proceeding with uinput grab on '{DeviceName}' while keys remain held.")]
  public static partial void ProceedingWithUinputGrabWhileHeld(ILogger logger, string deviceName);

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

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "Failed to clone capabilities for '{DeviceName}' on {UinputPath}; " +
                "falling back to passive monitoring.")]
  public static partial void CloneCapabilitiesFailed(
      ILogger logger,
      string deviceName,
      string uinputPath);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "UI_DEV_SETUP failed for '{DeviceName}' (errno={Errno}); " +
                "falling back to passive monitoring.")]
  public static partial void UiDevSetupFailed(ILogger logger, string deviceName, int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "UI_DEV_CREATE failed for '{DeviceName}' (errno={Errno}); " +
                "falling back to passive monitoring.")]
  public static partial void UiDevCreateFailed(ILogger logger, string deviceName, int errno);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "EVIOCGRAB failed for '{DeviceName}' ({DevicePath}, errno={Errno}); " +
                "rolling back virtual device and falling back to passive monitoring.")]
  public static partial void EviocGrabFailed(
      ILogger logger,
      string deviceName,
      string devicePath,
      int errno);

  [LoggerMessage(
      Level = LogLevel.Information,
      Message = "Created uinput mirror and grabbed '{DeviceName}' ({DevicePath}).")]
  public static partial void CreatedUinputMirror(
      ILogger logger,
      string deviceName,
      string devicePath);

  [LoggerMessage(
      Level = LogLevel.Warning,
      Message = "uinput write failed for '{DeviceName}': errno={Errno}")]
  public static partial void UinputWriteFailed(ILogger logger, string deviceName, int errno);
}
