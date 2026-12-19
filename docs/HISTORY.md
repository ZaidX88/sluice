# History

What was built, in order (each line is a branch merged into `main`; `git log --first-parent main` shows them).

**2026-11-10: foundations**
- Core engine: `.ppx` profiles, rule engine, SOCKS4/4a/5 and HTTPS clients, chains, relay, connection tracking, local SOCKS5
  listener, process detection, CLI.
- Windows capture with WinDivert (packet reflection to a local relay).
- DNS through tunnels: fake IPs from 198.18.0.0/15, hostname rules for captured traffic, loop prevention.
- Proxifier-compatible profile password encryption.
- Tunnel checker, statistics per app/target/rule, daily log file, clean shutdown.
- First desktop app (WPF), monochrome design.
- Proxies renamed to tunnels; `.sluice` profile format.
- SSH tunnels (password/key, host-key pinning, payload and TLS/SNI modes).
- sing-box helper: Shadowsocks, VMess, VLESS (+REALITY/Vision), Trojan, Hysteria2, TUIC.
- Share links and subscriptions.
- UDP through tunnels (Windows).
- Happy Eyeballs for IPv6/NAT64 networks; firewall detection banner; session status.

**2026-11-11: speed and lifecycle**
- SSH at full speed through sing-box's SSH client (no head-of-line blocking).
- Tunnel lifecycle: on/off switch, idle stop, health checks, retries, notifications.
- Notifications titled "Sluice" with its icon (Start Menu shortcut with an app ID).

**2026-11-13: Linux**
- Dead tunnels detected in seconds; restart on network change.
- Avalonia UI for Windows and Linux; platform modules; Linux capture with nftables + NFQUEUE.
- Fixes found by running on Linux (check panel after a fast failure).
- Linux package with `install.sh` and capture without root (setcap, ambient capability for `nft`).
- Fixes from testing 79 real public servers and every protocol end to end on Linux: SNI for CDN-fronted links, Xray-only
  uTLS fingerprints, private folder for sing-box configs.

**2026-11-14: release and publishing prep**
- nft ruleset forced to LF (a CRLF checkout broke capture on a real Linux PC).
- Linux release made app-only; `install.sh` installs .NET 10 and the other dependencies.
- WinDivert and sing-box fetched at build time instead of committed.
- Documentation reorganised; agent notes in `claude/`; history cleaned for publishing.
- Stale fake addresses fixed: the fake-DNS pool is saved between runs (`fake-dns.json`), and a fake address Sluice
  doesn't know is reset at once instead of being sent into a tunnel.
- Architecture reference: `docs/ARCHITECTURE.md` (connection and DNS flow) with one page per part in
  `docs/architecture/`, read from the code.
- Windows capture speed (2026-11-17): connection decisions moved off the packet thread to 4 workers, WinDivert queue
  at its maximum, timing counters; the health check no longer restarts a tunnel that is carrying data. Captured
  traffic now matches the SOCKS listener on the same server (docs/windows/FIXES.md §3, docs/core/FIXES.md §3).
- sing-box configs moved out of the temp folder (2026-11-17): emptying the temp folder while Sluice ran made every
  later tunnel start fail ("Could not find a part of the path …"). They now go to a per-user app folder that is
  recreated before each start (`HelperConfigFolder`).
- Narrowed Windows capture filter (2026-11-17): only packets Sluice may rewrite reach user mode (`CaptureFilter`):
  new SYNs, the relay's packets, the fake-address range, and a reopened "followers" handle for redirected real
  addresses. Direct traffic and the tunnel helpers' own connections stay in the kernel (docs/windows/FIXES.md §3).
- Relay counters (2026-11-17): reads per direction, read size and Sluice's CPU per MB, logged every 5 s at Verbose
  ("Relay (5 s)"), to explain CPU spikes (`RelayStats`).

**2026-11-18: published**
- Repository published on GitHub. Work split into areas (Linux, Windows, UI, Core) for parallel contributors
  (`AGENTS.md`, `docs/CONTRIBUTING.md`, `docs/linux/WORK.md`); release packaging moved to `release/linux` and
  `release/windows`, agent notes to `agent-notes`. A real server address in a test was replaced by a documentation
  address throughout the history.
- DNS settings changed during capture take effect at once (2026-11-18, issues #5, #12): the policy follows the setting
  values (`DnsPolicyCache`) instead of the profile object, and the system DNS cache is flushed on a change. Linux part by
  a contributor (PR #13).
- Linux capture relay bound to 127.0.0.1 and ::1 instead of every interface (2026-11-18, PR #14, contributor).
- Tests split by platform (2026-11-18, issue #18): shared tests run on both OSes; `tests/Sluice.Tests.Linux` and
  `tests/Sluice.Tests.Windows` belong to their areas; each area runs `Sluice.Linux.slnf` or `Sluice.Windows.slnf`.
- Linux builds without extra flags (2026-11-18, issues #1, #6): `Directory.Build.props` sets `EnableWindowsTargeting`;
  `out/` is ignored by git.
- Issue dependencies enforced (2026-11-18): the "Blocked issues" check fails a PR while an issue it fixes is blocked by
  an open issue; a branch rule on `main` requires it.
- Docs-first workflow (2026-11-18): docs pull request → issue → code pull request for every fix, feature or required
  item; check an issue for open blockers before starting it (`docs/CONTRIBUTING.md`, `AGENTS.md`).
- Issue-then-PR workflow and docs by area (2026-11-19): an issue (templates in `.github/ISSUE_TEMPLATE/`), then one pull
  request with code, tests and docs; `FIXES.md` / `FEATURES.md` split per area (`docs/core|linux|windows|ui/`); every
  area may update the shared docs for its own changes. New issues are triaged (and split) by the owner, claimed by
  comment and assigned by the owner before work starts; labels, a project board and a 14-day unclaim rule.
- Linux capture: connections that share a source port are no longer reset or mixed up (2026-11-19, issue #38,
  contributor): flow records keyed by source and destination, found through conntrack.
- Contributors in any area (2026-11-19): the area comes from the claimed issue; one issue at a time; Core on `help wanted`
  only; the "Area" check (`.github/workflows/area-check.yml`) fails a pull request that spans areas; `.github/CODEOWNERS`.
- Coordination and syncing rules (2026-11-19): every split parent has a Coordination section the sub-issues follow;
  work starts from the latest `main` and is updated onto it before each push. Review follow-ups of PR #75 recorded as
  docs/linux/FIXES.md §3.
- Shared IPv6 fallback tracker (2026-11-19, #29): `RoutingEngine.Ipv6Fallback` marks a tunnel or chain route that
  can't reach IPv6 destinations (2 IPv6 addresses failing before they opened, while IPv4 works through it) for
  10 minutes; the Linux (#30) and Windows (#31) captures will refuse IPv6 through it. `ProxyException` keeps the
  SOCKS5 reply code.
- Linux capture: a connection's owner from the kernel's socket diagnostics instead of parsing `/proc/net/tcp` for each
  new connection (2026-11-19, issue #82, contributor): 60 connections at once are decided in ~10 ms instead of ~200 ms.
- Linux refuses IPv6 through a marked route (2026-11-19, #30): new IPv6 SYNs for a tunnel or chain that
  `RoutingEngine.Ipv6Fallback` marked get a TCP reset from the nft chain `refuse`, so apps fall back to IPv4 at once.
- Log retention (2026-11-19, #39): `FileLog` keeps the last 7 days of `Sluice-yyyy-MM-dd.log` files (`RetainDays`;
  0 keeps everything), so the desktop app can turn the file log on by default (#40).
- Linux capture decides new connections on 4 worker threads instead of the NFQUEUE thread (2026-11-19, issue #83,
  contributor): a program Sluice hasn't seen yet no longer holds up other programs' new connections.
- Windows refuses IPv6 through a marked route (2026-11-19, #31): new IPv6 SYNs for a tunnel or chain that
  `RoutingEngine.Ipv6Fallback` marked are answered with an injected TCP reset, so apps fall back to IPv4 at once;
  with #29 and #30 this fixes #4.
- One version for every build (2026-11-19, #91): `<Version>` in `Directory.Build.props` (`1.0.0-dev`), shown as
  `1.0.0-dev+abc1234` by `Sluice.Cli --version`, the CLI's first line and the first line of every log file.
- File dialogs with capture rights on Linux (2026-11-19, issue #25, contributor): the in-process GTK dialog instead of
  the portal, which refuses a `setcap` process; the profile menu closes before its dialog opens. While capture runs,
  the dialog still needs two Linux fixes (group IDs #28, ambient capability).
- Licence (2026-11-19, #92): Sluice is GPL-3.0-only (`LICENSE`); `THIRD-PARTY-NOTICES.md` lists sing-box, WinDivert,
  the NuGet libraries and the font with their versions, licences and sources.
- Packaging on `main` (2026-11-19, #93): packaging scripts are code on `main` (Linux: `packaging/linux/`,
  `scripts/package-linux.sh`; Windows: `packaging/windows/`, `scripts/package-windows.ps1`), releases are built from
  tags `vX.Y.Z`; `release/linux` and `release/windows` are retired. The files move in a follow-up pull request.
- Linux packaging moved onto `main` (2026-11-19, #93): `packaging/linux/` (`install.sh`, `uninstall.sh`,
  `sluice.desktop`, `README.txt`) and `scripts/package-linux.sh`, unchanged from `release/linux`.
- Ambient capability lowered after `nft` (2026-11-19, issue #99, contributor): `NftRules` no longer leaves
  `CAP_NET_ADMIN` raised on the thread that started capture, which broke GTK's file dialog (part of #9).
- Platform interfaces for the Core split fixed (2026-11-19, #52): `PlatformServices.Use/Current`, `IPlatformServices`
  `ProcessLookup`, `TieChildProcess`, `FlushDnsCache`, `SecretProtector`; `ISecretProtector`; `UdpFlows` with
  `AppDatagram` / `IDatagramSender` (docs/architecture/platforms.md §6).
- Core side of the platform interfaces (2026-11-19, #104): `PlatformServices`, the new `IPlatformServices` members and
  `ISecretProtector` in Core, called by the desktop app, the CLI, `SingBoxSession` and the `.ppx` password codec; no
  behaviour change until the platform parts (#54–#57) fill them in.
- Capture rights and autostart in the platform interface (2026-11-19, #68): `IPlatformServices.CanGrantCaptureRights`,
  `TryGrantCaptureRightsAsync`, `AutostartSupported`, `Autostart` as default members, for Linux (#69) and the UI (#70).
- Capture's saved group ID set too (2026-11-19, issue #28, contributor): `LinuxCapture` switches the real, effective
  and saved group, so GTK's file dialog starts while capture runs (part of #9).
- Fake DNS answers after capture stops (2026-11-19, #43): not reproduced; every stop path flushes the Windows DNS cache
  and now logs it; real answers within 0.11 s of each stop (docs/windows/FIXES.md §2).
- sing-box helpers end with Sluice on Linux (2026-11-19, #57): `LinuxPlatform.TieChildProcess` ends them on exit
  signals, and the next start ends those of a Sluice killed with SIGKILL; `FlushDnsCache` and `ProcessLookup` on
  `LinuxPlatform`.
- WSL and virtual machines work with capture on (2026-11-19, #42): their DNS questions to Windows' DNS proxy get
  real answers from Sluice for the names it fakes; the proxy's replies and DHCP aren't blocked by the UDP mode.
  Not tunneled; WSL with DNS tunneling not covered (docs/windows/FIXES.md §1).
- Start Menu shortcut and app ID only in the Windows module (2026-11-20, #62): confirmed; the shortcut's
  mis-encoded tooltip fixed, and older shortcuts rewritten at start (docs/windows/FIXES.md §4).
- File log on by default at Normal level (2026-11-20, #40): a "Log detail" choice, and the folder, the 7 days kept and
  a privacy note in Settings; on Linux the settings folder no longer falls back to the current folder on a fresh account.
- Fake-DNS state always in the settings folder (2026-11-20, #115): on a fresh Linux account it went to the current
  folder (docs/core/FIXES.md §8).
- Security policy (2026-11-20): `.github/SECURITY.md`; security problems are reported through GitHub's private
  vulnerability reporting, linked from the README and CONTRIBUTING.
- Sluice's own title bar on Windows (2026-11-20, #81): every window derives from `SluiceWindow`; white bar and 1 px
  black border in light, black bar in dark, following the theme; snapping and snap layouts kept.
- "Grant capture rights" and "Start Sluice when I log in" in the desktop app (2026-11-20, #70): shown only where the
  platform offers them (Linux, with #69); hidden on Windows.
- Closing the window quits when there is no tray (2026-11-20, #45): on stock GNOME the hidden window had no way
  back; Sluice now asks the session bus for a StatusNotifier host when the window is closed.
- A failing file dialog no longer closes the app, and a crash stops capture first (2026-11-20, #24, contributor): the
  pickers show "The file dialog couldn't open: …"; `CrashGuard` logs an unexpected error, stops capture (on Linux the
  nftables table is removed) and exits (docs/ui/FIXES.md §5).
- Linux: Sluice starts through a small launcher that holds the capabilities (2026-11-20, contributor):
  `/opt/sluice/sluice` (C, `packaging/linux/launcher/`) is the only file `install.sh` grants capture rights to; it
  starts the desktop app or the CLI with a fixed environment and passes the rights on. Sluice clears them before
  starting any other program (docs/linux/BUILD.md → The launcher).
- Avalonia's own file dialogs with capture rights on Linux (2026-11-20, #126): no portal and no GTK in the process
  that holds the capture capabilities; the dialogs follow Sluice's theme.
- After granting capture rights, the banner says how to start Sluice with them (2026-11-20, #129): the platform's
  hint (on Linux, through the launcher) instead of a fixed "open it again".
- Capture rights and autostart on Linux (2026-11-20, #69): "Grant capture rights" runs `pkexec setcap` on the
  launcher next to the running copy (and removes any capabilities from the apps), only when root alone can change that
  folder, every folder above it and the .NET folder (checked again right before the prompt); "Start Sluice when I log
  in" writes `~/.config/autostart/sluice.desktop`, which starts the launcher.
- Changelog (2026-11-20, #94): `CHANGELOG.md` at the root for users (Keep a Changelog: `Unreleased`, then a drafted
  `1.0.0` with its known limitations). A pull request with a change users would notice adds a line; it is a shared
  file in the rules and the area check, and the release notes come from it.
- Own title bar on Linux (2026-11-21, #84): X11 windows (XWayland included) drop the window manager's decorations and
  use `TitleBar` like Windows; moving and maximising through `BeginMoveDrag`, resizing from the edges and corners
  through `BeginResizeDrag`. Avalonia's experimental drawn X11 decorations were left out.
- pacman in install.sh (2026-11-21, #140): Arch supports no partial upgrades, so when `pacman -S --needed` fails
  (no synced database, or one older than the mirror) install.sh stops before changing anything and says to run
  `sudo pacman -Syu` first; upgrading the whole system stays the user's call. apt and dnf keep the warning.
- install.sh final check (2026-11-21, #141): the end checks the four desktop libraries again with `has_lib` and
  warns with the missing ones, since the `sluice-cli --help` check doesn't load them; it now says "The command-line
  version starts." INSTALL.md gains a note on the three capabilities a Docker container needs to start Sluice.
- Search box (2026-11-21, #135): a `TextBox.Bare` style (transparent, no border in any state, so focus shows as the
  caret), font 13 in a 32 px row that clicks into the box; the main window clears focus on a press where neither the
  element nor its parents can take focus (`FocusManager.Focus(null)`: Avalonia 12 has no `ClearFocus`), and `Esc`
  clears the search.
- Selection colour (2026-11-21, #143): Fluent fills a selection with the accent, which Sluice sets to the text colour;
  `SelectionBg` / `SelectionText` in the palette (grey fills, monochrome) set on every `TextBox` state and on
  `SelectableTextBlock`, so an unfocused selection keeps them too. The accent is unchanged for other controls.
- Ghost buttons (2026-11-21, #136): `GhostButton` (and `IconButton`, based on it) in `Text` instead of `TextMuted`,
  with a `Hover` fill on hover and press; disabled keeps 0.35 opacity with no fill and an arrow cursor. Destructive
  ones stay `Text` too (no red; red is `DangerButton`). The capture bar's two hand-set icon colours are gone.
- Ghost button press (2026-11-21, #160): `GhostButton`'s `:pressed` style sets `Opacity` 0.7 next to the `Hover` fill;
  its `:pointerover` style (Opacity 1) had overridden the base's press fade, since a pressed button is also hovered.
- No more `.ppx` in Core (2026-11-21, #138): `PpxSerializer` and its tests are gone; `OpenCodec` moved into
  `SluiceProfileSerializer`, with the password codec and the `.sluice` bytes unchanged. `ProfileFile` opens `.sluice` only
  and refuses anything else with "Not a Sluice profile". The CLI's usage no longer mentions `.ppx`.
- Version in the app (2026-11-21, #96): Settings → General ends with "Version …" (`SluiceVersion.Text`, a
  `SelectableTextBlock`, with Copy); the Log page's first line is `SluiceVersion.Banner`, queued by `LogViewModel` (the
  host logs before the page subscribes, and `FileLog` already writes the banner to each file).
- Names through the tunnel by default (2026-11-21, #167): `ResolveOptions.ViaProxy` defaults to `true`, so
  `Profile.CreateDefault()`, new profiles, a fresh app (no `AppSettings.Network`) and `sluice-cli` fake names. Saved
  files keep their value: the `.sluice` writer and `settings.json` always write the bool. Shared tests that expect local
  lookups set `ViaProxy = false`.
- Linux notification icon (2026-11-21, #178): `LinuxPlatform.NotifyArguments` builds notify-send's arguments, with
  `--icon=sluice` when install.sh's `/usr/share/icons/hicolor/256x256/apps/sluice.png` exists (otherwise
  `network-vpn`, as before). No `desktop-entry` hint: GNOME Shell ties such a notification to the app and removes it
  when the sender leaves the bus, which notify-send does at once, so it never showed. Tests in `LinuxNotifyTests`.
- Import dialog crash (2026-11-21, #181): adding a subscription closed Sluice. `ImportDialog.ShowStatus` (was `Show`)
  looked up the palette's per-theme brushes without the theme variant and cast `UnsetValue` to `IBrush`; it now uses
  `TryFindResource(key, ActualThemeVariant, …)`. `--screenshot` adds `dialog-import-error.png`.
- Single instance (2026-11-22, #171): a second launch started a second Sluice. The running copy closed the pipe without
  reading, so the new copy's write failed and it took that for "nobody listening"; it now reads the request to its end,
  and the new copy counts a successful connect as "another Sluice runs". On Windows the pipe allows the same user from
  a non-elevated process (`NamedPipeServerStreamAcl`), so a normal launch reaches a Sluice running as administrator.
- WPF app retired (2026-11-22, #63, #48): `src/Sluice.App` and its `Sluice.slnx` entry are deleted, after the hand check
  of the Avalonia app on Windows (#61). The UI area, CODEOWNERS and the area check no longer list it; REQUIRED.md §3 is
  marked done.
- UDP flow logic in Core (2026-11-22, #59): `UdpFlows` with `AppDatagram` / `IDatagramSender` (platforms.md §6.4), the
  flow logic of `UdpNat` with no packet format in it, beside the unchanged `UdpNat` until #53 switches Windows over.
  New: a Direct rule to a placeholder address sends the datagram by name through the flow's own UDP socket (replies
  from the placeholder), where `UdpNat` dropped it. Tests in `UdpFlowsTests` with a fake sender and a local echo server.
- Windows installer (2026-11-22, #64): `scripts/package-windows.ps1` publishes `Sluice.Desktop` and `Sluice.Cli`
  self-contained for win-x64 and compiles `packaging/windows/Sluice.iss` (Inno Setup, adapted from the unreleased 0.1.0
  installer without its .NET download): Start Menu shortcut with the app ID "Sluice", firewall rules, WinDivert
  unloaded before an upgrade and on uninstall. `docs/windows/INSTALL.md`.
- Release workflow (2026-11-22, #74): `.github/workflows/release.yml` checks a `vX.Y.Z[-rc.N]` tag against
  `<Version>` and `main`, builds the Linux tar.gz and the Windows installer (Inno Setup 7.1.1 pinned by SHA-256),
  renames them with the version and drafts a GitHub Release whose notes come from `scripts/release-notes.sh`
  (the CHANGELOG section, comments removed, plus download links). A manual run only builds. Signing (#65) is a
  marked step for later.
- UDP through tunnels on Linux (2026-11-22, #60): `DecideUdp` passes, drops or takes a flow; a taken one (tunnel, or
  Direct to a placeholder) gets mark 0x5C1D0 with its NFQUEUE verdict, kept in conntrack and put back on later packets
  by a route chain; `PolicyRoutes` (rtnetlink: fwmark rule + "local default dev lo" in table 1473, IPv4 and IPv6) sends
  them back in through `lo`, where `tproxy` hands them to `TransparentUdp` (IP_RECVORIGDSTADDR) and on to `UdpFlows`.
  Replies leave from a transparent socket bound to the original destination. Without tproxy support capture starts and
  drops those flows as before. `LinuxUdpTproxyNetnsTests` checks the kernel path in a throwaway network namespace.
- Update check in Core (2026-11-22, #197): `UpdateCheck.GetNewerAsync` asks GitHub's releases API for the latest
  published release newer than `SluiceVersion` (drafts skipped, candidates only on request), with the package for
  this system (Windows installer, Ubuntu `.deb` from `/etc/os-release`, else the tar.gz); `SemVersion` compares
  versions. Never throws. Tests in `UpdateCheckTests` from a saved sample of the API's JSON. The UI part is #198.
- Update notice (2026-11-22, #198): `MainViewModel.StartUpdateChecks` runs `UpdateCheck` a minute after start and
  daily while `CheckForUpdates` is on; a newer version shows its own bar above the banner (Download, Release notes,
  close = `DismissedUpdate`) and a tray item. Settings → General has the switch. `banner-update.png` in screenshots.
- Linux UDP choice in Settings (2026-11-22, #200): `SettingsViewModel.UdpOrder` is the same four choices on both
  systems ("Through the tunnel" first); the Linux branch and the `Shown` mapping (Tunnel shown as "Block it", from before
  #60) are gone, so the selected index and the saved value are `UdpMode` itself.
- Windows job object and DNS flush in the Windows module (2026-11-22, #56): `WindowsPlatform.TieChildProcess` puts
  sing-box helpers in the kill-on-close job object (`HelperJob`, out of `SingBoxSession`), `WindowsPlatform.FlushDnsCache`
  calls `DnsFlushResolverCache` (`DnsCache`, out of `Interceptor`). No change in the desktop app; the Windows CLI gets
  both back with #58.
- WinDivert capture in the Windows module (2026-11-22, #53): `Interceptor`, `WinDivertNative` and `CaptureFilter` moved
  to `Sluice.Platform.Windows/Capture/`; Windows UDP goes through Core's `UdpFlows` (adapter `WinDivertUdp`), so `UdpNat`
  and `UdpNatTests` are gone and a Direct app's UDP to a faked name now reaches the real host, as on Linux. `TcpPacket`
  is public. The CLI part of #58 came along: `Sluice.Cli` is multi-targeted, picks its platform module with
  `#if WINDOWS` and takes its capture from `CreateCapture`; Windows packet diagnostics follow the tracker's Debug level.
  A failed DNS cache flush is logged again (`DnsCache.Flush`).
- Linux UDP to placeholders when UDP goes direct (2026-11-22, #209, part of #207): in `UdpMode.Bypass`
  `LinuxCapture` starts the UDP tproxy too, and `NftRules` (`UdpToPlaceholdersOnly`, `PlaceholderRange`) queues only
  new UDP flows to 198.18.0.0/15, which `UdpFlows` sends Direct by name; other UDP stays untouched, and without tproxy
  nothing changes. `LinuxCapture.UdpRules` picks the UDP settings per mode. Tests in `LinuxCaptureTests` and a netns
  test.
- Windows UDP to placeholders in "let it go direct" (2026-11-22, #208, part of #207): `CaptureFilter.Main` without UDP
  capture now takes `udp.DstPort == 53` or the fake range (still not UDP from port 53), and `Interceptor` creates
  `WinDivertUdp` in every mode, so `UdpFlows` sends those datagrams direct by name; UDP to real addresses stays in the
  kernel. `WinDivertNative.TakesOutbound` (WinDivertHelperEvalFilter) lets `CaptureFilterTests` check which packets the
  filter takes. Live: `localtest.me` echo through `--udp bypass` came back from its placeholder; a datagram to
  192.0.2.1 left no flow.
- Ubuntu `.deb` (2026-11-22, #67): `scripts/package-linux.sh --deb` builds `sluice_<version>_amd64.deb` with `dpkg-deb
  --root-owner-group` from the tar.gz's files: `/opt/sluice` with the launcher and the bundled sing-box (pin read from
  `install.sh`), `/usr/bin` links, menu entry, icon; `packaging/linux/deb/` holds the control file and `preinst`
  (replaces an `install.sh` copy), `postinst` (`/etc/dotnet` only if needed, setcap on the launcher), `prerm`/`postrm`
  (undo; `prerm` closes a running Sluice first). Lowest release 24.04 (22.04's archive has no `dotnet-runtime-10.0`).
  Checked in Docker on 24.04 and 26.04 without .NET: install, capture as a normal user, remove, purge.
- Failing log file (2026-11-24, #226): `FileLog.OnLog` catches open and write errors instead of letting them leave
  `ConnectionTracker.Write` (the relay-statistics timer ended the process on a full disk). It closes the writer
  quietly, reports once, retries after `RetryAfter` (60 s, `Failing` while it waits), recreates a deleted folder, and
  logs the missing span when the file is written again; `Dispose` ignores a failing final flush. Tests in
  `FileLogFailureTests` (folder replaced by a file, read-only file, full-disk stream). After the live check: a file
  deleted while open (Linux) is found within `ExistsCheckEvery` (5 s) and started again, and a cut-off last line gets a
  line break before the next one.
- Long secrets (2026-11-24, #213): `ProxifierPasswordCodec.Encode` refused more than 256 characters, so a pasted SSH
  key couldn't be saved in any mode. The character limit is gone; AES values over 255 blocks use a long form (block
  byte 0, then the count as a little-endian `int32`), which `Decode` reads next to Proxifier's layout. Shorter values
  are written as before. `LongSecretTests` round-trips a 4096-bit RSA key in every mode (account mode with a stand-in
  `ISecretProtector`).
- Unparsable Ports (2026-11-25, #230): `RuleEngine.ParsePorts` returned null ("any port") when no part parsed, so
  Ports `https` or `80 443` made a rule apply to every port. Public `RuleEngine.TryParsePorts` (for the rule dialog's
  check, #247) splits on `;`, `,`, newlines and spaces, takes digits only, 0–65535, and returns the parts that aren't
  ports; those are dropped, and a non-empty value with nothing left gives an empty list that matches nothing.
  `RuleEngine.Problems` names the rule and parts; `RoutingEngine` writes them at Error when a profile loads, not per
  connection. Tests in `RuleEngineTests`.
- Linux tarball name in the docs (2026-11-24, #217): `docs/linux/INSTALL.md` (check and install steps) and
  `packaging/linux/README.txt` use `sluice-<version>-linux-x64.tar.gz`, the name `release.yml` publishes and its
  `.sha256` checks; the folder inside stays `sluice-linux-x64`.
- Release-candidate notes (2026-11-25, #214): `scripts/release-notes.sh` took only `[1.0.0]` for `1.0.0-rc.1`
  because the section exists, leaving out everything under `[Unreleased]`. A candidate now joins `[Unreleased]` with a
  version section still marked "not released yet", merging the `### ` groups (Keep a Changelog order, Known
  limitations last); a release refuses a non-empty `[Unreleased]`. The prerelease argument defaults from the version.
- Startup profile not opened (2026-11-25, #248): `App.OnFrameworkInitializationCompleted` swallowed a cancelled master
  password and went on with the in-memory "Untitled profile" (all Direct, `ProfilePath` null so edits never saved),
  still turning capture on at launch. Now any failure to open the startup profile shows an error banner
  (`MainViewModel.ShowProfileNotOpened`, naming the profile the password was asked for), capture is not started on
  launch, and the banner clears once a profile with a file is opened. `banner-profile-not-opened.png` in screenshots.
- UDP flow with an owner not found yet (2026-11-25, #255): `UdpFlows.NewFlow` passed a flow whose owner lookup gave
  pid 0 for its whole life, with no log line, so on Windows (where the UDP table can miss a fresh socket) an app's first
  flow could skip its rule. Such a flow now waits (`Way.Wait`, up to 16 held datagrams) while `FindOwnerLaterAsync`
  looks again off the packet thread (`OwnerRetryDelays`, about 1 s), then is decided and replaced with
  `TryUpdate`; held datagrams follow the decided way. Still unknown: Pass, as before. The live testkit scenario that
  reported it (`udp-dns-non53`) sends to port 5353, which `IsNeverCaptured` always leaves alone, so it can't show the
  fix. Moved to UDP 443 (50 probes, each a new process), `main` and this branch both tunneled every query and the
  owner was always found at once: the race wasn't seen live. Tests in `UdpFlowsTests`; `Socks5UdpServer.Hosts` may
  now map an address too.
- Linux capture without IPv6 (2026-11-25, #216): `LinuxDnsServer.BindLoopbackPair` treats `AddressNotAvailable` (`::1`
  gone with `disable_ipv6`) as no IPv6, as `LoopbackRelay` did; `PolicyRoutes.Add` treats any IPv6 failure (EACCES
  when IPv6 is disabled) as IPv6-only, removing what it added for IPv6, and removes the IPv4 rule if the IPv4 part
  fails. Without IPv6 to the transparent socket, `LinuxCapture.CanTake` drops IPv6 flows it would take, so a
  tunnel-rule app's IPv6 UDP isn't marked and sent out past the tunnel. `LinuxIpv6DisabledNetnsTests` (namespace with
  IPv6 off); the namespace tests share one xUnit collection.
- App rules with a Linux path (2026-11-25, #212): `RuleEngine.ParseApps` turned every `/` in an Applications value
  into `\`, so `/usr/bin/curl` never matched on Linux. It now folds `/` and `\` only for Windows paths, in both the
  value and the process path (a `windowsPaths` switch, `OperatingSystem.IsWindows()` in the app, so tests cover both on
  any system); Linux compares as written. Tests in `RuleEngineTests`; checked live with a `/usr/bin/curl` Block rule.
- The .deb in releases (2026-11-25, #272): the release workflow's Linux job runs `scripts/package-linux.sh --deb`, so a
  release carries `sluice_<version>_amd64.deb` (+ `.sha256`) next to the tar.gz, and the release notes list it with
  `sudo apt install ./…deb` and Debian / older Ubuntu → tar.gz. The job is pinned to `ubuntu-24.04`, because the
  launcher compiled there sets the .deb's `libc6` dependency (2.34 now; a newer runner could raise it past 24.04's).
- Stale docs before the first release candidate (2026-11-25, #215): README, QUICKSTART, STATUS, REQUIRED and the
  architecture pages describe the Windows installer (#64, unsigned in 1.0.0, #65), the Ubuntu `.deb` (#67), the
  multi-targeted CLI (#53), the finished online-install tests (#71) and release CI (#74); `platforms.md` no longer says
  #54/#55 moved; superseded decisions marked; the docs index lists `windows/INSTALL.md`.
- `IPlatformServices.PrefersDarkTheme` (2026-11-25, #265, part of #253): the desktop's theme as an unprivileged process
  of the signed-in user reads it (true dark, false light, null not known), as in #253's Coordination; a default member
  returning null, and `NoPlatform` returns null too, so nothing changes until the Linux (#266), Windows (#267) and UI
  (#268) parts land. `PlatformServicesTests`, `platforms.md` §6.1.
- Linux desktop theme (2026-11-25, #266, part of #253): `LinuxPlatform.PrefersDarkTheme` asks xdg-desktop-portal's
  `org.freedesktop.appearance` `color-scheme` through a helper started with capabilities cleared (`DesktopTheme`:
  `gdbus`, else `busctl`; `ReadOne`, then `Read` for portals before 1.18), since the portal refuses Sluice itself while
  it has capture rights. 1 dark, 2 light, anything else null; one second in all. `LinuxDesktopThemeTests` with stand-in
  helpers. Nothing calls it until the UI part (#268).
- Start in the desktop's theme (2026-11-25, #268, part of #253): with no `--theme`, `App.StartInDesktopTheme` sets
  `RequestedThemeVariant` from `PrefersDarkTheme()` after the single-instance check and before any window opens, asks
  again off the UI thread on each `PlatformSettings.ColorValuesChanged` (only null goes back to `Default`, so an
  accent-colour change doesn't fall back to Avalonia's light value) and whenever a Sluice window becomes active
  (Avalonia raises that event only when its own stored values change, so with capture rights it misses the first
  switch to light; #280 is for instant switches), and asks once more 5 s later when the first answer is null (the
  portal at login). `ScreenshotMode`'s demo platform answers null. Live on Linux with capture rights: opens dark, then
  follows light and back.
- Portal "no preference" is light (2026-11-26, #284, part of #253): `DesktopTheme.ToDark` maps the portal's
  `color-scheme` 0 to light like 2, since GNOME stores its "Light" style as 0 (`color-scheme` 'default'); as null it
  left Sluice dark on the first switch to Light after start. Null now only means Sluice couldn't ask (or an undefined
  value). #253's and #280's Coordination updated by the owner. The live run found a second cause: once capture is on,
  Sluice runs in its network group (`setresgid`), so every helper started after start-up ran in it and the portal
  refused it (its `/proc/<pid>/root` check needs matching user and group IDs). `DesktopTheme.Run` now starts the
  helper as the signed-in user (`ProcessStartInfo.UserName`: their groups, set before exec with the thread's
  `CAP_SETGID`), and as before when that can't be done.
- glibc minimum (2026-11-30, #242): the release launcher is built on Ubuntu 24.04 and needs `GLIBC_2.34`, so Sluice
  can't start on an older glibc (Debian 11, Ubuntu 20.04, RHEL 8), whatever the `getdents64` import does. The owner
  decided to state the minimum for 1.0 instead of a fallback. `package-linux.sh` reads the launcher's highest `GLIBC_`
  version (`objdump -T`, as for the `.deb`'s `libc6` dependency) and writes it into the packaged `install.sh` as
  `GLIBC_MIN`; `install.sh` compares it with `getconf GNU_LIBC_VERSION` (else `ldd --version`) and stops before
  changing anything on an older system. `INSTALL.md` Requirements: glibc 2.34 or later.
- Profile and settings edge cases (2026-11-30, #249): `EngineHost.NewProfile` saves the new file before switching
  (a failed save used to leave the engine on the new profile while the pages showed the old one); `LastProfilePath`
  is recorded only for profiles in the folder (`RememberAsLast`), so a `--profile` file elsewhere is no longer copied
  in again on each normal launch; a missing `--profile` file is logged and shown in a banner; `ChangeSocksPortAsync`
  opens the new SOCKS5 port before closing the old one and saving it, and `SocksError` shows a port that couldn't be
  opened at start on the Settings page. `--screenshot` adds `settings-socks-port.png`,
  `banner-profile-arg-missing.png` and `banner-profile-not-created.png`.
- Lock-screen notification icon (2026-11-30, #288): since libnotify 0.8.8, `notify-send --icon` sets only the image
  (`image-path` hint) and leaves `app_icon` empty, and GNOME's lock screen shows the source icon taken from `app_icon`
  (a gear when empty). `LinuxPlatform.NotifyArguments` adds `--app-icon` (also new in 0.8.8) with the same name when
  `notify-send --help` lists it (`HasAppIcon`, asked once), rather than going by the version number. Older notify-send
  (0.7.9 on Ubuntu 22.04, 0.8.3 on 24.04, 0.8.1 on Debian 12) stops at an unknown option, and its `--icon` sets
  `app_icon` already, so the option isn't passed there. Tests in `LinuxNotifyTests`.
- Windows desktop theme (2026-12-01, #267, part of #253): `WindowsPlatform.PrefersDarkTheme` reads
  `AppsUseLightTheme` (0 dark, 1 light) of the user signed in to Sluice's session (`DesktopTheme`, user name from
  `WTSQuerySessionInformation`): from `HKCU` when Sluice runs as that user, otherwise from `HKU\<their SID>`, so
  "Restart as administrator" with another administrator's password keeps the signed-in user's theme instead of
  `UISettings`' answer for the other account. `WindowsDesktopThemeTests`. Live: in a dark signed-in user's
  session, Sluice running elevated as a light administrator account opens dark and follows switches on activation;
  an unelevated `runas` start may not read the other hive (Administrators deny-only), so it keeps that account's theme.
- Release install test (2026-12-01, #292): `release.yml` installs every package before the draft Release. Windows
  Server 2022 and 2025: Setup runs silently with outbound network blocked (default outbound Block, the runner's own
  processes allowed) and the CLI starts offline; files, self-contained runtime, Start Menu shortcut and its app ID,
  both firewall rules and the uninstall entry are checked; `--screenshot`; a CLI capture sends `curl` through a local
  SOCKS5 test tunnel by name; the silent uninstall leaves nothing. Containers (`--cap-add` for the launcher's
  capabilities): the `.deb` on Ubuntu 24.04 and 26.04, `install.sh` on Debian 12, Ubuntu 22.04 and 24.04, each
  removed again. The Ubuntu 24.04 runner itself: the `.deb`, `--screenshot` under Xvfb, the same capture with the
  launcher's capture rights (not root), the nftables table gone after stop, purge. Scripts in `.github/install-test/`.
- SSH bridge closing quietly (2026-12-01, #295): `SshSession` and `SshSingBoxSession` bridged the local socket and
  the server connection with `Task.WhenAny` of two copies and never awaited the other one, which failed once the
  streams were closed (aborted read, disposed `NetworkStream`) and reached `TaskScheduler.UnobservedTaskException`;
  `CrashGuard` logged each as an error. Both now use `StreamBridge.CopyUntilEitherEndsAsync`, which observes both
  copies. `StreamBridgeTests` checks the old pattern leaves an unobserved failure and the bridge leaves none.
- sing-box SSH login verdict (2026-12-01, #297): `SshSingBoxSession.VerifyLoginAsync` read sing-box's last three
  output lines once, right after its test connection; the output arrives asynchronously, so a failed login read a moment
  too early counted as connected, skipping the fallback to the built-in client until the health probes restarted the
  tunnel. `LoginFailureAsync` now waits up to 2 s for the verdict line when the test connection failed (not when it went
  through) and looks at the last six lines. Tests in `SshSingBoxTests` with a late error line.
- Linux scripts and small fixes (2026-12-01, #246): `install.sh` unpacked sing-box in one `tar … && cp … && cp …`
  list, which `set -e` doesn't stop, so a failed unpack still printed "verified"; each step now stops the install.
  `install.sh --check` reports the sing-box tarball next to it (used first by the install, and checked) instead of
  "will be downloaded". `TransparentUdp.SendToApp` dropped a reply when the idle sweep closed its socket between the
  lookup and the send (the first reply of a flow idle for 2 minutes); it now opens a new socket, and the sweep
  re-checks the socket under its lock before closing it. Test: `LinuxUdpTproxyNetnsTests`
  (`A_reply_racing_the_idle_sweep_still_arrives`). The README UDP line from the issue was already fixed by #204. The
  `scripts/get-sing-box.sh` resume fix is left out: that script is in the Core area.
- sing-box download script (2026-12-01, #302, split out of #246): `scripts/get-sing-box.sh` skipped the download
  whenever the file existed, so after an interrupted download it failed the SHA-256 check on every later run until the
  file was deleted by hand. It now downloads unless the file already verifies, resuming a partial file (`curl -C -`),
  and removes a complete file that fails the check so the next run starts over; a failed download says to run it again.
- glibc 2.31 (2026-12-01, #299, part of #294): the release's Linux job packages inside an `ubuntu:20.04` container
  (with a `cc` wrapper that drops gcc's built-in `_FORTIFY_SOURCE`, which `-D_FORTIFY_SOURCE=3` redefined under
  `-Werror`). Built there, the launcher's highest symbol version is only `GLIBC_2.4`, so `package-linux.sh` no longer
  takes the minimum from the launcher alone: it writes the build system's glibc (2.31) into `install.sh`'s
  `GLIBC_MIN` and the `.deb`'s `libc6` dependency, or the launcher's version if that were higher; the app itself needs
  2.30 for `getdents64` in `Native/Libc.cs`. The install test adds the tar.gz on `ubuntu:20.04`, and `debian:10`
  (glibc 2.28), where `install.sh` must refuse and change nothing (`tar-refused`). `debian:11` was left out: its
  security archive no longer serves the image's packages, so `install.sh` can't install its dependencies there.
  Tested on Linux Lite 5.8 (Ubuntu 20.04, nftables 0.9.3), capture didn't start: nft rejected the `to_sluice` chain's
  `priority dstnat` ("invalid priority expression value in this context"), a name that nft version accepts only on
  prerouting. `NftRules` now writes its value, `-100`; test in `LinuxCaptureTests`.
- Release 1.0.0 (2026-12-03): `<Version>` 1.0.0; CHANGELOG's [Unreleased] moved into the dated [1.0.0] section (one list
  per group, as `scripts/release-notes.sh` joins them), with the unsigned installer (#65) under Known limitations.
- Release draft attaches only the packages (2026-12-03): the first tag push (v1.0.0) built and tested everything, but
  the draft job downloaded every artifact of the run, the install tests' logs and profile included (#292), and
  `gh release create` stopped on an empty `cli.err` ("Bad Content-Length"). It now downloads only `linux` and
  `windows` and checks that `dist/` holds exactly the six package files, none empty. The tag was moved to this fix.
- Product website (2026-12-04, #309): a one-page site in `site/` (plain HTML/CSS, a little JS for the theme switch and
  tabs, no build step), published to GitHub Pages by `.github/workflows/pages.yml` when `site/` changes on `main`.
  Its screenshots come from `Sluice.Desktop --screenshot` (demo profile, `--theme light` / `dark`); facts from the
  README, QUICKSTART and the install guides. Downloads point at the Releases page.
- Website visit counts (2026-12-04, #311): GoatCounter (`sluice.goatcounter.com`, no cookies) counts page views,
  referrers and clicks on the download links (`data-count` events). `site/site.js` sends the hits itself, so the site
  still loads no third-party script; a local preview only logs them. A footer line says so.
- Board sync survives the auto-add race (2026-12-04, #313): when a pull request has just opened, the board's own
  auto-add can win the race and `addProjectV2ItemById` then fails with "Content already exists in this project"
  instead of returning the item, which failed the `sync` check (PR #312). `.github/scripts/project-status.sh` now looks
  the item up through the content's `projectItems` (a few tries, as it can take a moment to show) and sets the Status.
- winget manifests (2026-12-05, no issue: promotion work is tracked locally). `packaging/windows/winget/1.0.0/` holds
  the version, installer (Inno, machine scope, the release's SHA-256, `ProductCode` = the installer's AppId + `_is1`)
  and en-US locale manifests for `ZaidX88.Sluice`, with a README on updating, validating and submitting them to
  microsoft/winget-pkgs. Not submitted yet: they still need `winget validate` and an install/uninstall test on a clean
  Windows machine.
- Promotion: website, README and release notes (2026-12-05, no issue: promotion work is tracked locally). The website's
  hero button downloads the installer for the visitor's system straight from the latest release (GitHub's public API;
  the releases page and the Download section stay the fallback) and shows the version, date and size; a Star button
  shows the star count. The quick start moved up, a "What it is, and what it isn't" box was added, and a new page
  `site/proxifier-alternative/` compares Sluice with Proxifier, ProxyBridge and Proxychains-ng, with its sources.
  The README starts with the logo, a one-line promise, badges and a demo GIF (`site/img/demo-{light,dark}.gif`: four
  captioned frames from `--screenshot`, with a local `Sluice.Cli` SOCKS5 server standing in for the demo tunnel), and
  links a Chinese README (`README.zh-CN.md`, to be checked by a native speaker). `scripts/release-notes.sh` ends the
  notes with a line asking for a star.
- Sluice's apt repository (2026-12-05, no issue: promotion work is tracked locally). The Pages workflow now also runs
  when a release is published and builds a signed apt repository at `<site>/apt/` (`scripts/apt-repo.sh`): the .deb
  of the latest three published releases, each checked against its .sha256, indexed with `apt-ftparchive` (suite
  `stable`, component `main`, amd64), signed (`InRelease`, `Release.gpg`) with the armored key in the
  `APT_SIGNING_KEY` secret, and the public key next to it for `signed-by`. Without the secret the site is published
  alone. Checked in WSL with a throwaway key and a dummy package: apt finds it, and a tampered `InRelease` is refused.
- Linux install guide: Sluice's apt repository (2026-12-05, no issue: promotion work is tracked locally). A section
  "Updates through apt" in `docs/linux/INSTALL.md` shows how to add the signed repository on Ubuntu 24.04 or later
  (keyring in `/etc/apt/keyrings`, `signed-by`) so `apt upgrade` brings new releases, and how to stop using it.
- `IPlatformServices.DesktopThemeChanged` (2026-12-06, #281, part of #280): an event a platform raises when the
  desktop's theme changes, with the answer `PrefersDarkTheme()` would now give. A default member that never raises it,
  so nothing changes yet; Linux (#282) and the app (#283) build on it.
- Idle redirected connections kept (2026-12-06, #227): `PacketReflector.Sweep` dropped a flow after 10 minutes
  without packets even while the relay's connection was open, so an idle SSH session's next segment went to the real
  server and was reset. `IRedirectTable.Hold` (a default member that keeps nothing) lets `TransparentInbound` hold
  the flow while it serves the connection; the reflector's sweep skips held flows. Linux's `FlowRecords` needs no
  hold: nftables rewrites the packets there, and the record is only read when the connection is accepted.
- Placeholders over SOCKS5 (2026-12-06, #225, Core part): a local SOCKS5 client that resolves names itself while
  capture runs got a 198.18.x placeholder from Sluice's DNS and sent it as a literal; the engine took it for one from
  before a restart and reset the connection. `ITrafficCapture.FakeIps` (a default member; both captures already had
  the property) and `RoutingEngine.Placeholders` let `HandleAsync` map a placeholder the running capture handed out
  back to its name; unknown ones still reset, with a log line that no longer blames a restart only. The CLI sets it
  when capture starts; the desktop app's `EngineHost` follows in a UI pull request.
- Placeholders over SOCKS5 in the desktop app (2026-12-06, #225, UI part): `EngineHost.StartInterception` gives the
  capture's `FakeIps` to `Engine.Placeholders`; both stop paths clear it. With the Core part (#339), `curl --socks5`
  through the app's SOCKS5 listener works while capture runs.
- One bad link no longer aborts an import (2026-12-06, #228): `ShareLinks.Parse` caught only some exception types, so
  `vmess://` JSON that isn't an object (`AsObject` threw `InvalidOperationException`) or `[2001:db8::1]:99999999999`
  (`int.Parse` overflow in `TunnelTransport.SplitHostPort`) threw out of the whole import or refresh. `Parse` now
  turns any failure but out-of-memory into an invalid line; the vmess check says the JSON isn't an object;
  `SplitHostPort` never throws (a bad bracketed port gives 0, a missing `]` keeps the text as the host), which also
  covers the tunnel dialog's remote-proxy check.
- DnsResolver fixes (2026-12-07, #233): rcode 2/5 (and any other but 0 and NXDOMAIN) from a server is that server's
  failure (`SocketError.TryAgain`), so the next server is asked; before it became "host not found". Answers are
  cached for their lowest A/AAAA TTL (`DnsMessage.ParseAddresses` reports it), at most `CacheTime` (60 s), TTL 0 not at
  all, and the cache is capped at `MaxCacheEntries` (1000): expired entries go first, then the soonest to expire.
  `TunnelConnector.OpenTcpAsync` turns a timeout of the OS resolver into a `TimeoutException` too (SOCKS reply 6, not
  1), as it already did for Sluice's resolver.
- Relay test on Linux (2026-12-07, #33, test only): `RelayTests.PairAsync` shrank the socket buffers to 16 KB after
  connecting, which makes Linux drop loopback segments, so `SlowApp_DoesNotBlockUpstream_OnlyWithElasticBuffer` with
  the elastic buffer stalled and failed every run. The sizes are now set on the listener (accepted sockets take them)
  and on the connecting socket before `ConnectAsync`. Passes on Windows and on Linux (WSL2 Ubuntu 24.04); the case
  without the elastic buffer still blocks. `Relay.cs` is unchanged.
- Reliable live sing-box tests (2026-12-07, #41, tests only): the test server's Shadowsocks inbound listens on TCP and
  UDP, but its port was only checked free for TCP; Windows reserves UDP ranges for Hyper-V and WSL, so sing-box
  sometimes exited at start and the whole live class failed. `FreeTcpAndUdpPort` checks both. `LiveSingBoxTests`
  now runs without parallelisation, waits up to 15 s for every TCP inbound (it waited for one, 5 s), and reports the
  server's exit code and output when it doesn't start. Five full runs in a row on Windows: no live failure.
- CI (2026-12-07, #72, part of #51): `.github/workflows/ci.yml` builds the Windows and the Linux app and runs
  `Sluice.Windows.slnf` on `windows-latest` and `Sluice.Linux.slnf` on `ubuntu-latest` for every pull request to
  `main` and every push to it (`pull_request`, read-only, no secrets). NuGet and the pinned binaries in `.deps/` are
  cached; `.trx` results are kept when a job fails. The jobs `Build and test (Windows)` and `Build and test (Linux)`
  became required checks on `main`.
- Live sing-box tests on Linux (2026-12-07, #346): `LiveSingBoxTests`, `SshSingBoxTests` and `LiveSshTests` looked for
  `sing-box.exe` only, so on Linux (and in CI's Linux job) they returned at once. They now pick `sing-box` there, and
  the dead-link tests freeze the test server with `SIGSTOP`/`SIGCONT` on Linux instead of `NtSuspendProcess`.
- Names looked up through the tunnel (2026-12-15, #363, #364, #365): a tunnel server whose DNS couldn't resolve a
  public name (SSH server, `Temporary failure in name resolution`) failed the site. Faked names going to a tunnel or
  chain are now looked up with DNS-over-HTTPS through that route (Cloudflare, then Google, by default; a switch in
  Settings, and a choice per rule), and the tunnel gets the address; names the resolver doesn't know, or when none
  answers, still go by name. A live run showed a campus site that public DNS knows by its outside address failing, so
  such sites need a rule that uses the tunnel's server. `TunnelNameResolver`.
- Faster name lookups through slow tunnels (2026-12-16, #368): after #363, new connections on a weak SSH link waited
  up to 20 s for their address (a 10 s timeout at Cloudflare, then another at Google) and one timeout disposed the
  shared connection, cancelling every other lookup on it (134 of 439 failures in a day's log). A timeout now ends the
  lookup and retires the connection without cancelling others; connections are kept 5 minutes with HTTP/2 when offered;
  answers are kept up to an hour, expired ones used at once while refreshed, and saved between runs; a connection waits
  at most 2 s, then goes by name, with one retry by address if that fails before opening; a tunnel that connects opens
  its rules' DNS connections at once. `TunnelNameResolver.ResolveWithinAsync`, `RoutingEngine.NameLookupWait`,
  `NameCachePath`.
- The desktop app keeps looked-up DNS addresses between runs (2026-12-16, #374): `EngineHost` sets
  `RoutingEngine.NameCachePath` (from #368) the first time capture starts, as the CLI does.
- Weak-link tunnel restarts (2026-12-16, #362): on a phone's hotspot the owner's SSH tunnel restarted up to 50
  times a day: one failed urgent check (3 s per target) with no data for 10 s disposed the session. `TunnelBackends`
  now restarts only after `StallTime` (60 s, replaces `BusyGrace`) with no data and no working check; the check timeout
  adapts (4 x recent working checks, 6-30 s); `ReportProblem` takes the target and needs two different ones; replaced
  sessions drain 90 s (`DrainTime`, helpers still excluded from capture); `ResolveServerAsync` keeps the last good
  server address; `MaxAttempts` now gives up only on a refused login (`IsRefusedLogin`), DECISIONS row added.
- Racing slow opens (2026-12-16, #371): redundancy chains waited the full `RedundancyTimeoutSeconds` (5 s) on a slow
  first tunnel, and public DNS asked Google only after Cloudflare failed. Both now start the next attempt once the
  current one is slower than its recent 95th percentile ("hedged requests", Dean and Barroso 2013) and use the first
  that answers; at most one extra attempt. A chain hop that loses a race goes last for the recheck time: on the local
  link-emulator bench, without that, the slow first hop was never marked failed and stayed first, so later connections
  waited for a race and some stayed on it. `RecentTimes`, `TunnelConnector.Raced` / `Outraced`,
  `TunnelNameResolver.Raced`.
- Several SSH sessions per tunnel (2026-12-16, #369): every connection through an SSH tunnel shared one TCP
  connection, so on a lossy link one lost packet stalled all of them (head-of-line blocking). A second session to the
  same server now starts when the first is loaded, and new connections go to the cheaper one (power of two choices,
  peak-EWMA open time × open connections). `SessionPool.cs`, `TunnelBackends.AcquireAsync`, `PooledTcpClient`.
- SSH stalls after #362/#369 (2026-12-17, #379): on the owner's hotspot each second SSH session to the same server
  (the pool's, or the 90 s drain's) made new channels through both hang; trickling data on old channels kept a stuck
  session; checks could pass after ~45 s. A one-session default was tried and dropped: on a good link the second
  session halved request times. Now the pool backs off to one session for 30 min (`FailedSessionWait`,
  `BackOffAsync`) when an extra session fails or dies or an urgent check fails while one is open; `DrainTime` 0;
  `StallTime` (30 s) counts only new connections (`NoteOpened`) and working checks; `BusyGrace` is back for scheduled
  checks; `ProbeTimeoutMax` 12 s.
- Helper flows on Windows (2026-12-17, #380): with `HandleDirectConnections` on, `Interceptor.Decide` redirected the
  sing-box helper's connection to the tunnel server into the relay (rule "Tunnel helper", Direct), so the one TCP
  connection carrying a whole SSH tunnel went through Sluice. It now passes helper flows like Sluice's own, as
  `LinuxCapture.DecideTcp` always did.
- Public DNS through a tunnel that can't reach it (2026-12-19, #386): the local tunnel matrix (capture, SSH tunnel
  whose server drops traffic to 1.1.1.1 and 8.8.8.8) showed 8 of 24 page loads over two minutes waiting the full 2 s
  `NameLookupWait`: a failed server was skipped for a flat 15 s, then asked again, and every name before the first
  10 s timeout waited too. `TunnelNameResolver` now multiplies the skip by 4 per failure in a row (`SkipFor`, up to
  `FailedSkipMax` 30 min, reset by one answer through the route; `Failed` reports the skip) and doesn't ask a server
  that hasn't answered through the route while a lookup there is over `UnprovenWait` (2 s) old (the next server still
  is); once a skip ends, a server that failed and hasn't answered since is asked again in the background, without
  waiting. Same run (SSH, VLESS, Hysteria2; public DNS, Cloudflare, Google): 1 of 24 waited, the first lookup.
