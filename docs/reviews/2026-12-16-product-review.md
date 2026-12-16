# Cantibeam product review, December 2026

A critical look at the desktop app and the portal, compared with KerkBeamer (the main Dutch alternative) and ProPresenter (the international reference). Each item says what is wrong or missing, why it matters for a church, and what to build. The ranking is by value for effort.

Sources: the code on `Development` (2026-12-16), kerkbeamer.nl (home, kerkpresentaties, tv-uitzendingen, database, licences, tarieven, the 2026-12-07 news about the new management environment), and renewedvision.com and its support pages (ProPresenter 17-22).

## 1. Fix first: verified bugs

| # | Where | Problem | Fix |
|---|---|---|---|
| B1 | Portal, `ScheduleEditorViewModel.RenewAsync` | **Lost update.** Renewing the lock takes the server's version without checking whether someone else saved in the meantime. A's phone sleeps, the lock expires, B edits and saves, A's page wakes up and renews: A's next Save overwrites B's work without a warning. The same happens with one user in two tabs. `AcquireLockAsync` raises the version by exactly 1, so a jump of more than 1 means another save. | Accept a renewal only when `result.Version == _version + 1`. Otherwise reload and show "Anna changed this schedule while you were away". |
| B2 | Portal, schedule and song editors | **Unsaved work vanishes.** There is no `NavigationLock` or `beforeunload` anywhere. The user guide (`user-guide.md:98`) says the portal reminds you; it does not. On a phone, a screen lock that drops the circuit loses every edit. | `<NavigationLock ConfirmExternalNavigation=...>` in both editors. Better: autosave while holding the lock (see P2). |
| B3 | Portal, lock lost | After the lock is lost, the unsaved items stay on screen in read-only mode, so they look like the saved schedule. | Reload the saved schedule and offer the lost changes as "your version". |
| B4 | Portal, Songs | The label says "Search by title, author, CCLI number or words", but `SongLibraryService.SearchAsync` does not search the lyrics. Volunteers look songs up by a line they remember. The count "{0} songs" hides the 200 cap. | Search the lyrics (the desktop app already has FTS5), and say "first 200 of N". |
| B5 | Portal, schedule list | `@for` without `@key` in the item list: after moving an item with the keyboard, the focus stays on the row, which now holds the other item. | `@key="item"` and explicit focus after moving or removing an item. |

## 2. Portal usability

The portal works, but it is built as an admin tool, while the people who use it are volunteers on a phone on Saturday evening.

**Editing a schedule**
- **P1. Items cannot be edited after they are added.** Text, countdown and Bible items can only be removed and added again, and the new item goes to the end of the schedule. Add inline Edit, and insert after the selected item.
- **P2. Explicit Save plus a 2-minute lock is the wrong model for phones.** Save every change while the user holds the lock, and turn Save into Done. This removes B2 and most of B3.
- **P3. Reordering takes one tap and one server round trip per step.** Moving item 14 to place 2 is 12 taps. Add a drag handle (keep the arrows for keyboard users) and "Move to...".
- **P4. On a phone, the add panel sits below the whole list,** and Save, errors and the "added" message are at the top, off screen. Tapping Add seems to do nothing. Add a sticky bottom bar (Save / Cancel / unsaved mark), show errors next to the form, and a short toast after each add.
- **P5. No undo.** ✕ removes an item at once. Add an Undo link in the message, and a trash with 14-day restore for deleted schedules. Today any member can delete this Sunday's final schedule.
- **P6. Song items are copies.** A typo fixed in the library stays wrong in schedules that already have the song. Show "a newer version is in the library: update?".

**Navigation and wording**
- **P7. Seven menu items in a sticky header** take 2-3 rows (about 150 px) on a phone. Collapse them into a menu below 700 px. Rename "Library" to "Bibles & media" (it is easily confused with Songs) and move Statistics under Organisation.
- **P8. The overview is thin.** Make next Sunday the main card (status, items, who is editing, Open), list drafts due within 7 days, and let "Plan a schedule" open the new-schedule form with the next Sunday filled in.
- **P9. Draft / Final and "Download" are jargon.** A `.cbschedule` file is useless on a phone. Suggested names: "Ready for the church computer" and "Download for Cantibeam".
- **P10. No onboarding.** Owners get no checklist (invite people, add a Bible, link the church computer, plan the first service). The instructions for linking the app are muted grey text on the Organisation page.
- **P11. Accessibility:** tap targets are 36-40 px (aim for 44); ↑ ↓ ✕ are bare characters; headings sit inside `<summary>`; wide tables need horizontal scrolling on phones (use cards).

**Song library**
- **P12. A failed search opens a new-song form** with the misspelt search as its title. This creates duplicates. Offer "new song" as an action, and show "similar songs" (title and first line) before saving.
- **P13. No slide preview while editing lyrics,** no unsaved-changes guard, translation languages as free text ("Dutch", "dutch", "Nederlands" become three), and no "last used" column, although the usage data is there.

**Collaboration features that are missing (KerkBeamer advertises these)**
- **P14. Templates, and copy from a previous service.** Most services have the same structure. With 14-day retention and no templates, every service starts from nothing. This is KerkBeamer's core flow ("Standaard liturgie", "Presentatie vullen vanuit een sjabloon").
- **P15. Notes on the schedule itself,** per schedule and per item, with e-mail notification. Today notes go to one person and nobody hears about them unless they log in.
- **P16. A shareable order of service:** a read-only link or PDF for musicians and readers (with chords for the band), and an ICS calendar feed.
- **P17. Roles per service** (worship leader, reader, sound, beamer) and "my next tasks". This one is larger; do it after P14-P16.

## 3. A third screen

Today the app has two physical outputs: the projector (audience) and the stage view. NDI is a third, software-only output that mirrors the projector. Churches that stream or have a TV in the hall want a **second audience output with its own look**. KerkBeamer sells this as "TV-uitzendingen / aparte layout voor beamer en kerkTV", and ProPresenter calls it Looks. Most often:

- the livestream gets the lyrics as a **lower third** on a key colour (green) or transparent, while the hall projector shows them full screen on the theme background;
- a screen in the hall or the crèche shows the same slides, without black screen or logo;
- a confidence screen for the preacher shows only Bible text and notices.

Proposal for **Output 2** (it fits the existing code: `ProjectorHost` already places two windows, and `SlideView` renders any slide with any theme):

1. **Options > Screens:** a third screen picker, "Second audience screen", next to Projector and Stage, using the same `ScreenMatcher` key logic.
2. **Per output, a look:** "Same as the projector", or a fixed theme for all items (the built-in "Lower Third" theme already exists: green background, bottom-centre text). There is also a choice whether Black / Hide text / Logo apply to this output. A livestream usually keeps the camera picture when the hall goes black.
3. **NDI follows a chosen output** (the projector or output 2), so a stream with lower thirds can go to OBS or vMix without a capture card. Transparent NDI (alpha) instead of the green key is a later step: `NdiOutput` now sends BGRX (no alpha), so it would need BGRA frames rendered on a transparent background.
4. The pre-service check warns when output 2 is chosen but not connected (as it does for the stage view).

Estimated size: medium (a settings model, an Options row, the window in `ProjectorHost`, a theme override in the binding, and tests). It needs no change to the schedule format.

## 4. Features compared with KerkBeamer and ProPresenter

What Cantibeam already does well: free and open source, works offline, imports from Quelea, CCLI reports, two Bible translations side by side, Planning Center, an AI-made schedule, a phone remote and lyrics page, NDI, and a self-hosted portal. KerkBeamer charges €17.50-34 a month plus €1 per song book and per Bible translation per month. ProPresenter costs a yearly licence per machine.

### For Dutch churches (KerkBeamer's strength)

| # | Feature | Why | Size |
|---|---|---|---|
| F1 | **Song book and number** on songs ("Opwekking 733", "Psalm 42", "Liedboek 868"), shown in the footer and searchable as `opw 733` / `ps 42`. | This is how Dutch liturgies are written; the AI order-of-service import would also match far better. Today a song has only title, author and CCLI. | Small-medium (field, search, footer, Quelea/OpenLyrics mapping) |
| F2 | **Verse selection per service:** "Psalm 42: 1, 3 en 5" sings only those verses, without changing the song in the library. | Every Reformed or Protestant service does this. Today `SongItem` always shows the whole song or the song's own sequence. | Medium (schedule-level sequence on `SongItem`, editor UI, schedule format field) |
| F3 | **Service templates** ("Standaard liturgie") in the app and the portal, with fixed parts: welcome, votum and groet, the law, Bible reading, sermon, collection, blessing. | Same as P14; the app needs it too. | Medium |
| F4 | **Liturgy overview slide:** one slide that lists the songs and readings of the service, made from the schedule. | A common Dutch habit ("liturgie op de beamer"). | Small |
| F5 | **Collection and "votum" fixed slides** as ready-made announcement templates. | Small, cuts preparation time. | Small |

We cannot ship copyrighted lyrics like KerkBeamer does (they pay the rights holders through the per-book fee). The free song books (Psalmen 1773, Gereformeerd Kerkboek 2006, 12 Enige Gezangen) could be offered as an optional download.

### Outputs and live control (ProPresenter's strength)

| # | Feature | Why | Size |
|---|---|---|---|
| F6 | **Output 2 with its own look** (section 3). | Livestream lower thirds and hall TVs. | Medium |
| F7 | **Bitfocus Companion / Stream Deck:** a documented control API with a token instead of a password session, plus a Companion module (next, previous, black, logo, clear, go to item, section jump, timers, message). | Many churches already own a Stream Deck; ProPresenter has an official plugin. The `/api/command` endpoint is most of the way there. | Small-medium |
| F8 | **Stage view layouts:** choose what the stage screen shows (current and next slide, chords, clock, timers, message, a picture of the projector), with large text for musicians. | ProPresenter's stage layouts are a major reason churches buy it. Today the stage view is one fixed layout. | Medium |
| F9 | **Layers you can clear one by one:** background, slide text, announcement/notice, logo. For example, keep the video background running while you clear the text, or hide only the notices. | Live operators need this; there is some of it now (Hide text). | Medium |
| F10 | **Transitions per item or theme** (cut, fade, longer fade), and a fade for audio. | Today there is one global fade time. | Small |
| F11 | **Timers on slides:** a `{timer:Sermon}` or `{clock}` placeholder in announcement text, and timers started by an item going live. | The countdown item covers one case; this generalises it. | Small-medium |
| F12 | **Video input as a background** (a camera or capture card via VLC's dshow/v4l2), for example the pulpit camera behind the lyrics, or picture-in-picture for the hall screen. | KerkBeamer's TV add-on and ProPresenter both do this. | Medium-large |
| F13 | **Timed schedule start:** start the pre-service loop at a set time (for example 9:45), and a countdown that goes to the first item at 0. | The operator can then arrive at 9:55 and nothing has to be started by hand. | Small |

### Preparation and content

| # | Feature | Why | Size |
|---|---|---|---|
| F14 | **Slide editor for announcements:** several text boxes, a title style, an image or QR code on the slide. | Announcements are plain text today; ProPresenter and KerkBeamer let you design slides. Start small: a title line and an optional picture or QR code (the app already makes QR codes). | Medium |
| F15 | **Media bin:** folders, thumbnails, and drag from the bin to the schedule or straight to live. | The Media tab is a flat list. | Small-medium |
| F16 | **Live captions / sermon subtitles** via an AI speech-to-text service, shown on output 2 or the lyrics page, optionally translated. | Accessibility and bilingual services; no competitor does this natively. The AI plumbing (`AiClient`) exists. | Large |
| F17 | **SongSelect search inside the app** (the official API needs a partner contract; until then, keep the file import). | ProPresenter has it. | Depends on CCLI |
| F18 | **Two-way Planning Center sync** instead of a one-off import. | ProPresenter does it, but few Dutch churches use Planning Center. | Medium; low priority |

## 5. Suggested order

1. **Now (small, prevents data loss):** B1-B5.
2. **Portal release "for volunteers":** P1, P2, P4, P5, P7, P8, P12, P14 (templates and copy from a previous service).
3. **App release "Dutch liturgy":** F1, F2, F3, F4.
4. **App release "outputs":** F6 (output 2 / livestream lower thirds), F7 (Companion), F8 (stage layouts), F10.
5. **Later:** F9, F12, F14, F15, P15-P17, F16.
