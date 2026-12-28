# Switchboard (`swbd`)

Switchboard (`swbd`) is a lightweight, low-overhead, plugin-driven global hotkey daemon for Linux (Wayland and X11 via `evdev`) written in C# on `.NET 10`.

- **Zero-polling idle loop**: Uses a single `epoll_wait` loop multiplexing `/dev/input/event*` descriptors, `inotify` device hotplugging, and `eventfd` signaling.
- **Passive by default**: Opens input devices read-only. Only opens `/dev/uinput` and grabs (`EVIOCGRAB`) matching devices when at least one binding specifies `"swallow": true`.
- **Dynamic C# plugins**: Loads plugin `.dll` assemblies in isolated collectible `AssemblyLoadContext` instances, with built-in plugins for **TeamSpeak 6 Remote Apps** (`ts6`) and **command execution** (`exec`).
- **Live reload**: Reloads configuration and plugins cleanly on `SIGHUP` without leaving physical or virtual keys stuck down.

---

## Requirements

- Linux kernel with `evdev` (`/dev/input/event*`) and, optionally for key swallowing, `uinput` (`/dev/uinput`).
- `.NET 10` SDK (only needed when building from source; GitHub Release archives ship self-contained binaries).

---

## Installation

### Prebuilt Linux Binaries (GitHub Releases)

Self-contained tarballs for `linux-x64` and `linux-arm64` (including the bundled `ts6` and `exec` plugins) are published on the [GitHub Releases](https://github.com/mrazza/swbd/releases) page:

```bash
tar -xzf swbd-v0.1.0-linux-x64.tar.gz
cd swbd-v0.1.0-linux-x64
./swbd --version
```

### Gentoo Linux (`razza-overlay`)

Switchboard is packaged as `app-misc/swbd` in the [`razza`](https://github.com/mrazza/razza-overlay) Portage overlay.

Enable and sync the overlay:

```bash
sudo eselect repository add razza git https://github.com/mrazza/razza-overlay.git
sudo emaint sync -r razza
```

Install the latest versioned release:

```bash
sudo emerge -av app-misc/swbd
```

To track the live `main` branch instead (`app-misc/swbd-9999`), unmask the live keyword first:

```bash
echo "=app-misc/swbd-9999 **" | sudo tee -a /etc/portage/package.accept_keywords/swbd
sudo emerge -av =app-misc/swbd-9999
```

The ebuild installs `/usr/bin/swbd` and places the example config, udev rule, and systemd/OpenRC service templates under `/usr/share/doc/swbd-<version>/`.

### Build from Source

Build and run the test suite from the repository root:

```bash
dotnet build Switchboard.sln
dotnet test Switchboard.sln --verbosity normal
```

Publish a user-local installation into `~/.local/bin` (with bundled plugins staged automatically under `~/.local/bin/plugins/`):

```bash
dotnet publish src/Switchboard.Daemon/Switchboard.Daemon.csproj \
  -c Release \
  -o ~/.local/bin
```

Or install system-wide (for example under `/usr/local/lib/switchboard` with a symlink at `/usr/local/bin/swbd`):

```bash
sudo dotnet publish src/Switchboard.Daemon/Switchboard.Daemon.csproj \
  -c Release \
  -o /usr/local/lib/switchboard
sudo ln -sf /usr/local/lib/switchboard/swbd /usr/local/bin/swbd
```

Verify the installation:

```bash
swbd --version
swbd --help
```

---

## Linux Permissions

### 1. Passive Monitoring (`/dev/input/event*`)

Reading global keyboard and mouse events requires membership in the `input` group:

```bash
sudo usermod -aG input "$USER"
```

Log out and back in (or start a new login session) so group membership takes effect. You can verify device access with:

```bash
swbd devices
```

### 2. Optional Key Swallowing (`/dev/uinput`)

If any binding sets `"swallow": true`, Switchboard creates a virtual mirror device via `/dev/uinput` (`Switchboard Virtual <DeviceName>`) and grabs the matching physical device with `EVIOCGRAB` so swallowed keystrokes do not reach other applications.

Install the provided udev rule so members of the `input` group can access `/dev/uinput`:

```bash
sudo install -Dm644 docs/udev/99-switchboard-uinput.rules \
  /etc/udev/rules.d/99-switchboard-uinput.rules
sudo modprobe uinput
sudo udevadm control --reload-rules
sudo udevadm trigger /dev/uinput
```

If `/dev/uinput` is unavailable or inaccessible, Switchboard logs a warning and falls back safely to passive mode.

> **Note on modifier chords with `"swallow": true`**: When swallowing a chord such as `Ctrl+Shift+M`, modifier keys (`Ctrl`, `Shift`) pass through normally so typing and other shortcuts are never delayed; only the final trigger key (`M`) press/release is swallowed while matched.

---

## TeamSpeak 6 Remote Apps Setup

1. Open TeamSpeak 6 and enable **Settings -> Remote Apps** (default WebSocket port: `5899` on `127.0.0.1`).
2. Copy the example configuration and start `swbd`:

   ```bash
   mkdir -p ~/.config/switchboard
   cp docs/config.example.json ~/.config/switchboard/config.json
   swbd validate
   swbd run --log-level debug
   ```

3. On first connection, TeamSpeak 6 prompts you to approve **Switchboard**. Once accepted, Switchboard saves the issued API key to `~/.local/state/switchboard/plugins/ts6/auth.json` with `0600` permissions for future runs.
4. In TeamSpeak 6, go to **Settings -> Key Bindings**, create or edit a binding (such as **Push-to-Talk** or **Toggle Microphone Mute**), click to assign a key, and press your configured Switchboard hotkey (`Mouse4` or `Ctrl+Shift+M` in the example config).
5. If TeamSpeak 6 restarts while `swbd` is running, the `ts6` plugin automatically reconnects with bounded exponential backoff.

---

## CLI Commands

| Command | Description |
| --- | --- |
| `swbd` / `swbd run [--config <path>] [--log-level debug\|info\|warn\|error]` | Start the Switchboard daemon (default command). |
| `swbd inspect [--device <filter>]` | Monitor input devices passively and print live `KeyCode` and Linux `evdev` key/button names. |
| `swbd devices` | List discovered `/dev/input/event*` devices, paths, and keyboard/mouse capabilities. |
| `swbd validate [--config <path>]` | Parse the configuration, discover plugins, validate bindings, and exit `0` if valid or `1` on error. |
| `swbd --help` / `-h` | Show CLI usage information. |
| `swbd --version` / `-v` | Print version information. |

Use `swbd inspect` to find exact key or device names to paste into `config.json`.

---

## Configuration Reference

Switchboard reads configuration from XDG Base Directories:

- **Config file**: `$XDG_CONFIG_HOME/switchboard/config.json` (fallback `~/.config/switchboard/config.json`), or `--config <path>`
- **State directory**: `$XDG_STATE_HOME/switchboard` (fallback `~/.local/state/switchboard`)
- **User plugins directory**: `$XDG_DATA_HOME/switchboard/plugins` (fallback `~/.local/share/switchboard/plugins`)
- **Bundled plugins directory**: `<appDir>/plugins`

The configuration file supports JSONC (`//` line comments, `/* ... */` block comments, and trailing commas). See [`docs/config.example.json`](docs/config.example.json) for a complete starting point.

### Top-Level Fields

- `pluginDirectories`: Optional array of extra directories whose immediate subdirectories are scanned for plugin `.dll` files.
- `plugins`: Object keyed by plugin ID (`"ts6"`, `"exec"`, etc.) containing plugin-specific configuration.
- `bindings`: Array of hotkey binding objects.

### Binding Fields

| Field | Required | Default | Description |
| --- | --- | --- | --- |
| `id` | Yes | — | Unique identifier for the binding. |
| `hotkey` | Yes | — | Hotkey expression (see below). |
| `trigger` | No | `"press"` | `"hold"` (fires on press and release), `"press"`, or `"release"`. |
| `swallow` | No | `false` | Suppresses the trigger key event from reaching other apps using `/dev/uinput`. |
| `device` | No | `null` | Optional exact device path (`/dev/input/event3`) or case-insensitive substring of the device name. |
| `plugin` | Yes | — | Target plugin ID (e.g., `"ts6"` or `"exec"`). |
| `action` | Yes | — | Action name handled by the plugin. |
| `params` | No | `null` | JSON object passed to the plugin action. |

### Hotkey Syntax

Hotkeys are `+`-separated, case-insensitive expressions with zero or more modifiers followed by a trigger key:

- **Modifiers**: `Ctrl` (`Control`, `LeftCtrl`, `RightCtrl`), `Shift` (`LeftShift`, `RightShift`), `Alt` (`LeftAlt`, `RightAlt`), `Super` (`Meta`, `Win`, `LeftMeta`, `RightMeta`)
- **Friendly key names**: `A`–`Z`, `D0`–`D9` (or `0`–`9`), `F1`–`F24`, `Space`, `Enter`/`Return`, `Esc`/`Escape`, `Tab`, `Backspace`, `Delete`/`Del`, `PageUp`/`PgUp`, `PageDown`/`PgDn`, `Grave`/`Backquote`/`Tilde`, `Mouse1`–`Mouse5` (`MouseLeft`, `MouseRight`, `MouseMiddle`, `MouseSide`/`Mouse4`, `MouseExtra`/`Mouse5`), etc.
- **Specific modifier keys as triggers**: `RightCtrl`, `LeftAlt`, etc. are valid single-key triggers without additional modifiers.
- **Raw Linux evdev names**: `KEY_F13`, `KEY_RIGHTCTRL`, `KEY_GRAVE`, `BTN_SIDE`, `BTN_EXTRA`, etc.

### Built-in `ts6` Plugin

- **Plugin ID**: `"ts6"`
- **Config options**: `host` (`"127.0.0.1"`), `port` (`5899`), `appIdentifier` (`"dev.switchboard.ts6"`), `appName` (`"Switchboard TS6 Plugin"`), `appVersion` (`"0.1.0"`), `appDescription`, `reconnectInitialDelayMs` (`1000`), `reconnectMaxDelayMs` (`10000`).
- **Actions**:
  - `"button"`: Sends `buttonPress` (`state: true` on press, `state: false` on release). Params: `button` (required string), optional `tap` (`false`), optional `durationMs` (`50`).
  - `"tap"`: Sends `state: true`, waits `durationMs` (default `50`), and sends `state: false` asynchronously. Params: `button` (required string), optional `durationMs` (`50`).

### Built-in `exec` Plugin

- **Plugin ID**: `"exec"`
- **Config options**: `defaultShell` (`"/bin/sh"`).
- **Actions**:
  - `"run"`: Spawns a command asynchronously without blocking the input loop.
    - `command` (required string): Executable name/path, or shell command if `shell: true`.
    - `args` (optional string array): Passed safely via `ProcessStartInfo.ArgumentList`.
    - `shell` (optional bool, default `false`): Runs `defaultShell -c <command>`.
    - `workingDirectory` (optional string).
    - `env` (optional string map): Additional environment variables. Switchboard also injects `SWITCHBOARD_PHASE`, `SWITCHBOARD_BINDING`, and `SWITCHBOARD_KEY`.
    - `phase` (optional `"pressed"` \| `"released"` \| `"both"`, default `"pressed"`).

---

## Live Reload (`SIGHUP`)

Send `SIGHUP` to reload `config.json` and plugins without restarting `swbd`:

```bash
kill -HUP $(pidof swbd)
```

Switchboard loads and validates the new configuration **before** tearing down the running input loop or active plugins. If the updated config is invalid, Switchboard logs the validation error and keeps the previous configuration active. On a valid reload, any active `"hold"` bindings receive a clean `Released` transition before plugins are unloaded.

---

## Writing Custom C# Plugins

1. Create a `net10.0` class library project referencing `Switchboard.Abstractions` with `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>` so the host's shared contract assembly is used at runtime:

   ```xml
   <Project Sdk="Microsoft.NET.Sdk">
     <PropertyGroup>
       <TargetFramework>net10.0</TargetFramework>
       <ImplicitUsings>enable</ImplicitUsings>
       <Nullable>enable</Nullable>
     </PropertyGroup>
     <ItemGroup>
       <ProjectReference Include="..\..\src\Switchboard.Abstractions\Switchboard.Abstractions.csproj">
         <Private>false</Private>
         <ExcludeAssets>runtime</ExcludeAssets>
       </ProjectReference>
     </ItemGroup>
   </Project>
   ```

2. Implement `Switchboard.Abstractions.IHotkeyPlugin` with a public parameterless constructor:

   ```csharp
   using System.Text.Json;
   using Microsoft.Extensions.Logging;
   using Switchboard.Abstractions;

   namespace MyPlugin;

   public sealed class HelloPlugin : IHotkeyPlugin {
     private PluginContext? _context;

     public string Id => "hello";
     public string Name => "Hello Plugin";
     public Version Version => new(0, 1, 0);

     public Task InitializeAsync(
         PluginContext context,
         JsonElement? config,
         CancellationToken cancellationToken) {
       _context = context;
       _context.Logger.LogInformation("Hello plugin initialized.");
       return Task.CompletedTask;
     }

     public Task ExecuteAsync(ActionInvocation invocation, CancellationToken cancellationToken) {
       _context?.Logger.LogInformation(
           "Triggered {BindingId} ({Action}, {Phase})",
           invocation.BindingId,
           invocation.Action,
           invocation.Phase);
       return Task.CompletedTask;
     }

     public ValueTask DisposeAsync() {
       return ValueTask.CompletedTask;
     }
   }
   ```

3. Build and copy the plugin `.dll` (plus any `.deps.json` and private dependency `.dll`s, excluding `Switchboard.Abstractions.dll` and `Microsoft.Extensions.Logging.Abstractions.dll`) into a dedicated subdirectory under `~/.local/share/switchboard/plugins/hello/`.

4. Reference `"plugin": "hello"` in a binding inside `~/.config/switchboard/config.json` and run `swbd validate` (or send `SIGHUP` to reload).

---

## Service Installation

### OpenRC (User Service + Sway `exec` — Recommended)

Running Switchboard as an OpenRC user service supervised by `supervise-daemon` gives you automatic crash restarts, single-instance protection, persistent logging (`~/.local/state/switchboard/swbd.log`), and native `SIGHUP` reloads—while launching it from Sway ensures seat `uaccess` ACLs and Wayland/D-Bus session environment variables (for `exec` plugin commands) are already active.

1. Install [`docs/openrc/user/switchboard`](docs/openrc/user/switchboard) (adjust `command=` if `swbd` is not at `/usr/bin/swbd`):

   ```bash
   # Per-user installation:
   install -Dm755 docs/openrc/user/switchboard ~/.config/rc/init.d/switchboard

   # Or system-wide for all users (e.g., alongside a Portage package):
   sudo install -Dm755 docs/openrc/user/switchboard /etc/user/init.d/switchboard
   ```

2. Allow desktop session environment variables to pass through OpenRC by adding to `~/.config/rc/rc.conf`:

   ```sh
   rc_env_allow="WAYLAND_DISPLAY SWAYSOCK DBUS_SESSION_BUS_ADDRESS"
   ```

3. Start the user service when Sway launches by adding to `~/.config/sway/config`:

   ```sway
   exec rc-service --user switchboard start
   ```

   *(If you don't need Wayland/Sway environment variables—for example, `ts6`-only bindings—you can instead enable it on login with `rc-update --user add switchboard default`.)*

Manage and reload the service at any time with:

```bash
rc-service --user switchboard status
rc-service --user switchboard reload
rc-service --user switchboard restart
```

### systemd (User Service)

Provided in [`docs/systemd/switchboard.service`](docs/systemd/switchboard.service):

```bash
install -Dm644 docs/systemd/switchboard.service ~/.config/systemd/user/switchboard.service
systemctl --user daemon-reload
systemctl --user enable --now switchboard.service
```

Reload configuration at any time with:

```bash
systemctl --user reload switchboard.service
```

### OpenRC (System Service)

Provided in [`docs/openrc/switchboard`](docs/openrc/switchboard) for system-wide boot startup (runs outside your graphical/seat session; prefer the OpenRC user service above for desktop use):

```bash
sudo install -Dm755 docs/openrc/switchboard /etc/init.d/switchboard
sudo rc-update add switchboard default
sudo rc-service switchboard start
```

Reload configuration with:

```bash
sudo rc-service switchboard reload
```

---

## License

Licensed under the [Apache License, Version 2.0](LICENSE).
