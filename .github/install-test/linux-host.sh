#!/bin/bash
# Release install test on the Ubuntu runner itself (#292), where nftables works (containers can't load it):
#
#   .github/install-test/linux-host.sh <version> <dir with the packages> <install-test.sluice> <output dir>
#
# Run as the runner's normal user with sudo. Installs the .deb, renders the app's pages under Xvfb, captures curl
# through a local SOCKS5 test tunnel with the installed launcher's capture rights (not as root), then purges.
# Every check is reported; the script fails at the end when any failed.
set -u
VERSION=$1; DIST=$(realpath "$2"); PROFILE=$(realpath "$3"); OUT=$(realpath -m "$4")
HERE=$(dirname "$(realpath "$0")")
FAILED=()
check() { if eval "$2" >/dev/null 2>&1; then echo "  ok    $1"; else echo "  FAIL  $1"; FAILED+=("$1"); fi; }
step() { printf '\n== %s\n' "$*"; }
mkdir -p "$OUT"
DEB="$DIST/sluice_${VERSION}_amd64.deb"

step "Install"
# The runner image ships a .NET SDK in /usr/share/dotnet that the runner's user can change; the launcher rightly refuses
# such a runtime. Remove it so the .deb is tested as on a clean system: with Ubuntu's dotnet-runtime-10.0.
sudo rm -rf /usr/share/dotnet /etc/dotnet
# The hosted image also lets its user write to /opt; the launcher refuses to run below a folder others can change, as
# it should. On a normal system /opt is root's, 755.
sudo chown root:root /opt && sudo chmod 755 /opt
sudo apt-get update -q
check "apt installs the .deb with its dependencies" "sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -q '$DEB' >&2"
check "the launcher has its capture rights" "getcap /opt/sluice/sluice | grep -q cap_net_admin"
OUT_V=$(sluice-cli --version 2>&1); echo "  sluice-cli --version: $OUT_V"
check "sluice-cli --version prints $VERSION" "[[ '$OUT_V' == 'Sluice $VERSION'* ]]"

step "The app renders its pages (--screenshot, under Xvfb)"
sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -q xvfb xauth >/dev/null
timeout 180 xvfb-run -a sluice --screenshot "$OUT/screenshots" > "$OUT/screenshot.log" 2>&1; RC=$?
check "sluice --screenshot exits with 0 (exit code $RC)" "[ $RC -eq 0 ]"
check "screenshots written" "ls '$OUT'/screenshots/*.png"

step "Capture: curl through the SOCKS5 test tunnel (launcher's capture rights, no root)"
python3 -u "$HERE/../../scripts/linux/test-socks5.py" 1080 > "$OUT/socks.log" 2>&1 & SOCKS=$!
sluice-cli "$PROFILE" --intercept --socks 127.0.0.1:10808 --log debug --duration 40 > "$OUT/cli.log" 2>&1 & CLI=$!
for _ in $(seq 30); do grep -q 'interception ON' "$OUT/cli.log" 2>/dev/null && break; kill -0 $CLI 2>/dev/null || break; sleep 1; done
check "capture started" "grep -q 'interception ON' '$OUT/cli.log'"
check "Sluice's nftables table is in place" "sudo nft list table inet sluice"
sleep 3
CODE=$(curl -sS -m 20 -o /dev/null -w '%{http_code}' https://example.com/ 2>&1)
check "curl https://example.com through the tunnel (http $CODE)" "[[ '$CODE' =~ ^[23][0-9][0-9]$ ]]"
wait $CLI; RC=$?
check "the CLI stops cleanly (exit code $RC)" "[ $RC -eq 0 ]"
kill $SOCKS 2>/dev/null; sleep 1
# Public DNS (#363): Sluice looks example.com up through the tunnel and gives the tunnel the address it got; by name
# only when that lookup fails.
ADDR=$(sed -n 's/.*example\.com resolved by .* to \([0-9a-fA-F.:]*\).*/\1/p' "$OUT/cli.log" | head -1)
check "the tunnel got curl's connection (SOCKS CONNECT ${ADDR:-example.com}:443)" "grep -qF 'SOCKS CONNECT ${ADDR:-example.com}:443' '$OUT/socks.log'"
check "the nftables table is gone after stop" "! sudo nft list table inet sluice"
CODE=$(curl -sS -m 20 -o /dev/null -w '%{http_code}' https://example.com/ 2>&1)
check "after capture, curl works directly (http $CODE)" "[[ '$CODE' =~ ^[23][0-9][0-9]$ ]]"

step "Remove"
check "apt purges sluice" "sudo DEBIAN_FRONTEND=noninteractive apt-get purge -y -q sluice >&2"
check "/opt/sluice is gone" "! test -e /opt/sluice"
check "the commands are gone" "! test -e /usr/bin/sluice && ! test -e /usr/bin/sluice-cli"

echo
if [ ${#FAILED[@]} -gt 0 ]; then echo "${#FAILED[@]} check(s) failed:"; printf '  - %s\n' "${FAILED[@]}"; exit 1; fi
echo "All checks passed."
