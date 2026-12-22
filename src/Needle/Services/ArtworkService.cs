using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using ImageSource = System.Windows.Media.ImageSource;
using Media = System.Windows.Media;

namespace Needle.Services
{
    public sealed class ArtworkService
    {
        private static readonly string[] FolderArtworkNames =
        {
            "cover.jpg", "cover.jpeg", "cover.png",
            "folder.jpg", "folder.jpeg", "folder.png",
            "album.jpg", "album.png", "front.jpg", "front.png"
        };

        private static readonly string[] ArtistImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

        private readonly string _cacheDirectory;
        private readonly ConcurrentDictionary<string, BitmapImage?> _cache = new ConcurrentDictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);

        public ArtworkService(string cacheDirectory)
        {
            _cacheDirectory = cacheDirectory;
            Directory.CreateDirectory(_cacheDirectory);
        }

        public string? ResolveAndCacheArtwork(string audioFilePath, TagLib.File? tagFile)
        {
            try
            {
                if (tagFile?.Tag?.Pictures != null && tagFile.Tag.Pictures.Length > 0)
                {
                    var pic = tagFile.Tag.Pictures[0];
                    if (pic.Data?.Data != null && pic.Data.Data.Length > 0)
                    {
                        var hash = ComputeShortHash(pic.Data.Data);
                        var ext = GetExtensionFromMime(pic.MimeType);
                        var cachedPath = Path.Combine(_cacheDirectory, $"{hash}{ext}");
                        if (!File.Exists(cachedPath))
                        {
                            var tempPath = cachedPath + ".tmp";
                            File.WriteAllBytes(tempPath, pic.Data.Data);
                            File.Move(tempPath, cachedPath, overwrite: true);
                        }
                        return cachedPath;
                    }
                }
            }
            catch
            {
                // Ignore corrupt embedded cover data and fall back to folder artwork.
            }

            return FindFolderArtwork(Path.GetDirectoryName(audioFilePath));
        }

        public static string? FindFolderArtwork(string? folderPath)
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
                return null;

            foreach (var name in FolderArtworkNames)
            {
                var candidate = Path.Combine(folderPath, name);
                if (File.Exists(candidate))
                    return candidate;
            }
            return null;
        }

        public BitmapImage? LoadImage(string? path, int decodePixelWidth = 300)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            long stamp = 0;
            try { if (File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
            var key = $"{path}|{decodePixelWidth}|{stamp}";
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            try
            {
                if (!File.Exists(path))
                    return null;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = decodePixelWidth;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                if (_cache.Count > 250)
                {
                    var excess = _cache.Count - 250 + 50;
                    foreach (var oldKey in _cache.Keys.Take(excess))
                        _cache.TryRemove(oldKey, out _);
                }

                _cache[key] = bitmap;
                return bitmap;
            }
            catch
            {
                // A transient lock or read error must not cache "no image" forever.
                return null;
            }
        }

        #region Artist images

        // An artist image is either a file the user picked (copied into the app's own folder) or
        // a picture built from the covers of the artist's albums.
        public string ArtistImageDirectory => Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(_cacheDirectory).TrimEnd('\\', '/')) ?? _cacheDirectory,
            "ArtistImages");

        /// <summary>Copies a user-chosen picture into the app data folder and returns its path.</summary>
        public string ImportArtistImage(string artist, string sourcePath)
        {
            Directory.CreateDirectory(ArtistImageDirectory);
            var stem = ComputeShortHash(Encoding.UTF8.GetBytes(artist.Trim().ToLowerInvariant()));
            var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
            // LoadArtistImage probes only these extensions; keep imported files discoverable.
            if (!ArtistImageExtensions.Contains(extension))
                extension = ".png";
            var target = Path.Combine(ArtistImageDirectory, stem + extension);
            var tempTarget = target + ".tmp";
            File.Copy(sourcePath, tempTarget, overwrite: true);
            File.Move(tempTarget, target, overwrite: true);
            // Remove pictures imported earlier: LoadArtistImage probes several extensions, and
            // leaving an old one behind would show a stale image forever.
            foreach (var ext in ArtistImageExtensions)
            {
                if (string.Equals(ext, extension, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { File.Delete(Path.Combine(ArtistImageDirectory, stem + ext)); } catch { }
            }
            return target;
        }

        public void DeleteArtistImage(string artist, string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>A square picture for an artist: the chosen image if there is one, otherwise one cover or a 2x2 mosaic.</summary>
        public ImageSource? LoadArtistImage(string artist, IReadOnlyList<string?> coverPaths, int size = 300)
        {
            var chosen = Path.Combine(ArtistImageDirectory, ComputeShortHash(Encoding.UTF8.GetBytes(artist.Trim().ToLowerInvariant())));
            var picked = ArtistImageExtensions.Select(ext => chosen + ext).FirstOrDefault(File.Exists);
            if (picked != null)
                return LoadImage(picked, size);

            var covers = coverPaths.Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
            if (covers.Count == 0) return null;
            if (covers.Count == 1) return LoadImage(covers[0], size);

            // Mosaic: every tile decoded small, drawn once into a single bitmap.
            var tile = size / 2;
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                for (var i = 0; i < 4; i++)
                {
                    dc.DrawRectangle(new Media.ImageBrush(LoadImage(covers[i % covers.Count], tile)) { Stretch = Media.Stretch.UniformToFill },
                        null, new System.Windows.Rect((i % 2) * tile, (i / 2) * tile, tile, tile));
                }
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, Media.PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        #endregion

        public void ClearMemoryCache() => _cache.Clear();

        private static string GetExtensionFromMime(string? mime)
        {
            if (string.IsNullOrEmpty(mime)) return ".jpg";
            if (mime.Contains("png", StringComparison.OrdinalIgnoreCase)) return ".png";
            if (mime.Contains("webp", StringComparison.OrdinalIgnoreCase)) return ".webp";
            return ".jpg";
        }

        private static string ComputeShortHash(byte[] data)
        {
            var hash = SHA256.HashData(data);
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
