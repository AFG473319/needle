# Changelog

## Unreleased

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
