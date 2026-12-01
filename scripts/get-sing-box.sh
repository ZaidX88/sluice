#!/bin/bash
# Downloads the pinned sing-box release for Linux (used by Sluice's encrypted tunnels and fast SSH client)
# into lib/sing-box-linux-amd64 and verifies it against the SHA-256 GitHub publishes. sing-box is GPL-3.0.
# An interrupted download is resumed on the next run; a complete file that fails the check is removed, so the next
# run downloads it again.
set -euo pipefail
VERSION=1.14.4
SHA256=699a1b510aa4396b2176d32d1181920399ebf1e267835da6f3b598d0f7c24968   # sing-box-1.14.4-linux-amd64.tar.gz
ASSET=sing-box-$VERSION-linux-amd64.tar.gz
URL=https://github.com/SagerNet/sing-box/releases/download/v$VERSION/$ASSET
DEST=$(cd "$(dirname "$0")/.." && pwd)/lib/sing-box-linux-amd64
FILE=$DEST/$ASSET
verified() { echo "$SHA256  $FILE" | sha256sum -c --status - >/dev/null 2>&1; }
mkdir -p "$DEST"
if ! verified; then
    if ! curl -fL --retry 5 -C - -o "$FILE" "$URL"; then
        echo "The download failed or was interrupted; run this script again to resume it." >&2
        exit 1
    fi
    if ! verified; then
        rm -f "$FILE"
        echo "$ASSET doesn't match the official release (SHA-256), so it was removed; run this script again." >&2
        exit 1
    fi
fi
echo "$FILE: OK"
