# Cantibeam

[![CI](https://github.com/dib0/Cantibeam/actions/workflows/ci.yml/badge.svg)](https://github.com/dib0/Cantibeam/actions/workflows/ci.yml)

Cantibeam is free, open-source projection software for churches. It displays song lyrics, Bible passages, images and announcements on a projector or second screen during worship services.

Cantibeam is a .NET 10 port of [Quelea](https://github.com/quelea-projection/Quelea), rebuilt for speed, security and a cleaner interface, and it runs on Windows and Linux.

**Are you here to download the latest version? Great! You want one of these:**

- **Windows x64:** `cantibeam-<version>-win-x64-setup.exe` (installer) from the releases page
- **Linux x64:** `cantibeam-<version>-linux-x64.tar.gz` (a single binary, plus `install.sh` for a per-user install)

No Java or .NET runtime is needed: each download contains everything in one executable.

**Problems or suggestions?** Please open an issue. We don't bite!

![Cantibeam main window](docs/screenshot.png)

## Moving from Quelea

Cantibeam can import an existing Quelea installation, and it does not need Java or Quelea to do so:

1. Close Quelea (recommended, so its database is complete on disk).
2. Start Cantibeam. If it finds Quelea on the computer, it offers to import straight away. Otherwise choose **File > Import from Quelea...**.
3. Pick what to bring over: songs (including translations, sequences and per-song themes), themes, Bibles, images and videos, and settings such as your CCLI licence number and your default song and Bible themes.

Quelea's files are only read, never changed. You can import again later: songs imported before are updated, not duplicated.

Quelea schedules (`.qsch`) open directly with **File > Open schedule...** or by dropping them on the schedule.

Cantibeam looks for Quelea in `~/.quelea` (Windows and Linux), and in the Snap and Flatpak locations on Linux.

## Using Cantibeam

The main window has four panels, left to right: **library** (songs, Bible, media), **schedule**, **preview** and **live**.

- Search songs by title, author or any words of the lyrics. Search is full-text, accent-insensitive and matches word prefixes.
- Press **Enter** to add the selected song or Bible passage to the schedule.
- Select a schedule item to preview it, then press **F5** to put it live. The projector window opens on your second screen.
- Step through slides with **Page Down / Page Up**. Presentation clickers work out of the box (they send these keys, plus **B** for a black screen).

| Shortcut | Action |
| --- | --- |
| Ctrl+F | Search songs |
| Enter | Add selected song or passage to the schedule |
| F5, Ctrl+Enter | Go live with the previewed item |
| Page Down, Space, Ctrl+Right | Next slide |
| Page Up, Ctrl+Left | Previous slide |
| B, period, Ctrl+B | Black screen |
| Ctrl+T | Hide text, keep the background |
| Esc | Clear the live screen |
| Ctrl+P | Show or hide the projector window |
| Alt+Up / Alt+Down, Delete | Reorder or remove schedule items |
| Ctrl+N, Ctrl+O, Ctrl+S | New song, open schedule, save schedule |

### Lyrics format

Lyrics use the same plain-text format as Quelea: sections are separated by a blank line, and a section may start with a title such as `Verse 1`, `Chorus` or `Bridge`. Chord lines are recognised and kept out of the projection. A sequence such as `V1 C V2 C B C` sets the order sections are shown in.

### Bibles

Cantibeam reads Zefania XML Bibles (the format Quelea uses) and simple OSIS files. Put them in the `bibles` folder of the data directory, or import them from Quelea. Type references naturally: `John 3:16`, `jn 3:16-18`, `1 Cor 13`, `Ps 23:1-4`.

### Where data is stored

| Platform | Location |
| --- | --- |
| Windows | `%APPDATA%\Cantibeam` |
| Linux | `~/.config/Cantibeam` |

Set the `CANTIBEAM_HOME` environment variable, or place an empty file named `portable` next to the executable, to keep data elsewhere (for example on a USB stick). Uninstalling never deletes this data.

## What is different from Quelea

- **Fast:** songs live in SQLite with an FTS5 full-text index; searching thousands of songs is instant. Bibles load in parallel in the background, and all disk and database work runs off the UI thread.
- **Secure:** schedule archives are extracted into a private folder with generated names, so a crafted schedule cannot write files elsewhere on disk (Quelea writes them to paths named inside the archive). XML is read with external entities disabled, all SQL is parameterised, and archive size and entry limits stop decompression bombs.
- **Interface:** one window with library, schedule, preview and live side by side, keyboard and clicker control throughout, live slide preview in the song editor, dark and light modes, and screen-reader names on controls.
- **No Java:** a single native executable per platform.

## Not yet ported

Cantibeam covers the core of Quelea. How each of Quelea's open issues and pull requests relates to Cantibeam is listed in [docs/quelea-issues.md](docs/quelea-issues.md). These Quelea features are not in Cantibeam yet: video and audio playback (videos can be scheduled but are not played), PowerPoint and PDF presentations, the mobile lyrics and remote control web servers, timers and countdowns, notices over live content, chord display and printing, song import from other programs (OpenLP, EasyWorship, SongPro and others), the online song database, and user interface translations. Contributions are welcome.

## Building from source

Requirements: the .NET 10 SDK (or later). For the Windows installer also [NSIS 3](https://nsis.sourceforge.io).

```sh
dotnet build Cantibeam.slnx
dotnet test --project tests/Cantibeam.Tests
dotnet run --project src/Cantibeam.App
```

Release builds:

```sh
# Windows: single-file Cantibeam.exe and the NSIS installer in artifacts/installer
pwsh build/build-installer.ps1

# Linux: single-file binary packed with a desktop entry in artifacts/
build/publish-linux.sh
```

The solution has three projects: `Cantibeam.Core` (songs, lyrics parsing, Bibles, schedules, themes, storage), `Cantibeam.Import.Quelea` (reads Quelea's HSQLDB database, themes, settings and schedules directly) and `Cantibeam.App` (the Avalonia user interface).

## I've found a bug!

Please report it so we can fix it! Open an issue and describe, step by step, how to make it happen after starting Cantibeam. Please note that if we can't recreate a bug, we can't fix it, so as much detail as possible really helps.

## Thank you, Quelea

Cantibeam would not exist without [Quelea](https://github.com/quelea-projection/Quelea). Its design, its lyrics and theme formats, its Bible handling and years of real-world use in churches are the foundation of this port. A heartfelt thank you to Michael Berry and everyone who has contributed to Quelea. If you are happy with Java, Quelea itself is mature, full-featured and well worth using.

## License

Cantibeam is licensed under the [GNU General Public License v3.0](LICENSE), the same license as Quelea.
