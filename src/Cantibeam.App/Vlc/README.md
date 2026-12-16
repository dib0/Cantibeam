# VLC DirectShow plugin

`libdshow_plugin.dll` lets VLC open cameras and capture cards on Windows (camera backgrounds in themes).
The VideoLAN.LibVLC.Windows NuGet package leaves it out, so it is added here and copied to
`libvlc/win-x64/plugins/access` at build and publish.

- Source: the official VLC 3.0.24 win64 zip, `vlc-3.0.24/plugins/access/libdshow_plugin.dll`
  (https://download.videolan.org/pub/videolan/vlc/3.0.24/win64/vlc-3.0.24-win64.zip,
  zip SHA-256 fcf30850371ad10c9373cc4f0f4501e7dee49e3e9ae9f20c72fb2661a1ca6323, as published by VideoLAN).
- DLL SHA-256: a12ca9d27e988d7321fb380b32ffcbc0645d97471c000375e5e2dfe2d66d2992, Authenticode-signed by VideoLAN.
- Licence: LGPL-2.1-or-later, like the rest of libVLC.

When VideoLAN.LibVLC.Windows is updated, replace this file with the one from the same VLC version.
