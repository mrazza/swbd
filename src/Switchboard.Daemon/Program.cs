using System.CommandLine;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Switchboard.Abstractions;
using Switchboard.Core;
using Switchboard.Core.Config;
using Switchboard.Core.Plugins;
using Switchboard.Input.Linux;

namespace Switchboard.Daemon;

internal static class Program {
  private const string _executableName = "swbd";

  public static async Task<int> Main(string[] args) {
    RootCommand rootCommand = BuildRootCommand();
    InvocationConfiguration invocationConfig = new() {
      ProcessTerminationTimeout = TimeSpan.FromSeconds(5),
    };
    return await rootCommand.Parse(args).InvokeAsync(invocationConfig).ConfigureAwait(false);
  }

  internal static RootCommand BuildRootCommand() {
    var rootCommand = new RootCommand("Switchboard (swbd) - global hotkey daemon for Linux");

    foreach (Option option in rootCommand.Options) {
      if (option is VersionOption versionOption) {
        versionOption.Aliases.Add("-v");
        break;
      }
    }

    Option<string?> rootConfigOption = CreateConfigOption();
    Option<LogLevel> rootLogLevelOption = CreateLogLevelOption();
    rootCommand.Options.Add(rootConfigOption);
    rootCommand.Options.Add(rootLogLevelOption);
    rootCommand.SetAction((parseResult, cancellationToken) => RunDaemonAsync(
        parseResult.GetValue(rootConfigOption),
        parseResult.GetValue(rootLogLevelOption),
        cancellationToken));

    Option<string?> runConfigOption = CreateConfigOption();
    Option<LogLevel> runLogLevelOption = CreateLogLevelOption();
    var runCommand = new Command("run", "Start the daemon (default command)");
    runCommand.Options.Add(runConfigOption);
    runCommand.Options.Add(runLogLevelOption);
    runCommand.SetAction((parseResult, cancellationToken) => RunDaemonAsync(
        parseResult.GetValue(runConfigOption),
        parseResult.GetValue(runLogLevelOption),
        cancellationToken));

    Option<string?> deviceOption = CreateDeviceOption();
    var inspectCommand = new Command(
        "inspect",
        "Print live key/button presses and releases passively");
    inspectCommand.Options.Add(deviceOption);
    inspectCommand.SetAction((parseResult, cancellationToken) => RunInspectAsync(
        parseResult.GetValue(deviceOption),
        cancellationToken));

    var devicesCommand = new Command("devices", "List discovered /dev/input/event* devices");
    devicesCommand.SetAction(_ => RunDevices());

    Option<string?> validateConfigOption = CreateConfigOption();
    var validateCommand = new Command("validate", "Validate configuration and plugin availability");
    validateCommand.Options.Add(validateConfigOption);
    validateCommand.SetAction(parseResult => RunValidate(
        parseResult.GetValue(validateConfigOption)));

    rootCommand.Subcommands.Add(runCommand);
    rootCommand.Subcommands.Add(inspectCommand);
    rootCommand.Subcommands.Add(devicesCommand);
    rootCommand.Subcommands.Add(validateCommand);

    return rootCommand;
  }

  internal static bool TryParseLogLevel(string value, out LogLevel level) {
    if (string.IsNullOrWhiteSpace(value)) {
      level = LogLevel.Information;
      return false;
    }

    string normalized = value.Trim();
    if (!char.IsDigit(normalized[0]) &&
        normalized[0] != '-' &&
        Enum.TryParse(normalized, ignoreCase: true, out level) &&
        Enum.IsDefined(level)) {
      return true;
    }

    switch (normalized.ToLowerInvariant()) {
      case "dbg":
        level = LogLevel.Debug;
        return true;
      case "info" or "inf":
        level = LogLevel.Information;
        return true;
      case "warn" or "wrn":
        level = LogLevel.Warning;
        return true;
      case "err":
        level = LogLevel.Error;
        return true;
      case "crit":
        level = LogLevel.Critical;
        return true;
      default:
        level = LogLevel.Information;
        return false;
    }
  }

  private static ILoggerFactory CreateLoggerFactory(LogLevel minLevel) {
    return LoggerFactory.Create(builder => {
      builder.SetMinimumLevel(minLevel);
      builder.AddConsole(options => {
        options.FormatterName = ConsoleFormatterNames.Simple;
        options.LogToStandardErrorThreshold = LogLevel.Warning;
      });
      builder.AddSimpleConsole(options => {
        options.SingleLine = true;
        options.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff ";
      });
    });
  }

  private static Option<string?> CreateConfigOption() {
    Option<string?> option = new("--config", "-c") {
      Description = "Path to configuration file (defaults to XDG config path)",
      HelpName = "path",
    };
    option.Validators.Add(result => {
      string? value = result.GetValueOrDefault<string?>();
      if (value is not null && string.IsNullOrWhiteSpace(value)) {
        result.AddError("Option '--config' cannot be empty.");
      }
    });
    return option;
  }

  private static Option<LogLevel> CreateLogLevelOption() {
    Option<LogLevel> option = new("--log-level", "-l") {
      Description = "Minimum log level (trace, debug, info, warn, error, critical, none)",
      HelpName = "level",
      DefaultValueFactory = _ => LogLevel.Information,
      CustomParser = result => {
        if (result.Tokens.Count == 0) {
          return LogLevel.Information;
        }

        string token = result.Tokens[0].Value;
        if (TryParseLogLevel(token, out LogLevel level)) {
          return level;
        }

        result.AddError(
            $"Invalid log level '{token}'. " +
            "Expected trace, debug, info, warn, error, critical, or none.");
        return LogLevel.Information;
      },
    };
    option.CompletionSources.Add("trace", "debug", "info", "warn", "error", "critical", "none");
    return option;
  }

  private static Option<string?> CreateDeviceOption() {
    Option<string?> option = new("--device", "-d") {
      Description = "Filter events by device path or name substring",
      HelpName = "filter",
    };
    option.Validators.Add(result => {
      string? value = result.GetValueOrDefault<string?>();
      if (value is not null && string.IsNullOrWhiteSpace(value)) {
        result.AddError("Option '--device' cannot be empty.");
      }
    });
    return option;
  }

  private static async Task<int> RunDaemonAsync(
      string? configPath,
      LogLevel logLevel,
      CancellationToken cancellationToken) {
    using ILoggerFactory loggerFactory = CreateLoggerFactory(logLevel);
    ILogger logger = loggerFactory.CreateLogger(_executableName);
    await using var inputProvider = new LinuxEvdevInputProvider(
        loggerFactory.CreateLogger<LinuxEvdevInputProvider>());
    await using var host = new DaemonHost(inputProvider, configPath, loggerFactory);

    using PosixSignalRegistration? sighupRegistration =
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD()
            ? PosixSignalRegistration.Create(
                PosixSignal.SIGHUP,
                ctx => {
                  ctx.Cancel = true;
                  host.RequestReload();
                })
            : null;

    try {
      await host.RunAsync(cancellationToken).ConfigureAwait(false);
      return 0;
    } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
      return 0;
    } catch (Exception ex) {
      Log.DaemonFailed(logger, ex, ex.Message);
      return 1;
    }
  }

  private static async Task<int> RunInspectAsync(
      string? deviceFilter,
      CancellationToken cancellationToken) {
    using ILoggerFactory loggerFactory = CreateLoggerFactory(LogLevel.Warning);
    ILogger logger = loggerFactory.CreateLogger("inspect");
    await using var inputProvider = new LinuxEvdevInputProvider(logger);

    Console.WriteLine(
        deviceFilter is null
            ? "Inspecting input events (Ctrl+C to stop)..."
            : $"Inspecting input events matching '{deviceFilter}' (Ctrl+C to stop)...");

    try {
      await inputProvider.RunAsync(
          Array.Empty<SwallowRule>(),
          (in InputEvent ev) => {
            if (ev.Type is not (KeyEventType.Press or KeyEventType.Release)) {
              return false;
            }

            if (!MatchesDeviceFilter(ev, deviceFilter)) {
              return false;
            }

            string evdevName = EvdevKeyMap.TryToEvdevCode(ev.Key, out ushort code) &&
                EvdevKeyMap.TryGetEvdevName(code, out string rawName)
                ? rawName
                : "UNKNOWN";

            Console.WriteLine(
                $"[{ev.Type,-7}] Key={ev.Key,-14} Evdev={evdevName,-16} " +
                $"Device=\"{ev.DeviceName}\" ({ev.DeviceId})");
            return false;
          },
          cancellationToken).ConfigureAwait(false);
      return 0;
    } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
      return 0;
    } catch (Exception ex) {
      Log.InspectFailed(logger, ex, ex.Message);
      return 1;
    }
  }

  private static int RunDevices() {
    using ILoggerFactory loggerFactory = CreateLoggerFactory(LogLevel.Warning);
    var inputProvider = new LinuxEvdevInputProvider(loggerFactory.CreateLogger("devices"));
    IReadOnlyList<InputDeviceInfo> devices = inputProvider.EnumerateDevices();

    if (devices.Count == 0) {
      Console.WriteLine("No /dev/input/event* input devices found.");
      return 0;
    }

    foreach (InputDeviceInfo device in devices) {
      if (device.IsAccessible) {
        Console.WriteLine(
            $"{device.Path}  \"{device.Name}\"  " +
            $"[keyboard={device.HasKeyboardKeys}, mouse={device.HasMouseButtons}, " +
            $"keys={device.SupportedKeys.Count}]");
      } else if (device.HasKeyboardKeys || device.HasMouseButtons) {
        Console.WriteLine(
            $"{device.Path}  \"{device.Name}\"  " +
            $"[keyboard={device.HasKeyboardKeys}, mouse={device.HasMouseButtons}, " +
            $"keys={device.SupportedKeys.Count}, permission denied]");
      } else {
        Console.WriteLine($"{device.Path}  \"{device.Name}\"  [permission denied]");
      }
    }

    return 0;
  }

  private static int RunValidate(string? configPath) {
    string resolvedPath = XdgPaths.GetConfigFilePath(configPath);
    using ILoggerFactory loggerFactory = CreateLoggerFactory(LogLevel.Warning);
    ILogger logger = loggerFactory.CreateLogger("validate");

    SwitchboardConfig config;
    try {
      config = ConfigLoader.LoadFromFile(resolvedPath);
    } catch (Exception ex) {
      Console.Error.WriteLine($"Error loading configuration '{resolvedPath}': {ex.Message}");
      return 1;
    }

    string configDirectory = Path.GetDirectoryName(resolvedPath) ?? Environment.CurrentDirectory;
    IReadOnlySet<string> availablePlugins = PluginManager.DiscoverAvailablePluginIds(
        config,
        configDirectory,
        logger);

    ValidationResult validation = ConfigValidator.Validate(config, availablePlugins);

    foreach (string warning in validation.Warnings) {
      Console.Error.WriteLine($"Warning: {warning}");
    }

    foreach (string error in validation.Errors) {
      Console.Error.WriteLine($"Error: {error}");
    }

    if (!validation.IsValid) {
      Console.Error.WriteLine(
          $"Configuration '{resolvedPath}' is invalid ({validation.Errors.Count} error(s)).");
      return 1;
    }

    Console.WriteLine(
        $"Configuration '{resolvedPath}' is valid " +
        $"({config.Bindings.Count} binding(s), {availablePlugins.Count} plugin(s) available).");
    return 0;
  }

  private static bool MatchesDeviceFilter(in InputEvent ev, string? deviceFilter) {
    if (string.IsNullOrWhiteSpace(deviceFilter)) {
      return true;
    }

    return ev.DeviceId.Equals(deviceFilter, StringComparison.OrdinalIgnoreCase) ||
           ev.DeviceName.Contains(deviceFilter, StringComparison.OrdinalIgnoreCase);
  }
}
