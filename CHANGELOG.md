# Changelog

## 1.3.1

- **Faster startup and browsing:** Page views and overlay controls are created on demand, restored queue audio loads after the first frame, home covers load asynchronously, and background artwork and Wrapped work is deferred so the window opens sooner.
- **Lighter tag cleaning and database work:** Compiled cleaner patterns are cached and reused, plain tags skip unnecessary cleaner passes, and SQLite WAL mode is set once during schema initialization.
- **Navigation and accessibility:** Album and playlist pages support column-header sorting, artist album counts are faster, shared search inputs keep visible focus rings, and shared animation durations honor the reduced-motion setting.
- **Fixes:** Corrected navigation history restore, queue Escape handling and the playlist prompt heading; added a confirmation guard to the one-song album tag cleanup; isolated yt-dlp cookie storage by data directory; removed unused resources, converters and duplicate view-model work.

## 1.3.0

- **Direct tag, cover and file editing:** Right-click a song, album, artist, Home card, player view or queue item to edit tags, track number and cover art directly on the original audio files, or use the selection action bar and `Ctrl+E` / `F2`. The single and batch Edit dialogs show a live `old → new` rename preview, find-and-replace titles, renumbering, cover embed/remove, and a pre-flight review before bulk writes. **Apply changes to the original audio files** is checked by default, with an explicit library-only option backed by partial SQLite overrides for tags, track number and cover. **Copy library tags & cover to files…** reviews every change before writing, skips already-matching files, and reports read-only, locked or unsupported files clearly. Saving refreshes only the edited files instead of rescanning the whole library; audio streams are never re-encoded.
- **Safer file names and history:** Quick rename (`F2`) validates names as you type and previews the final name; batch renames avoid overwriting existing files, move adjacent `.lrc` lyrics alongside the audio, and keep playlists, favorites, play counts, history, overrides and the active queue attached through renames.
- **Singles are first-class:** Albums are optional across the library. Home mixes individual song cards for singles and untagged tracks with album cards for multi-track releases, and right-clicking a song card acts on that song alone. Online lookup no longer invents album tags for singles or overwrites existing albums, and Settings offers **Clear one-song album tags** as a library-only cleanup for older libraries.
- **Download page improvements:** Search results now show cover thumbnails, downloaded files get clean names without `[video-id]` brackets and clean title/artist tags plus embedded cover art, and YouTube "Sign in to confirm you're not a bot" blocks can be worked around with **Cookies for YouTube → Set up cookies…**. The step-by-step dialog imports a `cookies.txt` file or a `Cookie` header from DevTools with live validation; cookies are converted to a local Netscape `cookies.txt` under `LocalAppData\Needle\cookies` (never stored in SQLite or passed on the command line) and passed to yt-dlp via `--cookies` only while enabled on explicit searches and downloads, with a one-click toggle and removal. Bot-check errors point directly to cookie setup or to refreshing expired cookies.
- **Navigation and browsing:** Back/Forward navigation history, sortable track-list columns, a grouped sidebar that fits standard window heights, a keyboard shortcuts dialog, and a contextual action bar for selected rows.
- **Interface and accessibility:** Stronger active states and tertiary text contrast (WCAG AA), clearer keyboard focus, a resizable window for snap layouts, polished player bar, Now Playing and detail panel views, and reduced-motion support that honors the Windows setting.
- **Verification:** Added offline dialog preview and layout checks (`Needle.Checks --render-dialogs`) and an off-screen JSON-lines harness (`tests/Needle.Harness`) for automated UI checks and screenshots without touching the normal library database.
- **Releases:** GitHub Releases now publish the curated changelog entry for the version instead of only auto-generated commit notes.

## 1.2.3

- Fixed downloads failing with "WinError 448: untrusted mount point" on machines whose PATH contains a junction (for example a driver tool folder): yt-dlp now gets a sanitized PATH with junction/symlink entries removed and the registry PATH merged in, so deno/ffmpeg installed since logon are still found.

## 1.2.2

- Bundled the single-file yt-dlp.exe with both the portable build and the installer, so the Download page works with no separate install and no large dependency downloads (no FFmpeg or Deno needed; ready-made audio files are fetched without merging or converting). Downloads are rate-limited to 20 MB/s, and the help text no longer suggests winget.

## 1.2.1

- Fixed a startup crash: the download progress bar's two-way binding targeted a read-only property, so showing the window threw. The library database was never damaged; the error dialog also no longer blames the database for unrelated startup failures.

## 1.2.0

- Added a Download page: search YouTube or paste a link from YouTube Music, SoundCloud or any other site yt-dlp supports, and save the audio into a chosen folder. Downloads run only when you press the button, through a locally installed yt-dlp (next to Needle.exe, in %LocalAppData%\Needle\tools, or on the PATH); files saved inside the music folder join the library automatically, with title and artist filled in from the search result.
- Added volume normalization (Settings → Sound): each song's loudness is measured locally once, then quiet songs are turned up and loud ones down during playback so the level stays consistent across sources. Choose between matching average loudness or matching peaks. Audio files are never modified.

## 1.1.3

- Made Left/Right seek ±5 seconds consistently regardless of whether a transport button, list row or the seek slider has focus; the seek slider's arrow step now matches the shortcut.

## 1.1.2

- Fixed rename adoption when a file is also retagged, including a column mismatch in the similarity fallback and loss of album-only/artist-only overrides and online cover art.
- Rescans no longer wipe cover art fetched online when the audio file has no embedded or folder cover.
- Fixed search text overflowing the top bar and list header, stale Settings version text and outdated shortcut list.
- Fixed Welcome vinyl rotation origin, durations over 24 hours, the empty-folder placeholder, playlist mosaic order after reordering, volume shortcut focus conflicts, cancellation on Edit Info Cancel, and cancellation-token cleanup in the lookup dialog.

## 1.1.1

- Fixed audio, history, queue and UI state getting out of sync when files are renamed, retagged or deleted while playing: rename adoption now covers files without tag IDs, keeps favorites, play counts, playlist entries, overrides, lyrics and the active listen intact, and never drops valid WAL data during recovery.
- Tag overrides are now partial: editing one field no longer freezes or blanks untouched fields, and case renames preserve them.
- Fixed stale artwork, lyrics, playlists, search layers, duplicate queue rows, favorites and sleep-timer checkmarks; search is cleared when opening another page, and keyboard shortcuts no longer autorepeat toggles.
- Removed the focus outline from the seek and volume sliders, made Up/Down adjust volume everywhere, and added a taskbar favorite button plus the `F` shortcut.
- The Windows volume mixer and media controls now show the playing song, with a quick heart control on the taskbar preview.
- Hardened scans against transient drive errors and dropped watcher events, guarded online lookups against stale windows and tracks, and made malformed `.lrc` lines skip safely.
- Hardened database recovery: a zero-length database restores from its backup, an empty database no longer replaces a healthy backup, and rename adoption rejects placeholder IDs and repeated reports. Playlist reordering tolerates duplicate ids.
- Guarded non-finite values throughout settings, playback, durations and Wrapped charts; fixed small-screen window placement, lyric auto-scroll and shutdown crashes.
- Made online lookups safer: accent-insensitive title matching, verified cover-art responses and file names, cancellable downloads, and disposal-safe lookup windows.
- Fixed history re-entrancy, numeric song titles, long-lyric caching, stale artist images, repeated queue removals and per-keystroke settings writes.
- Added regression checks for the database, formatting, metadata and queue fixes.

## 1.1.0

- Retargeted to .NET 10 (Windows 10 2004 or Windows 11, 64-bit) and updated dependencies. .NET 8 ended support in November 2026.
- Scanner deletions are scoped to the music folder and skipped when a scan is incomplete; switching the music folder now asks first.
- Database schema is versioned with a backup before migration; settings save atomically; queue position saves no longer rewrite the whole queue.
- Hardened library identity: Unicode-aware path matching with healing of case-duplicate tracks, rename adoption that preserves favorites, playlists and history, validated atomic backup restore, and an atomic music-folder switch.
- Added a hideable right-hand panel (player-bar icon) with the current track, a collapsed lyrics preview around the active line, and Up Next. Full lyrics remain in the full-screen view.
- Artwork loads lazily in the background, and the shuffle order survives queue edits.
- Queue and playlist tracks can be reordered from their menus; keyboard focus is visible, shortcuts no longer hijack focused buttons and sliders, and unplayable files are skipped automatically.
- Releases ship SHA-256 checksums next to the downloads, and the installer can optionally remove library data on uninstall.
