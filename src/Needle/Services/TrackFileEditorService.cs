using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using TagLib;
using File = System.IO.File;

namespace Needle.Services
{
    /// <summary>
    /// Writes metadata and cover art into the user's audio files and renames those files on disk,
    /// only when the caller explicitly asks for it. Audio streams are never re-encoded or altered
    /// (TagLibSharp rewrites tag frames only). Nothing here deletes a pre-existing file and no
    /// rename ever overwrites another file.
    /// </summary>
    public sealed class TrackFileEditorService
    {
        /// <summary>Fields to apply to one audio file. Null text/track values leave that tag as it is.</summary>
        public sealed record TagEdit(
            string? Title,
            string? Artist,
            string? Album,
            int? TrackNumber,
            byte[]? CoverJpegBytes,
            bool RemoveCover);

        public static bool HasAnyTagChange(TagEdit edit)
            => edit.Title != null || edit.Artist != null || edit.Album != null
               || edit.TrackNumber != null || edit.CoverJpegBytes != null || edit.RemoveCover;

        /// <summary>Writes the supplied fields into the file's tags, leaving audio data untouched.
        /// Returns Changed=false (Ok=true) without touching the file or its timestamp when every
        /// requested field already matches on disk — even if the file is marked read-only.
        /// Fails gracefully (returns a readable reason) on missing, read-only, locked or unsupported files.</summary>
        public static (bool Ok, bool Changed, string? Error) WriteTags(string filePath, TagEdit edit)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    return (false, false, "File was not found.");

                using var file = TagLib.File.Create(filePath);
                var tag = file.Tag;

                var targetArtist = edit.Artist?.Trim();
                var targetAlbum = edit.Album?.Trim();
                if (targetAlbum != null && targetAlbum.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase))
                    targetAlbum = string.Empty;
                uint? targetTrack = edit.TrackNumber.HasValue ? (uint)Math.Clamp(edit.TrackNumber.Value, 0, 9999) : null;

                var coverMatches = edit.RemoveCover
                    ? (tag.Pictures == null || tag.Pictures.Length == 0)
                    : edit.CoverJpegBytes is { Length: > 0 } checkJpeg ? CoverMatches(tag, checkJpeg) : true;

                bool changed =
                    (edit.Title != null && !string.Equals(tag.Title?.Trim() ?? string.Empty, edit.Title.Trim(), StringComparison.Ordinal))
                    || (targetArtist != null && !PerformersMatch(tag, targetArtist))
                    || (targetAlbum != null && !string.Equals(tag.Album?.Trim() ?? string.Empty, targetAlbum, StringComparison.Ordinal))
                    || (targetTrack.HasValue && tag.Track != targetTrack.Value)
                    || !coverMatches;

                if (!changed)
                    return (true, false, null);

                if ((File.GetAttributes(filePath) & FileAttributes.ReadOnly) != 0)
                    return (false, false, "File is read-only.");

                if (edit.Title != null)
                    tag.Title = edit.Title.Trim();
                if (targetArtist != null)
                {
                    tag.Performers = targetArtist.Length == 0 || MetadataCleanerService.IsUnknownArtist(targetArtist)
                        ? Array.Empty<string>()
                        : new[] { targetArtist };
                }
                if (targetAlbum != null)
                    tag.Album = targetAlbum;
                if (targetTrack.HasValue)
                    tag.Track = targetTrack.Value;

                if (edit.RemoveCover)
                {
                    tag.Pictures = Array.Empty<IPicture>();
                }
                else if (edit.CoverJpegBytes is { Length: > 0 } jpeg)
                {
                    var picture = new TagLib.Picture(new ByteVector(jpeg))
                    {
                        Type = PictureType.FrontCover,
                        MimeType = "image/jpeg",
                        Description = "Cover"
                    };
                    tag.Pictures = new IPicture[] { picture };
                }

                file.Save();
                return (true, true, null);
            }
            catch (UnauthorizedAccessException)
            {
                return (false, false, "Permission denied — the file or folder is read-only.");
            }
            catch (IOException)
            {
                return (false, false, "The file is locked by another program.");
            }
            catch (Exception ex)
            {
                var msg = ex.Message;
                if (string.IsNullOrWhiteSpace(msg))
                    msg = ex.GetType().Name;
                return (false, false, msg.Length > 180 ? msg[..180] : msg);
            }
        }

        private static bool PerformersMatch(TagLib.Tag tag, string targetArtist)
        {
            if (targetArtist.Length == 0 || MetadataCleanerService.IsUnknownArtist(targetArtist))
                return tag.Performers == null || tag.Performers.Length == 0 || tag.Performers.All(string.IsNullOrWhiteSpace);
            return tag.Performers is { Length: 1 }
                && string.Equals(tag.Performers[0]?.Trim() ?? string.Empty, targetArtist, StringComparison.Ordinal);
        }

        private static bool CoverMatches(TagLib.Tag tag, byte[] jpeg)
        {
            var pic = tag.Pictures?.FirstOrDefault(p => p.Type == PictureType.FrontCover) ?? tag.Pictures?.FirstOrDefault();
            var existing = pic?.Data?.Data;
            if (existing == null || existing.Length == 0)
                return false;
            return SHA256.HashData(existing).AsSpan().SequenceEqual(SHA256.HashData(jpeg));
        }

        /// <summary>Decodes an image file and re-encodes it as JPEG (upright, max ~1000px, quality 92)
        /// so embedded covers are valid in every player and decodable by WPF. Returns null when unreadable.</summary>
        public static byte[]? PrepareCoverJpeg(string? imagePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                    return null;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = 1000;
                bitmap.UriSource = new Uri(Path.GetFullPath(imagePath!), UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                if (bitmap.PixelWidth < 1 || bitmap.PixelHeight < 1)
                    return null;

                var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = new MemoryStream();
                encoder.Save(output);
                return output.ToArray();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Stores prepared JPEG cover bytes in Needle's artwork cache and returns the path
        /// so the library's ArtworkPath points at the exact same cover embedded in the file.</summary>
        public static string? CacheCoverJpeg(byte[]? jpegBytes, string cacheDirectory)
        {
            if (jpegBytes == null || jpegBytes.Length == 0)
                return null;
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                var hash = Convert.ToHexString(SHA256.HashData(jpegBytes))[..20].ToLowerInvariant();
                var path = Path.Combine(cacheDirectory, $"cover-{hash}.jpg");
                if (!File.Exists(path))
                {
                    var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.WriteAllBytes(temp, jpegBytes);
                    File.Move(temp, path, overwrite: true);
                }
                return path;
            }
            catch
            {
                return null;
            }
        }

        private static readonly Regex ExtensionTail = new(@"\.[A-Za-z0-9]{1,5}$", RegexOptions.Compiled);

        /// <summary>Strips characters Windows forbids in file names, trailing dots/spaces and
        /// reserved device names, and caps the stem length. Also strips a trailing file extension
        /// if the user typed one (".mp3") so extensions never double up.</summary>
        public static string SanitizeFileStem(string? raw)
        {
            var value = (raw ?? string.Empty).Trim();
            if (value.Length == 0)
                return "Track";

            var ext = Path.GetExtension(value);
            if (ext.Length >= 2 && ext.Length <= 6 && ExtensionTail.IsMatch(value))
                value = value[..^ext.Length];

            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(value
                .Where(c => !invalid.Contains(c) && !char.IsControl(c) && c != '/' && c != '\\' && c != ':' && c != '*' && c != '?' && c != '"' && c != '<' && c != '>' && c != '|')
                .ToArray());
            cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim().TrimEnd('.', ' ').Trim();
            if (cleaned.Length > 140)
                cleaned = cleaned[..140].TrimEnd('.', ' ');
            if (cleaned.Length == 0)
                cleaned = "Track";
            if (IsReservedDeviceName(cleaned))
                cleaned = "_" + cleaned;
            return cleaned;
        }

        private static bool IsReservedDeviceName(string name)
        {
            var upper = name.ToUpperInvariant();
            if (upper is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$")
                return true;
            if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
                return char.IsDigit(upper[3]) && upper[3] >= '1' && upper[3] <= '9';
            return false;
        }

        public const string RenameKeep = "";
        public const string RenameArtistTitle = "artist-title";
        public const string RenameTitleOnly = "title";
        public const string RenameTrackTitle = "track-title";

        /// <summary>Builds a sanitized filename stem (no extension) from a rename pattern.</summary>
        public static string BuildFileStem(string? pattern, string? title, string? artist, int trackNumber)
        {
            var t = (title ?? string.Empty).Trim();
            var a = (artist ?? string.Empty).Trim();
            if (MetadataCleanerService.IsUnknownArtist(a) || a.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
                a = string.Empty;

            var stem = pattern switch
            {
                RenameArtistTitle => a.Length > 0 ? $"{a} - {t}" : t,
                RenameTitleOnly => t,
                RenameTrackTitle => trackNumber > 0 ? $"{trackNumber:00} - {t}" : t,
                _ => t
            };
            if (string.IsNullOrWhiteSpace(stem) || stem.Trim().Equals("-", StringComparison.Ordinal))
                stem = string.IsNullOrWhiteSpace(t) ? a : t;
            return SanitizeFileStem(stem);
        }

        /// <summary>Finds a target path in the same folder that never overwrites any existing file
        /// (other than the file itself) and never collides with another planned target.</summary>
        public static string ResolveCollisionFreeTarget(
            string directory,
            string desiredStem,
            string extension,
            string ownCurrentPath,
            ISet<string> reservedTargets)
        {
            var candidateStem = SanitizeFileStem(desiredStem);
            var candidate = Path.Combine(directory, candidateStem + extension);
            var n = 2;
            while (TargetIsTaken(candidate, ownCurrentPath, reservedTargets) && n <= 999)
            {
                candidate = Path.Combine(directory, $"{candidateStem} ({n})" + extension);
                n++;
            }
            reservedTargets.Add(candidate);
            return candidate;
        }

        private static bool TargetIsTaken(string candidate, string ownCurrentPath, ISet<string> reservedTargets)
        {
            if (reservedTargets.Contains(candidate))
                return true;
            bool sameAsSelf;
            try
            {
                sameAsSelf = string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(ownCurrentPath), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                sameAsSelf = false;
            }
            if (sameAsSelf)
                return false;
            try { return File.Exists(candidate); }
            catch { return true; }
        }

        /// <summary>Moves the file on disk and, when present and not already taken, its adjacent .lrc lyrics file.</summary>
        public static (bool Ok, string NewPath, string? Error) RenameOnDisk(string currentPath, string targetPath)
        {
            try
            {
                if (!File.Exists(currentPath))
                    return (false, currentPath, "File was not found.");
                var fullCurrent = Path.GetFullPath(currentPath);
                var fullTarget = Path.GetFullPath(targetPath);
                if (string.Equals(fullCurrent, fullTarget, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(fullCurrent, fullTarget, StringComparison.Ordinal))
                    return (true, currentPath, null);
                if (File.Exists(fullTarget) && !string.Equals(fullCurrent, fullTarget, StringComparison.OrdinalIgnoreCase))
                    return (false, currentPath, "Another file already has that name.");

                File.Move(currentPath, targetPath);

                // Keep adjacent .lrc synced lyrics attached to the renamed audio file.
                try
                {
                    var oldLrc = Path.ChangeExtension(currentPath, ".lrc");
                    var newLrc = Path.ChangeExtension(targetPath, ".lrc");
                    if (File.Exists(oldLrc) && !File.Exists(newLrc))
                        File.Move(oldLrc, newLrc);
                }
                catch { }

                return (true, targetPath, null);
            }
            catch (UnauthorizedAccessException)
            {
                return (false, currentPath, "Permission denied.");
            }
            catch (IOException)
            {
                return (false, currentPath, "The file is in use by another program.");
            }
            catch (Exception ex)
            {
                return (false, currentPath, ex.Message);
            }
        }
    }
}
