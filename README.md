# Needle

Fast, lightweight, offline Windows desktop music player built with C#, .NET 10, WPF, and NAudio.

## Screenshots

![Needle home screen](docs/screenshots/home.png)

Home shelves for recently played and recently added music.

![Needle albums view](docs/screenshots/albums.png)

Album covers in a grid for multi-track releases; open one to browse its songs.

![Needle now playing view](docs/screenshots/now-playing.png)

Now Playing with synced `.lrc` lyrics.

![Needle download page](docs/screenshots/download.png)

Download page: search YouTube or paste a link, pick a result, and save it to a folder.

## Features

- **Offline-first & full control of your files:** Zero telemetry, zero logins, and no network call unless you start one yourself (see *Metadata editing* and *Download page* below). Needle never edits, renames or deletes your audio files on its own — but you can edit tags, covers and file names directly on the original files from the app whenever you choose. Audio streams themselves are never re-encoded or altered.
- **Folder-based library:** Choose a local music folder for recursive indexing in SQLite (`LocalAppData\Needle\needle.db`) with instant startup from cache, manual rescan, and optional file watcher. Cover art comes from embedded tags or folder images (`cover.jpg`, `folder.jpg`, and similar).
- **Playback & queue:** Play/Pause, Previous, Next, accurate seek bar, persisted volume and mute, non-repeating Fisher-Yates **Shuffle**, 3-state **Repeat** (`Off -> All -> One`), Up Next queue (Play Next, Add to Queue, reorder, remove, clear), multi-track selections with bulk actions (play next, add to playlist, favorite, batch-edit, show in Explorer), and session restore on reopen — including queue position and window size, position, and maximized state.
- **Volume normalization:** Settings → Sound keeps quiet and loud songs at a steady level. Needle measures each song's loudness on this computer once, then turns quiet tracks up and loud ones down during playback, matching either average loudness or peaks. Your audio files are never modified.
- **System tray & taskbar controls:** Minimize or close to the system tray with context menu controls (Play/Pause, Next, Previous, Mute, Show, Exit). Native Windows taskbar thumbnail toolbar buttons provide Previous, Play/Pause, Next, and Favorite on hover, and the Windows volume mixer and media controls show the song that is playing.
- **Media keys & shortcuts:** Global media key support, Windows System Media Transport Controls (SMTC) integration, and keyboard shortcuts (`Space`, `Enter`, `Left`/`Right` seek, `Ctrl+Left`/`Right` previous/next, `Up`/`Down` volume, `M`, `F` favorite, `S`, `R`, `Ctrl+F`, `F2` rename file, `Ctrl+E` edit info & cover, `Esc` close panel or clear selection).
- **Library views:** Songs are first-class — singles and untagged songs are never forced into fake albums. Home shelves (recently played and recently added) mix individual song cards with album cards for multi-track releases, and right-clicking a song card acts on that song alone. Browse via Songs, Albums (cover grid for multi-track releases), Artists, Music folders, Favorites, custom Playlists (create, rename, delete, reorder), instant search, sorting by title, artist, album, duration, date added, or play count, and play/shuffle-play for any page's songs. A hideable side panel shows the current track, a compact lyrics preview around the active line, and the Up Next queue.
- **Download page:** Search YouTube or paste a link from YouTube Music, SoundCloud, or any other site yt-dlp supports, pick a result from a list with cover thumbnails, and save the audio to a folder you choose. A single-file `yt-dlp.exe` ships next to the app, so nothing else needs installing; downloads are rate-limited to 20 MB/s and only start when you press the button. Thumbnails are fetched only for results of a search you explicitly run and cached locally under `LocalAppData`. New files are given a clean name without `[video-id]` brackets, and clean title/artist tags plus the thumbnail cover art are embedded into the downloaded audio file itself. Songs saved inside your music folder join the library automatically. Nothing is streamed or played from the network. If YouTube blocks a download with "Sign in to confirm you're not a bot", **Cookies for YouTube → Set up cookies…** on the Download page walks you through getting your own cookies — either exporting a `cookies.txt` file with a browser extension (easiest) or copying a `Cookie` header from browser DevTools without any extension. You can pick the `cookies.txt` file, paste its text, or paste the raw header; Needle checks it and saves a clean copy locally at `LocalAppData\Needle\cookies\cookies.txt` (never in the database and never printed on a command line) and passes it to yt-dlp with `--cookies` only while enabled. Cookies never leave your PC through Needle and can be removed with one click.
- **Lyrics & sleep timer:** Adjacent `.lrc` files are picked up automatically and the active line is highlighted in Now Playing (click a line to seek). A track without lyrics offers **Find lyrics online**, which asks LRCLIB (no key, no sign-in) — synced lyrics are preferred, plain lyrics are timed evenly across the track — and caches the result locally as `.lrc`. **Cache missing lyrics** (Settings) does this for every track missing lyrics, in the background. Includes a sleep timer (`15/30/45/60 min` or end of track).
- **Listening history & Wrapped:** Logs actual listening time locally in SQLite (`play_history`) once at least 30 seconds (or 50% of a track shorter than 60 seconds) is played. Browse any month or year, export the summary card as a local PNG, or open **Play story**: a deck of nine story cards (top artist, on repeat, top lists, the numbers) that you step through with the arrow keys and export one page or all of them as sharp PNGs.
- **Metadata, cover & file-name editing (single or batch):** Right-click a song for **Edit info & cover…** (`Ctrl+E`) and **Rename file…** (`F2`) right on the menu, or use **Tags, cover & file** to push what Needle shows into the original audio files. Albums, artists, Home cards and page **More** menus offer the same direct edit action; selecting rows also shows an action bar above the player bar. It offers:
  - **Edit info & cover…** — set **title**, **artist**, **album** and **track number** for one song, or in batch mode edit only the **artist** or **album** boxes you type in (untouched boxes keep each song's own value, and **Clear** empties a field on all selected songs). Expand **Find & replace titles or renumber tracks** to strip prefixes from titles or number a batch in list order. **Choose…** embeds any local JPG/PNG/BMP as JPEG cover art, **Remove** clears it, and **Look up online** fills tags from MusicBrainz, iTunes or YouTube Music.
  - **Apply changes to the original audio files** is on by default; untick it for library-only edits (SQLite overrides for tags, track number and cover). Saving to files writes the values Needle shows (including cleaned tags and earlier library-only edits), skips files that already match without touching their timestamps, and refreshes only the edited files rather than rescanning the whole library. **Revert to file tags** asks first and restores tag, track number and cover overrides without touching files on disk. Optional pattern renaming (`Artist - Title`, `Title`, `Track number - Title`) shows a live `old → new` preview with collision-free names, or a custom name for one song — never overwriting an existing file, and keeping adjacent `.lrc` lyrics attached. Playlists, favorites, play counts, history and queue follow renames automatically.
  - **Copy library tags & cover to files…** — writes what Needle already shows (cleaned tags, your edits and cover art) into the original files without changing any values. The review window compares each file against the tags and cover Needle shows, counts how many files will actually change, and previews old → new values and optional pattern renaming; already-matching files and read-only or playing files are reported before you apply. Use it on a selection, an album, an artist, or for the whole library via Settings → *Write library tags & covers to files* → **Review & write…**.
  - **Rename file…** (single song) for a quick filename change, and **Fill album & cover online…** for online lookup. Read-only, locked (currently playing) or unsupported files fail gracefully with a clear summary, and audio streams are never touched. **Clean watermarked tags** (Settings) strips site names and URLs from messy titles, with an editable block list. Every artist gets a picture automatically from their covers, or one you choose.
- **Optional online metadata lookup:** From the Edit Info dialog, **Look up online** searches MusicBrainz by default — or the iTunes Search API or YouTube Music when you pick that source — and shows matching releases and their track lists. Nothing changes until you press **Use this release**; the cover, if found, is saved to the local cache. YouTube Music access is unofficial (no sign-in) and may stop working. An optional proxy (Settings → Online & privacy) can be set for online lookups and downloads; it is never used for playback or scanning. It works offline-safe: with no connection you simply get a clear message.
- **Bulk artist-info fix:** Settings' **Identify missing artists** (also **Fill album & cover online…** in context menus) runs the same sources over every track missing an artist. Albums are optional: confirmed matches never invent an album for a song without one, and may only correct an existing album tag. You can switch source (MusicBrainz, iTunes, or YouTube Music) before and during the run, review and tick matches before applying, and use the **Try iTunes & YouTube Music for the rest** fallback for songs the first source didn't match. **Also write album info and covers to the original audio files** writes confirmed tags and covers directly into the files (untick it to update only the library database). Settings also offers **Clear one-song album tags** for older libraries that tagged each single with its own title as the album, updating SQLite overrides only.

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

The resulting `publish/win-x64/Needle.exe` is a single file of about 75 MB and runs portably with no separate .NET runtime installation required.

To build the installer instead (requires [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
.\installer\build-installer.ps1
```

This publishes the app and writes `publish\installer\NeedleSetup.exe`, a per-user installer that needs no administrator rights.

## License

MIT — see [LICENSE](LICENSE).
