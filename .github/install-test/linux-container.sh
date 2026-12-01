#!/bin/bash
# Release install test in a clean distribution container (#292), as root:
#
#   .github/install-test/linux-container.sh deb|tar|tar-refused <version> <dir with the packages>
#
# deb: apt installs sluice_<version>_amd64.deb with its dependencies from the distribution's archive, then purges it.
# tar: install.sh from sluice-<version>-linux-x64.tar.gz installs everything it needs, then /opt/sluice/uninstall.sh.
# tar-refused: on a glibc older than the launcher needs, install.sh stops with the glibc message and changes nothing.
# Both: the launcher has its capture rights and both commands start. The container needs the capabilities the launcher
# carries (--cap-add NET_ADMIN SYS_PTRACE DAC_READ_SEARCH): a file with capabilities outside the bounding set can't run.
# Every check is reported; the script fails at the end when any failed.
set -u
KIND=$1; SLUICE_VERSION=$2; DIST=$(realpath "$3")
FAILED=()
check() { if eval "$2" >/dev/null 2>&1; then echo "  ok    $1"; else echo "  FAIL  $1"; FAILED+=("$1"); fi; }
step() { printf '\n== %s\n' "$*"; }
export DEBIAN_FRONTEND=noninteractive

echo "== $(. /etc/os-release && echo "$PRETTY_NAME"), package: $KIND"

step "Checksums"
case $KIND in
  deb) PKG="sluice_${SLUICE_VERSION}_amd64.deb" ;;
  tar|tar-refused) PKG="sluice-${SLUICE_VERSION}-linux-x64.tar.gz" ;;
  *) echo "deb, tar or tar-refused" >&2; exit 2 ;;
esac
check "$PKG matches its .sha256" "cd '$DIST' && sha256sum -c '$PKG.sha256'"

if [ "$KIND" = tar-refused ]; then
  step "install.sh on glibc $(getconf GNU_LIBC_VERSION | cut -d' ' -f2), older than the launcher needs"
  WORK=$(mktemp -d)
  tar -xzf "$DIST/$PKG" -C "$WORK"
  sh "$WORK/sluice-linux-x64/install.sh" > "$WORK/install.log" 2>&1; RC=$?
  sed 's/^/  | /' "$WORK/install.log"
  check "install.sh fails (exit code $RC)" "[ $RC -ne 0 ]"
  check "it names the glibc it needs" "grep -q 'Sluice needs glibc .* or later' '$WORK/install.log'"
  check "nothing was installed" "! test -e /opt/sluice && ! test -e /usr/local/bin/sluice"
  echo
  if [ ${#FAILED[@]} -gt 0 ]; then echo "${#FAILED[@]} check(s) failed:"; printf '  - %s\n' "${FAILED[@]}"; exit 1; fi
  echo "All checks passed."; exit 0
fi

step "Install"
if [ "$KIND" = deb ]; then
  apt-get update -q
  check "apt installs the .deb with its dependencies" "apt-get install -y -q '$DIST/$PKG' >&2"
else
  if command -v apt-get >/dev/null; then apt-get update -q && apt-get install -y -q ca-certificates curl >&2; fi
  WORK=$(mktemp -d)
  tar -xzf "$DIST/$PKG" -C "$WORK"
  check "install.sh finishes" "sh '$WORK/sluice-linux-x64/install.sh' >&2"
fi

step "Installed"
check "/opt/sluice/sluice (the launcher)" "test -x /opt/sluice/sluice"
check "Sluice.Desktop and Sluice.Cli" "test -x /opt/sluice/Sluice.Desktop && test -x /opt/sluice/Sluice.Cli"
check "sing-box" "test -x /opt/sluice/sing-box"
check "the launcher has its capture rights" "getcap /opt/sluice/sluice | grep -q cap_net_admin"
check "the menu entry" "test -f /usr/share/applications/sluice.desktop"
OUT=$(sluice-cli --version 2>&1); echo "  sluice-cli --version: $OUT"
check "sluice-cli --version prints $SLUICE_VERSION" "[[ '$OUT' == 'Sluice $SLUICE_VERSION'* ]]"
check "sluice-cli --help" "sluice-cli --help"

step "Remove"
if [ "$KIND" = deb ]; then
  check "apt purges sluice" "apt-get purge -y -q sluice >&2"
  check "the commands are gone" "! test -e /usr/bin/sluice && ! test -e /usr/bin/sluice-cli"
else
  check "uninstall.sh finishes" "sh /opt/sluice/uninstall.sh >&2"
  check "the commands are gone" "! test -e /usr/local/bin/sluice && ! test -e /usr/local/bin/sluice-cli"
fi
check "/opt/sluice is gone" "! test -e /opt/sluice"
check "the menu entry is gone" "! test -e /usr/share/applications/sluice.desktop"

echo
if [ ${#FAILED[@]} -gt 0 ]; then echo "${#FAILED[@]} check(s) failed:"; printf '  - %s\n' "${FAILED[@]}"; exit 1; fi
echo "All checks passed."
