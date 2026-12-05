<p align="center">
  <img src="site/img/sluice.png" alt="" width="72" height="72">
</p>

<h1 align="center">Sluice</h1>

<p align="center">
  <strong>按应用分流：直连、阻止，或走隧道。应用本身无需任何代理设置。</strong><br>
  开源、基于规则的 Windows 和 Linux 隧道客户端。
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>简体中文</strong>
</p>

<p align="center">
  <a href="https://github.com/ZaidX88/sluice/releases/latest"><img alt="最新版本" src="https://img.shields.io/github/v/release/ZaidX88/sluice?label=release"></a>
  <a href="https://github.com/ZaidX88/sluice/releases"><img alt="下载次数" src="https://img.shields.io/github/downloads/ZaidX88/sluice/total"></a>
  <a href="LICENSE"><img alt="许可证：GPL-3.0" src="https://img.shields.io/github/license/ZaidX88/sluice"></a>
</p>

<p align="center">
  <a href="https://zaidx88.github.io/sluice/#download"><strong>下载</strong></a> ·
  <a href="docs/QUICKSTART.md">快速上手（英文）</a> ·
  <a href="https://zaidx88.github.io/sluice/">网站</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="site/img/demo-dark.gif">
  <img alt="四步使用 Sluice：粘贴分享链接、检测隧道、添加规则，每个应用直连、阻止或走隧道" src="site/img/demo-light.gif">
</picture>

## 它能做什么

Sluice 接管其他应用的连接，并按应用、主机和端口决定每个连接是 **直连**、**阻止**，还是走某条 **隧道**（或隧道链）。
应用不需要支持代理，也不需要改任何设置。

- **无需应用支持的分流规则：** Windows 上使用 WinDivert，Linux 上使用 nftables + NFQUEUE。应用也可以直接使用 Sluice
  的本地 SOCKS5 服务器。
- **支持常见的隧道类型：** SSH（直连、HTTP payload 和 TLS/SNI 模式）、SOCKS4/5、HTTP(S)，以及通过 sing-box 支持的
  Shadowsocks（含 2022）、VMess、VLESS（REALITY/Vision）、Trojan、Hysteria2 和 TUIC，传输层可选 TCP、WebSocket、gRPC
  或 HTTP；可单独使用，也可组成隧道链。
- **分享链接和订阅：** `vless://`、`vmess://`、`ss://`、`trojan://`、`hysteria2://`、`tuic://`、`ssh://` 等。
- **域名直达隧道：** 内置 fake-DNS，保留原始域名，`*.example.com` 这类规则可以直接生效，DNS 也不会泄漏。
- **隧道健康检查：** 定期检测、自动重连、空闲停止、通知提醒。
- **配置文件** 是 `.sluice` 文件（JSON），可选密码加密；提供 **桌面应用**（浅色/深色、托盘）和适合无界面机器的
  **命令行**。

## 它是什么，不是什么

- **是客户端，不是 VPN 服务。** Sluice 不卖服务器，也没有账号。服务器由你自己提供：SSH 服务器、VPS，或服务商给你的订阅。
- **它决定连接走哪里。** 它本身不会让你匿名；对方看到什么，取决于你选择的隧道。
- **不会向我们发送任何数据。** 规则、配置和日志都是本地文件。Sluice 自身只连接你的隧道（健康检查会通过隧道访问一个常用网站）、你平常使用的 DNS 服务器，以及大约每天一次访问 GitHub 检查新版本（可以关闭）。
- **请在你有权使用的地方使用。** 只连接你有权使用的服务器和网络。

## 安装

| 系统 | 文件 | 说明（英文） |
|---|---|---|
| Windows 10 / 11，x64 | `Sluice-Setup-<版本>-x64.exe`（已包含 .NET） | [docs/windows/INSTALL.md](docs/windows/INSTALL.md) |
| Ubuntu 24.04 LTS 及以上，x86-64 | `sluice_<版本>_amd64.deb` | [docs/linux/INSTALL.md](docs/linux/INSTALL.md) |
| 其他 Linux，x86-64（Debian、Ubuntu 22.04 及更早、Fedora、Arch 等） | `sluice-<版本>-linux-x64.tar.gz` | [docs/linux/INSTALL.md](docs/linux/INSTALL.md) |

在 Ubuntu 上请用 `sudo apt install ./sluice_<版本>_amd64.deb` 安装（注意 `./`，不要用 `dpkg -i`），这样 apt 会一并安装
.NET 运行时。tar.gz 中的 `sudo ./install.sh` 会安装 .NET、nftables 等依赖。1.0.0 的 Windows 安装包尚未签名，SmartScreen
可能会提示警告。每个文件旁都有 `.sha256`，可用于校验下载。

## 快速上手

1. **安装** Windows 或 Linux 版本。
2. **添加隧道：** 粘贴分享链接或订阅，或填写 SSH / SOCKS 服务器。
3. **添加分流规则：** 选择要走隧道的应用。
4. **开始接管。** 连接页面会显示每个连接以及命中的规则。

详细步骤见 [docs/QUICKSTART.md](docs/QUICKSTART.md)（英文）。

## 更多文档

其余文档目前只有英文：各平台状态 [docs/STATUS.md](docs/STATUS.md)、架构 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)、
构建与参与开发 [README.md](README.md) 和 [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md)。

## 许可证

Sluice 以 [GNU GPL v3](LICENSE) 发布。随附组件及其许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
