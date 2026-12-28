using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Switchboard.Abstractions;
using Switchboard.Plugins.Exec;

namespace Switchboard.Tests;

public sealed class ExecPluginTests {
  [Fact]
  public void ExecConfigParsesDefaultShellAndLogsWarningsOnInvalidValues() {
    var logger = new CapturingLogger();

    var defaults = ExecConfig.Parse(null, logger);
    Assert.Equal("/bin/sh", defaults.DefaultShell);
    Assert.Empty(logger.Entries);

    using var customDoc = JsonDocument.Parse("""{ "defaultShell": " /bin/bash " }""");
    var custom = ExecConfig.Parse(customDoc.RootElement, logger);
    Assert.Equal("/bin/bash", custom.DefaultShell);

    using var emptyDoc = JsonDocument.Parse("""{ "defaultShell": "   " }""");
    var emptyFallback = ExecConfig.Parse(emptyDoc.RootElement, logger);
    Assert.Equal("/bin/sh", emptyFallback.DefaultShell);
    Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
  }

  [Fact]
  public async Task RunPassesArgumentListLiterallyWithoutShellInjection() {
    using var temp = new TempDirectoryScope("exec-arglist");
    string outputFile = temp.Combine("args.txt");
    string injectedFile = temp.Combine("injected.txt");

    await using var plugin = new ExecPlugin();
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        null,
        CancellationToken.None);

    string maliciousArg1 = $"; touch {injectedFile}";
    const string maliciousArg2 = "$(id)";
    const string spacedArg3 = "hello world";

    await plugin.ExecuteAsync(
        RunInvocation(
            "arg-test",
            TriggerPhase.Pressed,
            KeyCode.F13,
            new {
              command = "/bin/sh",
              args = new[] {
                "-c",
                "printf '%s\\n' \"$@\" > \"$0\"",
                outputFile,
                maliciousArg1,
                maliciousArg2,
                spacedArg3,
              },
            }),
        CancellationToken.None);

    string content = await WaitForFileContentAsync(outputFile, TimeSpan.FromSeconds(5));
    string[] lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    Assert.Equal([maliciousArg1, maliciousArg2, spacedArg3], lines);
    Assert.False(File.Exists(injectedFile));
  }

  [Fact]
  public async Task RunSetsSwitchboardEnvVarsCustomEnvAndWorkingDirectory() {
    using var temp = new TempDirectoryScope("exec-env");
    string workDir = temp.Combine("subdir");
    Directory.CreateDirectory(workDir);
    string outputFile = temp.Combine("env.txt");

    await using var plugin = new ExecPlugin();
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        null,
        CancellationToken.None);

    await plugin.ExecuteAsync(
        RunInvocation(
            "my-binding",
            TriggerPhase.Released,
            KeyCode.MouseSide,
            new {
              command = "/bin/sh",
              args = new[] {
                "-c",
                "printf '%s|%s|%s|%s|%s' " +
                "\"$SWITCHBOARD_PHASE\" \"$SWITCHBOARD_BINDING\" \"$SWITCHBOARD_KEY\" " +
                "\"$MY_CUSTOM\" \"$PWD\" > \"$0\"",
                outputFile,
              },
              phase = "released",
              workingDirectory = workDir,
              env = new Dictionary<string, string> {
                ["MY_CUSTOM"] = "custom-val",
              },
            }),
        CancellationToken.None);

    string content = await WaitForFileContentAsync(outputFile, TimeSpan.FromSeconds(5));
    Assert.Equal($"released|my-binding|MouseSide|custom-val|{workDir}", content);
  }

  [Fact]
  public async Task RunFiltersByPhasePressedReleasedAndBoth() {
    using var temp = new TempDirectoryScope("exec-phase");
    string pressedOnlyFile = temp.Combine("pressed.txt");
    string releasedOnlyFile = temp.Combine("released.txt");
    string bothFile = temp.Combine("both.txt");

    await using var plugin = new ExecPlugin();
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        null,
        CancellationToken.None);

    // Default phase ("pressed"): ignores Released.
    await plugin.ExecuteAsync(
        RunInvocation(
            "p-only",
            TriggerPhase.Released,
            KeyCode.F13,
            new {
              command = "/bin/sh",
              args = new[] { "-c", $"echo ran >> \"{pressedOnlyFile}\"" },
            }),
        CancellationToken.None);

    // Phase "released": ignores Pressed.
    await plugin.ExecuteAsync(
        RunInvocation(
            "r-only",
            TriggerPhase.Pressed,
            KeyCode.F13,
            new {
              command = "/bin/sh",
              args = new[] { "-c", $"echo ran >> \"{releasedOnlyFile}\"" },
              phase = "released",
            }),
        CancellationToken.None);

    // Phase "both": runs on both Pressed and Released.
    await plugin.ExecuteAsync(
        RunInvocation(
            "b-both",
            TriggerPhase.Pressed,
            KeyCode.F14,
            new {
              command = "/bin/sh",
              args = new[] { "-c", "printf '%s\\n' \"$SWITCHBOARD_PHASE\" >> \"$0\"", bothFile },
              phase = "both",
            }),
        CancellationToken.None);
    await plugin.ExecuteAsync(
        RunInvocation(
            "b-both",
            TriggerPhase.Released,
            KeyCode.F14,
            new {
              command = "/bin/sh",
              args = new[] { "-c", "printf '%s\\n' \"$SWITCHBOARD_PHASE\" >> \"$0\"", bothFile },
              phase = "both",
            }),
        CancellationToken.None);

    DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
    while (DateTime.UtcNow < deadline) {
      if (File.Exists(bothFile)) {
        string[] lines = (await File.ReadAllTextAsync(bothFile))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 2) {
          break;
        }
      }

      await Task.Delay(20);
    }

    string bothContent = await File.ReadAllTextAsync(bothFile);
    string[] bothLines = bothContent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    Assert.Equal(2, bothLines.Length);
    Assert.Contains("pressed", bothLines);
    Assert.Contains("released", bothLines);
    Assert.False(File.Exists(pressedOnlyFile));
    Assert.False(File.Exists(releasedOnlyFile));
  }

  [Fact]
  public async Task RunWithShellTrueUsesDefaultShellAndReturnsNonBlocking() {
    using var temp = new TempDirectoryScope("exec-shell");
    string outputFile = temp.Combine("shell.txt");

    await using var plugin = new ExecPlugin();
    JsonElement pluginConfig = JsonSerializer.SerializeToElement(new {
      defaultShell = "/bin/sh",
    });
    await plugin.InitializeAsync(
        new PluginContext("exec", temp.Path, temp.Path, new CapturingLogger()),
        pluginConfig,
        CancellationToken.None);

    var sw = Stopwatch.StartNew();
    await plugin.ExecuteAsync(
        RunInvocation(
            "shell-cmd",
            TriggerPhase.Pressed,
            KeyCode.F15,
            new {
              command = $"sleep 0.25 && echo shell-ok > \"{outputFile}\"",
              shell = true,
            }),
        CancellationToken.None);
    sw.Stop();

    Assert.True(
        sw.ElapsedMilliseconds < 150,
        $"ExecuteAsync blocked for {sw.ElapsedMilliseconds} ms.");

    string content = await WaitForFileContentAsync(outputFile, TimeSpan.FromSeconds(5));
    Assert.Equal("shell-ok", content.Trim());
  }

  private static ActionInvocation RunInvocation(
      string bindingId,
      TriggerPhase phase,
      KeyCode key,
      object parameters) {
    JsonElement elem = JsonSerializer.SerializeToElement(parameters);
    return new ActionInvocation(
        bindingId,
        "run",
        phase,
        elem,
        key,
        ModifierMask.None);
  }

  private static async Task<string> WaitForFileContentAsync(string path, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline) {
      if (File.Exists(path)) {
        try {
          string content = await File.ReadAllTextAsync(path);
          if (content.Length > 0) {
            return content;
          }
        } catch (IOException) {
          // Writer may still hold file open.
        }
      }

      await Task.Delay(20);
    }

    throw new TimeoutException($"Timed out waiting for non-empty file '{path}'.");
  }
}
