using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Needle.Models
{
    /// <summary>Names the singers in a track's artist tag, so a song with several of them belongs to each.</summary>
    public static class ArtistNames
    {
        // Tags list several singers with a semicolon; "feat.", "ft.", "featuring" and "vs." name a guest.
        private static readonly Regex Guest = new(@"\s+(?:feat\.?|ft\.?|featuring|vs\.?)\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Every singer in the tag, in order, each once. Empty for a missing tag.</summary>
        public static List<string> Split(string? artist)
        {
            var names = new List<string>();
            if (string.IsNullOrWhiteSpace(artist)) return names;
            foreach (var part in Guest.Split(artist))
                foreach (var piece in part.Split(';'))
                {
                    var name = piece.Trim();
                    if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                        names.Add(name);
                }
            return names;
        }

        /// <summary>The singer named first, who stands for the track where one name is needed.</summary>
        public static string Lead(string? artist)
        {
            var names = Split(artist);
            return names.Count > 0 ? names[0] : "Unknown Artist";
        }
    }
}
