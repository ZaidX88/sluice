<p align="center">
  <img src="site/img/sluice.png" alt="" width="72" height="72">
</p>

<h1 align="center">Sluice</h1>

<p align="center">
  <strong>Send every app where it belongs: direct, blocked, or through a tunnel. No proxy settings in the app.</strong><br>
  An open-source, rule-based tunnelling client for Windows and Linux.
</p>

<p align="center">
  <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/ZaidX88/sluice/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/ZaidX88/sluice?label=release"></a>
  <a href="https://github.com/ZaidX88/sluice/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/ZaidX88/sluice/total"></a>
  <a href="LICENSE"><img alt="Licence: GPL-3.0" src="https://img.shields.io/github/license/ZaidX88/sluice"></a>
</p>

<p align="center">
  <a href="https://zaidx88.github.io/sluice/#download"><strong>Download</strong></a> ·
  <a href="docs/QUICKSTART.md">Quick start</a> ·
  <a href="https://zaidx88.github.io/sluice/">Website</a> ·
  <a href="https://zaidx88.github.io/sluice/proxifier-alternative/">Compared with Proxifier</a>
</p>

<!-- Demo GIF (P2): replace this picture with a 15-30 s recording: paste a link, add a rule, start, Connections. -->
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="site/img/connections-dark.png">
  <img alt="The Connections page: each app's connections with the rule that matched and the tunnel they went through" src="site/img/connections-light.png">
</picture>

- **Per-app rules without app support:** WinDivert on Windows, nftables + NFQUEUE on Linux, by application, host and
  port. Apps can also use Sluice's local SOCKS5 server instead.
- **Every common tunnel type:** SSH (direct, HTTP-payload and TLS/SNI modes), SOCKS4/5, HTTP(S), and through the sing-box
  helper Shadowsocks (incl. 2022), VMess, VLESS (REALITY/Vision), Trojan, Hysteria2 and TUIC over TCP, WebSocket, gRPC or
  HTTP transports, alone or in chains.
- **Share links and subscriptions** (`vless://`, `vmess://`, `ss://`, `trojan://`, `hysteria2://`, `tuic://`, `ssh://`…).
- **Hostnames reach the tunnel:** a built-in fake-DNS server keeps names intact, so rules like `*.example.com` work and
  DNS doesn't leak.
- **Tunnel health:** checks, automatic reconnect, idle stop, notifications.
- **Profiles** are `.sluice` files (JSON), with optional password encryption; a **desktop app** (light/dark, tray) and a
  **command line** for headless machines.

Status per platform, including what isn't done yet: [docs/STATUS.md](docs/STATUS.md). How one codebase serves both
Windows and Linux, and how every part works: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Getting started

- **Use it:** [docs/QUICKSTART.md](docs/QUICKSTART.md)
- **Linux:** install a release with [docs/linux/INSTALL.md](docs/linux/INSTALL.md): on Ubuntu 24.04 or later
  `sudo apt install ./sluice_<version>_amd64.deb`; on Debian, older Ubuntu and other distributions the tar.gz, whose
  `sudo ./install.sh` adds .NET, nftables and the rest. Build from source with [docs/linux/BUILD.md](docs/linux/BUILD.md).
- **Windows:** install a release with [docs/windows/INSTALL.md](docs/windows/INSTALL.md) (`Sluice-Setup-<version>-x64.exe`,
  .NET included; 1.0.0 isn't code-signed yet, so SmartScreen may warn). Build from source with
  [docs/windows/BUILD.md](docs/windows/BUILD.md).

## Building

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone <this repository> && cd sluice
dotnet build src/Sluice.Desktop -f net10.0-windows10.0.19041.0   # Windows app
dotnet build src/Sluice.Desktop -f net10.0                       # Linux app
dotnet test  Sluice.Windows.slnf                                # Windows: shared + Windows tests
dotnet test  Sluice.Linux.slnf                                  # Linux: shared + Linux tests
```

The first build downloads the two runtime helpers, pinned and checked against their SHA-256: **WinDivert 2.2.2-A**
(Windows capture driver) and **sing-box 1.14.4** (encrypted tunnels). Details and the offline switch are in
`build/Dependencies.targets`.

## Layout

```
src/Sluice.Core              engine: rules, tunnels, relay, DNS, profiles (shared, no UI)
src/Sluice.Platform.Windows  Windows-specific code (notifications, WinDivert capture)
src/Sluice.Platform.Linux    Linux-specific code (nftables/NFQUEUE capture, /proc lookups, notifications)
src/Sluice.Desktop           the desktop app (Avalonia), Windows and Linux
src/Sluice.Cli               command line
tests/Sluice.Tests*          xUnit tests: shared, .Linux, .Windows, .Support (helpers)
build/                       build-time dependency fetching
packaging/                   release packaging: Linux (install.sh, .deb) and Windows (Inno Setup)
scripts/                     packaging and release scripts, live-test helpers, sing-box download scripts
docs/                        user guides, status, plans, contributing
AGENTS.md, CLAUDE.md         rules for AI coding agents
```

## Contributing and continuing the work

Work is split into areas (Linux, Windows, UI) so people can work in parallel through forks and pull requests:
[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md). AI coding agents follow [AGENTS.md](AGENTS.md). The plan of record is in [docs/REQUIRED.md](docs/REQUIRED.md), each area's `FIXES.md` and `FEATURES.md` ([docs/README.md](docs/README.md)) and the GitHub issues. Security problems are reported privately:
[.github/SECURITY.md](.github/SECURITY.md).

## Third-party software

Not stored in this repository; downloaded by the build or the Linux installer, and included in the Windows installer and
the `.deb`:
- [WinDivert](https://github.com/basil00/WinDivert), LGPL-3.0 / GPL-2.0;
- [sing-box](https://github.com/SagerNet/sing-box), GPL-3.0, which runs as a separate helper process.

NuGet packages (Avalonia, SSH.NET, …) come under their own licences. Every bundled component, its version, licence and
source: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Licence

Sluice is free software under the [GNU General Public License, version 3](LICENSE) (GPL-3.0-only). You may use,
change and share it; versions you distribute must stay under the same licence, with their source.
