# Cantibeam plugin for the Elgato Stream Deck program

Keys for the Elgato Stream Deck program (and Stream Deck Mobile) that control Cantibeam over the network, through
its [control API](../../docs/control-api.md). To use a Stream Deck plugged into the Cantibeam computer without the
Elgato program, you need no plugin: turn it on in Cantibeam under **Options > Stream Deck**.

## Actions

| Action | What it does | Lights up |
|---|---|---|
| Previous slide, Next slide | The previous or next slide of the live item. | |
| Previous item, Next item | Puts the item before or after the live one live. | |
| Black screen | Black screen on or off. | red while black |
| Hide content | Hides or shows the text, picture or presentation; the background stays. | orange while hidden |
| Hide background | The text without the background picture or video. | orange while hidden |
| Hide notices | Takes the scrolling notices off the projector. | orange while hidden |
| Logo | Shows or hides the logo. | blue while shown |
| Clear | Clears the live screen. | |
| Go to section | Jumps to a section of the live song: C, V2, B. | |
| Go to item | Puts item *n* of the schedule live; the key shows its title. | green while live |
| Stage message | Shows the text on the stage view. | orange while shown |
| Clear stage message | Removes the stage message. | while a message shows |

## Setting up

1. In Cantibeam, **Options > Network**: turn on the lyrics page and remote control, tick **Let the Stream Deck
   plugin, Bitfocus Companion and other tools control the live screen with a token**, and press **Copy** next to the
   token.
2. Double-click `Cantibeam.streamDeckPlugin` (from the release page) to install it, and drag Cantibeam actions onto
   keys.
3. In the settings of any Cantibeam key, fill in the address of the Cantibeam computer with the remote control
   port, such as `192.168.0.120:1113`, and paste the token. These settings are shared by all Cantibeam keys.

Over HTTPS, the plugin remembers Cantibeam's own certificate the first time and refuses another one afterwards, so
the token is never sent to a computer that pretends to be Cantibeam. Compare the fingerprint in the key settings
with the one in Cantibeam's Options > Network. After making a new certificate in Cantibeam, press **Forget
certificate**.

## Development

The plugin is plain JavaScript for the Node.js runtime of the Stream Deck program, with no packages:
`bin/plugin.js` talks to the Stream Deck program, `bin/cantibeam.js` to Cantibeam, and `pi/settings.html` is the
key settings page. Run the tests with `node --test "integrations/streamdeck/test/*.test.js"`, and build
`artifacts/integrations/Cantibeam.streamDeckPlugin` with `build/pack-integrations.ps1`.
