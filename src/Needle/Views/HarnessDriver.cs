using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>
    /// JSON-lines driver for off-screen automated checks. Runs entirely in-process over stdin/stdout:
    /// no sockets, no HTTP, no dialogs, no visible window, no writes to the real library.
    /// </summary>
    internal sealed class HarnessDriver
    {
        private readonly MainWindow _window;
        private readonly MainViewModel _vm;
        private static readonly MethodInfo MenuItemOnClick =
            typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("MenuItem.OnClick is unavailable");

        internal HarnessDriver(MainWindow window, MainViewModel vm)
        {
            _window = window;
            _vm = vm;
        }

        internal void Start()
        {
            var thread = new Thread(ReadLoop) { IsBackground = true, Name = "NeedleHarness" };
            thread.Start();
        }

        private void ReadLoop()
        {
            string? line;
            while ((line = Console.In.ReadLine()) != null)
            {
                JsonObject response;
                try
                {
                    var request = JsonNode.Parse(line) as JsonObject
                        ?? throw new ArgumentException("Expected a JSON object");
                    response = _window.Dispatcher.Invoke(() => Execute(request));
                }
                catch (Exception ex)
                {
                    response = Error(ex.Message);
                }
                Console.Out.WriteLine(response.ToJsonString());
                Console.Out.Flush();
            }
            _window.Dispatcher.BeginInvoke(new Action(() => Application.Current?.Shutdown()));
        }

        private JsonObject Execute(JsonObject request)
        {
            var cmd = Text(request["cmd"]) ?? string.Empty;
            switch (cmd)
            {
                case "hello": return Ok(new JsonObject
                {
                    ["version"] = _vm.AppVersion,
                    ["dataDir"] = _window.HarnessDataDirectory,
                    ["window"] = WindowInfo()
                });
                case "state": return Ok(State());
                case "ui": return Ok(UiTree(request));
                case "menus": return Ok(Menus());
                case "menu-click": return MenuClick(Text(request["menu"]), Text(request["item"]));
                case "set": return SetProperty(Text(request["property"]), request["value"]);
                case "command": return InvokeCommand(Text(request["name"]), request["arg"]);
                case "screenshot": return Screenshot(Text(request["target"]), Text(request["path"]));
                case "exit":
                    _window.Dispatcher.BeginInvoke(new Action(() => Application.Current?.Shutdown()));
                    return Ok();
                default: return Error($"Unknown command '{cmd}'");
            }
        }

        private static JsonObject Ok(JsonObject? data = null)
        {
            var result = new JsonObject { ["ok"] = true };
            if (data != null)
                foreach (var kv in data)
                    result[kv.Key] = kv.Value?.DeepClone();
            return result;
        }

        private static JsonObject Error(string message) => new() { ["ok"] = false, ["error"] = message };

        private static string? Text(JsonNode? node)
        {
            if (node == null) return null;
            try { return node.GetValue<string>(); }
            catch { return node.ToJsonString(); }
        }

        private JsonObject WindowInfo() => new()
        {
            ["left"] = _window.Left,
            ["top"] = _window.Top,
            ["width"] = _window.Width,
            ["height"] = _window.Height,
            ["showInTaskbar"] = _window.ShowInTaskbar,
            ["showActivated"] = _window.ShowActivated,
            ["isActive"] = _window.IsActive
        };

        // ---------- State ----------

        private JsonObject State() => new()
        {
            ["window"] = WindowInfo(),
            ["page"] = new JsonObject
            {
                ["current"] = _vm.CurrentPage.ToString(),
                ["title"] = _vm.PageTitle,
                ["eyebrow"] = _vm.PageEyebrow,
                ["subtitle"] = _vm.PageSubtitle,
                ["tile"] = _vm.PageTile,
                ["artistLink"] = _vm.PageArtist,
                ["greeting"] = _vm.Greeting,
                ["homeSummary"] = _vm.HomeSummary,
                ["statusMessage"] = _vm.StatusMessage,
                ["isScanning"] = _vm.IsScanning,
                ["emptyListTitle"] = _vm.EmptyListTitle,
                ["emptyListMessage"] = _vm.EmptyListMessage,
                ["isSearching"] = _vm.IsSearching,
                ["hasGroupSelection"] = _vm.HasGroupSelection,
                ["isAlbumPage"] = _vm.IsAlbumPage,
                ["isArtistPage"] = _vm.IsArtistPage,
                ["isFolderPage"] = _vm.IsFolderPage,
                ["isPlaylistPage"] = _vm.IsPlaylistPage,
                ["isFavoritesPage"] = _vm.IsFavoritesPage,
                ["isLibraryPage"] = _vm.IsLibraryPage,
                ["showHome"] = _vm.ShowHome,
                ["showListPage"] = _vm.ShowListPage,
                ["showAlbumsGrid"] = _vm.ShowAlbumsGrid,
                ["showArtistsGrid"] = _vm.ShowArtistsGrid,
                ["showFoldersGrid"] = _vm.ShowFoldersGrid,
                ["showPlaylistsHome"] = _vm.ShowPlaylistsHome,
                ["showNowPlaying"] = _vm.ShowNowPlaying,
                ["showPageMore"] = _vm.ShowPageMore,
                ["showWelcome"] = _vm.ShowWelcome,
                ["showLibraryEmpty"] = _vm.ShowLibraryEmpty,
                ["showSearchTools"] = _vm.ShowSearchTools,
                ["showSortControls"] = _vm.ShowSortControls,
                ["canGoBack"] = _vm.CanGoBack,
                ["canGoForward"] = _vm.CanGoForward
            },
            ["playback"] = new JsonObject
            {
                ["currentTrack"] = TrackInfo(_vm.CurrentTrack),
                ["isPlaying"] = _vm.IsPlaying,
                ["volume"] = _vm.Volume,
                ["isMuted"] = _vm.IsMuted,
                ["isShuffle"] = _vm.IsShuffle,
                ["repeatMode"] = _vm.RepeatMode.ToString(),
                ["hasCurrentAlbum"] = _vm.HasCurrentAlbum,
                ["hasLyrics"] = _vm.HasLyrics,
                ["currentQueueIndex"] = _vm.CurrentQueueIndex,
                ["hasQueueItems"] = _vm.HasQueueItems,
                ["isDetailPanelOpen"] = _vm.IsDetailPanelOpen
            },
            ["sort"] = new JsonObject
            {
                ["field"] = _vm.SortField.ToString(),
                ["ascending"] = _vm.SortAscending
            },
            ["appearance"] = new JsonObject
            {
                ["theme"] = _vm.Theme.ToString(),
                ["isLightMode"] = _vm.IsLightMode
            },
            ["counts"] = new JsonObject
            {
                ["tracks"] = _vm.LibraryTrackCount,
                ["albums"] = _vm.LibraryAlbumCount,
                ["artists"] = _vm.LibraryArtistCount,
                ["folders"] = _vm.Folders.Count,
                ["playlists"] = _vm.Playlists.Count,
                ["displayed"] = _vm.DisplayedTracks.Count,
                ["queue"] = _vm.QueueTracks.Count
            },
            ["displayedTracks"] = Tracks(_vm.DisplayedTracks),
            ["queueTracks"] = Tracks(_vm.QueueTracks),
            ["playlistTracks"] = _vm.SelectedPlaylist == null ? new JsonArray() : Tracks(_vm.PlaylistTracks),
            ["albums"] = new JsonArray(_vm.Albums.Select(a => (JsonNode?)new JsonObject
            {
                ["album"] = a.Album,
                ["artist"] = a.Artist,
                ["trackCount"] = a.TrackCount,
                ["artworkPath"] = a.ArtworkPath,
                ["coverLoaded"] = a.CoverImage != null,
                ["latestAddedUtc"] = a.LatestAddedUtc.ToString("O", CultureInfo.InvariantCulture)
            }).ToArray()),
            ["artists"] = new JsonArray(_vm.Artists.Select(a => (JsonNode?)new JsonObject
            {
                ["artist"] = a.Artist,
                ["trackCount"] = a.TrackCount,
                ["albumCount"] = a.AlbumCount,
                ["hasImage"] = a.HasImage
            }).ToArray()),
            ["folders"] = new JsonArray(_vm.Folders.Select(f => (JsonNode?)new JsonObject
            {
                ["displayName"] = f.DisplayName,
                ["folderPath"] = f.FolderPath,
                ["trackCount"] = f.TrackCount
            }).ToArray()),
            ["playlists"] = new JsonArray(_vm.Playlists.Select(p => (JsonNode?)new JsonObject
            {
                ["id"] = p.Id,
                ["name"] = p.Name,
                ["trackCount"] = p.TrackCount
            }).ToArray()),
            ["home"] = new JsonObject
            {
                ["recentlyPlayed"] = Shelf(_vm.RecentlyPlayed),
                ["recentlyAdded"] = Shelf(_vm.RecentlyAdded)
            },
            ["metadata"] = new JsonObject
            {
                ["missingInfoText"] = _vm.MissingInfoText,
                ["missingLyricsText"] = _vm.MissingLyricsText,
                ["singleAlbumText"] = _vm.SingleAlbumText,
                ["hasSingleAlbumTags"] = _vm.HasSingleAlbumTags,
                ["cleanMetadata"] = _vm.CleanMetadata
            }
        };

        private static JsonArray Tracks(IEnumerable<Track> tracks) =>
            new(tracks.Select(t => (JsonNode?)TrackInfo(t)).ToArray());

        private static JsonObject TrackInfo(Track? t) => t == null ? new JsonObject() : new JsonObject
        {
            ["id"] = t.Id,
            ["filePath"] = t.FilePath,
            ["fileName"] = t.FileName,
            ["title"] = t.Title,
            ["artist"] = t.Artist,
            ["album"] = t.Album,
            ["displayAlbum"] = t.DisplayAlbum,
            ["trackNumber"] = t.TrackNumber,
            ["durationSeconds"] = t.DurationSeconds,
            ["isFavorite"] = t.IsFavorite,
            ["playCount"] = t.PlayCount,
            ["isPlaying"] = t.IsPlaying,
            ["folderPath"] = t.FolderPath,
            ["artworkPath"] = t.ArtworkPath,
            ["thumbnailLoaded"] = t.Thumbnail != null
        };

        private static JsonArray Shelf(IEnumerable<ShelfItem> items) => new(items.Select(s => (JsonNode?)new JsonObject
        {
            ["kind"] = s.Track != null ? "song" : s.Album != null ? "album" : "empty",
            ["title"] = s.Title,
            ["subtitle"] = s.Subtitle,
            ["artworkLoaded"] = s.Artwork != null,
            ["track"] = s.Track == null ? null : TrackInfo(s.Track),
            ["album"] = s.Album == null ? null : $"{s.Album.Album}|{s.Album.Artist}"
        }).ToArray());

        // ---------- Visual tree ----------

        private JsonObject UiTree(JsonObject request)
        {
            var rootName = Text(request["root"]);
            var maxDepth = request["maxDepth"]?.GetValue<int>() ?? 6;
            FrameworkElement? root = string.IsNullOrEmpty(rootName) ? _window : FindNamed(_window, rootName!);
            if (root == null)
                return Error($"Element '{rootName}' was not found");

            var node = Describe(root, 0, maxDepth);
            return new JsonObject { ["root"] = node };
        }

        private static JsonObject Describe(FrameworkElement element, int depth, int maxDepth)
        {
            var text = element switch
            {
                TextBlock tb => tb.Text,
                Button b => b.Content as string ?? (b.ToolTip as string),
                MenuItem mi => mi.Header as string,
                _ => null
            };
            var node = new JsonObject
            {
                ["type"] = element.GetType().Name,
                ["name"] = element.Name,
                ["text"] = text,
                ["visible"] = element.IsVisible,
                ["enabled"] = element.IsEnabled,
                ["bounds"] = new JsonArray(Math.Round(element.ActualWidth), Math.Round(element.ActualHeight))
            };
            if (depth >= maxDepth || !element.IsVisible || element is not Panel and not ContentControl and not Decorator and not ItemsControl)
                return node;

            var children = new JsonArray();
            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < count && children.Count < 120; i++)
            {
                if (VisualTreeHelper.GetChild(element, i) is FrameworkElement child)
                    children.Add(Describe(child, depth + 1, maxDepth));
            }
            node["children"] = children;
            return node;
        }

        private static FrameworkElement? FindNamed(DependencyObject root, string name)
        {
            if (root is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
                return fe;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var found = FindNamed(VisualTreeHelper.GetChild(root, i), name);
                if (found != null)
                    return found;
            }
            return null;
        }

        private FrameworkElement FindVisiblePage()
            => FindVisiblePage(_window) ?? _window;

        private static FrameworkElement? FindVisiblePage(DependencyObject node)
        {
            if (node is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 100 && fe.ActualHeight > 100
                && (fe.GetType().Namespace == "Needle.Views.Pages" || fe.GetType().Name == "NowPlayingView"))
                return fe;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var found = FindVisiblePage(VisualTreeHelper.GetChild(node, i));
                if (found != null)
                    return found;
            }
            return null;
        }

        // ---------- Menus ----------

        private JsonObject Menus()
        {
            var result = new JsonObject();
            result["track"] = SerializeMenu(TrackMenuSafe());
            result["queue"] = SerializeMenu(QueueMenuSafe());
            foreach (var (key, shelf) in ShelfRefs())
                result[key] = SerializeMenu(AppMenus.ShelfMenu(_vm, shelf));
            for (var i = 0; i < _vm.Albums.Count && i < 20; i++)
                result[$"album:{i}"] = SerializeMenu(AppMenus.AlbumMenu(_vm, _vm.Albums[i]));
            for (var i = 0; i < _vm.Artists.Count && i < 20; i++)
                result[$"artist:{i}"] = SerializeMenu(AppMenus.ArtistMenu(_vm, _vm.Artists[i]));
            for (var i = 0; i < _vm.Playlists.Count && i < 20; i++)
                result[$"playlist:{i}"] = SerializeMenu(AppMenus.PlaylistMenu(_vm, _vm.Playlists[i], _window));
            if (_vm.ShowPageMore)
                result["page"] = SerializeMenu(AppMenus.PageMenu(_vm, _vm.DisplayedTracks.ToList(), _window));
            return result;
        }

        private IEnumerable<(string Key, ShelfItem Item)> ShelfRefs()
        {
            for (var i = 0; i < _vm.RecentlyAdded.Count; i++)
                yield return ($"shelf:RecentlyAdded:{i}", _vm.RecentlyAdded[i]);
            for (var i = 0; i < _vm.RecentlyPlayed.Count; i++)
                yield return ($"shelf:RecentlyPlayed:{i}", _vm.RecentlyPlayed[i]);
        }

        private Track? FirstDisplayed() => _vm.DisplayedTracks.FirstOrDefault();

        private ContextMenu TrackMenuSafe()
        {
            var first = FirstDisplayed();
            return first == null ? new ContextMenu() : AppMenus.TrackMenu(_vm, new[] { first }, first);
        }

        private ContextMenu QueueMenuSafe()
        {
            var first = _vm.QueueTracks.FirstOrDefault();
            return first == null ? new ContextMenu() : AppMenus.QueueMenu(_vm, new[] { first }, first);
        }

        private static JsonArray SerializeMenu(ContextMenu menu) =>
            SerializeItems(menu.Items);

        private static JsonArray SerializeItems(ItemCollection items)
        {
            var array = new JsonArray();
            foreach (var raw in items)
            {
                if (raw is Separator)
                {
                    array.Add(new JsonObject { ["separator"] = true });
                }
                else if (raw is MenuItem item)
                {
                    array.Add(new JsonObject
                    {
                        ["header"] = item.Header?.ToString(),
                        ["enabled"] = item.IsEnabled,
                        ["items"] = item.Items.Count > 0 ? SerializeItems(item.Items) : null
                    });
                }
            }
            return array;
        }

        private ContextMenu BuildMenu(string? key)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentException("A menu key is required");
            if (key == "track")
                return TrackMenuSafe();
            if (key == "queue")
                return QueueMenuSafe();
            if (key == "page")
                return AppMenus.PageMenu(_vm, _vm.DisplayedTracks.ToList(), _window) ?? new ContextMenu();

            var parts = key.Split(':');
            if (parts.Length == 3 && parts[0] == "shelf"
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                var shelf = parts[1] == "RecentlyAdded"
                    ? _vm.RecentlyAdded.ElementAtOrDefault(index)
                    : parts[1] == "RecentlyPlayed"
                        ? _vm.RecentlyPlayed.ElementAtOrDefault(index)
                        : null;
                if (shelf != null)
                    return AppMenus.ShelfMenu(_vm, shelf);
            }
            if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
            {
                if (parts[0] == "album" && _vm.Albums.ElementAtOrDefault(i) is { } album)
                    return AppMenus.AlbumMenu(_vm, album);
                if (parts[0] == "artist" && _vm.Artists.ElementAtOrDefault(i) is { } artist)
                    return AppMenus.ArtistMenu(_vm, artist);
                if (parts[0] == "playlist" && _vm.Playlists.ElementAtOrDefault(i) is { } playlist)
                    return AppMenus.PlaylistMenu(_vm, playlist, _window);
            }
            throw new ArgumentException($"Unknown menu '{key}'");
        }

        private JsonObject MenuClick(string? menuKey, string? header)
        {
            if (string.IsNullOrEmpty(header))
                return Error("An item header is required");
            var menu = BuildMenu(menuKey);
            var item = FindMenuItem(menu.Items, header);
            if (item == null)
                return Error($"Menu '{menuKey}' has no item '{header}'");
            MenuItemOnClick.Invoke(item, null);
            // MenuItem.Click can queue work on the dispatcher; flush it so the next command sees the result.
            _window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            return Ok(new JsonObject { ["menu"] = menuKey, ["clicked"] = header });
        }

        private static MenuItem? FindMenuItem(ItemCollection items, string header)
        {
            foreach (var raw in items)
            {
                if (raw is not MenuItem item)
                    continue;
                if (string.Equals(item.Header?.ToString(), header, StringComparison.OrdinalIgnoreCase))
                    return item;
                if (item.Items.Count > 0 && FindMenuItem(item.Items, header) is { } nested)
                    return nested;
            }
            return null;
        }

        // ---------- Set / command ----------

        private JsonObject SetProperty(string? name, JsonNode? value)
        {
            if (string.IsNullOrEmpty(name))
                return Error("A property name is required");
            try
            {
                switch (name)
                {
                    case "SearchQuery": _vm.SearchQuery = Text(value) ?? string.Empty; break;
                    case "MusicFolder": _vm.MusicFolder = Text(value); break;
                    case "SortField": _vm.SortField = ParseEnum<SortField>(value); break;
                    case "SortAscending": _vm.SortAscending = Bool(value); break;
                    case "Volume": _vm.Volume = Num(value); break;
                    case "IsMuted": _vm.IsMuted = Bool(value); break;
                    case "IsShuffle": _vm.IsShuffle = Bool(value); break;
                    case "RepeatMode": _vm.RepeatMode = ParseEnum<RepeatMode>(value); break;
                    case "IsDetailPanelOpen": _vm.IsDetailPanelOpen = Bool(value); break;
                    case "MinimizeToTray": _vm.MinimizeToTray = Bool(value); break;
                    case "CloseToTray": _vm.CloseToTray = Bool(value); break;
                    case "WatchFolderChanges": _vm.WatchFolderChanges = Bool(value); break;
                    case "CleanMetadata": _vm.CleanMetadata = Bool(value); break;
                    case "Theme": _vm.Theme = ParseEnum<AppTheme>(value); break;
                    case "IsLightMode": _vm.IsLightMode = Bool(value); break;
                    case "BlocklistDraft": _vm.BlocklistDraft = Text(value) ?? string.Empty; break;
                    case "CurrentPage": _vm.CurrentPage = ParseEnum<NavPage>(value); break;
                    case "SelectedAlbum": _vm.SelectedAlbum = ResolveAlbum(value); break;
                    case "SelectedArtist": _vm.SelectedArtist = ResolveArtist(value); break;
                    case "SelectedFolder": _vm.SelectedFolder = ResolveFolder(value); break;
                    case "SelectedPlaylist": _vm.SelectedPlaylist = ResolvePlaylist(value); break;
                    default: return Error($"Property '{name}' is not exposed to the harness");
                }
                return Ok(new JsonObject { ["property"] = name });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        private JsonObject InvokeCommand(string? name, JsonNode? arg)
        {
            if (string.IsNullOrEmpty(name))
                return Error("A command name is required");
            var prop = typeof(MainViewModel).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || !typeof(ICommand).IsAssignableFrom(prop.PropertyType))
                return Error($"Command '{name}' does not exist");
            try
            {
                var command = (ICommand?)prop.GetValue(_vm);
                if (command == null)
                    return Error($"Command '{name}' is not initialized");
                var argType = prop.PropertyType.IsGenericType
                    ? prop.PropertyType.GetGenericArguments()[0]
                    : null;
                var parameter = argType == null ? null : ResolveArg(argType, arg);
                if (!command.CanExecute(parameter))
                    return Error($"Command '{name}' cannot execute in the current state");
                command.Execute(parameter);
                return Ok(new JsonObject { ["command"] = name });
            }
            catch (Exception ex)
            {
                return Error(ex.Message);
            }
        }

        private object? ResolveArg(Type type, JsonNode? arg)
        {
            if (arg == null || arg is not JsonValue)
                return type.IsValueType ? Activator.CreateInstance(type) : null;
            if (type == typeof(Track)) return ResolveTrack(arg);
            if (type == typeof(AlbumGroup)) return ResolveAlbum(arg);
            if (type == typeof(ArtistGroup)) return ResolveArtist(arg);
            if (type == typeof(FolderGroup)) return ResolveFolder(arg);
            if (type == typeof(Playlist)) return ResolvePlaylist(arg);
            if (type == typeof(ShelfItem)) return ResolveShelf(arg);
            if (type == typeof(LyricLine)) return ResolveLyric(arg);
            if (type.IsEnum) return ParseValue(type, Text(arg));
            if (type == typeof(string)) return Text(arg);
            if (type == typeof(bool)) return Bool(arg);
            if (type == typeof(double)) return Num(arg);
            if (type == typeof(int)) return Convert.ToInt32(Text(arg), CultureInfo.InvariantCulture);
            return arg;
        }

        private Track? ResolveTrack(JsonNode? arg)
        {
            var text = Text(arg);
            if (arg is JsonObject obj)
                text = Text(obj["filePath"]) ?? Text(obj["path"]) ?? Text(obj["id"]);
            if (string.IsNullOrEmpty(text))
                return null;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                return _vm.DisplayedTracks.FirstOrDefault(t => t.Id == id)
                    ?? FindInAllTracks(t => t.Id == id);
            return _vm.DisplayedTracks.FirstOrDefault(t => t.FilePath.Equals(text, StringComparison.OrdinalIgnoreCase))
                ?? FindInAllTracks(t => t.FilePath.Equals(text, StringComparison.OrdinalIgnoreCase));
        }

        private Track? FindInAllTracks(Func<Track, bool> predicate)
            => _vm.AllTracks.FirstOrDefault(predicate);

        private AlbumGroup? ResolveAlbum(JsonNode? arg)
        {
            var text = Text(arg) ?? string.Empty;
            var parts = text.Split('|', 2);
            var album = parts[0].Trim();
            var artist = parts.Length > 1 ? parts[1].Trim() : null;
            return _vm.Albums.FirstOrDefault(a => a.Album.Equals(album, StringComparison.OrdinalIgnoreCase)
                                               && (artist == null || a.Artist.Equals(artist, StringComparison.OrdinalIgnoreCase)))
                ?? _vm.Albums.FirstOrDefault(a => a.Album.Equals(album, StringComparison.OrdinalIgnoreCase));
        }

        private ArtistGroup? ResolveArtist(JsonNode? arg)
        {
            var text = Text(arg) ?? string.Empty;
            return _vm.Artists.FirstOrDefault(a => a.Artist.Equals(text, StringComparison.OrdinalIgnoreCase));
        }

        private FolderGroup? ResolveFolder(JsonNode? arg)
        {
            var text = Text(arg) ?? string.Empty;
            return _vm.Folders.FirstOrDefault(f => f.FolderPath.Equals(text, StringComparison.OrdinalIgnoreCase)
                                                || f.DisplayName.Equals(text, StringComparison.OrdinalIgnoreCase));
        }

        private Playlist? ResolvePlaylist(JsonNode? arg)
        {
            var text = Text(arg) ?? string.Empty;
            return _vm.Playlists.FirstOrDefault(p => p.Id.ToString(CultureInfo.InvariantCulture) == text
                                                  || p.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
        }

        private ShelfItem? ResolveShelf(JsonNode? arg)
        {
            var text = Text(arg) ?? string.Empty;
            var parts = text.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                return null;
            return parts[0] == "RecentlyAdded" ? _vm.RecentlyAdded.ElementAtOrDefault(i)
                : parts[0] == "RecentlyPlayed" ? _vm.RecentlyPlayed.ElementAtOrDefault(i)
                : null;
        }

        private LyricLine? ResolveLyric(JsonNode? arg)
        {
            if (int.TryParse(Text(arg), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                return _vm.Lyrics.ElementAtOrDefault(i);
            return null;
        }

        private static T ParseEnum<T>(JsonNode? value) where T : struct, Enum
            => (T)ParseValue(typeof(T), Text(value));

        private static object ParseValue(Type enumType, string? text)
            => Enum.TryParse(enumType, text, ignoreCase: true, out var parsed)
                ? parsed
                : throw new ArgumentException($"Invalid value '{text}' for {enumType.Name}");

        private static bool Bool(JsonNode? value) => value?.GetValue<bool>() ?? false;
        private static double Num(JsonNode? value) => value?.GetValue<double>() ?? 0;

        // ---------- Screenshot ----------

        private JsonObject Screenshot(string? target, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return Error("A screenshot path is required");
            target = string.IsNullOrEmpty(target) ? "window" : target;

            FrameworkElement element;
            if (target == "window")
                element = _window;
            else if (target == "page")
                element = FindVisiblePage() ?? throw new InvalidOperationException("No visible page was found");
            else if (target.StartsWith("element:", StringComparison.OrdinalIgnoreCase))
                element = FindNamed(_window, target.Substring("element:".Length))
                    ?? throw new ArgumentException($"Element '{target.Substring(8)}' was not found");
            else
                return Error($"Unknown screenshot target '{target}'");

            _window.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(element);
            var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX));
            var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY));
            var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            if (target == "page")
            {
                // Page controls have a transparent background; composite the app's base colour underneath.
                var brush = Application.Current?.TryFindResource("BgBase") as Brush
                    ?? new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x14));
                var backdrop = new DrawingVisual();
                using (var dc = backdrop.RenderOpen())
                    dc.DrawRectangle(brush, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                bitmap.Render(backdrop);
            }
            bitmap.Render(element);

            var fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(fullPath))
                encoder.Save(stream);

            return Ok(new JsonObject
            {
                ["target"] = target,
                ["path"] = fullPath,
                ["width"] = width,
                ["height"] = height
            });
        }
    }
}
