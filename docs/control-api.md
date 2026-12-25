# Cantibeam control API

The control API lets other tools drive the live screen: the Cantibeam Stream Deck plugin, the Bitfocus Companion
module, or a script of your own. (A Stream Deck plugged into the Cantibeam computer needs none of this: turn it on
in Options > Stream Deck.) It uses the same commands and state as the phone remote control, with a token
instead of a password sign-in.

## Turning it on

1. In **Options > Network**, turn on **Show the lyrics and a remote control on phones and tablets on this network**.
2. Turn on **Let the Stream Deck plugin, Bitfocus Companion and other tools control the live screen with a token**.
   A token is made at once. **Copy** puts it on the clipboard; **New token** replaces it.
3. Connect to the remote control port (default 1113) of the Cantibeam computer. With **Encrypt the remote control
   (HTTPS)** on (the default), use `https://` and accept Cantibeam's own certificate; otherwise `http://`.

Every request sends the token as `Authorization: Bearer <token>`. A wrong token answers `401`; after five wrong
tries from one address, requests from it answer `429` for five minutes. With the API turned off the paths answer
`404`.

## Reading the state

`GET /api/v1/state` returns:

```json
{
  "version": 42,
  "quiet": 120,
  "closing": false,
  "look": 3,
  "page": { },
  "state": {
    "title": "Psalm 42: 1, 3",
    "index": 0,
    "isBlack": false,
    "isTextHidden": false,
    "isLogoShown": false,
    "isBackgroundHidden": false,
    "areNoticesHidden": false,
    "areCaptionsOn": false,
    "liveItem": 2,
    "scheduleRevision": 7,
    "slides": [ { "label": "Verse 1", "lines": ["..."], "chords": [], "translation": [] } ],
    "schedule": [ { "title": "Welcome", "kind": "Announcement" } ],
    "stage": { "message": "", "showClock": true, "showTimers": true, "itemStartedAt": null, "serviceStartedAt": null, "stopwatch": "0:00", "isStopwatchRunning": false, "transpose": 0 }
  }
}
```

`liveItem` is the position of the live item in `schedule` (from 0), or -1 when nothing is live; `index` is the live
slide. To wait for a change instead of polling, pass the last version: `GET /api/v1/state?v=42` answers as soon as
the state differs, or after 20 seconds with the same state. `wait` shortens that: `?v=42&wait=2` answers after at
most 2 seconds (1 to 20).

`quiet` is how many milliseconds ago Cantibeam's screen last said it is alive (it does several times a second); a
large number means the program hangs, even though its server still answers. `closing` is `true` once Cantibeam is
being closed on purpose. `scheduleRevision` changes whenever the schedule changes.

## The schedule

`GET /api/v1/schedule` returns the schedule as a Cantibeam schedule file (`application/zip`, the `.cbschedule`
format), with its pictures, videos and other media. A standby computer uses it; see below.

## Standby computer

A second Cantibeam can follow this one and take over the projector when it stops answering. On the second computer,
in **Options > Network > Standby computer**, turn on **This computer is a standby**, type this computer's remote
control address (such as `https://192.168.1.20:1113`) and paste its control token. The standby then:

- loads this computer's schedule, again whenever it changes;
- asks for the state every 2 seconds (`?v=...&wait=2`), and trusts the certificate it sees the first time only;
- takes over when there is no answer, or `quiet` stays above the takeover time (default 5 seconds): it shows the
  same item and slide on its own projector, or the words from `slides` when it lacks the item;
- does nothing when `closing` was `true`, or when nothing was live.

**Hand back** in its status bar clears its screen again. With **Show the main computer's live screen here all the
time** it mirrors the live screen continuously, for instance as a second input of a video switcher.

## Sending commands

`POST /api/v1/command` with a JSON body `{ "action": "...", "index": n, "text": "..." }` answers `204`.

| Action | What it does |
|---|---|
| `next`, `previous` | The next or previous slide of the live item. |
| `slide` | Shows slide `index` (from 0) of the live item. |
| `item` | Puts schedule item `index` (from 0) live. |
| `next-item`, `previous-item` | Puts the item after or before the live one live; with nothing live, the first item. |
| `section` | Jumps to a section of the live song by its key in `text`: `C` (chorus), `V2`, `B`. |
| `black`, `hide`, `logo` | Switch Black screen, Hide content and the logo on or off. Hide content leaves only the theme's background, also instead of a picture, a presentation or a video; the state calls it `isTextHidden`. |
| `background`, `notices` | Switch Hide background (the text on black) and Hide notices on or off. |
| `clear` | Clears the live screen. |
| `captions` | Switches live captions on or off (it needs a speech recognition service in Options, AI). |
| `message`, `clear-message` | Shows `text` (at most 200 characters) on the stage view, or removes it. |
| `stopwatch`, `stopwatch-reset` | Starts or pauses the count-up stopwatch, or sets it back to 0:00. |
| `stopwatch-restart` | Starts the stopwatch from 0:00. |
| `music`, `music-stop`, `music-next` | Background music on or off, off, or on to its next file. |
| `music-play` | Plays the music list named in `text`. |
| `signal` | Sends the signal named in `text`, as set up under Options > Signals. |
| `transpose-up`, `transpose-down`, `transpose-reset` | Moves the chords on the stage view and the phone pages a semitone up or down, or back to as written. The song is not changed. |

An unknown action, or a text longer than 200 characters, answers `400`. Commands that need something live are
ignored when nothing is.

## Example

```sh
curl -k -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"action":"section","text":"C"}' https://192.168.1.20:1113/api/v1/command
```

## Ready-made clients

- `integrations/streamdeck`: a plugin for the Elgato Stream Deck program.
- `integrations/companion`: a module for Bitfocus Companion.
