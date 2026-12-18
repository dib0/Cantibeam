#!/usr/bin/env bash
# Sets the version and the checksum of the Linux build in the AUR and Flatpak files, for a release.
# Usage: packaging/update-packages.sh <version> <cantibeam-VERSION-linux-x64.tar.gz> [release date, YYYY-MM-DD]
# The tarball is the one attached to the GitHub release V<version> (build/publish-linux.sh makes it).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
version="${1:?version, such as 2027.3}"
tarball="${2:?the Linux tarball}"
date="${3:-$(date +%F)}"
case "$version" in *[!0-9.]*|'') echo "The version should be numbers and dots: $version" >&2; exit 1 ;; esac
[ -f "$tarball" ] || { echo "No such file: $tarball" >&2; exit 1; }
sum="$(sha256sum "$tarball" | cut -d' ' -f1)"

pkgbuild="$here/aur/PKGBUILD"
sed -i -e "s/^pkgver=.*/pkgver=$version/" -e "s/^pkgrel=.*/pkgrel=1/" -e "s/^sha256sums=.*/sha256sums=('$sum')/" "$pkgbuild"

manifest="$here/flatpak/io.github.dib0.Cantibeam.yml"
url="https://github.com/dib0/Cantibeam/releases/download/V$version/cantibeam-$version-linux-x64.tar.gz"
# The Cantibeam source is the only one whose URL is on the Cantibeam release page; its sha256 is the line after it.
awk -v url="$url" -v sum="$sum" '
  /releases\/download\/[vV][^\/]*\/cantibeam-.*-linux-x64\.tar\.gz/ { sub(/url: .*/, "url: " url); print; fix = 1; next }
  fix && /sha256:/ { sub(/sha256: .*/, "sha256: " sum); fix = 0 }
  { print }' "$manifest" > "$manifest.new" && mv "$manifest.new" "$manifest"

metainfo="$here/flatpak/io.github.dib0.Cantibeam.metainfo.xml"
if ! grep -q "<release version=\"$version\"" "$metainfo"; then
  sed -i "s|  <releases>|  <releases>\n    <release version=\"$version\" date=\"$date\" />|" "$metainfo"
fi

echo "Version $version, sha256 $sum"
echo "AUR: run 'makepkg --printsrcinfo > .SRCINFO' in packaging/aur on Arch Linux, then push PKGBUILD and .SRCINFO to the AUR."
