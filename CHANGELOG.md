# Changelog

## 1.1.0

- Retargeted to .NET 10 (Windows 10 2004 or Windows 11, 64-bit) and updated dependencies. .NET 8 ended support in November 2026.
- Scanner deletions are scoped to the music folder and skipped when a scan is incomplete; switching the music folder now asks first.
- Database schema is versioned with a backup before migration; settings save atomically; queue position saves no longer rewrite the whole queue.
- Hardened library identity: Unicode-aware path matching with healing of case-duplicate tracks, rename adoption that preserves favorites, playlists and history, validated atomic backup restore, and an atomic music-folder switch.
- Added a hideable right-hand panel (player-bar icon) with the current track, a collapsed lyrics preview around the active line, and Up Next. Full lyrics remain in the full-screen view.
- Artwork loads lazily in the background, and the shuffle order survives queue edits.
- Queue and playlist tracks can be reordered from their menus; keyboard focus is visible, shortcuts no longer hijack focused buttons and sliders, and unplayable files are skipped automatically.
- Releases ship SHA-256 checksums next to the downloads, and the installer can optionally remove library data on uninstall.
