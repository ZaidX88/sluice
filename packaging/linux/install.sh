#!/bin/sh
# Installs Sluice from this folder and everything it needs.
#
#   sudo ./install.sh                 install (or update)
#   sudo ./install.sh --check         only report what is missing; change nothing
#
# What it does:
#   1. installs missing system packages with your package manager (apt, dnf, pacman or zypper):
#      the .NET 10 runtime, nftables, libcap (setcap), X11 / font libraries, notify-send
#      (.NET falls back to Microsoft's official installer where the distribution has no package)
#   2. downloads sing-box (encrypted tunnels) from GitHub and verifies its checksum; offline, put
#      sing-box-1.14.4-linux-amd64.tar.gz next to this script and it is used instead
#   3. copies Sluice to /opt/sluice, adds "sluice" / "sluice-cli" commands and a menu entry
#   4. grants the capture rights (setcap) to Sluice's launcher, so Sluice does not need to run as root
# Undo with: sudo /opt/sluice/uninstall.sh
set -eu

DEST=/opt/sluice
DOTNET_CHANNEL=10.0
SINGBOX_VERSION=1.14.4
SINGBOX_SHA256=699a1b510aa4396b2176d32d1181920399ebf1e267835da6f3b598d0f7c24968   # linux-amd64
SINGBOX_ASSET="sing-box-$SINGBOX_VERSION-linux-amd64.tar.gz"
SINGBOX_URL="https://github.com/SagerNet/sing-box/releases/download/v$SINGBOX_VERSION/$SINGBOX_ASSET"
CAPS="cap_net_admin,cap_setgid,cap_sys_ptrace,cap_dac_read_search+ep"
# The oldest glibc the launcher runs on: package-linux.sh writes the version it was built against here (#242). Empty in
# the source tree, where nothing is checked.
GLIBC_MIN=

CHECK_ONLY=0
[ "${1:-}" = "--check" ] && CHECK_ONLY=1

say()  { printf '%s\n' "$*"; }
step() { printf '\n== %s\n' "$*"; }
warn() { printf 'WARNING: %s\n' "$*" >&2; }
die()  { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

if [ "$(id -u)" -ne 0 ] && [ "$CHECK_ONLY" -eq 0 ]; then
    die "run this with sudo:  sudo ./install.sh"
fi
case "$(uname -m)" in
    x86_64|amd64) ;;
    *) die "this package is for 64-bit Intel/AMD (x86_64); this computer is $(uname -m)" ;;
esac

# This system's glibc version (e.g. 2.31), or nothing when it can't be told (another C library).
system_glibc() {
    v=$(getconf GNU_LIBC_VERSION 2>/dev/null | sed -n 's/^glibc \([0-9][0-9.]*\).*/\1/p')
    [ -n "$v" ] || v=$(ldd --version 2>/dev/null | head -n 1 | sed -n 's/.* \([0-9][0-9]*\.[0-9][0-9.]*\)$/\1/p')
    echo "$v"
}
# Version $1 is older than $2 (numbers separated by dots).
version_lt() {
    awk -v a="$1" -v b="$2" 'BEGIN { n = split(a, x, "."); m = split(b, y, "."); if (m > n) n = m
        for (i = 1; i <= n; i++) { if (x[i] + 0 < y[i] + 0) exit 0; if (x[i] + 0 > y[i] + 0) exit 1 }
        exit 1 }'
}
# Before anything changes: on an older glibc the launcher can't start at all.
if [ -n "$GLIBC_MIN" ]; then
    have=$(system_glibc)
    if [ -z "$have" ]; then
        warn "couldn't tell this system's glibc version; Sluice needs glibc $GLIBC_MIN or later"
    elif version_lt "$have" "$GLIBC_MIN"; then
        die "Sluice needs glibc $GLIBC_MIN or later; this system has $have. Nothing was changed."
    fi
fi

HERE=$(cd "$(dirname "$0")" && pwd)
[ -f "$HERE/app/Sluice.Desktop" ] && [ -f "$HERE/app/sluice" ] || die "app/Sluice.Desktop not found next to install.sh; run it from the unpacked Sluice folder"

# ---------------------------------------------------------------- package manager

PM=""
if   command -v apt-get >/dev/null 2>&1; then PM=apt
elif command -v dnf     >/dev/null 2>&1; then PM=dnf
elif command -v yum     >/dev/null 2>&1; then PM=yum
elif command -v pacman  >/dev/null 2>&1; then PM=pacman
elif command -v zypper  >/dev/null 2>&1; then PM=zypper
fi

APT_UPDATED=0
pkg_install() {   # names of packages for $PM
    [ $# -eq 0 ] && return 0
    say "Installing: $*"
    case "$PM" in
        apt)    if [ "$APT_UPDATED" -eq 0 ]; then DEBIAN_FRONTEND=noninteractive apt-get update -q || true; APT_UPDATED=1; fi
                DEBIAN_FRONTEND=noninteractive apt-get install -y -q "$@" ;;
        dnf)    dnf install -y -q "$@" ;;
        yum)    yum install -y -q "$@" ;;
        pacman) pacman -S --needed --noconfirm "$@" ;;
        zypper) zypper --non-interactive install --no-recommends "$@" ;;
        *)      return 1 ;;
    esac
}

# Package that provides each requirement, per package manager.
pkg_name() {   # requirement
    case "$PM:$1" in
        apt:nft)        echo nftables ;;      dnf:nft|yum:nft|pacman:nft|zypper:nft) echo nftables ;;
        apt:setcap)     echo libcap2-bin ;;   dnf:setcap|yum:setcap|pacman:setcap)  echo libcap ;;
        zypper:setcap)  echo libcap-progs ;;
        apt:libX11)     echo libx11-6 ;;      dnf:libX11|yum:libX11) echo libX11 ;;  pacman:libX11) echo libx11 ;;  zypper:libX11) echo libX11-6 ;;
        apt:libICE)     echo libice6 ;;       dnf:libICE|yum:libICE) echo libICE ;;  pacman:libICE) echo libice ;;  zypper:libICE) echo libICE6 ;;
        apt:libSM)      echo libsm6 ;;        dnf:libSM|yum:libSM)   echo libSM ;;   pacman:libSM)  echo libsm ;;   zypper:libSM)  echo libSM6 ;;
        apt:fontconfig) echo libfontconfig1 ;; *:fontconfig) echo fontconfig ;;
        apt:notify)     echo libnotify-bin ;; dnf:notify|yum:notify|pacman:notify) echo libnotify ;; zypper:notify) echo libnotify-tools ;;
        apt:curl|dnf:curl|yum:curl|pacman:curl|zypper:curl) echo curl ;;
        apt:certs|dnf:certs|yum:certs|pacman:certs|zypper:certs) echo ca-certificates ;;
        apt:dotnet|dnf:dotnet|yum:dotnet) echo dotnet-runtime-$DOTNET_CHANNEL ;;
        pacman:dotnet)  echo dotnet-runtime ;;
        *) echo "" ;;
    esac
}

has_lib() { ldconfig -p 2>/dev/null | grep -q "$1"; }

# ---------------------------------------------------------------- 1. system packages

step "Checking system packages${PM:+ ($PM)}"
missing=""
command -v nft    >/dev/null 2>&1 || missing="$missing nft"
command -v setcap >/dev/null 2>&1 || [ -x /usr/sbin/setcap ] || [ -x /sbin/setcap ] || missing="$missing setcap"
has_lib libX11.so.6       || missing="$missing libX11"
has_lib libICE.so.6       || missing="$missing libICE"
has_lib libSM.so.6        || missing="$missing libSM"
has_lib libfontconfig.so.1 || missing="$missing fontconfig"
command -v notify-send >/dev/null 2>&1 || missing="$missing notify"
command -v curl   >/dev/null 2>&1 || missing="$missing curl"
[ -d /etc/ssl/certs ] || [ -d /etc/pki/tls/certs ] || missing="$missing certs"

if [ -z "$missing" ]; then
    say "All present."
elif [ "$CHECK_ONLY" -eq 1 ]; then
    say "Missing:$missing"
elif [ -z "$PM" ]; then
    warn "no supported package manager found (apt, dnf, yum, pacman, zypper). Install these yourself:$missing"
else
    pkgs=""
    for r in $missing; do p=$(pkg_name "$r"); [ -n "$p" ] && pkgs="$pkgs $p"; done
    # shellcheck disable=SC2086
    if ! pkg_install $pkgs; then
        # pacman installs only against an up-to-date system (Arch supports no partial upgrades), and upgrading the whole
        # system is the user's call, not install.sh's. Its own error lines above say why; nothing was changed yet.
        [ "$PM" = pacman ] && die "pacman couldn't install the packages Sluice needs:$pkgs
Run  sudo pacman -Syu  then run install.sh again. Nothing was changed."
        warn "some packages failed to install:$pkgs"
    fi
fi

# ---------------------------------------------------------------- .NET 10 runtime

# The first line of an /etc/dotnet/install_location* file, without trailing blanks.
location_file() { head -n 1 "$1" 2>/dev/null | tr -d '\r' | sed 's/[[:space:]]*$//'; }

# Where an app like Sluice finds .NET: install_location_x64, then install_location, then /usr/share/dotnet.
host_location() {
    for f in /etc/dotnet/install_location_x64 /etc/dotnet/install_location; do
        l=$(location_file "$f"); [ -n "$l" ] && { echo "$l"; return; }
    done
    echo /usr/share/dotnet
}

# $1 and every folder above it are owned by root and not writable by group or others.
up_root_only() {
    d=$1
    while :; do
        [ "$(stat -L -c %u "$d" 2>/dev/null)" = 0 ] || return 1
        [ $(( 0$(stat -L -c %a "$d") & 022 )) -eq 0 ] || return 1
        [ "$d" = / ] && return 0
        d=$(dirname "$d")
    done
}

# Every link in folder $1 leads to a file or folder inside it that root alone can change (distribution packages link
# between their own files; the launcher refuses any other link).
links_inside() {
    targets=$(find "$1" -type l -exec readlink -e -- {} + 2>/dev/null) || return 1   # a dangling link fails too
    [ -z "$targets" ] && return 0
    printf '%s\n' "$targets" | awk -v p="$1/" 'index($0, p) != 1 { bad = 1 } END { exit bad }' || return 1
    printf '%s\n' "$targets" | tr '\n' '\0' | xargs -0 stat -c '%u %a' |
        awk '$1 != 0 || int(substr($2, length($2) - 1, 1)) % 4 >= 2 || int(substr($2, length($2), 1)) % 4 >= 2 { bad = 1 } END { exit bad }'
}

# Root alone can change the .NET folder $1: it, the folders above it (also through links) and everything in it, and
# its links stay inside it. Sluice's launcher checks the same and refuses to start the app with any other runtime.
root_only() {
    real=$(readlink -f "$1" 2>/dev/null) && [ -d "$real" ] && up_root_only "$1" && up_root_only "$real" &&
        [ -z "$(find "$real" ! -type l \( ! -user root -o -perm -g+w -o -perm -o+w \) -print -quit 2>/dev/null)" ] &&
        links_inside "$real"
}

# A .NET with the runtime Sluice needs, in a folder root alone can change.
dotnet_root_with_runtime() {
    for root in "$(location_file /etc/dotnet/install_location_x64)" "$(location_file /etc/dotnet/install_location)" \
                /usr/share/dotnet /usr/lib/dotnet /usr/lib64/dotnet /opt/dotnet \
                "$(dirname "$(readlink -f "$(command -v dotnet 2>/dev/null || echo /nonexistent)")")"; do
        [ -n "$root" ] && ls -d "$root"/shared/Microsoft.NETCore.App/$DOTNET_CHANNEL.* >/dev/null 2>&1 || continue
        if root_only "$root"; then echo "$root"; return 0; fi
        say "Not using the .NET in $root: users other than root can change it, or it links to files outside it" >&2
    done
    return 1
}

step "Checking the .NET $DOTNET_CHANNEL runtime"
if root=$(dotnet_root_with_runtime); then
    say "Found in $root"
elif [ "$CHECK_ONLY" -eq 1 ]; then
    say "Missing: .NET $DOTNET_CHANNEL runtime"
else
    p=$(pkg_name dotnet)
    if [ -n "$p" ]; then pkg_install "$p" || say "No $p package here; using Microsoft's installer instead."; fi
    if ! root=$(dotnet_root_with_runtime); then
        if [ -e /usr/share/dotnet ] && ! root_only /usr/share/dotnet; then
            die "/usr/share/dotnet can be changed by users other than root. Make it root's (sudo chown -R root:root /usr/share/dotnet; sudo chmod -R go-w /usr/share/dotnet) or remove it, then run install.sh again"
        fi
        say "Installing .NET $DOTNET_CHANNEL with Microsoft's official script (dot.net/v1/dotnet-install.sh)"
        tmp=$(mktemp -d)
        curl -fsSL --retry 3 https://dot.net/v1/dotnet-install.sh -o "$tmp/dotnet-install.sh" \
            || die "could not download the .NET installer; check the internet connection and run install.sh again"
        bash "$tmp/dotnet-install.sh" --channel "$DOTNET_CHANNEL" --runtime dotnet --install-dir /usr/share/dotnet \
            || die "the .NET installer failed"
        rm -rf "$tmp"
        ln -sf /usr/share/dotnet/dotnet /usr/local/bin/dotnet
        root=$(dotnet_root_with_runtime) || die ".NET $DOTNET_CHANNEL is still not found after installing"
    fi
    say ".NET $DOTNET_CHANNEL runtime: $root"
fi
# Sluice's launcher doesn't pass DOTNET_ROOT on, so Sluice finds .NET through /etc/dotnet: make that lead to the
# runtime chosen above, and make sure root alone can change it (the launcher checks the same).
if [ "$CHECK_ONLY" -eq 0 ] && [ -n "${root:-}" ]; then
    if [ "$(host_location)" != "$root" ]; then
        mkdir -p /etc/dotnet
        echo "$root" > /etc/dotnet/install_location_x64
        say "Registered $root in /etc/dotnet/install_location_x64"
    fi
    for f in /etc/dotnet /etc/dotnet/install_location /etc/dotnet/install_location_x64; do
        if [ -e "$f" ]; then chown root:root "$f"; chmod go-w "$f"; fi
    done
fi

# ---------------------------------------------------------------- 2. sing-box

step "Getting sing-box $SINGBOX_VERSION"
SINGBOX_TGZ=""
if [ "$CHECK_ONLY" -eq 1 ]; then
    # In the order the install uses them: the file next to this script first.
    if [ -f "$HERE/$SINGBOX_ASSET" ]; then
        if echo "$SINGBOX_SHA256  $HERE/$SINGBOX_ASSET" | sha256sum -c - >/dev/null 2>&1; then
            say "$SINGBOX_ASSET from this folder will be used (SHA-256 checked)."
        else
            say "$SINGBOX_ASSET in this folder doesn't match the official release; the install would stop. Replace it."
        fi
    elif [ -x "$DEST/sing-box" ] && "$DEST/sing-box" version 2>/dev/null | grep -q "$SINGBOX_VERSION"; then say "Installed."
    else say "Not installed yet (will be downloaded)."; fi
else
    work=$(mktemp -d)
    if [ -f "$HERE/$SINGBOX_ASSET" ]; then
        SINGBOX_TGZ="$HERE/$SINGBOX_ASSET"; say "Using $SINGBOX_ASSET from this folder"
    elif [ -x "$DEST/sing-box" ] && "$DEST/sing-box" version 2>/dev/null | grep -q "$SINGBOX_VERSION"; then
        cp "$DEST/sing-box" "$work/sing-box.keep"; say "Already installed; keeping it"
    elif curl -fsSL --retry 3 --connect-timeout 20 -o "$work/$SINGBOX_ASSET" "$SINGBOX_URL"; then
        SINGBOX_TGZ="$work/$SINGBOX_ASSET"
    else
        warn "could not download sing-box from GitHub. Sluice still works with SSH, SOCKS and HTTP tunnels;"
        warn "for VLESS/VMess/Trojan/Shadowsocks/Hysteria2/TUIC, download $SINGBOX_URL"
        warn "elsewhere, put it next to install.sh and run install.sh again."
    fi
    if [ -n "$SINGBOX_TGZ" ]; then
        echo "$SINGBOX_SHA256  $SINGBOX_TGZ" | sha256sum -c - >/dev/null 2>&1 || die "sing-box checksum mismatch: $SINGBOX_TGZ is not the official release"
        # Each step on its own: set -e doesn't stop a failing command inside an && list.
        tar -xzf "$SINGBOX_TGZ" -C "$work" || die "could not unpack $SINGBOX_TGZ. Sluice wasn't installed or updated."
        cp "$work"/sing-box-*/sing-box "$work/sing-box.keep" || die "sing-box is missing from $SINGBOX_TGZ. Sluice wasn't installed or updated."
        cp "$work"/sing-box-*/LICENSE "$work/sing-box-LICENSE.txt" || die "LICENSE is missing from $SINGBOX_TGZ. Sluice wasn't installed or updated."
        say "sing-box verified (SHA-256)"
    fi
fi

# ---------------------------------------------------------------- 3. install Sluice

if [ "$CHECK_ONLY" -eq 1 ]; then
    say; say "Check finished; nothing was changed."; exit 0
fi

step "Installing Sluice to $DEST"
rm -rf "$DEST"
mkdir -p "$DEST"
cp -a "$HERE/app/." "$DEST/"
cp "$HERE/uninstall.sh" "$HERE/README.txt" "$DEST/"
[ -f "$work/sing-box.keep" ] && cp "$work/sing-box.keep" "$DEST/sing-box"
[ -f "$work/sing-box-LICENSE.txt" ] && cp "$work/sing-box-LICENSE.txt" "$DEST/"
rm -rf "$work"
# The launcher gets capabilities below and refuses to run unless everything here is owned by root and not writable
# by others.
chown -R root:root "$DEST"
find "$DEST" -type d -exec chmod 755 {} +
find "$DEST" -type f -exec chmod 644 {} +
chmod 755 "$DEST/sluice" "$DEST/Sluice.Desktop" "$DEST/Sluice.Cli" "$DEST/uninstall.sh"
[ -f "$DEST/sing-box" ] && chmod 755 "$DEST/sing-box"

# Both commands go through the launcher; it starts Sluice.Cli when called "sluice-cli".
ln -sf "$DEST/sluice" /usr/local/bin/sluice
ln -sf "$DEST/sluice" /usr/local/bin/sluice-cli
mkdir -p /usr/share/icons/hicolor/256x256/apps /usr/share/applications
install -m 644 "$HERE/sluice.png" /usr/share/icons/hicolor/256x256/apps/sluice.png
install -m 644 "$HERE/sluice.desktop" /usr/share/applications/sluice.desktop
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q /usr/share/applications 2>/dev/null || true

# ---------------------------------------------------------------- 4. capture rights

#   cap_net_admin        nftables rules and the NFQUEUE netlink socket
#   cap_setgid           Sluice's private network group (its own traffic is never captured)
#   cap_sys_ptrace,
#   cap_dac_read_search  see which app (of any user) owns a connection, for rules by application
# Only the launcher gets them; it passes them on to the app it starts. The apps themselves carry none.
step "Granting capture rights"
SETCAP=$(command -v setcap || ls /usr/sbin/setcap /sbin/setcap 2>/dev/null | head -1 || true)
if [ -n "$SETCAP" ]; then
    "$SETCAP" "$CAPS" "$DEST/sluice"
    "$SETCAP" -r "$DEST/Sluice.Desktop" 2>/dev/null || true
    "$SETCAP" -r "$DEST/Sluice.Cli" 2>/dev/null || true
    say "Done (setcap)."
else
    warn "setcap is not available; capture will need: sudo sluice"
fi

# ---------------------------------------------------------------- final check

step "Checking the installation"
# Only the command-line version is started here; it doesn't load the desktop app's X11 and font libraries.
if /usr/local/bin/sluice-cli --help >/dev/null 2>&1; then say "The command-line version starts."; else warn "Sluice did not start: run sluice-cli --help to see why"; fi
libs=""
has_lib libX11.so.6        || libs="$libs libX11.so.6"
has_lib libICE.so.6        || libs="$libs libICE.so.6"
has_lib libSM.so.6         || libs="$libs libSM.so.6"
has_lib libfontconfig.so.1 || libs="$libs libfontconfig.so.1"
[ -z "$libs" ] || warn "the desktop app won't start until these libraries are installed:$libs"
command -v nft >/dev/null 2>&1 || warn "nftables is missing: capturing traffic will not work until it is installed"
[ -f "$DEST/sing-box" ] || warn "sing-box is missing: only SSH, SOCKS and HTTP tunnels work"

say
say "Done. Start Sluice from the applications menu, or run: sluice"
