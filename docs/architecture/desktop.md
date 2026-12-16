# The desktop app (`Sluice.Desktop`)

Part of the [architecture reference](../ARCHITECTURE.md). Paths are relative to `src/Sluice.Desktop/`. One Avalonia 12
project, built twice (Windows and Linux; see [platforms.md](platforms.md)), with the same design on both: monochrome,
JetBrains Mono (`Assets/Fonts/`), pill buttons, cards, light and dark themes.

## Structure

```
Program.cs ──▶ App (App.axaml.cs)
                 ├─ PlatformServices.Use(OsPlatform.Current)
                 ├─ single-instance pipe, OsPlatform.Current.OnAppStart()
                 ├─ AppSettings.Load()
                 ├─ EngineHost(settings)  ──owns──▶ RoutingEngine, ConnectionTracker, Statistics, FileLog,
                 │                                  Socks5Inbound, ITrafficCapture
                 ├─ MainViewModel(host)   ──owns──▶ page view models
                 ├─ MainWindow(vm, settings)
                 └─ AppTray(app, vm, show, exit)
```

| Folder / file | Holds |
|---|---|
| `Program.cs` | Avalonia set-up; on Linux with capture rights, Avalonia's own managed file dialogs instead of the portal, so GTK is never loaded there ([ui/FIXES §4](../ui/FIXES.md), #126) |
| `App.axaml(.cs)` | Start-up and shutdown, command-line options, single instance, clipboard and folder helpers |
| `MainWindow.axaml(.cs)` | The shell: sidebar navigation, top bar (capture button, search, rates sparkline), banner, current page; a press on anything that can't take focus clears it, and `Esc` in the search box clears the search and its focus; closing hides to the tray when `MinimizeToTray` is on and a tray is there (`TrayHost`), otherwise quits |
| `Services/EngineHost.cs` | The bridge between UI and engine (below) |
| `Services/Platform.cs` | `OsPlatform.Current`, chosen with `#if WINDOWS` |
| `Services/AppSettings.cs` | Per-user settings ([profiles.md](profiles.md#app-settings-and-the-settings-folder)) |
| `Services/TrayHost.cs` | Whether a tray can show Sluice's icon (#45): always on Windows; on Linux a `org.kde.StatusNotifierWatcher` with `IsStatusNotifierHostRegistered`, asked over the session bus (`Tmds.DBus.Protocol`, which Avalonia already uses) when the window is closed |
| `Services/AppTray.cs` | Tray icon: open, "Capture traffic" toggle, exit; tooltip with status and rates; icon changes with capture state (`AppIcon`) |
| `Services/Dialogs.cs` | Modal dialogs (`MessageDialog`, tunnel / rule / import / password dialogs, file pickers) |
| `Services/ScreenshotMode.cs` | `--screenshot DIR`: a demo profile in memory, real traffic through the app's own SOCKS5 listener, every page rendered to PNG (Settings also with Advanced open, plus the capture-rights banner, the update bar and the profile menu with demo profiles, never the real folder's); touches no user files, never captures. It replaces `OsPlatform.Current` with a demo platform that offers granting rights and autostart, so both show in the images |
| `ViewModels/` | `MainViewModel` and one `PageViewModel` per page |
| `Views/` | The pages (`ConnectionsView`, `StatisticsView`, `LogView`, `TunnelsView`, `RulesView`, `SettingsView`; code-behind in `PageViews.axaml.cs`) and dialogs (`TunnelDialog`, `RuleDialog`, `ImportDialog`, `PasswordDialog`) |
| `Mvvm/ObservableObject.cs` | A minimal MVVM kit: `ObservableObject`, `RelayCommand`, `AsyncCommand` (no MVVM library) |
| `Controls/IconView.cs` | Line icons drawn from vector paths (the WPF app's Segoe Fluent Icons font does not exist on Linux) |
| `Controls/SluiceWindow.cs`, `Controls/TitleBar.cs` | Every window derives from `SluiceWindow` (#44). On Windows (a Win32 window handle) it turns the system title bar off (`ExtendClientAreaToDecorationsHint`, `WindowDecorations.BorderOnly`) and draws `TitleBar` (icon, title, minimise / maximise / close; close only when the window can't be resized) with a 1 px `WindowBorder`; Windows keeps the resize edges, shadow, rounded corners and snapping. Each part has its window role (`WindowDecorationProperties.ElementRole`): the bar is the caption (move, double-click to maximise, Aero Snap), the maximise button gives Windows 11's snap layouts. The bar's height is added to the window's height, so the content keeps its space. Colours: `TitleBarBg`, `TitleBarText`, `TitleBarButtonHover`, `WindowBorder` in `Palette.axaml`. On X11 (an XID window handle, which includes XWayland on Wayland desktops) the window manager's decorations are off (`WindowDecorations.None`) and Sluice draws the same bar and border; the bar moves the window (`BeginMoveDrag`) and maximises or restores it on a double-click, and 5 px strips at the edges and 12 px squares at the corners resize it (`BeginResizeDrag`; hidden when maximised or not resizable), so the window manager's keyboard shortcuts keep working (#84). Avalonia's own X11 frame drawing (`X11PlatformOptions.EnableDrawnDecorations`) isn't used: it is marked experimental. Other window systems keep their own title bar |
| `Theme/` | `Palette.axaml` (light/dark colours), `Controls.axaml`, `Styles.axaml` |

## Start-up and shutdown: `App`

`OnFrameworkInitializationCompleted` runs, in order:

1. `PlatformServices.Use(OsPlatform.Current)`, before anything else: Core reaches the OS module through it, and the
   call points `ProcessLookup.Backend` at the platform's process lookup (`IPlatformServices.ProcessLookup`; #104).
   Until then `PlatformServices.Current` is a platform that does nothing
   ([platforms.md §6.1](platforms.md#61-reaching-the-platform-from-core-platformservices)).
2. `--theme dark|light` sets `RequestedThemeVariant` (it wins over the desktop's theme, step 4); `--screenshot DIR`
   short-circuits into `ScreenshotMode` and exits (its demo platform answers null, so screenshots use `--theme`).
3. **Single instance:** connect to the named pipe `Sluice-<user name>`; if the connect succeeds, another Sluice runs:
   send `show` and exit, even if the write fails (#171). Otherwise listen on that pipe (`ListenForShowRequestsAsync`),
   read each request to its end before closing it, and show the window. On Windows the pipe (`CreatePipeServer`) also
   lets the same user connect from a process without admin rights, so a normal launch reaches a Sluice running as
   administrator.
4. **The desktop's theme** (#268, #253), when there's no `--theme`, before any window opens and after the
   single-instance check (so a second launch hands over without waiting for the platform): `StartInDesktopTheme` sets
   `RequestedThemeVariant` from `PlatformServices.Current.PrefersDarkTheme()`, the desktop's theme as the signed-in
   user's unprivileged process reads it. With raised rights Avalonia can't see it itself (Linux: the portal refuses a
   process with capabilities; Windows: an elevated administrator's own theme), so Sluice opened light on a dark desktop.
   On each `PlatformSettings.ColorValuesChanged` the platform is asked again off the UI thread and its answer applied;
   only a null answer goes back to `Default` (Avalonia's own value stays light with capture rights, so an accent-colour
   change mustn't fall back to it). Avalonia raises that event only when its own stored values change, so with capture
   rights the first switch to light raises nothing; the platform is therefore also asked whenever a Sluice window
   becomes active (`WindowBase.IsActiveProperty`), where a null answer changes nothing. Instant switches without
   coming back to Sluice are #280. A null at start changes nothing and is asked again once, 5 s later (at login the
   portal may not be up yet); an answer asked before the latest colour change isn't applied.
5. `OsPlatform.Current.OnAppStart()` (Windows: `StartMenuShortcut.Ensure()` registers the app ID "Sluice" and a Start
   Menu shortcut carrying it, so notifications show Sluice's name and icon; Linux: nothing).
6. Create `EngineHost` and install `CrashGuard` on it (below), then `MainViewModel`, `MainWindow`, `AppTray`; route
   `EngineHost.TunnelNotice` to `OsPlatform.Current.Notify`.
7. Open the profile (`EngineHost.OpenStartupProfile`, asking for a master password if needed): `--profile` as it is;
   otherwise `AppSettings.LastProfilePath`, copied into the profiles folder once if it is elsewhere (#134); otherwise
   the first profile there, or a new `Default`. Only a profile in the folder becomes `LastProfilePath`, so a
   `--profile` file elsewhere isn't copied in again on the next normal launch (#249). A `--profile` file that doesn't
   exist is logged and opens the usual profile instead, with a banner saying so (`ShowProfileArgMissing`,
   `banner-profile-arg-missing.png`). If it can't be opened (its master password cancelled or wrong, an
   unreadable file), the app runs an empty profile without a file, which sends everything Direct and saves no edits:
   `MainViewModel.ShowProfileNotOpened` shows a banner saying so ("<name> wasn't opened; choose it from the profile
   menu"), cleared when a profile is opened (#248). `--screenshot` renders it as `banner-profile-not-opened.png`.
8. `--log-file DIR` (a Debug-level log for this run only), start the local SOCKS5 listener, and turn capture on with
   `--intercept` or `StartInterceptionOnLaunch`, but only when step 7 opened a profile (#248).

`ShutdownMode` is explicit: closing the window only hides it when tray mode is on and `TrayHost` finds a tray (stock
GNOME has none without the AppIndicator extension: there, closing quits). `ExitApp` (tray "Exit", or closing
without tray mode) closes the window, removes the tray icon, stops the pipe listener and disposes `EngineHost`.

**After an unexpected error** (`Services/CrashGuard.cs`, #24): an exception nothing caught, on the UI thread or any
other, is logged, capture is stopped off the UI thread (`EngineHost.StopInterceptionForCrash`, at most 5 s), the tray
icon is removed (Avalonia removes it in its next pass of UI work, which is run before exiting; otherwise Windows keeps a
dead icon until the mouse passes over it), and the app exits. Unobserved task exceptions are only logged. `--crash-test ui|thread|task` raises such an error 15 s after
start, for testing. File pickers that fail show a message instead (`Dialogs.PickFile`).

## `EngineHost`: the bridge

`Services/EngineHost.cs` owns the running engine for the UI. All its methods are called on the UI thread; engine events
from other threads are marshalled with `Dispatcher.UIThread.Post`.

- **Engine objects:** one `ConnectionTracker` (level Verbose), `Statistics`, one `RoutingEngine` for the whole run,
  the optional `FileLog`s.
- **Profile:** `LoadProfile` (`.sluice` files only), `UseProfile`, `CommitProfileEdit` (reload + autosave), `TrySave`,
  `ApplyNetworkSettings` (the app-wide network options into the current profile,
  [profiles.md](profiles.md#app-settings-and-the-settings-folder)). Events `ProfileChanged`, `StateChanged`, `Notice`.
- **Profiles folder (#134):** every profile is a `<name>.sluice` in `AppSettings.ProfilesFolder` (`ProfileStore`: list,
  name checks, copy-in). `ProfileNames`, `SwitchTo`, `NewProfile(name)`, `SaveProfileAs`, `RenameProfile`,
  `DeleteProfile`, `ImportProfile`. The profile menu (`MainWindow.BuildProfileMenu`, refilled on each press of the profile button) lists
  the profiles with the open one ticked, then New, Save as, Rename, Delete, Password protection, Import and the folder;
  names are asked with `NameDialog`. **Password protection** (#150) belongs to each profile file, so it is in this menu,
  not on the Settings page: `Views/PasswordProtectionDialog` has one switch for a master password (set, change,
  remove), and without one says the passwords are only hidden; on Windows they can be tied to the Windows account
  instead. Changes apply at once and save the profile. Plain text is no longer offered: a profile saved that way loads
  as basic (`EngineHost.LoadProfile`) and is saved so from then on. There is no unsaved profile: edits autosave, and the first start creates `Default`.
  `NewProfile` saves the new file first and switches only when that worked; otherwise the current profile keeps
  running and `ShowProfileNotCreated` says why (#249, `banner-profile-not-created.png`).
- **SOCKS5:** `StartSocks` on `127.0.0.1:<AppSettings.SocksPort>`; if the port can't be opened, `SocksError` says so
  on the Settings page. `ChangeSocksPortAsync` (the Settings port field) opens the new port first, and only then
  closes the old one and saves the setting; if it can't be opened, nothing changes and the page says why (#249,
  `settings-socks-port.png`).
- **Capture:** `StartInterception` checks `CaptureUnavailableReason` and `HasCaptureRights`, calls
  `OsPlatform.Current.CreateCapture(Engine)`, subscribes to `RelayUnreachable`, starts it, gives its placeholder
  addresses to `Engine.Placeholders` (so a SOCKS5 client that resolved a name through Sluice's DNS reaches that name,
  #225) and warms up tunnels; `StopInterceptionAsync` and `StopInterceptionForCrash` clear `Engine.Placeholders`. A
  profile edit that changes the UDP mode restarts capture (`NeedsRestartFor`).
- **Elevation:** `RestartElevated` relaunches through UAC (`runas`) with `--intercept` (Windows only).
- **Firewall:** `AllowThroughFirewall` adds the `netsh` allow rule, only from the banner button.
- **Tunnel settings:** `ApplyTunnelSettings` sets `Backends.IdleTimeout`; `HostKeyLearned` writes SSH host keys into the
  profile.
- `DisposeAsync`: disconnect everything (2 s grace), stop capture, the SOCKS listener and the engine (closing tunnel
  sessions and helpers), close the file log.

## View models and refresh

`MainViewModel` builds the pages and groups them in the sidebar: **Monitor** (`ConnectionsViewModel`,
`StatisticsViewModel`, `LogViewModel`), **Configure** (`TunnelsViewModel`, `RulesViewModel`), **App**
(`SettingsViewModel`). It owns the capture switch (`Intercepting`, `TurnOn`), file commands, search, rates and the
banner.

The **Settings page** (#149, rules in #147) shows what most people change in three short sections: General (start-up,
tray, tunnel notifications), Privacy (names looked up through the tunnel or on this PC; with "through the tunnel",
a switch "Look up tunnelled names with public DNS", on by default, #363: `NetworkSettings.Resolver` `PublicDns` or
`TunnelServer`; `EngineHost` sets `RoutingEngine.NameCachePath` when capture first starts, so looked-up addresses are
kept between runs, #374) and Tunnels (idle
stop, and UDP worded without "UDP", with the same four choices on Windows and Linux since #200). Everything else is
under **Advanced**, closed by default and remembered in `AppSettings.SettingsAdvancedOpen`: the names list and invert,
leak prevention, other DNS query types, the connection switches, the log and the SOCKS5 port (applied when the field
loses focus or on Enter). General ends with the version (`SluiceVersion.Text`, selectable, with Copy; #96).
Password protection isn't on this page: it belongs to the profile, in the profile menu (#150).

`RuleDialog` has a **Look up names with** choice for tunnel and chain rules (`Rule.Resolver`: as in Settings, public
DNS, Cloudflare only, Google only, the tunnel's server, or an own DNS-over-HTTPS server whose https URL goes in
`Rule.ResolverUrl`, checked on Save), and the Rules page a **DNS** column (a dash for direct and block rules; #363).

The UI does not bind to engine objects directly. A **1-second `DispatcherTimer`** in `MainViewModel` drains the log
(`LogViewModel.Pump`, which queues lines from the tracker's `Log` event in a `ConcurrentQueue`; the first line is
`SluiceVersion.Banner`, queued by `LogViewModel` itself, #96), refreshes only the
visible page (`PageViewModel.Refresh`) and updates rates and status. `TunnelsViewModel` additionally listens to
`Backends.StatusChanged` (posted to the UI thread) and runs its own 3-second timer for session states; it also runs
`TunnelChecker`, imports links and subscriptions, and copies share links. When the profile is replaced, every page gets
`OnProfileChanged`.

## Notifications and banners

- **Notifications** go through `OsPlatform.Current.Notify(title, text, isError)`: Windows toasts under the app ID
  "Sluice" (`StartMenuShortcut`), `notify-send` on Linux. Sources: tunnel transitions (`EngineHost.OnTunnelStatus`,
  only real ones: connected, reconnected, disconnected, could not connect, stopped; off with
  `AppSettings.TunnelNotifications`) and the one-time "still running" hint when the window first hides to the tray
  (`AppTray.ShowHiddenHint`).
- **The banner** at the top of the content area (`MainViewModel.Banner`) shows errors and notices, with optional
  actions:
  - capture rights missing → `CaptureRightsHint` (`ShowRightsBanner`), plus "Restart as administrator" only when
    `CanRestartElevated`, and "Grant capture rights" only when `CanGrantCaptureRights` (#70). Granting runs
    `TryGrantCaptureRightsAsync` (the OS's password prompt); afterwards capture starts if the rights already apply,
    otherwise the banner shows the platform's `CaptureRightsHint`, which says how to start Sluice with them (Linux:
    through the launcher, #129);
  - capture impossible (Linux without `nft`) → `CaptureUnavailableReason`;
  - `FirewallBlocked` (from `RelayUnreachable`) → "Allow" button running `AllowThroughFirewall`;
  - neutral notices (`ShowInfo`), e.g. "Sluice is now allowed in Windows Firewall".
- **The update bar** (#198), a separate bar above the banner so neither hides the other: `MainViewModel.StartUpdateChecks`
  (called by `App` after start-up) checks about a minute after start and then once a day while Sluice runs, if
  `AppSettings.CheckForUpdates` is on (default on; Settings → General). It calls `UpdateCheck.GetNewerAsync` (Core,
  #197) with release candidates only when the running version is one; a failure is a verbose log line. A newer
  version shows "Sluice X is available." with **Download** (the package for this system, else the release page) and
  **Release notes**; closing it stores `AppSettings.DismissedUpdate`, so it stays hidden until a newer version. The
  tray menu gets "Sluice X is available…" at the top while it shows (`AppTray.ShowUpdateItem`). Nothing is downloaded
  or installed by the app. `--screenshot` renders it as `banner-update.png`.

Checking UI changes: `Sluice.Desktop --screenshot <dir> [--theme dark]`, light and dark (see
[windows/BUILD.md](../windows/BUILD.md)). Known UI gaps: [ui/FIXES.md §1 and §2](../ui/FIXES.md).
