# scrap 2.1 for Mac

Features ported from the iPhone version (`~/scrapiOS/SCRAP_2.1.md`) and adapted for the Mac, plus two from the Windows version. Versioned 2.1; release notes in `docs/release-notes/2.1.txt`.

---

# Staying signed in

- A single "invalid session key" error (error 9) from last.fm no longer clears the session in memory. last.fm session keys never expire, so scrap marks itself offline and keeps scrobbles queued instead.
- The iPhone's Keychain fix (readable after first unlock) isn't needed on the Mac: the login keychain is unlocked whenever you're logged in.

# Ignored scrobbles explained

When last.fm ignores a scrobble, the status now says why: artist ignored, track ignored, timestamp too old or too new, or daily limit reached.

---

# Tilting artwork

On artist, album, song and tag pages, the big cover or artist photo turns in 3D.

- The Mac has no motion sensors, so it **turns toward the pointer** while the pointer is over it (up to 12° each way), with a glare and shadow that follow, and springs back flat when the pointer leaves.
- **Settings → General → Tilt artwork** (on by default).
- Off in **Low Power Mode** (the toggle greys out and says so) and with **Reduce Motion**.

# last.fm artwork in Now Playing

**Settings → General → last.fm artwork in Now Playing** (off by default). Uses last.fm's cover instead of the one from Apple Music or the browser, and falls back to that one when last.fm has none.

---

# Your listens

A fourth stat on artist, album and song pages: every scrobble that credits the artist (collaborations and features), albums with the same name that credit the main artist (*ADL* by Yeat also counts *ADL* by Yeat & Don Toliver), and songs with or without "(feat. …)". The rules are the same as on the iPhone, including the shared band and duo list.

- **Settings → General → Your listens → Scan library / Rescan library**, with **Last scanned** next to it.
- A capsule at the top of the window shows progress, then "Your listens are ready" or "Couldn't scan your library".
- After a scan, an ⓘ next to **Your listens** opens a popover explaining that page's count and the scan date. Before a scan the stat shows "—", with a tooltip pointing to settings.
- **Your listens by artist**: on a collaboration's artist page, a tile per credited artist (up to 9) with their own listens, opening their page. Replaces the top-row stat there, which would repeat Your scrobbles. Before a scan, it shows each artist's scrobbles. Ported from Windows.
- **Refresh reminders**: a notification two weeks after each scan, on by default.
- Saved per account in `~/Library/Application Support/scrap/YourListens/`.

---

# Profile

## This week and This month

New chart periods, separate from Last 7 days and Last 30 days. **This week** starts on the Mac's first day of the week (region, or **System Settings → General → Language & Region → First day of week**).

## Period pace

For **This week**, **This month** and **This year**, a card under the period picker:

- Scrobbles so far, in large text.
- "So far this week, you're averaging more / fewer / around the same scrobbles per day than you did last week" (within 10% counts as around the same).
- **Avg. scrobbles per day** bars: the current period highlighted ("This week (14 Dec – Today)"), the previous one under it ("Last week (7 Dec – 13 Dec)", "Last year (2025)").

## Pro badge

A white-on-black **last.fm pro** capsule after the display name (or the username when there's none), for Pro subscribers.

## Overall stats note

Under **last.fm and You**: "Your overall stats: everything you've listened to since you made your last.fm account in *Month Year*."

---

# Preferred covers for last.fm Pro

Pro members' preferred album covers, read from their own top albums (album.getInfo only returns the default). Pro is detected from `subscriber` in user.getInfo, and non-Pro accounts skip this.

- Up to 10,000 albums, cached in `~/Library/Caches/scrap/` and refreshed every 6 hours.
- Used in Now Playing (cover, top tracks and top albums), album pages, the album art on song pages, profile charts and See more.
- **Discord**: used for the Rich Presence cover too, also when the cover is filed under a collaboration's lead artist. **Settings → Discord → Use your preferred covers (last.fm Pro)**, on by default. Ported from Windows.

---

# Smaller changes

- **Friends:** "Now playing" is a small animated waveform right next to the text, instead of a `Label` with a gap.
- **Now Playing:** the note for remote plays says "Playing from another scrobbler, according to last.fm".

---

# Not ported (iPhone only)

- **Missed-play scan fixes** (Nothing found popup, stale list, remembered plays, bottom bar): the Mac has no missed-play scan.
- **Keychain accessibility**: see above.
