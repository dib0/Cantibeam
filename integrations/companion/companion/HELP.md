## Cantibeam

Controls [Cantibeam](https://github.com/dib0/Cantibeam), the free church presentation program, over the network.

### Setting up

1. In Cantibeam, open **Options > Network**. Turn on the lyrics page and remote control, tick **Let the Stream Deck plugin, Bitfocus Companion and other tools control the live screen with a token**, and press **Copy** next to the token.
2. In this connection, fill in the address of the Cantibeam computer, the remote control port (default 1113) and the token. Leave **Encrypted (HTTPS)** on when it is on in Cantibeam.
3. Over HTTPS, the module remembers Cantibeam's own certificate on the first connection and refuses another one afterwards, so the token is never sent to another computer. Compare the fingerprint with the one in Cantibeam's Options > Network. After making a new certificate in Cantibeam, empty the fingerprint field.

### Actions

Next and previous slide, Go to slide, Next and previous item, Go to item, Go to section of the live song (C, V2, B), Black screen, Hide content, Hide background, Hide notices, Logo, Clear, Stage message (variables allowed) and Clear stage message.

### Feedbacks

Black screen is on, Content is hidden, Background is hidden, Notices are hidden, Logo is showing, Item is live and A stage message is showing.

### Variables

`title`, `slide`, `slides`, `section`, `item`, `item_title`, `next_item_title`, `items`, `message`, `black`, `text_hidden`, `background_hidden`, `notices_hidden` and `logo`, for example `$(cantibeam:title)`.

### Presets

Ready-made buttons for slides, items 1 to 8, sections, the screen and the stage message.
