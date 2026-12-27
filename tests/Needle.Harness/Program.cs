using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Needle.Harness
{
    /// <summary>
    /// Launches Needle off-screen with an isolated data folder and drives it over JSON lines.
    /// Used to capture screenshots, inspect menus/state and exercise commands without showing a window.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string? exe = null;
            string? outDir = null;
            string? scriptPath = null;
            string? musicDir = null;
            var verbose = false;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--exe" when i + 1 < args.Length: exe = args[++i]; break;
                    case "--out" when i + 1 < args.Length: outDir = args[++i]; break;
                    case "--script" when i + 1 < args.Length: scriptPath = args[++i]; break;
                    case "--music" when i + 1 < args.Length: musicDir = args[++i]; break;
                    case "--verbose": verbose = true; break;
                    case "--help":
                        Console.WriteLine("Usage: Needle.Harness [--exe <Needle.exe>] [--out <dir>] [--script <file.jsonl>] [--music <dir>]");
                        return 0;
                }
            }

            try
            {
                var appExe = string.IsNullOrWhiteSpace(exe) ? FindApp() : Path.GetFullPath(exe);
                if (!File.Exists(appExe))
                    throw new FileNotFoundException("Needle executable not found; pass --exe", appExe);

                var root = string.IsNullOrWhiteSpace(outDir)
                    ? Path.Combine(Path.GetTempPath(), "needle-harness-" + Guid.NewGuid().ToString("N"))
                    : Path.GetFullPath(outDir);
                Directory.CreateDirectory(root);
                // Fresh isolated database and screenshots on every run for deterministic checks.
                var dataDir = Path.Combine(root, "data");
                if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
                Directory.CreateDirectory(dataDir);
                var shotsDir = Path.Combine(root, "shots");
                if (Directory.Exists(shotsDir)) Directory.Delete(shotsDir, true);
                var library = string.IsNullOrWhiteSpace(musicDir)
                    ? Path.Combine(root, "music")
                    : Path.GetFullPath(musicDir);
                if (string.IsNullOrWhiteSpace(musicDir))
                    SyntheticLibrary.Create(library);

                var lines = string.IsNullOrWhiteSpace(scriptPath)
                    ? DefaultScript(library)
                    : File.ReadAllLines(Path.GetFullPath(scriptPath));

                Console.WriteLine($"Harness root: {root}");
                using var session = new HarnessSession(appExe, dataDir);
                var failures = session.Run(lines, shotsDir, verbose);
                Console.WriteLine(failures == 0 ? "HARNESS PASSED" : $"HARNESS FAILED ({failures})");
                return failures == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("HARNESS ERROR: " + ex.Message);
                return 1;
            }
        }

        private static string FindApp()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, @"src\Needle\bin\Debug\net10.0-windows10.0.19041.0\Needle.exe");
                if (File.Exists(candidate))
                    return candidate;
                dir = dir.Parent;
            }
            throw new FileNotFoundException("Build Needle first or pass --exe <path>");
        }

        private static string[] DefaultScript(string library) => new[]
        {
            """{"cmd":"hello"}""",
            $"{{\"cmd\":\"set\",\"property\":\"MusicFolder\",\"value\":\"{Escape(library)}\"}}",
            """{"cmd":"command","name":"RescanLibraryCommand"}""",
            """{"wait-until":{"page.isScanning":false,"counts.tracks":5}}""",
            """{"cmd":"state"}""",
            """{"check":{"counts.tracks":5,"counts.albums":1,"home.recentlyAdded[0].kind":"song","home.recentlyAdded[3].kind":"album"}}""",
            """{"cmd":"menus"}""",
            """{"assert-menu":{"menu":"shelf:RecentlyAdded:0","contains":["Play song","Add to queue","Edit info & cover…"],"excludes":["Add album to queue","Play album"]}}""",
            """{"assert-menu":{"menu":"shelf:RecentlyAdded:3","contains":["Play album","Add album to queue"],"excludes":["Play song","Add to queue"]}}""",
            """{"shot":"home.png","target":"page"}""",
            """{"cmd":"menu-click","menu":"shelf:RecentlyAdded:0","item":"Add to queue"}""",
            """{"cmd":"state"}""",
            """{"check":{"counts.queue":1}}""",
            """{"cmd":"set","property":"CurrentPage","value":"Albums"}""",
            """{"shot":"albums.png","target":"page"}""",
            """{"cmd":"set","property":"CurrentPage","value":"AllTracks"}""",
            """{"cmd":"set","property":"SearchQuery","value":"Single"}""",
            """{"cmd":"state"}""",
            """{"check":{"counts.displayed":2}}""",
            """{"shot":"search.png","target":"page"}""",
            """{"cmd":"set","property":"SearchQuery","value":""}""",
            """{"cmd":"set","property":"IsDetailPanelOpen","value":true}""",
            """{"shot":"window.png","target":"window"}""",
            """{"cmd":"exit"}"""
        };

        private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    internal sealed class HarnessSession : IDisposable
    {
        private readonly Process _process;
        private readonly string _crashLog;
        private JsonNode? _lastState;
        private JsonNode? _lastMenus;

        public HarnessSession(string exe, string dataDir)
        {
            _crashLog = Path.Combine(dataDir, "crash.log");
            var start = new ProcessStartInfo(exe)
            {
                Arguments = $"--harness --data-dir \"{dataDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            _process = new Process { StartInfo = start };
            if (!_process.Start())
                throw new InvalidOperationException("Could not start Needle");
            _ = _process.StandardError.ReadToEndAsync();
            WaitForReady();
        }

        private void WaitForReady()
        {
            var hello = Send("""{"cmd":"hello"}""") ?? throw new InvalidOperationException("No response from harness");
            var window = hello["window"] ?? throw new InvalidOperationException("Missing window info");
            var left = window["left"]?.GetValue<double>() ?? 0;
            var top = window["top"]?.GetValue<double>() ?? 0;
            var active = window["isActive"]?.GetValue<bool>() ?? true;
            var taskbar = window["showInTaskbar"]?.GetValue<bool>() ?? true;
            Console.WriteLine($"Off-screen window: left={left}, top={top}, isActive={active}, showInTaskbar={taskbar}");
            Check(left <= -10000 || top <= -10000, "window is off-screen");
            Check(!active, "window is not active");
            Check(!taskbar, "window is not in the taskbar");
            CheckWindowRectOffScreen();
        }

        private void CheckWindowRectOffScreen()
        {
            var deadline = DateTime.UtcNow.AddSeconds(3);
            var count = 0;
            var screenLeft = GetSystemMetrics(76); // SM_XVIRTUALSCREEN
            var screenTop = GetSystemMetrics(77);
            var screenRight = screenLeft + GetSystemMetrics(78);
            var screenBottom = screenTop + GetSystemMetrics(79);
            while (DateTime.UtcNow < deadline)
            {
                count = 0;
                var intersects = false;
                EnumWindows((handle, _) =>
                {
                    uint pid = 0;
                    NativeRect rect = default;
                    if (!IsWindowVisible(handle) || GetWindowThreadProcessId(handle, out pid) == 0
                        || pid != (uint)_process.Id || !GetWindowRect(handle, out rect))
                        return true;
                    count++;
                    if (rect.Right > screenLeft && rect.Left < screenRight
                        && rect.Bottom > screenTop && rect.Top < screenBottom)
                        intersects = true;
                    return true;
                }, IntPtr.Zero);
                if (count > 0)
                {
                    Check(!intersects, "no native window intersects any monitor");
                    Console.WriteLine($"Verified {count} native window(s) completely outside all monitors");
                    return;
                }
                Thread.Sleep(100);
            }
            throw new InvalidOperationException("Needle did not create a visible window handle");
        }

        public int Run(IEnumerable<string> lines, string shotsDir, bool verbose = false)
        {
            Directory.CreateDirectory(shotsDir);
            var failures = 0;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                    continue;
                try
                {
                    if (ExecuteLine(line, shotsDir, verbose))
                        continue;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("FAIL: " + ex.Message);
                    failures++;
                    if (!_process.HasExited)
                        Send("""{"cmd":"state"}""");
                }
            }
            return failures;
        }

        private bool ExecuteLine(string line, string shotsDir, bool verbose)
        {
            var obj = JsonNode.Parse(line) as JsonObject
                ?? throw new InvalidOperationException("Script line is not a JSON object: " + line);

            if (obj["check"] is JsonObject check)
            {
                AssertValues(_lastState, check, "state");
                Console.WriteLine("PASS: state checks");
                return true;
            }
            if (obj["assert-menu"] is JsonObject menuCheck)
            {
                AssertMenu(menuCheck);
                Console.WriteLine("PASS: menu checks");
                return true;
            }
            if (obj["wait-until"] is JsonObject wait)
            {
                WaitUntil(wait);
                Console.WriteLine("PASS: wait condition");
                return true;
            }
            if (obj["shot"] is JsonValue shot)
            {
                var name = shot.GetValue<string>();
                var target = obj["target"]?.GetValue<string>() ?? "page";
                var path = Path.Combine(shotsDir, name);
                var result = Send(new JsonObject
                {
                    ["cmd"] = "screenshot",
                    ["target"] = target,
                    ["path"] = path
                }.ToJsonString());
                Console.WriteLine($"SHOT: {target} -> {path} ({result?["width"]}x{result?["height"]})");
                return true;
            }

            var response = Send(obj.ToJsonString(), obj["allowFail"]?.GetValue<bool>() == true);
            if (response == null)
                return true;
            var cmd = obj["cmd"]?.GetValue<string>();
            if (cmd == "state") _lastState = response;
            if (cmd == "menus") _lastMenus = response;
            Console.WriteLine($"OK: {cmd ?? line}");
            if (verbose)
                Console.WriteLine("  " + response.ToJsonString());
            return false;
        }

        private void WaitUntil(JsonObject conditions)
        {
            var timeout = conditions["timeoutMs"]?.GetValue<int>() ?? 15000;
            var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                var state = Send("""{"cmd":"state"}""");
                _lastState = state;
                try
                {
                    var copy = new JsonObject();
                    foreach (var kv in conditions)
                        if (kv.Key != "timeoutMs") copy[kv.Key] = kv.Value?.DeepClone();
                    AssertValues(state, copy, "wait");
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(200);
                }
            }
            throw new TimeoutException("Wait condition not met: " + last?.Message);
        }

        private JsonNode? Send(string json, bool allowFail = false)
        {
            if (_process.HasExited)
                throw new InvalidOperationException($"Needle exited with code {_process.ExitCode}. " + CrashDetails());
            try
            {
                _process.StandardInput.WriteLine(json);
                _process.StandardInput.Flush();
                var replyTask = _process.StandardOutput.ReadLineAsync();
                if (!replyTask.Wait(TimeSpan.FromSeconds(30)))
                    throw new TimeoutException("Needle did not respond in time");
                var raw = replyTask.Result ?? throw new InvalidOperationException("Needle closed the harness pipe");
                var reply = JsonNode.Parse(raw) as JsonObject
                    ?? throw new InvalidOperationException("Malformed harness response");
                if (reply["ok"]?.GetValue<bool>() != true && !allowFail)
                    throw new InvalidOperationException($"Command failed: {reply["error"]}");
                return reply;
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException("Harness pipe closed. " + CrashDetails(), ex);
            }
        }

        private string CrashDetails()
            => File.Exists(_crashLog) ? File.ReadAllText(_crashLog) : string.Empty;

        private static void AssertValues(JsonNode? root, JsonObject expected, string label)
        {
            if (root == null)
                throw new InvalidOperationException($"No {label} has been fetched yet");
            foreach (var kv in expected)
            {
                var actual = GetAt(root, kv.Key);
                var want = kv.Value?.ToJsonString();
                var got = actual?.ToJsonString();
                if (want == "\"*\"")
                {
                    if (actual == null)
                        throw new InvalidOperationException($"{kv.Key}: expected a value, got null");
                    continue;
                }
                if (!string.Equals(want, got, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{kv.Key}: expected {want}, got {got ?? "null"}");
            }
        }

        private void AssertMenu(JsonObject check)
        {
            if (_lastMenus == null)
                throw new InvalidOperationException("No menus response has been fetched yet");
            var key = check["menu"]?.GetValue<string>()
                ?? throw new InvalidOperationException("Missing menu key");
            var menu = _lastMenus[key] as JsonArray
                ?? throw new InvalidOperationException($"Menu '{key}' is not in the last menus response");
            var headers = new List<string>();
            CollectHeaders(menu, headers);
            foreach (var item in AsStrings(check["contains"]))
                if (!headers.Contains(item, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Menu '{key}' is missing '{item}'");
            foreach (var item in AsStrings(check["excludes"]))
                if (headers.Contains(item, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Menu '{key}' unexpectedly has '{item}'");
        }

        private static void CollectHeaders(JsonArray items, List<string> headers)
        {
            foreach (var node in items)
            {
                if (node is not JsonObject obj)
                    continue;
                if (obj["header"] is JsonValue header)
                    headers.Add(header.GetValue<string>());
                if (obj["items"] is JsonArray nested)
                    CollectHeaders(nested, headers);
            }
        }

        private static IEnumerable<string> AsStrings(JsonNode? node)
        {
            if (node is JsonArray array)
                foreach (var item in array)
                    if (item is JsonValue value)
                        yield return value.GetValue<string>();
        }

        private static JsonNode? GetAt(JsonNode? root, string path)
        {
            var current = root;
            foreach (var segment in path.Split('.'))
            {
                var open = segment.IndexOf('[');
                var name = open >= 0 ? segment.Substring(0, open) : segment;
                if (name.Length > 0)
                {
                    if (current is not JsonObject obj)
                        return null;
                    current = obj[name];
                }
                while (open >= 0 && current != null)
                {
                    var close = segment.IndexOf(']', open);
                    if (close < 0 || !int.TryParse(segment.Substring(open + 1, close - open - 1), out var index))
                        return null;
                    if (current is not JsonArray array || index < 0 || index >= array.Count)
                        return null;
                    current = array[index];
                    open = segment.IndexOf('[', close + 1);
                }
            }
            return current;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException("Off-screen check failed: " + message);
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.StandardInput.WriteLine("""{"cmd":"exit"}""");
                    _process.StandardInput.Flush();
                    if (!_process.WaitForExit(3000))
                        _process.Kill();
                }
            }
            catch { }
            _process.Dispose();
        }

        private delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }
    }

    /// <summary>Creates a small deterministic library of singles, one-track album tags and a real album.</summary>
    internal static class SyntheticLibrary
    {
        public static void Create(string root)
        {
            Directory.CreateDirectory(root);
            var singles = Path.Combine(root, "A_Singles");
            var album = Path.Combine(root, "B_Album");
            Directory.CreateDirectory(singles);
            Directory.CreateDirectory(album);

            // Old lookup pattern: the album tag equals the song title.
            Write(Path.Combine(singles, "01 Single One.wav"), "Single One", "Artist B", "Single One", 0);
            Write(Path.Combine(singles, "02 Single Two.wav"), "Single Two", "Artist B", "Single Two", 0);
            // Untagged song: the scanner falls back to the file name.
            Write(Path.Combine(singles, "03 Loose Song.wav"), null, null, null, 0);
            // A real two-track shared album.
            Write(Path.Combine(album, "01 Album Track A.wav"), "Album Track A", "Artist A", "Shared Album", 1);
            Write(Path.Combine(album, "02 Album Track B.wav"), "Album Track B", "Artist A", "Shared Album", 2);
        }

        private static void Write(string path, string? title, string? artist, string? album, uint trackNumber)
        {
            // 0.1 s of silence: 8 kHz, 8-bit mono. Small, valid, decodable by TagLib and NAudio.
            var data = new byte[800];
            using (var stream = File.Create(path))
            {
                stream.Write(new byte[]
                {
                    (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x24, 0x03, 0x00, 0x00, (byte)'W', (byte)'A', (byte)'V', (byte)'E',
                    (byte)'f', (byte)'m', (byte)'t', (byte)' ', 0x10, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
                    0x40, 0x1f, 0x00, 0x00, 0x40, 0x1f, 0x00, 0x00, 0x01, 0x00, 0x08, 0x00,
                    (byte)'d', (byte)'a', (byte)'t', (byte)'a', 0x20, 0x03, 0x00, 0x00
                });
                stream.Write(data);
            }

            if (title == null)
                return;
            using var file = TagLib.File.Create(path);
            file.Tag.Title = title;
            file.Tag.Performers = artist == null ? Array.Empty<string>() : new[] { artist };
            file.Tag.Album = album ?? string.Empty;
            file.Tag.Track = trackNumber;
            file.Save();
        }
    }
}
