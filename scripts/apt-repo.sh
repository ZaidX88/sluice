#!/bin/bash
# Builds Sluice's signed apt repository (published by .github/workflows/pages.yml at <site>/apt/):
#
#   scripts/apt-repo.sh <output dir> [<folder with .deb files>]
#
# Without a folder it takes the .deb of each of the latest $KEEP published releases (not drafts or pre-releases) from
# GitHub and checks it against the release's .sha256. The repository has one suite, "stable", one component, "main",
# for amd64. It is signed with the armored private key in $APT_SIGNING_KEY (an Actions secret); the public key goes
# next to it as sluice-archive-keyring.gpg (binary, for signed-by) and sluice-archive-keyring.asc.
#
# Users (Ubuntu 24.04 or later, like the .deb):
#   sudo install -d -m 0755 /etc/apt/keyrings
#   curl -fsSL <site>/apt/sluice-archive-keyring.gpg | sudo tee /etc/apt/keyrings/sluice-archive-keyring.gpg >/dev/null
#   echo "deb [arch=amd64 signed-by=/etc/apt/keyrings/sluice-archive-keyring.gpg] <site>/apt stable main" |
#     sudo tee /etc/apt/sources.list.d/sluice.list
#   sudo apt update && sudo apt install sluice
set -euo pipefail

OUT=$1
DEBS=${2:-}
KEEP=${KEEP:-3}
REPO=${GITHUB_REPOSITORY:-ZaidX88/sluice}

die() { printf 'apt-repo: %s\n' "$*" >&2; exit 1; }
[ -n "${APT_SIGNING_KEY:-}" ] || die "APT_SIGNING_KEY is empty: no key to sign the repository with"
command -v apt-ftparchive >/dev/null || die "apt-ftparchive is missing (package apt-utils)"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
pool="$OUT/pool/main/s/sluice"
mkdir -p "$pool"

if [ -n "$DEBS" ]; then
    cp "$DEBS"/*.deb "$pool/"
else
    # Newest first; gh lists drafts and pre-releases too, so they are filtered out here.
    tags=$(gh api "repos/$REPO/releases?per_page=30" \
        --jq '[.[] | select(.draft == false and .prerelease == false)][] | .tag_name' | head -n "$KEEP")
    [ -n "$tags" ] || die "no published release found in $REPO"
    for tag in $tags; do
        v=${tag#v}
        deb="sluice_${v}_amd64.deb"
        if ! gh release download "$tag" --repo "$REPO" --dir "$work" --pattern "$deb" --pattern "$deb.sha256" --clobber; then
            echo "apt-repo: $tag has no $deb; skipped" >&2
            continue
        fi
        (cd "$work" && sha256sum -c "$deb.sha256") || die "$deb doesn't match its .sha256"
        mv "$work/$deb" "$pool/"
    done
fi
ls "$pool"/*.deb >/dev/null 2>&1 || die "no .deb to publish"

# Index and release files. Paths in Packages are relative to the repository root ($OUT).
dist="$OUT/dists/stable"
mkdir -p "$dist/main/binary-amd64"
(cd "$OUT" && apt-ftparchive packages pool) > "$dist/main/binary-amd64/Packages"
gzip -9nkf "$dist/main/binary-amd64/Packages"
apt-ftparchive \
    -o APT::FTPArchive::Release::Origin=Sluice \
    -o APT::FTPArchive::Release::Label=Sluice \
    -o APT::FTPArchive::Release::Suite=stable \
    -o APT::FTPArchive::Release::Codename=stable \
    -o APT::FTPArchive::Release::Architectures=amd64 \
    -o APT::FTPArchive::Release::Components=main \
    -o "APT::FTPArchive::Release::Description=Sluice, rule-based tunnelling client" \
    release "$dist" > "$work/Release"
mv "$work/Release" "$dist/Release"

# Signing, in a keyring of its own that is thrown away afterwards.
export GNUPGHOME="$work/gnupg"
mkdir -m 700 "$GNUPGHOME"
printf '%s\n' "$APT_SIGNING_KEY" | gpg --batch --quiet --import
fpr=$(gpg --batch --with-colons --list-secret-keys | awk -F: '$1 == "fpr" { print $10; exit }')
[ -n "$fpr" ] || die "APT_SIGNING_KEY holds no secret key"
gpg --batch --yes --local-user "$fpr" --clearsign -o "$dist/InRelease" "$dist/Release"
gpg --batch --yes --local-user "$fpr" --armor --detach-sign -o "$dist/Release.gpg" "$dist/Release"
gpg --batch --export "$fpr" > "$OUT/sluice-archive-keyring.gpg"
gpg --batch --armor --export "$fpr" > "$OUT/sluice-archive-keyring.asc"

echo "apt-repo: $(ls "$pool" | wc -l) package(s) in $OUT, signed by $fpr"
