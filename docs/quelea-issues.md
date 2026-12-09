# Quelea issues and pull requests

Cantibeam started as a port of [Quelea](https://github.com/quelea-projection/Quelea). On 6 December 2026 all of Quelea's open issues (84) and pull requests (11) were checked against Cantibeam. This page records the outcome. Numbers link to Quelea's tracker.

| Status | Issues | Pull requests |
| --- | ---: | ---: |
| Fixed in Cantibeam | 18 | 4 |
| Already works in Cantibeam | 8 | 2 |
| Partly covered | 21 | 2 |
| Candidate for later | 16 | 2 |
| Not ported / not applicable | 21 | 1 |

## Issues

### Fixed in Cantibeam

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#653](https://github.com/quelea-projection/Quelea/issues/653) | Some things about the 2024.0 update | The logo screen and video playback are both in Cantibeam. |
| [#640](https://github.com/quelea-projection/Quelea/issues/640) | Feature request: Restart mobile/lyrics server without restarting the application | The lyrics page and remote start, stop or move to a new port as soon as Options are saved. |
| [#615](https://github.com/quelea-projection/Quelea/issues/615) | Text wrapping doesn't work for Chinese bible passage | Bible text wraps per character where needed, and Chinese, Japanese and Korean characters count double when a passage is split into slides. |
| [#524](https://github.com/quelea-projection/Quelea/issues/524) | Checkbox to show song tags on stage monitor | The stage view shows the section name (Verse 1, Chorus) above the lyrics. |
| [#487](https://github.com/quelea-projection/Quelea/issues/487) | The Songs in Database View dont scroll automatic | The live and preview slide lists, the song list and the schedule scroll to keep the selected entry visible. |
| [#369](https://github.com/quelea-projection/Quelea/issues/369) | Modernization of remote control web app | A new remote page made for phones: large buttons, slide and schedule lists, black and hide-text switches, arrow keys. |
| [#341](https://github.com/quelea-projection/Quelea/issues/341) | In stage view Bible verse are super small | Bible passages are sized by their wrapped height instead of shrinking each verse to fit on one line. |
| [#339](https://github.com/quelea-projection/Quelea/issues/339) | Mobile Lyrics Request (Chords Visibility) | The lyrics page has a Chords switch, remembered on each device. |
| [#336](https://github.com/quelea-projection/Quelea/issues/336) | NDI Output support | Options > Network > NDI output sends the projector picture as an NDI source (needs NDI Tools or the NDI Runtime). |
| [#323](https://github.com/quelea-projection/Quelea/issues/323) | <Song titles search> not really working in chinese character | Searches in Chinese, Japanese or Korean match any part of a title, author or lyrics. |
| [#269](https://github.com/quelea-projection/Quelea/issues/269) | Write an Easyworship 6 importer | EasyWorship 6 and 7 song databases can be imported. |
| [#256](https://github.com/quelea-projection/Quelea/issues/256) | cannot resize an incomplet setting window | The Options window can be resized, scrolls on small screens and keeps OK and Cancel visible. |
| [#222](https://github.com/quelea-projection/Quelea/issues/222) | Copyright Display | Song copyright is always shown; with a church licence number the footer reads "CCLI song # · CCLI licence #". |
| [#220](https://github.com/quelea-projection/Quelea/issues/220) | Import song and overwrite | Importing again updates songs instead of duplicating them, and Quelea song packs (.qsp) can be imported. |
| [#219](https://github.com/quelea-projection/Quelea/issues/219) | New theme options | New theme option ALL CAPS. |
| [#205](https://github.com/quelea-projection/Quelea/issues/205) | Import OpenLP 2.4.6 songs.sqlite - missing song labels and author | The OpenLP importer reads authors, verse labels and the verse order. |
| [#145](https://github.com/quelea-projection/Quelea/issues/145) | Margins in themes | New theme option: extra margin around the text, in percent of the screen. |
| [#74](https://github.com/quelea-projection/Quelea/issues/74) | Respect EXIF orientation value for images | Photos are turned upright using their EXIF orientation. |

### Already works in Cantibeam

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#637](https://github.com/quelea-projection/Quelea/issues/637) | Bug report for navigation issue | Schedule entries are separate objects even for the same song, so next and previous move by position and never loop. |
| [#354](https://github.com/quelea-projection/Quelea/issues/354) | Stage view - preview next slide | The stage view shows the first line of the next slide, and now the section name. |
| [#322](https://github.com/quelea-projection/Quelea/issues/322) | Using Edit song in <order of service> does not overwrite the song in database , it created another same file name in the database | Editing a song from the schedule updates the stored song. Now also safe for schedules from another computer: the edit never overwrites a different song with the same id. |
| [#265](https://github.com/quelea-projection/Quelea/issues/265) | Further theme observations | Media embedded in a schedule is extracted to the permanent data folder, not a temporary folder that is emptied on exit. |
| [#242](https://github.com/quelea-projection/Quelea/issues/242) | Feature Request: Image and Live Transitions | The crossfade applies to every slide change, including images and putting an item live. |
| [#241](https://github.com/quelea-projection/Quelea/issues/241) | Font Size Adjustment | The minimum and maximum font size are in Options. |
| [#148](https://github.com/quelea-projection/Quelea/issues/148) | Possible bug in automatic bible verse division across slides | Passages are split by a maximum number of verses and a character budget, not a characters-per-line estimate. |
| [#104](https://github.com/quelea-projection/Quelea/issues/104) | Live issue 2 consecutive, identical verses (but with different translation lines) | Every slide is laid out from its own lines and translation, so nothing carries over from the previous slide. |

### Partly covered

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#747](https://github.com/quelea-projection/Quelea/issues/747) | Video backgrounds use ~5x more GPU than 2020.0 and stutter on integrated graphics | Theme video backgrounds play through VLC and are drawn by the slide renderer; not measured on integrated graphics. |
| [#702](https://github.com/quelea-projection/Quelea/issues/702) | Quelea 'play' for videos | Videos play on the projector when they go live, with play/pause, stop, seek, repeat and volume. |
| [#610](https://github.com/quelea-projection/Quelea/issues/610) | Printing issues - Language | Song sheets are web pages printed by the browser, so any language and script prints. |
| [#607](https://github.com/quelea-projection/Quelea/issues/607) | Stage View - Summary of Issues & major update | Stage view now names each section, wraps and fits Bible text and shows the next line. Separate stage fonts and sizes are not there yet. |
| [#597](https://github.com/quelea-projection/Quelea/issues/597) | I propose - Preference Windows Section => "Connected devices" | Options has a Phones and tablets section with the port and password; the addresses to open are in the status bar. |
| [#550](https://github.com/quelea-projection/Quelea/issues/550) | stopwatch and/or countdown in stage view | Countdowns show on the projector and the stage view; there is no stopwatch. |
| [#543](https://github.com/quelea-projection/Quelea/issues/543) | Printing | Songs and schedules print as song sheets, with chords and transposition if wanted. |
| [#527](https://github.com/quelea-projection/Quelea/issues/527) | Improving preview on stage monitor | See #607. |
| [#526](https://github.com/quelea-projection/Quelea/issues/526) | Adjust font size and auto line break on stage monitor | The stage view fits and wraps text to the screen; its own font size setting is not there yet. |
| [#392](https://github.com/quelea-projection/Quelea/issues/392) | Feature Request: WebSockets Server for Remote Lyrics & Control | The lyrics page and remote update straight away through long polling instead of WebSockets. |
| [#351](https://github.com/quelea-projection/Quelea/issues/351) | Feature Request: Change Preview/Live Layout and Behavior | Preview and live sit side by side; F5, Enter and double-click put an item live. A one-click live mode is not there. |
| [#349](https://github.com/quelea-projection/Quelea/issues/349) | Allow lyrics to be spaced out for stage view | The stage view can show chords above the lyrics; extra line spacing is not an option. |
| [#340](https://github.com/quelea-projection/Quelea/issues/340) | Mobile Lyrics (Persistent size) | The lyrics page scales the text to the screen; there is no size setting. |
| [#264](https://github.com/quelea-projection/Quelea/issues/264) | Theme: Video Contrast Option | Themes can have a video background; a contrast setting for it is not there. |
| [#253](https://github.com/quelea-projection/Quelea/issues/253) | Presentations not fully supported | PDF and PowerPoint presentations are shown as one picture per slide; animations and embedded media are not kept. |
| [#232](https://github.com/quelea-projection/Quelea/issues/232) | Zooming | Image groups and presentations show one picture per slide; zooming into a picture is not possible. |
| [#230](https://github.com/quelea-projection/Quelea/issues/230) | bilingual language lyric request different font size and color | The translation font and colour are set per theme; its size is fixed at 75% (see PR #738). |
| [#141](https://github.com/quelea-projection/Quelea/issues/141) | Feature Request: Countdown over slideshow | A countdown is its own schedule item, not an overlay on other slides. |
| [#126](https://github.com/quelea-projection/Quelea/issues/126) | PowerPoint Text Highlight not displaying | PowerPoint (or LibreOffice) renders the slides, so highlighting comes out as it renders there; not tested with this case. |
| [#63](https://github.com/quelea-projection/Quelea/issues/63) | Chinese characters do not show properly in Powerpoint slides | PowerPoint (or LibreOffice) renders the slides, Chinese text included, when the fonts are installed. |
| [#24](https://github.com/quelea-projection/Quelea/issues/24) | Add chord support to OpenLyrics importer / exporter | The OpenLyrics importer reads chords; there is no OpenLyrics export. |

### Candidate for later

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#600](https://github.com/quelea-projection/Quelea/issues/600) | set separate song and bible dimensions | One font size range applies to songs and Bible passages. |
| [#557](https://github.com/quelea-projection/Quelea/issues/557) | Can we improve the layering in Quelea and pannel control, and why they are related. | Independent layers (background, text, overlays) would need a new rendering model. |
| [#552](https://github.com/quelea-projection/Quelea/issues/552) | Constant font size for songs | Each slide is fitted on its own; a fixed size per song is not an option yet. |
| [#347](https://github.com/quelea-projection/Quelea/issues/347) | Provide the option on showing next slide first sentence for main projection screen | Showing the next line on the main screen is not an option yet. |
| [#345](https://github.com/quelea-projection/Quelea/issues/345) | Add custom keyboard shortcuts to the options dialog | Shortcuts are fixed and listed under Help > Keyboard shortcuts. |
| [#343](https://github.com/quelea-projection/Quelea/issues/343) | Theme Layering | A theme has one background layer. |
| [#278](https://github.com/quelea-projection/Quelea/issues/278) | Feature Request : Song / viedo usage statistics | No usage statistics yet. |
| [#248](https://github.com/quelea-projection/Quelea/issues/248) | Add option to Center Song Title | The footer is always left-aligned inside the margin; the new theme margin keeps it on screen. |
| [#243](https://github.com/quelea-projection/Quelea/issues/243) | Add Partial Bible Verses | Only whole verses can be selected. |
| [#234](https://github.com/quelea-projection/Quelea/issues/234) | Allow song database to be shared on a remote server | The song database is a local SQLite file. |
| [#225](https://github.com/quelea-projection/Quelea/issues/225) | Gobal theme limitations | A theme always includes its background. |
| [#223](https://github.com/quelea-projection/Quelea/issues/223) | Please release Quelea into Arch LInux User Repository(AUR) | There is no Arch Linux package yet. |
| [#151](https://github.com/quelea-projection/Quelea/issues/151) | Translation of section titles. | The interface is translated into Dutch, German, French and Spanish; section titles in lyrics are shown as written. |
| [#118](https://github.com/quelea-projection/Quelea/issues/118) | Allow comments to band to be added | There are no stage-only notes yet. |
| [#105](https://github.com/quelea-projection/Quelea/issues/105) | Enable remote control via configurable midi messages | No MIDI control yet. |
| [#29](https://github.com/quelea-projection/Quelea/issues/29) | Enable partial formatting (maybe using formatting tags) | No inline formatting yet. |

### Not ported / not applicable

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#750](https://github.com/quelea-projection/Quelea/issues/750) | Latest CI release doesn't generate video thumbnails if the library is large | Cantibeam has no video library yet. |
| [#749](https://github.com/quelea-projection/Quelea/issues/749) | Video library scrollbar becomes too small when video library is big (300 approx) | Cantibeam has no video library yet. |
| [#708](https://github.com/quelea-projection/Quelea/issues/708) | quelea and planning centre | Done: songs import from Planning Center (File > Import songs from other programs), and File > New schedule from Planning Center makes a schedule from an upcoming plan. |
| [#693](https://github.com/quelea-projection/Quelea/issues/693) | Kubuntu install unable to access config files | Java packaging issue. Cantibeam is one self-contained binary with a per-user install script. |
| [#657](https://github.com/quelea-projection/Quelea/issues/657) | Can't find Quelea on Play Store | There is no Android app. |
| [#652](https://github.com/quelea-projection/Quelea/issues/652) | official 2024 version for mac os doesn't even work, (m1 chip) | Cantibeam has no macOS build. |
| [#608](https://github.com/quelea-projection/Quelea/issues/608) | Opensong import problem | OpenSong is not among the song importers yet. |
| [#582](https://github.com/quelea-projection/Quelea/issues/582) | Improve import from VideoPsalm to include chords, song numbers and verse/chorus tags. | VideoPsalm is not among the song importers yet. |
| [#554](https://github.com/quelea-projection/Quelea/issues/554) | Option to cast to Android TV box | Out of scope. |
| [#533](https://github.com/quelea-projection/Quelea/issues/533) | Error adding Bible passage to the schedule with Mobile Remote via browser | The remote cannot add Bible passages to the schedule. |
| [#525](https://github.com/quelea-projection/Quelea/issues/525) | Option to allow import all items from Planning Center, not only songs and media | Done: File > New schedule from Planning Center brings in every item of a plan; songs come from the library or Planning Center, other items become text slides. |
| [#521](https://github.com/quelea-projection/Quelea/issues/521) | Easyworship 2009 database import is runnning with unicode issues (Brazilian Portuguese) | EasyWorship 2009 keeps songs in a Paradox database, which the importer does not read; EasyWorship 6 and 7 are supported. |
| [#515](https://github.com/quelea-projection/Quelea/issues/515) | Zionworx  2.6 database Garbled characters when importing Chinese lyrics | ZionWorx is not among the song importers yet. |
| [#499](https://github.com/quelea-projection/Quelea/issues/499) | Notes or images on for preview for musicians in the remote app during live performance | The remote shows the slide texts and the lyrics page can show chords, but there are no notes for musicians. |
| [#364](https://github.com/quelea-projection/Quelea/issues/364) | Feature Request: Trimming options on video and audio playback | Video and audio play in full; trimming is not there. |
| [#357](https://github.com/quelea-projection/Quelea/issues/357) | Spotify Music | Out of scope. |
| [#356](https://github.com/quelea-projection/Quelea/issues/356) | OBS | Out of scope; the projector window can be captured as a window source. |
| [#342](https://github.com/quelea-projection/Quelea/issues/342) | Search Box in Images and Videos Tabs | Cantibeam has no image or video library tabs yet. |
| [#292](https://github.com/quelea-projection/Quelea/issues/292) | Easyworship 2007 importer | EasyWorship 2007 keeps songs in a Paradox database, which the importer does not read. |
| [#257](https://github.com/quelea-projection/Quelea/issues/257) | Universal java installer cannot create linux shotcut properly | Java installer issue. The Linux package has its own desktop entry and icon. |
| [#157](https://github.com/quelea-projection/Quelea/issues/157) | Music Edit Tool Issue | A bug in Quelea's editor. |

## Pull requests

### Fixed in Cantibeam

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#752](https://github.com/quelea-projection/Quelea/pull/752) | Add option to show song section tags on stage view ( Per #524 ) | Same idea, done in Cantibeam's stage view (see #524). |
| [#720](https://github.com/quelea-projection/Quelea/pull/720) | Send the projector output over NDI | The projector picture, notices and logo included, is sent as an NDI source at 30 frames a second. |
| [#246](https://github.com/quelea-projection/Quelea/pull/246) | New theme option: Lyrics all uppercase | Theme option ALL CAPS. |
| [#190](https://github.com/quelea-projection/Quelea/pull/190) | Projector Screen Margins | Implemented as a theme margin, so different themes can use different margins (see #145). |

### Already works in Cantibeam

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#739](https://github.com/quelea-projection/Quelea/pull/739) | Apply server, PowerPoint, video tab and theme settings without a restart | Options take effect when you press OK; no restart is needed. |
| [#660](https://github.com/quelea-projection/Quelea/pull/660) | Added fading to lyric backgrounds on slide transitions | The whole slide crossfades, background included. |

### Partly covered

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#751](https://github.com/quelea-projection/Quelea/pull/751) | GPU accelerated video | Videos are decoded by VLC and drawn by the slide renderer; there is no separate GPU video path. |
| [#727](https://github.com/quelea-projection/Quelea/pull/727) | Remote Control v2: JSON API, WebSocket events, pairing and a new web remote | A new web remote and lyrics page with a JSON state endpoint and instant updates through long polling; no WebSockets or pairing. |

### Candidate for later

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#738](https://github.com/quelea-projection/Quelea/pull/738) | Set the size of translations in the theme | Translations are drawn at 75% of the main text size. |
| [#737](https://github.com/quelea-projection/Quelea/pull/737) | Show TIFF images | TIFF images are not decoded by Cantibeam's image library. |

### Not ported / not applicable

| # | Title | In Cantibeam |
| --- | --- | --- |
| [#742](https://github.com/quelea-projection/Quelea/pull/742) | Give each translation on a slide its own colour | A Cantibeam passage shows one Bible version. |
