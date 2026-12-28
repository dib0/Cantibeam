#!/usr/bin/env bash
# Publishes Cantibeam for Linux as a single self-contained binary and packs it with a
# desktop entry and icon. Usage: build/publish-linux.sh [version] [rid] [folder]
# (rid: linux-x64 or linux-arm64; folder: where the tarball goes, artifacts by default)
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props" | head -1)}"
rid="${2:-linux-x64}"
out="$root/artifacts/publish/$rid"
dest="${3:-$root/artifacts}"
# Through cd, so a Windows path (C:/...) becomes one that tar does not take for another computer.
mkdir -p "$dest" && dest="$(cd "$dest" && pwd)"
pkg="$dest/cantibeam-$version-$rid"

dotnet publish "$root/src/Cantibeam.App/Cantibeam.App.csproj" -c Release -r "$rid" -o "$out" -p:Version="$version"

rm -rf "$pkg" && mkdir -p "$pkg"
install -m 755 "$out/Cantibeam" "$pkg/cantibeam"
install -m 644 "$root/src/Cantibeam.App/Assets/cantibeam.png" "$pkg/cantibeam.png"
install -m 644 "$root/LICENSE" "$pkg/LICENSE"
install -m 644 "$root/README.md" "$pkg/README.md"
install -m 644 "$root/packaging/linux/cantibeam-mime.xml" "$pkg/cantibeam-mime.xml"
cat > "$pkg/cantibeam.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Cantibeam
Comment=Church projection for lyrics, Bible passages and media
Exec=cantibeam %f
Icon=cantibeam
Categories=AudioVideo;Presentation;Office;
MimeType=application/x-cantibeam-schedule;
Terminal=false
StartupWMClass=Cantibeam
DESKTOP
cat > "$pkg/install.sh" <<'INSTALL'
#!/usr/bin/env bash
# Installs Cantibeam for the current user (no root needed).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
install -Dm755 "$here/cantibeam" "$HOME/.local/bin/cantibeam"
install -Dm644 "$here/cantibeam.png" "$HOME/.local/share/icons/hicolor/256x256/apps/cantibeam.png"
install -Dm644 "$here/cantibeam.desktop" "$HOME/.local/share/applications/cantibeam.desktop"
# Desktops may not find a just installed icon by its name (a stale icon cache), so the menu entry gets its full path.
sed -i "s|^Icon=.*|Icon=$HOME/.local/share/icons/hicolor/256x256/apps/cantibeam.png|" "$HOME/.local/share/applications/cantibeam.desktop"
install -Dm644 "$here/cantibeam-mime.xml" "$HOME/.local/share/mime/packages/cantibeam.xml"
command -v update-mime-database >/dev/null && update-mime-database "$HOME/.local/share/mime" || true
command -v update-desktop-database >/dev/null && update-desktop-database "$HOME/.local/share/applications" || true
# A damaged personal font cache can keep Cantibeam from starting at all; rebuild it.
command -v fc-cache >/dev/null && { echo "Rebuilding the font cache..."; fc-cache -f >/dev/null 2>&1; } || true
echo "Installed to ~/.local/bin/cantibeam"
command -v vlc >/dev/null || echo "For video and audio, install VLC as well (for example: sudo apt install vlc)."
INSTALL
chmod 755 "$pkg/install.sh"

tar -C "$dest" -czf "$pkg.tar.gz" "$(basename "$pkg")"
(cd "$dest" && sha256sum "$(basename "$pkg").tar.gz" > "$(basename "$pkg").tar.gz.sha256")
echo "Built $pkg.tar.gz"
