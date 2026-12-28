using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Needle.Models;
using Needle.Services;
using Needle.ViewModels;

namespace Needle.Checks
{
    internal static partial class Program
    {
        private static void CookieChecks(string tempRoot)
        {
            const string netscapeInput =
                "# Netscape HTTP Cookie File\n" +
                "# comment line that should be ignored\n" +
                ".youtube.com\tTRUE\t/\tTRUE\t1893456000\tSID\tabc123\n" +
                "#HttpOnly_.youtube.com\tFALSE\t/\tTRUE\t1893456000\tHSID\thttpOnlyVal\n" +
                ".google.com\tFALSE\t/\tTRUE\t0\t__Secure-1PSID\tgoogleVal\n";

            var parsed = CookieJarService.TryParseCookies(netscapeInput);
            Check(parsed.Success && parsed.CookieCount == 3 && parsed.Error == null,
                "Netscape cookies.txt text parses with #HttpOnly_ rows and skips comments");
            Check(parsed.Content.StartsWith(CookieJarService.NetscapeHeader + "\n", StringComparison.Ordinal)
                  && parsed.Content.Contains("#HttpOnly_.youtube.com\tTRUE\t/\tTRUE\t1893456000\tHSID\thttpOnlyVal", StringComparison.Ordinal),
                "HttpOnly rows are preserved with domain flag matching leading dot");

            // Every output row must satisfy Python cookiejar's domain_specified == domain.startswith('.') assert.
            var rows = parsed.Content.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("# Netscape", StringComparison.Ordinal)).ToList();
            var flagInvariantOk = rows.All(r =>
            {
                var body = r.StartsWith("#HttpOnly_", StringComparison.Ordinal) ? r["#HttpOnly_".Length..] : r;
                var f = body.Split('\t');
                return f.Length == 7 && (f[1] == "TRUE") == f[0].StartsWith(".", StringComparison.Ordinal);
            });
            Check(flagInvariantOk, "normalized rows satisfy cookiejar domain flag invariant");

            var headerResult = CookieJarService.TryParseCookies("Cookie: SID=abc123; HSID=def456; __Secure-1PSID=xyz789");
            Check(headerResult.Success && headerResult.CookieCount == 3
                  && headerResult.DomainSummary == "youtube.com"
                  && headerResult.Content.Contains(".youtube.com\tTRUE\t/", StringComparison.Ordinal),
                "raw Cookie header with Cookie: prefix converts to youtube.com cookies");

            var headerSecureLine = headerResult.Content.Split('\n').FirstOrDefault(l => l.EndsWith("\t__Secure-1PSID\txyz789", StringComparison.Ordinal));
            Check(headerSecureLine != null && headerSecureLine.Split('\t')[3] == "TRUE" && headerSecureLine.Split('\t')[4] != "0",
                "header cookies get secure flag for __Secure- names and a non-expired future expiry");

            var bareResult = CookieJarService.TryParseCookies("SID=abc; SAPISID=def");
            Check(bareResult.Success && bareResult.CookieCount == 2, "bare Cookie header value without Cookie: prefix works");

            var multiLine = CookieJarService.TryParseCookies("Cookie: SID=one; HSID=two\nCookie: SID=three; APISID=four");
            Check(multiLine.Success && multiLine.CookieCount == 4 && multiLine.Content.Contains("\tSID\tthree", StringComparison.Ordinal),
                "multiple copied Cookie header lines are all combined");

            foreach (var bad in new[] { "", "   ", "hello world", "not-a-cookie", ".youtube.com\tTRUE\t/\tx" })
            {
                var failed = CookieJarService.TryParseCookies(bad);
                Check(!failed.Success && !string.IsNullOrWhiteSpace(failed.Error),
                    "invalid cookie input is rejected with a clear message");
            }

            var partialBad = CookieJarService.TryParseCookies(
                ".youtube.com\tTRUE\t/\tTRUE\t1893456000\tGOOD\t1\n" +
                ".youtube.com\tbroken\trow\n");
            Check(!partialBad.Success, "partially broken Netscape input fails rather than dropping rows silently");

            // File round-trip in a throwaway folder (never touches the real LocalAppData cookie file).
            var dir = Path.Combine(tempRoot, "cookies-test");
            var file = Path.Combine(dir, "cookies.txt");
            CookieJarService.SaveCookies(headerResult.Content, file);
            Check(File.Exists(file) && CookieJarService.CountSavedCookies(file) == 3,
                "cookie file saves atomically and saved row count reads back");
            var fromFile = CookieJarService.TryReadCookieFile(file);
            Check(fromFile.Success && fromFile.CookieCount == 3 && File.Exists(file),
                "reading a chosen cookie file validates it without modifying or deleting it");
            CookieJarService.DeleteCookies(file);
            Check(!File.Exists(file) && CookieJarService.CountSavedCookies(file) == 0,
                "removing cookies deletes only the saved copy");

            var cookiePath = Path.Combine(dir, "my cookies.txt");
            var dlArgs = DownloadService.BuildDownloadArguments("https://www.youtube.com/watch?v=abc", @"C:\music", null, cookiePath);
            var cookieFlagIndex = dlArgs.IndexOf("--cookies");
            Check(cookieFlagIndex >= 0 && cookieFlagIndex + 1 < dlArgs.Count && dlArgs[cookieFlagIndex + 1] == cookiePath
                  && dlArgs[dlArgs.Count - 1] == "https://www.youtube.com/watch?v=abc",
                "download arguments pass --cookies and file path as separate arguments");
            Check(!DownloadService.BuildDownloadArguments("https://example.com/x", @"C:\music", null).Contains("--cookies"),
                "download arguments omit --cookies when no cookie file is supplied");
            Check(!string.Join(" ", dlArgs).Contains("abc123", StringComparison.Ordinal),
                "cookie values themselves are never placed on the command line");

            var searchArgs = DownloadService.BuildSearchArguments("Daft Punk One More Time", "http://127.0.0.1:8080", cookiePath);
            var searchCookieIdx = searchArgs.IndexOf("--cookies");
            Check(searchCookieIdx >= 0 && searchArgs[searchCookieIdx + 1] == cookiePath
                  && searchArgs.Contains("--proxy") && searchArgs[searchArgs.Count - 1] == "ytsearch10:Daft Punk One More Time",
                "search arguments pass cookies and proxy alongside the search term");

            // Settings persist only the enable flag, never cookie values.
            var settingsDbPath = Path.Combine(tempRoot, "cookie-settings.db");
            var db = new DatabaseService(settingsDbPath);
            db.SaveSettings(new AppSettings { YtDlpCookiesEnabled = true });
            Check(new DatabaseService(settingsDbPath).LoadSettings().YtDlpCookiesEnabled,
                "YtDlpCookiesEnabled setting round-trips through SQLite");
            db.SaveSettings(new AppSettings { YtDlpCookiesEnabled = false });
            Check(!new DatabaseService(settingsDbPath).LoadSettings().YtDlpCookiesEnabled,
                "YtDlpCookiesEnabled=false round-trips through SQLite");

            Check(MainViewModel.IsYtDlpCookieBlock("Sign in to confirm you're not a bot. Use --cookies-from-browser or --cookies"),
                "yt-dlp bot-check message recognized as cookie-related");
            Check(!MainViewModel.IsYtDlpCookieBlock("Private video"), "unrelated yt-dlp error is not flagged as cookie block");
            var offHint = MainViewModel.FriendlyDownloadError(new InvalidOperationException("Sign in to confirm you're not a bot"), false);
            var onHint = MainViewModel.FriendlyDownloadError(new InvalidOperationException("Sign in to confirm you're not a bot"), true);
            Check(offHint.Contains("Set up cookies", StringComparison.Ordinal) && onHint.Contains("expired", StringComparison.Ordinal),
                "bot-check errors point users to cookie setup and warn about expired cookies when already enabled");
        }
    }
}
