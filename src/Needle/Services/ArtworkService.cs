using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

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
                            File.WriteAllBytes(cachedPath, pic.Data.Data);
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

            var key = $"{path}|{decodePixelWidth}";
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
                    _cache.Clear();

                _cache[key] = bitmap;
                return bitmap;
            }
            catch
            {
                _cache[key] = null;
                return null;
            }
        }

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
