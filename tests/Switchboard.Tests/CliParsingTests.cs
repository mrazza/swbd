using System.CommandLine;
using Microsoft.Extensions.Logging;
using Switchboard.Daemon;

namespace Switchboard.Tests;

public sealed class CliParsingTests {
  [Fact]
  public void RootCommandDefaultsToInfoLogLevelAndNullConfig() {
    RootCommand root = Program.BuildRootCommand();
    ParseResult result = root.Parse([]);

    Assert.Empty(result.Errors);
    Assert.Same(root, result.CommandResult.Command);
    Assert.Null(result.GetValue<string?>("--config"));
    Assert.Equal(LogLevel.Information, result.GetValue<LogLevel>("--log-level"));
  }

  [Fact]
  public void RootCommandParsesConfigAndLogLevelOptions() {
    RootCommand root = Program.BuildRootCommand();
    ParseResult result = root.Parse(["--config", "/tmp/test.json", "--log-level", "debug"]);

    Assert.Empty(result.Errors);
    Assert.Same(root, result.CommandResult.Command);
    Assert.Equal("/tmp/test.json", result.GetValue<string?>("--config"));
    Assert.Equal(LogLevel.Debug, result.GetValue<LogLevel>("--log-level"));
  }

  [Theory]
  [InlineData("trace", LogLevel.Trace)]
  [InlineData("debug", LogLevel.Debug)]
  [InlineData("dbg", LogLevel.Debug)]
  [InlineData("INFO", LogLevel.Information)]
  [InlineData("information", LogLevel.Information)]
  [InlineData("warn", LogLevel.Warning)]
  [InlineData("warning", LogLevel.Warning)]
  [InlineData("wrn", LogLevel.Warning)]
  [InlineData("err", LogLevel.Error)]
  [InlineData("critical", LogLevel.Critical)]
  [InlineData("none", LogLevel.None)]
  public void RunCommandParsesLogLevelAliases(string token, LogLevel expected) {
    RootCommand root = Program.BuildRootCommand();
    ParseResult result = root.Parse(["run", "-l", token, "-c", "/etc/swbd.json"]);

    Assert.Empty(result.Errors);
    Assert.Equal("run", result.CommandResult.Command.Name);
    Assert.Equal("/etc/swbd.json", result.GetValue<string?>("--config"));
    Assert.Equal(expected, result.GetValue<LogLevel>("--log-level"));
  }

  [Fact]
  public void RunCommandRejectsInvalidLogLevel() {
    RootCommand root = Program.BuildRootCommand();
    ParseResult result = root.Parse(["run", "--log-level", "verbose"]);

    Assert.NotEmpty(result.Errors);
    Assert.Contains(result.Errors, e => e.Message.Contains("Invalid log level 'verbose'"));
  }

  [Fact]
  public void InspectCommandParsesDeviceFilterAndRejectsWhitespace() {
    RootCommand root = Program.BuildRootCommand();
    ParseResult valid = root.Parse(["inspect", "--device", "TestMouse"]);

    Assert.Empty(valid.Errors);
    Assert.Equal("inspect", valid.CommandResult.Command.Name);
    Assert.Equal("TestMouse", valid.GetValue<string?>("--device"));

    ParseResult invalid = root.Parse(["inspect", "--device", "   "]);
    Assert.NotEmpty(invalid.Errors);
  }

  [Fact]
  public void DevicesAndValidateCommandsParseCleanly() {
    RootCommand root = Program.BuildRootCommand();

    ParseResult devices = root.Parse(["devices"]);
    Assert.Empty(devices.Errors);
    Assert.Equal("devices", devices.CommandResult.Command.Name);

    ParseResult validate = root.Parse(["validate", "--config", "docs/config.example.json"]);
    Assert.Empty(validate.Errors);
    Assert.Equal("validate", validate.CommandResult.Command.Name);
    Assert.Equal("docs/config.example.json", validate.GetValue<string?>("--config"));
  }

  [Fact]
  public void UnknownOptionProducesParseError() {
    RootCommand root = Program.BuildRootCommand();
    ParseResult result = root.Parse(["--unknown-flag"]);

    Assert.NotEmpty(result.Errors);
  }

  [Fact]
  public async Task HelpAndVersionOptionsSucceedWithZeroExitCode() {
    RootCommand root = Program.BuildRootCommand();
    using var helpOut = new StringWriter();
    InvocationConfiguration helpConfig = new() {
      Output = helpOut,
      Error = TextWriter.Null,
    };

    int helpExit = await root.Parse(["--help"]).InvokeAsync(helpConfig);
    Assert.Equal(0, helpExit);
    Assert.Contains("run", helpOut.ToString());
    Assert.Contains("inspect", helpOut.ToString());
    Assert.Contains("devices", helpOut.ToString());
    Assert.Contains("validate", helpOut.ToString());

    using var versionOut = new StringWriter();
    InvocationConfiguration versionConfig = new() {
      Output = versionOut,
      Error = TextWriter.Null,
    };

    int versionExit = await root.Parse(["-v"]).InvokeAsync(versionConfig);
    Assert.Equal(0, versionExit);
    Assert.False(string.IsNullOrWhiteSpace(versionOut.ToString()));
  }
}
