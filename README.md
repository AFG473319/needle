# Needle

Fast, lightweight, offline Windows desktop music player built with C#, .NET 10, WPF, and NAudio.

## Screenshots

![Needle home screen](docs/screenshots/home.png)

Home shelves for recently played and recently added music.

![Needle albums view](docs/screenshots/albums.png)

Album covers in a grid for multi-track releases; open one to browse its songs.

![Needle now playing view](docs/screenshots/now-playing.png)

Now Playing with synced `.lrc` lyrics.

## Features

- **Offline & non-destructive:** Zero telemetry, zero logins, and no network call unless you start one yourself (see *Metadata editing* below). Audio files are never renamed, moved, or deleted, and are modified only if you tick **Also write tags to audio file(s)** in the Edit Info dialog.
- **Folder-based library:** Choose a local music folder for recursive indexing in SQLite (`LocalAppData\Needle\needle.db`) with instant startup from cache, manual rescan, and optional file watcher. Cover art comes from embedded tags or folder images (`cover.jpg`, `folder.jpg`, and similar).
- **Playback & queue:** Play/Pause, Previous, Next, accurate seek bar, persisted volume and mute, non-repeating Fisher-Yates **Shuffle**, 3-state **Repeat** (`Off -> All -> One`), Up Next queue (Play Next, Add to Queue, reorder, remove, clear), multi-track selections with bulk actions (play next, add to playlist, favorite, batch-edit, show in Explorer), and session restore on reopen — including queue position and window size, position, and maximized state.
- **System tray & taskbar hover controls:** Minimize or close to the system tray with context menu controls (Play/Pause, Next, Previous, Mute, Show, Exit). Native Windows taskbar thumbnail toolbar buttons provide Previous, Play/Pause, and Next controls on hover.
- **Media keys & shortcuts:** Global media key support, Windows System Media Transport Controls (SMTC) integration, and keyboard shortcuts (`Space`, `Enter`, `Left`/`Right`, `Ctrl+Left`/`Right`, `Ctrl+F`, `M`, `S`, `R`, `Esc`).
- **Library views:** Songs are first-class — singles and untagged songs are never forced into fake albums. Home shelves (recently played and recently added) mix individual song cards with album cards for multi-track releases, and right-clicking a song card acts on that song alone. Browse via Songs, Albums (cover grid for multi-track releases), Artists, Music folders, Favorites, custom Playlists (create, rename, delete, reorder), instant search, sorting by title, artist, album, duration, date added, or play count, and play/shuffle-play for any page's songs.
- **Lyrics & sleep timer:** Adjacent `.lrc` files are picked up automatically and the active line is highlighted in Now Playing (click a line to seek). A track without lyrics offers **Find lyrics online**, which asks LRCLIB (no key, no sign-in) — synced lyrics are preferred, plain lyrics are timed evenly across the track — and caches the result locally as `.lrc`. **Cache missing lyrics** (Settings) does this for every track missing lyrics, in the background. Includes a sleep timer (`15/30/45/60 min` or end of track).
- **Listening history & Wrapped:** Logs actual listening time locally in SQLite (`play_history`) once at least 30 seconds (or 50% of a track shorter than 60 seconds) is played. Browse any month or year, export the summary card as a local PNG, or open **Play story**: a deck of nine story cards (top artist, on repeat, top lists, the numbers) that you step through with the arrow keys and export one page or all of them as sharp PNGs.
- **Metadata editing:** Right-click a track (or a multi-track selection for batch edits) and choose **Edit info…** to change its title, artist, or album. Edits are stored as overrides in the database and survive rescans, so the files stay untouched. **Clean watermarked tags** (Settings) strips site names and URLs from messy titles, with an editable block list. Every artist gets a picture automatically from their covers, or one you choose.
- **Optional online metadata lookup:** From the Edit Info dialog, **Look up online** searches MusicBrainz by default — or the iTunes Search API or YouTube Music when you pick that source — and shows matching releases and their track lists. Nothing changes until you press **Use this release**; the cover, if found, is saved to the local cache. YouTube Music access is unofficial (no sign-in) and may stop working. An optional proxy for lookups can be set in Settings. It works offline-safe: with no connection you simply get a clear message.
- **Bulk artist-info fix:** Settings' **Identify missing artists** runs the same sources over every track missing an artist (albums are optional). You can switch source (MusicBrainz, iTunes, or YouTube Music) before and during the run, review and tick matches before applying, and use the **Try iTunes & YouTube Music for the rest** fallback for songs the first source didn't match. Only the library database changes — audio files are never rewritten here.

## Audio Format Support

| Format | Backend | Notes |
| --- | --- | --- |
| MP3 | NAudio (`AudioFileReader`) | Native support |
| WAV | NAudio (`AudioFileReader`) | Native support |
| FLAC | Windows Media Foundation fallback | Built into Windows 10/11 |
| M4A / AAC | Windows Media Foundation fallback | Built into Windows 10/11 |
| OGG Vorbis | `NAudio.Vorbis` (`VorbisWaveReader`) | Included via NuGet |

Unsupported or corrupt files are skipped cleanly with a status message instead of crashing.

## Requirements

Windows 10 version 2004 (build 19041) or Windows 11, 64-bit. The portable executable and the setup need no separate .NET install. Downloads are not code-signed yet, so Windows SmartScreen may show an "unknown publisher" warning; release assets include SHA-256 checksum files next to the downloads. FLAC and M4A/AAC playback uses Windows media components — on Windows N editions the Media Feature Pack may be required.

## Building & Publishing

### GitHub Actions (Windows runner)

Push to `main` or run the **Build Needle** workflow manually from the Actions tab. It restores, compiles, smoke-tests, and uploads both the portable single-file executable (`Needle-win-x64`) and the per-user installer (`Needle-setup-win-x64`, built with Inno Setup from `installer/Needle.iss`).

Pushing a `v*` tag such as `v1.0.0` (matching the version in `Directory.Build.props`) additionally creates a GitHub Release with both files attached as `Needle-<version>-portable.exe` and `Needle-<version>-setup.exe`, plus SHA-256 checksum files.

### Local (.NET 10 SDK)

```powershell
dotnet build Needle.sln
dotnet publish src/Needle/Needle.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```

The resulting `publish/win-x64/Needle.exe` is a single file of about 74 MB and runs portably with no separate .NET runtime installation required.

To build the installer instead (requires [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
.\installer\build-installer.ps1
```

This publishes the app and writes `publish\installer\NeedleSetup.exe`, a per-user installer that needs no administrator rights.

## License

MIT — see [LICENSE](LICENSE).
