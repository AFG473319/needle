# Off-screen test harness

Needle can run in an isolated, off-screen harness mode for automated UI checks, screenshots and state inspection. The window is created at coordinates outside all monitors with activation and taskbar visibility disabled, so nothing appears on the desktop. All communication is line-delimited JSON over stdin/stdout — no sockets, no HTTP, no dialogs, and no writes to the normal library database.

## Run the built-in smoke check

```powershell
dotnet build Needle.sln
dotnet run --project tests/Needle.Harness -- --out <folder>
```

The runner creates a fresh isolated data folder and a small synthetic library (two singles with one-song album tags, one untagged song, and one real two-track album), launches Needle with `--harness --data-dir <folder>`, verifies that none of its native windows intersect any monitor, runs the smoke script, and writes PNG captures to `<folder>\shots`.

Options:

- `--out <folder>` — where data, crash logs and screenshots go (defaults to a fresh folder in the temp directory).
- `--script <file.jsonl>` — run a custom script instead of the built-in smoke check.
- `--music <folder>` — use an existing music folder instead of generating a synthetic library.
- `--exe <path>` — point at a specific `Needle.exe`.
- `--verbose` — print each JSON response.

## Script format

Each non-empty line is a JSON object. `#` comments and blank lines are ignored.

- `{"cmd":"<name>", ...}` — send any command below. Set `"allowFail":true` to continue on a failed command.
- `{"shot":"home.png","target":"page"}` — capture a PNG into `shots`. Targets: `window`, `page`, or `element:<Name>`.
- `{"check":{"counts.tracks":5,"home.recentlyAdded[0].kind":"song"}}` — compare dotted paths (with `[index]` support) against the most recent `state` response. `"*"` means any non-null value.
- `{"assert-menu":{"menu":"shelf:RecentlyAdded:0","contains":["Add to queue"],"excludes":["Add album to queue"]}}` — check the most recent `menus` response.
- `{"wait-until":{"page.isScanning":false,"counts.tracks":5,"timeoutMs":15000}}` — poll `state` until the conditions hold.

## Harness commands

| Command | Purpose |
| --- | --- |
| `hello` | Version, isolated data directory and window placement/activation info. |
| `state` | Full snapshot: page, playback, sort, counts, displayed/queue/playlist tracks, albums, artists, folders, playlists, Home shelves, metadata status and window info. |
| `ui` | Compact visual-tree dump; optional `"root":"<Name>"` and `"maxDepth":6`. |
| `menus` | All context menus (track, queue, Home song/album cards, albums, artists, playlists, page) with item headers and submenu items. |
| `menu-click` | Invoke an item by menu key and header, e.g. `{"cmd":"menu-click","menu":"shelf:RecentlyAdded:0","item":"Add to queue"}`. |
| `set` | Set a view-model property, e.g. `SearchQuery`, `MusicFolder`, `CurrentPage`, `SortField`, `Volume`, `IsDetailPanelOpen`. |
| `command` | Execute a named `ICommand`, e.g. `RescanLibraryCommand`, with an optional typed `"arg"` (file path, album `"Name|Artist"`, artist name, playlist name/id, shelf `"RecentlyAdded:0"`, enum name). |
| `screenshot` | Render `window`, `page` or `element:<Name>` to a PNG at `"path"`. |
| `exit` | Shut down the harness instance. |

The app must be launched with `--harness` for the driver to start. Without that flag, startup is unchanged.
