# AUR package (sluice-bin)

`PKGBUILD` and `sluice-bin.install` for the Arch User Repository. The package repackages the release tar.gz; nothing is
built from source. It matches `install.sh`:

| install.sh | sluice-bin |
|---|---|
| .NET 10, nftables, libcap, X11 and font libraries from the package manager | `depends=` (`libnotify` is optional) |
| sing-box downloaded and checked by SHA-256 | a second `source=`, same version and SHA-256 |
| `/opt/sluice`, root's, nothing writable by others | the same |
| `sluice` / `sluice-cli` in `/usr/local/bin` | in `/usr/bin` |
| `setcap` on the launcher | `post_install` and `post_upgrade` |
| `uninstall.sh` | `pre_remove`: closes Sluice, deletes the `inet sluice` table, removes the capabilities |

Arch's `dotnet-runtime` lives in `/usr/share/dotnet`, where the launcher looks by default, so nothing in `/etc/dotnet`
changes.

## A new release

1. Set `pkgver` (and `pkgrel=1`), and the first `sha256sums` entry from the release's
   `sluice-<version>-linux-x64.tar.gz.sha256`. When `install.sh` pins a new sing-box, change `_singbox` and the second
   entry to its `SINGBOX_SHA256`.
2. On Arch: `makepkg -si`, start Sluice, capture one app through a tunnel, then `sudo pacman -R sluice-bin` and check
   that `sudo nft list tables` shows no `sluice` table and `getcap /opt/sluice/sluice` finds nothing.
3. `makepkg --printsrcinfo > .SRCINFO`, then push `PKGBUILD`, `sluice-bin.install` and `.SRCINFO` to
   `ssh://aur@aur.archlinux.org/sluice-bin.git`.
