# Remote view: speed and picture quality

## What you choose
In the viewer toolbar, next to the control button, pick a picture quality:

| Mode | Picture size (max width) | Smoothness | Use it for |
|---|---|---|---|
| **Auto** (default) | adapts | adapts | almost always |
| Low (fastest) | 960 px | 15 fps | a weak network |
| Balanced | 1280 px | 20 fps | normal use |
| High | 1920 px | 30 fps | reading small text |
| Max (original size) | the PC's real size | 30 fps | pixel-exact checking on a fast LAN |

The line next to the title shows what you are getting right now: picture size, frames per second, bandwidth, latency and the quality level (1 to 6). "sharp" appears when the still picture has just been re-sent at high quality.

## How it works (and why it is faster than before)
1. **Only what changed is sent.** The screen is cut into 64-pixel blocks; only blocks that changed since the last frame are compressed and sent. A desktop with a cursor moving costs a few kilobytes per frame instead of a whole picture. When more than 60% of the screen changes (a game, a video), one whole-picture frame is sent instead.
2. **Sharp when still.** While things move, the picture is compressed harder to stay smooth. When the screen stops changing for a moment, the whole picture is sent once more at high quality, so text becomes crisp.
3. **No waiting in line.** The viewer confirms every frame it has drawn. The PC allows at most 3 unconfirmed frames, so when the viewer or the network is slow the PC waits and then captures the newest screen. Latency stays small instead of growing into a delay of seconds. Nothing is thrown away on the way, so the picture is never wrong.
4. **Auto quality** uses those confirmations. If a frame takes longer than about 220 ms to be drawn, quality steps down within a second; if frames arrive in under 70 ms for 3 seconds, it steps up one level. It never changes in fixed modes.
5. **A separate video connection.** Video no longer shares the connection that carries commands, and it is sent as plain binary instead of text (about a quarter smaller and cheaper to process). It uses the same security as the rest: encrypted, pinned to your server's certificate, signed in with the PC's key, only while a session is open. The server also checks the structure of every frame before it reaches a browser.

## What it does not do (yet)
- **Primary monitor only**, no sound.
- **Windows secure screens** (UAC prompts, Ctrl+Alt+Del, the sign-in screen) cannot be shown or controlled.
- Capture still uses the standard Windows screen copy. It handles smooth 1080p on a normal PC, but a very busy full-screen game on a weak CPU will lower the frame rate. A faster capture method (DXGI desktop duplication, which also reports exactly what changed) is the next step if you need it.
- Latency is measured to the browser drawing the picture; it does not include the capture itself.
- Video is JPEG, not H.264. H.264 would use less bandwidth for video-like content, but needs a hardware or library encoder on every PC, which this version avoids on purpose.

## Typical numbers (estimates, not measurements)
On a wired LAN, a mostly static desktop should use well under 1 Mbps; scrolling a web page a few Mbps; a full-screen game at High about 15 to 40 Mbps. Expect roughly 30 to 80 ms between a change on the PC and its appearance in the viewer on a good LAN. **These come from the design, not from a test.** Measure with the checklist in the README.
