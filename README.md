# Needle

Fast, lightweight, offline Windows desktop music player built with C#, .NET 8, WPF, and NAudio.

## Features

- **Offline & non-destructive:** Zero telemetry, zero network calls, zero logins. Audio files are opened read-only and never modified, renamed, or moved.
- **Folder-based library:** Choose a local music folder for recursive indexing in SQLite (`LocalAppData\Needle\needle.db`) with instant startup from cache, manual rescan, and optional file watcher.
- **Playback & queue:** Play/Pause, Previous, Next, accurate seek bar, persisted volume and mute, non-repeating Fisher-Yates **Shuffle**, 3-state **Repeat** (`Off -> All -> One`), Up Next queue (Play Next, Add to Queue, reorder, remove, clear), and session restore on reopen.
- **System tray & taskbar hover controls:** Minimize or close to the system tray with context menu controls (Play/Pause, Next, Previous, Mute, Show, Exit). Native Windows taskbar thumbnail toolbar buttons provide Previous, Play/Pause, and Next controls on hover.
- **Media keys & shortcuts:** Global media key support, Windows System Media Transport Controls (SMTC) integration, and keyboard shortcuts (`Space`, `Left`/`Right`, `Ctrl+Left`/`Right`, `Ctrl+F`, `M`, `S`, `R`).
- **Library views:** All Tracks, Albums (cover grid), Artists, Folders, Favorites, custom Playlists (create, rename, delete, reorder), instant search, and sorting.
- **Synced lyrics & sleep timer:** Automatically parses adjacent `.lrc` files offline and highlights the active line inside the Now Playing view. Includes a sleep timer (`15/30/45/60 min` or end of track).
- **Listening history & Wrapped:** Logs actual listening time locally in SQLite (`play_history`) once at least 30 seconds (or 50% of a track shorter than 60 seconds) is played. Browse any month or year and export the summary card as a local PNG.

## Audio Format Support

| Format | Backend | Notes |
| --- | --- | --- |
| MP3 | NAudio (`AudioFileReader`) | Native support |
| WAV | NAudio (`AudioFileReader`) | Native support |
| FLAC | Windows Media Foundation fallback | Built into Windows 10/11 |
| M4A / AAC | Windows Media Foundation fallback | Built into Windows 10/11 |
| OGG Vorbis | `NAudio.Vorbis` (`VorbisWaveReader`) | Included via NuGet |

Unsupported or corrupt files are skipped cleanly with a status message instead of crashing.

## Building & Publishing

### GitHub Actions (Windows runner)

Push to `main` or run the **Build Needle** workflow manually from the Actions tab. It restores, compiles, and uploads the portable single-file `Needle.exe` artifact (`Needle-win-x64`).

### Local (.NET 8 SDK)

```powershell
dotnet build Needle.sln
dotnet publish src/Needle/Needle.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```

The resulting `publish/win-x64/Needle.exe` runs portably with no separate .NET runtime installation required.
