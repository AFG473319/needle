using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Needle.Models;

namespace Needle.Services
{
    public sealed class LyricsService
    {
        private static readonly Regex TimeTagRegex = new Regex(@"\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\]", RegexOptions.Compiled);
        private static readonly Regex OffsetRegex = new Regex(@"^\[offset:\s*([+-]?\d+)\s*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public List<LyricLine> LoadLyricsForTrack(string? audioFilePath)
        {
            var result = new List<LyricLine>();
            if (string.IsNullOrWhiteSpace(audioFilePath))
                return result;

            try
            {
                var lrcPath = Path.ChangeExtension(audioFilePath, ".lrc");
                if (!File.Exists(lrcPath))
                    return result;

                var lines = File.ReadAllLines(lrcPath);
                int offsetMs = 0;

                foreach (var rawLine in lines)
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;

                    var trimmed = rawLine.Trim();
                    var offsetMatch = OffsetRegex.Match(trimmed);
                    if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out var parsedOffset))
                    {
                        offsetMs = parsedOffset;
                        continue;
                    }

                    var matches = TimeTagRegex.Matches(trimmed);
                    if (matches.Count == 0)
                        continue;

                    var text = TimeTagRegex.Replace(trimmed, string.Empty).Trim();
                    foreach (Match m in matches)
                    {
                        int min = int.Parse(m.Groups[1].Value);
                        int sec = int.Parse(m.Groups[2].Value);
                        int ms = 0;
                        if (m.Groups[3].Success)
                        {
                            var frac = m.Groups[3].Value;
                            if (frac.Length == 1) ms = int.Parse(frac) * 100;
                            else if (frac.Length == 2) ms = int.Parse(frac) * 10;
                            else ms = int.Parse(frac.Substring(0, 3));
                        }

                        var ts = new TimeSpan(0, 0, min, sec, ms) + TimeSpan.FromMilliseconds(offsetMs);
                        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;

                        result.Add(new LyricLine
                        {
                            Timestamp = ts,
                            Text = string.IsNullOrEmpty(text) ? "♪" : text
                        });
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
