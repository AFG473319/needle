using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Needle.Services
{
    /// <summary>Result of validating and normalizing user-supplied cookie data into Netscape cookies.txt format.</summary>
    public sealed class CookieParseResult
    {
        public bool Success { get; init; }
        public string Content { get; init; } = string.Empty;
        public int CookieCount { get; init; }
        public string DomainSummary { get; init; } = string.Empty;
        public string? Error { get; init; }
    }

    /// <summary>
    /// Parses and stores cookies the user explicitly supplies for yt-dlp (either a Netscape
    /// cookies.txt export or a raw Cookie request header copied from browser DevTools).
    /// Cookies live only in their own plain-text file under LocalAppData (never in SQLite and
    /// never printed on a command line) and are passed to yt-dlp via --cookies only when enabled.
    /// </summary>
    public static class CookieJarService
    {
        public const string NetscapeHeader = "# Netscape HTTP Cookie File";
        public const string DefaultDomain = ".youtube.com";
        public const long MaxCookieFileBytes = 2L * 1024 * 1024;

        private const string HttpOnlyPrefix = "#HttpOnly_";

        public static string DefaultCookieDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Needle", "cookies");

        public static string DefaultCookieFilePath => Path.Combine(DefaultCookieDirectory, "cookies.txt");

        /// <summary>Turns pasted cookie text into a valid Netscape cookies.txt body. Pure and offline.</summary>
        public static CookieParseResult TryParseCookies(string? rawInput, string? defaultDomain = null)
        {
            if (string.IsNullOrWhiteSpace(rawInput))
                return Fail("Paste cookie text below or choose a cookies.txt file first.");
            if (rawInput.Length > MaxCookieFileBytes || rawInput.Contains('\0'))
                return Fail("That file doesn't look like a plain-text cookie file. Choose the exported cookies.txt file.");

            var domain = NormalizeDomain(defaultDomain) ?? CookieJarService.DefaultDomain;
            var lines = rawInput.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var netscapeLines = new List<string>();
            var domains = new List<string>();
            var seenDomains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Netscape input is recognized by a header or any tab-separated line; never fall back
            // to treating broken tab lines as header pairs.
            var looksNetscape = lines.Any(l =>
                l.TrimStart().StartsWith("# Netscape", StringComparison.OrdinalIgnoreCase)
                || l.Count(c => c == '\t') >= 4);

            if (looksNetscape)
            {
                var invalidCount = 0;
                foreach (var rawLine in lines)
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0)
                        continue;
                    if (line.StartsWith("#", StringComparison.Ordinal) && !IsHttpOnlyLine(line))
                        continue;

                    if (TryNormalizeNetscapeLine(line, out var normalized, out var cookieDomain))
                    {
                        netscapeLines.Add(normalized);
                        if (seenDomains.Add(cookieDomain))
                            domains.Add(cookieDomain);
                    }
                    else
                    {
                        invalidCount++;
                    }
                }

                if (netscapeLines.Count == 0)
                    return Fail("No valid cookie rows found. A cookies.txt row needs 7 tab-separated columns (domain, flag, path, secure, expiry, name, value).");
                if (invalidCount > 0)
                    return Fail($"Some rows couldn't be read ({invalidCount} of {netscapeLines.Count + invalidCount}). Export a fresh cookies.txt file, or paste a Cookie header instead.");

                return BuildResult(string.Join("\n", netscapeLines), netscapeLines.Count, domains);
            }

            // Raw Cookie header input: "Cookie: a=1; b=2" (one or several lines) or bare "a=1; b=2".
            var headerPairs = new List<string>();
            foreach (var rawLine in lines)
            {
                var segment = rawLine.Trim();
                if (segment.Length == 0 || segment.StartsWith("#", StringComparison.Ordinal))
                    continue;
                if (segment.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                    segment = segment.Substring(7).Trim();
                if (segment.Length > 0)
                    headerPairs.Add(segment);
            }

            var headerText = string.Join("; ", headerPairs);
            foreach (var piece in headerText.Split(';'))
            {
                var pair = piece.Trim();
                if (pair.Length == 0)
                    continue;
                var eq = pair.IndexOf('=');
                if (eq <= 0)
                    continue;
                var name = pair[..eq].Trim();
                var value = pair[(eq + 1)..].Trim();
                if (!IsValidCookieName(name) || value.Any(char.IsControl))
                    continue;

                var secure = name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase)
                             || domain.Contains("youtube.com", StringComparison.OrdinalIgnoreCase);
                var flag = domain.StartsWith(".", StringComparison.Ordinal) ? "TRUE" : "FALSE";
                // Cookie headers carry no expiry: use a 1-year session window so no cookie jar
                // mistakes expiry 0 (epoch 1970) for an already-expired cookie.
                var expires = DateTimeOffset.UtcNow.AddDays(365).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                netscapeLines.Add($"{domain}\t{flag}\t/\t{(secure ? "TRUE" : "FALSE")}\t{expires}\t{name}\t{value}");
                if (seenDomains.Add(domain))
                    domains.Add(domain);
            }

            if (netscapeLines.Count == 0)
            {
                return Fail("Couldn't find name=value cookie pairs in that text. Copy the whole Cookie header (like Cookie: SID=...; HSID=...) or export a cookies.txt file.");
            }

            return BuildResult(string.Join("\n", netscapeLines), netscapeLines.Count, domains);
        }

        /// <summary>Reads and validates a cookie file the user explicitly picked. Never modifies it.</summary>
        public static CookieParseResult TryReadCookieFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return Fail("That file couldn't be found.");
            try
            {
                var info = new FileInfo(filePath);
                if (info.Length == 0 || info.Length > MaxCookieFileBytes)
                    return Fail("That file is empty or too large to be a cookies.txt file.");
                var text = File.ReadAllText(filePath);
                return TryParseCookies(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail("Needle couldn't read that file. Close any program locking it and try again.");
            }
        }

        /// <summary>Writes validated cookie text atomically to the cookie file (default: LocalAppData).</summary>
        public static void SaveCookies(string normalizedContent, string? filePath = null)
        {
            var target = filePath ?? DefaultCookieFilePath;
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var temp = target + ".tmp";
            File.WriteAllText(temp, normalizedContent.TrimEnd('\n') + "\n");
            File.Move(temp, target, overwrite: true);
        }

        /// <summary>Deletes the saved cookie file. Only Needle's own cookie copy is touched.</summary>
        public static void DeleteCookies(string? filePath = null)
        {
            var target = filePath ?? DefaultCookieFilePath;
            try
            {
                if (File.Exists(target))
                    File.Delete(target);
            }
            catch { }
        }

        /// <summary>Counts cookie rows in a saved Netscape file without failing when it is missing.</summary>
        public static int CountSavedCookies(string? filePath = null)
        {
            var target = filePath ?? DefaultCookieFilePath;
            try
            {
                if (!File.Exists(target) || new FileInfo(target).Length > MaxCookieFileBytes)
                    return 0;
                var count = 0;
                foreach (var rawLine in File.ReadLines(target))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0)
                        continue;
                    if (line.StartsWith("#", StringComparison.Ordinal) && !IsHttpOnlyLine(line))
                        continue;
                    if (line.Contains('\t'))
                        count++;
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private static bool IsHttpOnlyLine(string line)
            => line.StartsWith(HttpOnlyPrefix, StringComparison.Ordinal);

        private static bool TryNormalizeNetscapeLine(string line, out string normalized, out string cookieDomain)
        {
            normalized = string.Empty;
            cookieDomain = string.Empty;

            var isHttpOnly = IsHttpOnlyLine(line);
            var body = isHttpOnly ? line.Substring(HttpOnlyPrefix.Length) : line;
            var fields = body.Split('\t');
            if (fields.Length != 7)
                return false;

            var domain = fields[0].Trim();
            var path = fields[2].Trim();
            var expiresText = fields[4].Trim();
            var name = fields[5].Trim();
            var value = fields[6].Trim();

            if (domain.Length == 0 || domain.Contains(' ') || !domain.Contains('.') && !domain.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!path.StartsWith("/", StringComparison.Ordinal) || !IsValidCookieName(name) || value.Any(char.IsControl))
                return false;
            if (!long.TryParse(expiresText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expires) || expires < 0)
                return false;

            // Python's Netscape loader asserts domain_specified == domain.startswith('.').
            var flag = domain.StartsWith(".", StringComparison.Ordinal) ? "TRUE" : "FALSE";
            var secure = fields[3].Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase);
            var prefix = isHttpOnly ? HttpOnlyPrefix : string.Empty;
            normalized = $"{prefix}{domain}\t{flag}\t{path}\t{(secure ? "TRUE" : "FALSE")}\t{expires}\t{name}\t{value}";
            cookieDomain = domain;
            return true;
        }

        private static string? NormalizeDomain(string? domain)
        {
            var trimmed = (domain ?? string.Empty).Trim().ToLowerInvariant();
            if (trimmed.Length == 0 || trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                return null;
            return trimmed.StartsWith(".", StringComparison.Ordinal) ? trimmed : "." + trimmed;
        }

        private static bool IsValidCookieName(string name)
            => name.Length > 0 && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ';' or '=');

        private static CookieParseResult BuildResult(string body, int count, List<string> domains)
            => new CookieParseResult
            {
                Success = true,
                Content = NetscapeHeader + "\n" + body,
                CookieCount = count,
                DomainSummary = string.Join(", ", domains.Select(d => d.TrimStart('.')).Distinct(StringComparer.OrdinalIgnoreCase))
            };

        private static CookieParseResult Fail(string message)
            => new CookieParseResult { Success = false, Error = message };
    }
}
