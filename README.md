# Cantibeam

[![CI](https://github.com/dib0/Cantibeam/actions/workflows/ci.yml/badge.svg)](https://github.com/dib0/Cantibeam/actions/workflows/ci.yml)

Cantibeam is free, open-source projection software for churches. It displays song lyrics, Bible passages, images, videos, presentations, announcements and countdowns on a projector or second screen during worship services.

Cantibeam is a .NET 10 port of [Quelea](https://github.com/quelea-projection/Quelea), rebuilt for speed, security and a cleaner interface, and it runs on Windows, Linux and (new, less tested) macOS.

**Are you here to download the latest version? Great! You want one of these:**

- **Windows x64:** `cantibeam-<version>-win-x64-setup.exe` (installer) from the releases page
- **Linux x64:** `cantibeam-<version>-linux-x64.tar.gz` (a single binary, plus `install.sh` for a per-user install)
- **macOS (Apple silicon or Intel):** `cantibeam-<version>-osx-arm64.zip` or `-osx-x64.zip` with `Cantibeam.app`; it is not notarised, so open it the first time with right-click > Open, and install VLC from videolan.org for video and audio
- **Arch Linux and Flatpak:** the package files are in `packaging/` (see `packaging/README.md`)

No Java or .NET runtime is needed. The Windows installer includes everything; on Linux, install VLC for video and audio, and LibreOffice to show PowerPoint files.

If Cantibeam does not show a window on Linux, start it from a terminal: it says where the start waits, and `logs/startup.log` in `~/.config/Cantibeam` has the same lines. Waiting at "Setting up the window system" is usually a damaged font cache: `mv ~/.cache/fontconfig ~/fontconfig-cache-old && fc-cache -f` fixes it (`install.sh` rebuilds the cache as well).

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

Release notes are with each [release on GitHub](https://github.com/dib0/Cantibeam/releases). The full user manual, with every option explained, is in [docs/manual](docs/manual) as a [Word document](docs/manual/Cantibeam-User-Manual.docx) and a [PDF](docs/manual/Cantibeam-User-Manual.pdf), and in every language of the program:

| Language | Word | PDF |
|---|---|---|
| Nederlands | [docx](docs/manual/Cantibeam-User-Manual-nl.docx) | [pdf](docs/manual/Cantibeam-User-Manual-nl.pdf) |
| Deutsch | [docx](docs/manual/Cantibeam-User-Manual-de.docx) | [pdf](docs/manual/Cantibeam-User-Manual-de.pdf) |
| Français | [docx](docs/manual/Cantibeam-User-Manual-fr.docx) | [pdf](docs/manual/Cantibeam-User-Manual-fr.pdf) |
| Español | [docx](docs/manual/Cantibeam-User-Manual-es.docx) | [pdf](docs/manual/Cantibeam-User-Manual-es.pdf) |

The main window has four panels, left to right: **library** (songs, Bible, media), **schedule**, **preview** and **live**. Drag the grip below the preview or live picture to change its size. Buttons above the live picture that you never use can be left out under **Options > General**.

- Search songs by title, author or any words of the lyrics. Search is full-text, accent-insensitive and matches word prefixes.
- Press **Enter** to add the selected song or Bible passage to the schedule.
- Right-click a song for add, edit, print, new and delete, or a schedule item for go live, edit, move, remove and undo.
- Editing a song in the schedule changes it for that schedule only. Tick **Change the song in the library too** in the song editor to save it in the library as well.
- The **Add** button above the schedule adds any kind of item: songs and Bible passages (it opens their tab to choose from), pictures, a picture group, video, audio, a presentation, an announcement or a countdown.
- Before the service, press **F7** (Tools > Check before the service, or the check button above the schedule): it lists missing pictures and videos, presentations that could not be opened, video that cannot play, items with nothing to show, theme backgrounds that are gone, an unsaved schedule, and a projector or stage screen that is not connected. Pick a finding to go to its item.
- **Tools > Rehearse the service...** runs the whole service on this computer's screen, never the projector, with the slides in the projector's shape and a clock per item. **Finish and report** adds to the check: slides whose text does not fit on the projector even at the smallest size, songs without a CCLI number (public domain excepted), chosen verses a song does not have, the time per item and the items not reached. The report can be copied.
- The light at the left of the status bar shows whether everything is ready: green, orange or red for the projector, the video player, the phone pages and AI connection, disk space, memory, the portal sync and, on a standby, the main computer. Point at it for a short description; click it for every part.
- Select a schedule item to preview it, then press **F5** to put it live. The projector window opens on your second screen. A screen chosen in **Options > Display** is remembered by its name and resolution, so it is found again when the projector is plugged in later or the screens are listed in another order; the projector window moves to it when it is connected during the service.
- Step through slides with **Page Down / Page Up**. Presentation clickers work out of the box (they send these keys, plus **B** for a black screen). While a presentation is live they step through it wherever the keyboard focus is in Cantibeam, also in a search box or a dialog; only another program in front takes the keys away.
- During a song, jump to a section with **Shift** and its letter: **Shift+C** for the chorus, **Shift+B** for the bridge, **Shift+V** for the next verse, or **Shift+V** then **2** for verse 2 (the same keys as the song's sequence). The section keys are also buttons above the live slides.

| Shortcut | Action |
| --- | --- |
| Ctrl+F | Search songs |
| Enter | Add selected song or passage to the schedule |
| F5, Ctrl+Enter | Go live with the previewed item |
| F7 | Check before the service |
| Page Down, Ctrl+Right | Next slide (Space too, in the live panel) |
| Page Up, Ctrl+Left | Previous slide |
| Shift+letter (then a number) | Jump to a section of the live song: Shift+C chorus, Shift+V then 2 verse 2 |
| B, period, Ctrl+B | Black screen (the live monitor then shows a large SCREEN BLACK sign; the projector shows only black) |
| Ctrl+T | Hide content: only the background shows, also instead of a picture, a presentation or a video |
| Ctrl+L | Show the logo |
| Esc (in the live panel) | Clear the live screen |
| Ctrl+Z | Undo the last schedule change (add, remove, move, drop, song, announcement or timer edit) or Clear live, whichever came last |
| Ctrl+Y, Ctrl+Shift+Z | Redo |
| Ctrl+Shift+P | Turn the projector off, to show another program on it, and on again |
| Ctrl+P | Print the selected song's song sheet |
| Alt+Up / Alt+Down, Delete | Reorder or remove schedule items |
| Ctrl+N, Ctrl+O, Ctrl+S | New song, open schedule, save schedule |

### Lyrics format

Lyrics use the same plain-text format as Quelea: sections are separated by a blank line, and a section may start with a title such as `Verse 1`, `Chorus` or `Bridge`. Chord lines are recognised and kept out of the projection. A sequence such as `V1 C V2 C B C` sets the order sections are shown in.

### Bibles

Cantibeam reads Zefania XML Bibles (the format Quelea uses) and simple OSIS files. Put them in the `bibles` folder of the data directory, or import them from Quelea. Type references naturally: `John 3:16`, `jn 3:16-18`, `1 Cor 13`, `Ps 23:1-4`. Type words instead to search the text: every word must be in the verse (case and accents do not matter, and `lov` also finds "loved"); pick a verse from the results to show it. Choose a **second translation** under the Bible to show the same verses in two columns side by side on the slides, for bilingual services; the choice is remembered and kept in saved schedules. A third and fourth translation can be added as well.

**Online Bibles:** with your own key from [API.Bible](https://api.bible) (free for non-commercial use), entered under **Options > Bible**, you can use the modern translations that key may read. A passage is fetched when you look it up and kept with the schedule, so the service needs no internet; text older than 30 days is fetched again, as API.Bible asks.

### Tidying the song library

- **Library > Find duplicate songs...** shows songs that are in the library more than once side by side. You choose which to keep and which to delete.
- **Library > Complete song details...** looks for the author, CCLI number, copyright, year and publisher that songs lack: in other copies of the song, and if you ask for it with the AI service (see [AI features](#ai-features)). Go through what was found before you save it, and check CCLI numbers on SongSelect: the AI service can be wrong. **Look up CCLI numbers on SongSelect** opens the search for one song after the other in your browser; copy the address of the right song's page and Cantibeam fills in the number. The clipboard is read only while you do this. What a song already has is never replaced.
- Text between braces in the lyrics, such as `{repeat twice}`, is a comment for the operator. It is not projected, printed, exported or sent to phones.

### Songs from other programs

**File > Import songs from other programs...** reads OpenLyrics (OpenLP exports and others), OpenLP databases, OpenSong, EasyWorship 2007 to 7, ProPresenter 4 to 6, VideoPsalm, ZionWorx, ChordPro, CCLI SongSelect (lyrics files and text downloads, with the CCLI number), SongBeamer, Quelea song packs and plain text. The original files are only read. Importing the same files again updates the songs instead of adding copies.

**Planning Center:** choose Planning Center in the same dialog to bring in your church's song library from Planning Center Services: title, author, copyright, CCLI number, lyrics with chords, key and section order. Sign in with a personal access token made at <https://api.planningcenteronline.com/oauth/applications>; the secret is used for that import only and never saved. Importing again updates the songs instead of adding copies.

**File > New schedule from Planning Center...** makes a schedule from an upcoming plan: sign in with the same kind of token, pick the plan, and Cantibeam takes each song from your library (found by CCLI number, else by title), uses Planning Center's lyrics for songs that are not in the library (without adding them), and makes text slides of the other items with their descriptions. A report above the schedule says which songs were not found. Nothing is written to Planning Center.

### Chords and song sheets

**Check capitals** in the song editor writes words such as God, Heer and Jezus as they are in a word list, in the title, the lyrics and the translations, and says what it corrected; **Undo** takes it back. Besides the standard list of names (with *U* and *Uw* when Cantibeam is in Dutch, and *I* in English), Options > Text > **Words written your own way** takes a church's own: a word as it should be written, `wrong = right` for another spelling, or `-word` to leave a standard word out. A Cantibeam Portal has the same check in its song editor, with the organisation's own list.

Chord lines above the lyrics are kept with the song. The stage view can show them (Options > Display > Show chords on the stage view). Under **Details** in the song editor, **Links to listen** takes web addresses of a recording (YouTube or Spotify, for example), one per line. With a Cantibeam Portal, musicians find them with the song in the Cantibeam app on their phone, where each of them also reads the chords in their own key, with a capo, as Nashville numbers or in two columns.

The stage view also shows the time, how long the live item has been on screen and how long the service has been going (from the first item that went live). To tell the musicians something, press the stage button in the live panel (or **Projection > Message to the stage...**), type for example "one more chorus" and press Enter: it shows in a red band on the stage view only, until you take it off. The clock and timers can be turned off under Options > Display. **Library > Print song sheet...** and **File > Print song sheets for schedule...** make a printable page with or without chords, optionally transposed; print it from your browser or save it as PDF.

With the Cantibeam Portal, members answer their tasks (**I will do it** or **I cannot**), note the days they are away and propose songs for a service; whoever plans sees it on the overview and on the schedule. In the mobile app a schedule has **Read along** (one item at a time, the screen stays on, the page can scroll by itself, and it works without a connection once opened), a song takes a note of your own, and **More > Remote control** drives Cantibeam on the church computer over the control API (address and control token from Options > Network; the computer's certificate is trusted on first use and checked after that). The app's notifications also tell about a new task, remind two days before it and tell when a service you have a task in was changed. A schedule in the portal, and its shared page, can be downloaded as a PDF or Word file for musicians: the order of service, then every song on a page of its own, with or without chords.

### Song usage and CCLI reporting

Each song is noted when it goes live (using it again within six hours counts once). **Tools > Song usage and CCLI report** shows how often each song was used in a period you choose (six months by default), with its CCLI number, and **Export for CCLI (CSV)** saves the list as a CSV file to enter in CCLI's reporting. The log keeps songs that were later deleted. Turn it off under **Options > Text**; **Clear the log** deletes it.

### Media, presentations and timers

The **Media** tab adds pictures, image groups (several pictures as one item, one slide each), videos, music, PDF and PowerPoint presentations, announcements and countdowns. It also lists the files in Cantibeam's media folder, where pictures and videos imported from Quelea are kept. A presentation you show again and again can be kept as a **standard presentation**: right-click it in the schedule and choose **Save as a standard presentation**. A copy goes to the folder *presentations* of the media folder, so it is on the Media tab for later services, and with a Cantibeam Portal every linked computer gets it. Saving one of the same name replaces it, after asking.

For a slideshow before the service, add an image group, then **Edit item** on it: turn on **Next picture after** a number of seconds and **Start again after the last picture**. When it goes live the pictures move on by themselves, round and round, until something else goes live; black or the logo holds it, and Next or Previous still work. The timing is saved with the schedule. A presentation (PowerPoint or PDF) has the same two settings under **Edit item**, and an announcement has them in its own window.

To go on by itself to the next item when a video, sound, countdown or slideshow ends, right-click the item and choose **When it goes live...**. The same window lets an item start the stopwatch, start or stop the background music, or send a **signal** (MIDI on Windows, OSC or HTTP) to the lights, a camera or OBS; signals are set up under **Options > Signals** and stay on that computer.

**Drag and drop:** drag songs, the Bible passage shown in the Bible tab, media folder files and schedule items onto the schedule; a line shows where they will land. Files from your computer can be dropped there too.

- **Video and audio** play when they go live, with play/pause, stop, seek, repeat and volume under the live panel. Playback uses VLC: it is included in the Windows installer; on Linux install the `vlc` package.
- **Presentations** show one slide per page. PDF works everywhere. PowerPoint files are converted by Microsoft PowerPoint when it is installed, otherwise by LibreOffice; the pages are cached, so this happens once. A slide where something appears or disappears on a click (bullet points, for example) becomes a picture for each click: slide 3.1, 3.2 and so on.
  - **Some of the slides:** choose **Edit item** and tick the slides, or type their numbers in the order you want (*1-3, 5*). Right-click a slide in the preview to copy it to an item of its own or to split the presentation there, so a part can go elsewhere in the schedule.
  - **Speaker notes** of a PowerPoint file are shown to the operator in the preview and live panels, never on the projector.
- **Own slides** (Add > Make own slides...): text, pictures and shapes anywhere on the slide, with a small editor.
- **Web pages, YouTube and streams** (Add > Add web page or stream...): live streams (RTSP, RTMP, SRT, HLS) play like a video on every output. Web pages and YouTube show on the projector only, not on output 2, the stage view or NDI. On Linux they need the WebKitGTK package (`webkit2gtk`).
- **Sheet music:** right-click a song in the schedule and choose **Show the sheet music** to show a PDF or picture instead of the words, cut between the staves to fill the width of the screen.
- **Background music** (the note button above the live panel): music lists that play on while the slides change, and wait during a video. Choose the sound device for all sound under **Options > Display**.
- **Recording** (the round button above the live panel): records the sound of the service as an MP3 file. Video is not recorded.
- **Hymn board** (Add > Add hymn board): a slide with the songs of the schedule by song book, number and chosen verses, such as *Psalm 42: 1, 3* and *Opwekking 733*, as on the hymn board (liedbord) in church. It follows the schedule while live, like the order of service.
- **Countdowns** count down a number of minutes from going live, or to a time of day, with your own text such as "The service starts in {time}".
- **Notices** (Projection > Notices...) scroll over whatever is live, a set number of times or until removed: at the bottom of the projector, or in the middle or at the top (**Options > Display**).
- **Video backgrounds:** in Tools > Themes a theme's background can be a colour, a picture or a video. A video plays silently in a loop behind the text while the item is live.
- **Logo screen:** **Ctrl+L**, the star button on the live panel or the remote shows your logo on black instead of the live content. Choose the picture and its size in Options.

### Stream Deck and Companion

Plug a Stream Deck (the second version, MK.2 or XL) into the Cantibeam computer and turn it on under **Options > Stream Deck**: Cantibeam draws the keys itself, without the Elgato software, and lights them up for black screen, hidden text, the logo and the live item. With the Elgato software, or from another computer, use the plugin in [integrations/streamdeck](integrations/streamdeck); for Bitfocus Companion, the module in [integrations/companion](integrations/companion). Both talk to Cantibeam's [control API](docs/control-api.md) with a token from **Options > Network**.

### NDI output

Turn on NDI output under **Options > Network** to send the projector picture (notices and logo included) over the network as an NDI source, for OBS, vMix, a streaming computer or an NDI monitor. It works without a projector window too.

A laptop without an extra screen can project over NDI alone: under **Options > Display**, choose **NDI over the network (no screen needed)** for the projector, and if you like for the stage view and output 2 as well. Each becomes a source of its own ("Cantibeam", "Cantibeam Stage", "Cantibeam Output 2"), and the projector button switches them on and off. Web pages and YouTube cannot be sent over NDI.

Cantibeam uses the NDI runtime that comes with [NDI Tools](https://ndi.video/tools/) or the free NDI Runtime; install one of them first. The current version is best, but an older runtime (NDI 2 or later) is used too. **Send only the text, on a transparent background** lays the words over a camera picture without a green key.

### Phones and tablets

Turn on phones and tablets under **Options > Network** to serve pages on the local network; the addresses appear in the status bar, and clicking them shows a QR code for each to scan with the phone's camera:

- `http://<address>:1111/` shows the live lyrics, optionally with chords, and live pictures, presentation slides and sheet music (this can be turned off). No password is needed.
- `http://<address>:1111/stage` is the stage view for musicians and speakers: the live slide large, the next slide (or on the last slide the next item), the clock, how long the item and the service have been going, and the message sent from Projection > Message to the stage, as on the stage screen. It keeps the phone's screen on where the browser allows it. Like the lyrics page it needs no password, so anyone on the network can read the stage message.
- `http://<address>:1111/ask` lets people send a question, once you turn that on in **Projection > Questions...**. Nothing is shown until you choose a question there; a slide with the QR code of the page can be added to the schedule.
- `https://<address>:1113/remote` is a remote control: next and previous, black screen, hide content, and a tap on any slide or schedule item. It needs the password set in Options. It has a port of its own (a separate web origin), so nothing on the lyrics page can reach it; the old address `:1111/remote` forwards there. Both ports can be changed in Options.

The remote control is encrypted (HTTPS) with a certificate Cantibeam makes itself and keeps in the data folder (encrypted for your Windows account). Because no public authority signed it, a phone warns the first time it opens the remote control; accept the warning once. Options shows the certificate's fingerprint to compare with what the phone shows. Encryption can be turned off under **Encrypt the remote control (HTTPS)**; the password can then be read on the network. The lyrics page stays plain HTTP on port 1111. Use a password you use nowhere else. Windows may ask to allow Cantibeam through the firewall the first time.

To add your own content to the lyrics page, such as a statistics script (Plausible, Matomo, Google Analytics) or a notice, fill in **Extra HTML for the lyrics page** in the same section. It is added unchanged before the end of the page body. While it is filled in, the lyrics page may run inline scripts and load scripts, styles and images from other sites; the remote control page keeps its strict policy. Only add code you trust. Because the remote control is on another port, a script on the lyrics page cannot sign in to it or send commands.

On the lyrics page each phone picks its own reading style with the **Aa** button: one of the live song's translations (or none), only the translation, large or extra large text, high contrast, and an easy-to-read font for people with dyslexia. The choice is kept on that phone only.

Under **Lyrics page content** you choose whether the page shows the title and offers the Chords check box. Without the check box chords are never shown, so a song is always shown with its translation under each line. **Text when nothing is shown** (for example a welcome) appears on the lyrics page before the service starts, after Clear, and while the screen is black or the content is hidden. Open pages change at once.

### AI assistants

Cantibeam can let an AI assistant on the same computer, such as Claude Code, Codex or OpenCode, build a schedule for you, for example from an order of service in a Word document. Turn it on under **Options > Advanced > AI assistants**: Cantibeam makes a token and starts an [MCP](https://modelcontextprotocol.io) server at `http://localhost:1112/mcp` whenever it runs. On Windows the token is stored encrypted for your Windows account, like the AI service keys.

To connect an assistant, press **Copy for Claude Code** and paste the command into a terminal once, press **Copy for Codex** and add the lines to `config.toml` in the `.codex` folder in your home folder, or press **Copy for OpenCode** and save the text as `opencode.json` in the `.config/opencode` folder in your home folder (or add its `cantibeam` part to the file already there). Then ask, for example: *make a Cantibeam schedule from the order of service in Sunday.docx in my Documents folder*. The assistant saves the schedule in Cantibeam's schedules folder; open it with **File > Open schedule**. Files on network shares cannot be added to a schedule this way.

The assistant can read Word documents, search the song library and Bibles, add songs that are missing, list themes, report how often each song was used (as **Reports > Song usage and CCLI report** does) and save schedules (songs, Bible passages, text slides, countdowns, pictures, videos, audio and presentations). It cannot change what is on the live screen. The server only accepts connections from this computer, and only with the token; **New token** replaces it, after which assistants need the new setup.

### AI features

Cantibeam can use an AI service for these jobs. Choose a service under **Options > AI**: Claude (Anthropic), ChatGPT (OpenAI), Gemini (Google), DeepSeek, Mistral, OpenRouter, or another server with an OpenAI-compatible API, such as Ollama or LM Studio on your own computer. Enter the service's API key (a local server usually needs none) and, if you want, a model other than the default. On Windows the key is stored encrypted for your Windows account; on Linux it is only encoded, so keep your home folder private. The service may charge for each request; check every result before projecting it.

- **Auto translate** (song editor, Translations tab): pick one of the interface languages or type any other. The lyrics are sent without chord lines, with the title and author; section titles such as *Verse 1* stay as they are, so the translation follows the song's sequence. The instructions for translating can be changed under **Options > AI**; `{language}`, `{title}` and `{author}` are filled in.
- **Detect sections** (song editor, Lyrics tab): the AI says where the verses, chorus and bridge start and suggests a sequence. Cantibeam rebuilds the lyrics from your own lines, so no word changes; **Undo** puts the lyrics back.
- **New song from picture or PDF** (Library menu): choose photos or scans of a songbook page, or a PDF (up to six pages). The song opens in the song editor to check before it is saved. Author, copyright and CCLI number are filled in only when they are printed.
- **Complete song details** (Library menu): looks for authors, CCLI numbers and other details that songs lack. The titles, first lines and known details are sent.
- **New schedule from order of service** (File menu): choose a Word document or a text file. The AI looks up the songs in your library and the Bible readings, and the schedule opens unsaved. A report of what was added and what was left out stays above the schedule while you check it, until you close it or open another schedule. It adds only songs, Bible passages, text and countdowns: it cannot add pictures, videos or presentations, add songs to the library or change files.

### Languages

The interface, the lyrics page and the remote are available in English, Dutch, German, French and Spanish. Cantibeam follows the system language; choose another under Options > General > Language (it applies after a restart). Translations live in `src/Cantibeam.App/Languages/*.json`, one file per language, keyed by the English text; a test checks that every text is translated.

### Where data is stored

| Platform | Location |
| --- | --- |
| Windows | `%APPDATA%\Cantibeam` |
| Linux | `~/.config/Cantibeam` |
| macOS | `~/Library/Application Support/Cantibeam` |

Set the `CANTIBEAM_HOME` environment variable, or place an empty file named `portable` next to the executable, to keep data elsewhere (for example on a USB stick). Uninstalling never deletes this data.

### Standby computer

A second computer with Cantibeam can stand by during the service. Turn on the control API on the main computer (Options > Network), then on the standby tick **This computer is a standby** under **Standby computer** and enter the main computer's remote address and control token. The standby loads the main computer's schedule with its media whenever it changes and follows what is live. When the main computer stops answering for longer than the takeover time (5 seconds by default), the standby shows the same item and slide on its own projector; **Hand back** in its status bar clears it again. Closing the main Cantibeam on purpose is not taken for a failure. The main computer's certificate is trusted at the first connection and pinned. Optionally the standby shows the live screen all the time, for a video switcher. See [docs/control-api.md](docs/control-api.md).

### Backups and exporting songs

**File > Back up library...** saves a zip with the song library, settings, Bibles, media and schedules (the database is copied safely while Cantibeam runs). AI keys and the assistant token are left out, so enter them again after restoring. To restore, close Cantibeam and unzip the backup as the data folder above (rename the old folder first).

**Library > Export songs** writes every song as a separate file, as OpenLyrics XML (read by OpenLP and other programs) or as ChordPro (chord apps and song books), with chords inline. Both can be imported again with File > Import songs from other programs.

### If Cantibeam stops unexpectedly

While a schedule has unsaved changes, Cantibeam keeps a copy of it in the `recovery` folder of the data folder, about a second after each change. A song open in the song editor is copied every few seconds while it changes. When Cantibeam closes normally, the copies are removed. After a crash or power cut, the next start offers to restore the schedule (unsaved, still linked to its file) and to reopen the song in the editor with its changes. Work that is not restored then is not offered again. When work of more than one session is left over, each is offered in turn.

Pictures, videos and other media saved inside a schedule file are unpacked to the `embedded` folder of the data folder when the schedule is opened; they do not show in the Media tab. A schedule is not opened when its media together are over 8 GB, or would leave less than 1 GB of free disk space.

Only one Cantibeam runs per data folder. Starting it again, for example by double-clicking a schedule during a service, brings the running Cantibeam to the front instead; it opens that schedule after asking about unsaved changes. A copy with its own data folder (portable, or `CANTIBEAM_HOME`) runs separately.

An unexpected error does not close Cantibeam or the projector: it is shown in the status bar and written to a dated file in the `logs` folder (**Help > Open log folder**). Logs older than 30 days are removed.

Problems are also kept in a list for the session: a warning sign with a count appears at the left of the status bar, and clicking it lists what went wrong and when. A schedule item with a problem, such as a picture, video or presentation whose file is missing, has a warning sign of its own; point at it to read the problem, or click the problem in the list to select the item. The sign goes when the file is back.

## What is different from Quelea

- **Fast:** songs live in SQLite with an FTS5 full-text index; searching thousands of songs is instant. Bibles load in parallel in the background, and all disk and database work runs off the UI thread.
- **Secure:** schedule archives are extracted into a private folder with generated names, so a crafted schedule cannot write files elsewhere on disk (Quelea writes them to paths named inside the archive). XML is read with external entities disabled, all SQL is parameterised, and archive size and entry limits stop decompression bombs.
- **Interface:** one window with library, schedule, preview and live side by side, keyboard and clicker control throughout, live slide preview in the song editor, dark and light modes, and screen-reader names on controls.
- **No Java:** a single native executable per platform.

## Not yet ported

Cantibeam covers nearly all of Quelea. How each of Quelea's open issues and pull requests relates to Cantibeam is listed in [docs/quelea-issues.md](docs/quelea-issues.md). These Quelea features are not in Cantibeam yet: Elvanto integration, and the import from the Kingsway online song library, which Quelea's current version no longer has either. Contributions are welcome.

## Building from source

Requirements: the .NET 10 SDK (or later). For the Windows installer also [NSIS 3](https://nsis.sourceforge.io).

How the app, the portal and the shared libraries fit together is described in the [software architecture document](docs/architecture.md) ([Word](docs/Cantibeam-Architecture.docx), [PDF](docs/Cantibeam-Architecture.pdf)).

```sh
dotnet build Cantibeam.slnx
dotnet test --project tests/Cantibeam.Tests
dotnet test --project tests/Cantibeam.App.Tests
dotnet run --project src/Cantibeam.App
```

The mobile app for Android and iOS (.NET MAUI) is built apart, because it needs the MAUI workloads: see
[Developing the Cantibeam Portal](docs/portal/development.md#the-mobile-app).

`Cantibeam.App.Tests` runs the interface headless (no window appears) on temporary data folders. Code coverage (Cobertura reports in `TestResults/`):

```sh
dotnet test --project tests/Cantibeam.Tests --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml
dotnet test --project tests/Cantibeam.App.Tests --coverage --coverage-output-format cobertura --coverage-output app.cobertura.xml
```

Release builds:

```sh
# Windows: single-file Cantibeam.exe and the NSIS installer in artifacts/installer
pwsh build/build-installer.ps1

# Linux: single-file binary packed with a desktop entry in artifacts/
build/publish-linux.sh

# macOS (on a Mac, which signs the app ad hoc): Cantibeam.app zipped in artifacts/
build/publish-macos.sh "" osx-arm64

# Everything this computer can build, for one release, in artifacts/latest (emptied first): the installer,
# the Linux tarballs for x64 and ARM64, the Stream Deck plugin, the Companion module and the Android app
# (an AAB for Google Play and an APK when CANTIBEAM_ANDROID_KEYSTORE, CANTIBEAM_ANDROID_KEY_ALIAS and
# CANTIBEAM_ANDROID_KEYSTORE_PASSWORD name your upload key; a test APK with the debug key without them)
pwsh build/build-release.ps1
```

To sign `Cantibeam.exe`, the installer and its uninstaller, give a code-signing certificate; its password is read from the environment, never from the command line. This needs the Windows SDK's signtool and NSIS 3.08 or later. Without a certificate the build is unsigned and Windows SmartScreen warns about the installer; `-RequireSigning` makes a release build fail instead.

```powershell
$env:CANTIBEAM_SIGN_PASSWORD = Read-Host -MaskInput 'Certificate password'
pwsh build/build-installer.ps1 -CertificateFile C:\keys\cantibeam.pfx -RequireSigning
# or a certificate in the Windows store, such as on a hardware token:
pwsh build/build-installer.ps1 -CertificateThumbprint 0123456789ABCDEF0123456789ABCDEF01234567
```

The main projects are `Cantibeam.Core` (songs, lyrics parsing, Bibles, schedules, themes, storage, settings), `Cantibeam.Ai` (talking to the AI services: translating lyrics, finding song sections, reading songs from pictures; the only project with the Anthropic SDK), `Cantibeam.Import.Quelea` (reads Quelea's HSQLDB database, themes, settings and schedules directly), `Cantibeam.Import.Songs` (other song formats and Planning Center), `Cantibeam.Mcp` (the MCP server and tools for AI assistants, built on the official C# MCP SDK) and `Cantibeam.App` (the Avalonia user interface).

A kind of schedule item is its class in `Cantibeam.Core/Schedules` plus one entry in `ScheduleItemTypes.All`: its name in schedule files, the name and icon shown, the file extensions that make one, and how it is saved and loaded. Lists, icons, the phone remote, file pickers, drag and drop and schedule files all take it from there.

## I've found a bug!

Please report it so we can fix it! Open an issue and describe, step by step, how to make it happen after starting Cantibeam. Please note that if we can't recreate a bug, we can't fix it, so as much detail as possible really helps.

## Thank you, Quelea

Cantibeam would not exist without [Quelea](https://github.com/quelea-projection/Quelea). Its design, its lyrics and theme formats, its Bible handling and years of real-world use in churches are the foundation of this port. A heartfelt thank you to Michael Berry and everyone who has contributed to Quelea. If you are happy with Java, Quelea itself is mature, full-featured and well worth using.

## License

Cantibeam is licensed under the [GNU General Public License v3.0](LICENSE), the same license as Quelea.

The Windows build includes VLC's libraries for video and audio (libvlc, LGPL 2.1 or later; plugins under LGPL and GPL), used through LibVLCSharp (LGPL 2.1 or later). PDF pages are rendered with PDFium (BSD and Apache 2.0). QR codes are made with QRCoder (MIT). A Stream Deck is driven over USB with HidSharp (Apache 2.0). NDI® is a registered trademark of Vizrt NDI AB; Cantibeam does not include NDI, it uses the NDI runtime when you have installed it.
