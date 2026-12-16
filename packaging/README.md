# Linux packages

Two packages are made from the Linux build (`build/publish-linux.sh`) that is attached to each GitHub release:

- `aur/PKGBUILD`: **cantibeam-bin** for Arch Linux and its derivatives, through the AUR. It uses the system's VLC.
- `flatpak/io.github.dib0.Cantibeam.yml`: a Flatpak, for example for Flathub. It builds libVLC 3.0.21 itself and uses
  the runtime's full FFmpeg extension for video.

`linux/cantibeam-mime.xml` registers `.cbschedule` files; the tarball, the AUR package and the Flatpak install it.

## For a release

1. Attach `cantibeam-<version>-linux-x64.tar.gz` from CI to the GitHub release `v<version>`.
2. Download that file and run `packaging/update-packages.sh <version> cantibeam-<version>-linux-x64.tar.gz`. It sets
   the version and checksum in the PKGBUILD and the Flatpak manifest, and adds the release to the AppStream file.
   Use the file from the release page: a build made elsewhere has another checksum.
3. AUR: on Arch Linux, in `packaging/aur`, run `makepkg --printsrcinfo > .SRCINFO` and push `PKGBUILD` and
   `.SRCINFO` to `ssh://aur@aur.archlinux.org/cantibeam-bin.git`.
4. Flatpak: `flatpak-builder --user --install --force-clean build-dir packaging/flatpak/io.github.dib0.Cantibeam.yml`
   to try it; for Flathub, submit the manifest with the desktop and metainfo files as described on
   docs.flathub.org.

The **Linux packages** workflow (`.github/workflows/packages.yml`) builds both packages from a fresh build on every
release tag, or by hand from the Actions tab, and keeps the AUR `.SRCINFO` and the `.flatpak` bundle as artifacts.

## Permissions of the Flatpak

The Flatpak may use the network (remote control, lyrics page, portal, NDI, AI services), the home folder (songs,
media and schedules), all devices (cameras, the Stream Deck and screens), X11 and PulseAudio (sound and the
microphone for live captions). MIDI input is not available on Linux yet.
