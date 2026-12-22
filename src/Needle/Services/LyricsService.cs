using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Needle.Models;

namespace Needle.Services
{
    public sealed class LyricsService
    {
        // Four digits so plain lyrics cached for tracks over 1000 minutes parse back.
        private static readonly Regex TimeTagRegex = new Regex(@"\[(\d{1,4}):(\d{2})(?:\.(\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex OffsetRegex = new Regex(@"^\[offset:\s*([+-]?\d+)\s*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private const long MaxLrcBytes = 2L * 1024 * 1024;

        /// <summary>Lyrics saved next to the audio file, if any.</summary>
        public List<LyricLine> LoadLyricsForTrack(string? audioFilePath)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(audioFilePath))
                return result;

            try
            {
                var lrcPath = Path.ChangeExtension(audioFilePath, ".lrc");
                return LoadLrcFile(lrcPath);
            }
            catch
            {
                return new List<LyricLine>();
            }
        }

        /// <summary>
        /// Lyrics for a track: the .lrc beside the audio first, then the copy cached in the
        /// app data folder by an earlier online lookup. The audio folder is never written to.
        /// </summary>
        public List<LyricLine> LoadLyricsForTrack(Track track, string? cacheDirectory)
        {
            var beside = LoadLyricsForTrack(track.FilePath);
            if (beside.Count > 0)
                return beside;

            try
            {
                var cached = CachePathFor(track, cacheDirectory);
                if (cached != null)
                {
                    var lines = LoadLrcFile(cached);
                    if (lines.Count > 0)
                        return lines;
                }
                var byFile = CachePathForFile(track, cacheDirectory);
                if (byFile != null)
                    return LoadLrcFile(byFile);
            }
            catch
            {
            }
            return new List<LyricLine>();
        }

        private static List<LyricLine> LoadLrcFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new List<LyricLine>();
            try
            {
                // A corrupt or enormous .lrc must not be streamed into memory line by line.
                if (new FileInfo(path).Length > MaxLrcBytes)
                    return new List<LyricLine>();
                return ParseLrc(File.ReadLines(path));
            }
            catch
            {
                return new List<LyricLine>();
            }
        }

        /// <summary>Saves fetched lyrics in the cache (synced text as-is; plain text evenly timed) and returns the file path.</summary>
        public string? SaveLyricsCache(Track track, OnlineLyrics lyrics, string? cacheDirectory)
        {
            var path = CachePathFor(track, cacheDirectory);
            if (path == null)
                return null;

            try
            {
                var text = lyrics.HasSynced
                    ? lyrics.SyncedLyrics
                    : TimestampPlain(lyrics.PlainLyrics ?? string.Empty, track.DurationSeconds);
                if (string.IsNullOrWhiteSpace(text))
                    return null;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tempPath, text, Encoding.UTF8);
                File.Move(tempPath, path, overwrite: true);
                // A tag edit or online album fill changes the tag-based hash; keep a second
                // copy keyed by the file path so the cached lyrics are not orphaned.
                var byFile = CachePathForFile(track, cacheDirectory);
                if (byFile != null && !string.Equals(byFile, path, StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, byFile, overwrite: true);
                return path;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Cache file for a track, keyed by its tags and length so copies of a song share it.</summary>
        public static string? CachePathFor(Track track, string? cacheDirectory)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory))
                return null;
            var identity = track.Artist + "|" + track.Title + "|" + track.Album + "|" + (int)Math.Round(track.DurationSeconds);
            if (track.Artist == "Unknown Artist" || track.Title == "Unknown Title")
                identity += "|" + track.FilePath;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32];
            return Path.Combine(cacheDirectory, hash + ".lrc");
        }

        private static string? CachePathForFile(Track track, string? cacheDirectory)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) || string.IsNullOrWhiteSpace(track.FilePath))
                return null;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("file:" + track.FilePath)))[..32];
            return Path.Combine(cacheDirectory, hash + ".lrc");
        }

        // Plain lyrics have no timings; spread the lines evenly over the track so they can be followed.
        private static string TimestampPlain(string plain, double durationSeconds)
        {
            var lines = plain.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                             .Select(l => l.Trim())
                             .Where(l => l.Length > 0)
                             .ToList();
            if (lines.Count == 0)
                return string.Empty;
            var duration = double.IsFinite(durationSeconds) && durationSeconds > 0
                ? Math.Min(durationSeconds, TimeSpan.MaxValue.TotalSeconds - 1)
                : 0;
            var step = duration > 0 ? duration / lines.Count : 4.0;
            var builder = new StringBuilder();
            for (var i = 0; i < lines.Count; i++)
            {
                var at = TimeSpan.FromSeconds(step * i);
                builder.Append(CultureInfo.InvariantCulture, $"[{(int)at.TotalMinutes:00}:{at.Seconds:00}.{at.Milliseconds / 10:00}]");
                builder.AppendLine(lines[i]);
            }
            return builder.ToString();
        }

        private static List<LyricLine> ParseLrc(IEnumerable<string> lines)
        {
            var result = new List<LyricLine>();
            try
            {
                var allLines = lines.ToList();
                var offsetMs = 0;
                foreach (var rawLine in allLines)
                {
                    var offsetMatch = OffsetRegex.Match(rawLine.Trim());
                    if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out var parsedOffset))
                    {
                        offsetMs = parsedOffset;
                        break;
                    }
                }

                foreach (var rawLine in allLines)
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;

                    var trimmed = rawLine.Trim();

                    var matches = TimeTagRegex.Matches(trimmed);
                    if (matches.Count == 0)
                        continue;

                    var text = TimeTagRegex.Replace(trimmed, string.Empty).Trim();
                    foreach (Match m in matches)
                    {
                        // One malformed timestamp (e.g. seconds 60-99) must not throw away
                        // every good lyric line in the file.
                        try
                        {
                            int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                            int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                            if (sec > 59)
                                continue;
                            int ms = 0;
                            if (m.Groups[3].Success)
                            {
                                var frac = m.Groups[3].Value;
                                if (frac.Length == 1) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 100;
                                else if (frac.Length == 2) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 10;
                                else ms = int.Parse(frac.Substring(0, 3), CultureInfo.InvariantCulture);
                            }

                            var ts = new TimeSpan(0, 0, min, sec, ms) + TimeSpan.FromMilliseconds(offsetMs);
                            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;

                            result.Add(new LyricLine
                            {
                                Timestamp = ts,
                                Text = string.IsNullOrEmpty(text) ? "♪" : text
                            });
                        }
                        catch (ArgumentOutOfRangeException) { continue; }
                        catch (OverflowException) { continue; }
                        catch (FormatException) { continue; }
                    }
                }

                return result.OrderBy(l => l.Timestamp).ToList();
            }
            catch
            {
                return new List<LyricLine>();
            }
        }

        public int FindActiveLineIndex(IReadOnlyList<LyricLine> lines, double positionSeconds)
        {
            if (lines.Count == 0) return -1;

            int low = 0;
            int high = lines.Count - 1;
            int found = -1;

            while (low <= high)
            {
                int mid = (low + high) / 2;
                if (lines[mid].Timestamp.TotalSeconds <= positionSeconds + 0.15)
                {
                    found = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return found;
        }
    }
}
