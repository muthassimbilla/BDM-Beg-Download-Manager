using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BDM.Models;

namespace BDM.Services
{
    public class PlaylistEntry
    {
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
    }

    public class YtDlpUpdateCheckResult
    {
        public string CurrentVersion { get; set; } = "Not installed";
        public string LatestVersion { get; set; } = "";
        public bool HasUpdate { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public class YtDlpUpdateResult
    {
        public bool Success { get; set; }
        public string OldVersion { get; set; } = "Not installed";
        public string NewVersion { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public string Message { get; set; } = "";
    }

    public class MediaEngine
    {
        private readonly string _bundledToolsDir;
        private readonly string _localToolsDir;
        private static readonly SemaphoreSlim SetupLock = new(1, 1);

        public string BundledToolsDir => _bundledToolsDir;
        public string LocalToolsDir => _localToolsDir;

        /// <summary>
        /// Prefers a newer in-app updated yt-dlp.exe in %LocalAppData%\BDM\tools over the bundled copy,
        /// while falling back to bundled tools (or preferring bundled if a newer BDM installer was just installed).
        /// </summary>
        public string YtDlpPath
        {
            get
            {
                var bundled = Path.Combine(_bundledToolsDir, "yt-dlp.exe");
                var local = Path.Combine(_localToolsDir, "yt-dlp.exe");
                bool hasBundled = File.Exists(bundled);
                bool hasLocal = File.Exists(local);

                if (hasLocal && hasBundled)
                {
                    try
                    {
                        var localInfo = new FileInfo(local);
                        var bundledInfo = new FileInfo(bundled);
                        if (localInfo.Length > 100_000 && localInfo.LastWriteTimeUtc >= bundledInfo.LastWriteTimeUtc)
                            return local;
                    }
                    catch { }
                    return bundled;
                }
                if (hasLocal) return local;
                if (hasBundled) return bundled;
                return local;
            }
        }

        public string FfmpegPath
        {
            get
            {
                var bundled = Path.Combine(_bundledToolsDir, "ffmpeg.exe");
                var local = Path.Combine(_localToolsDir, "ffmpeg.exe");
                if (File.Exists(bundled)) return bundled;
                if (File.Exists(local)) return local;
                return local;
            }
        }

        public string ActiveToolsDir => Path.GetDirectoryName(FfmpegPath) ?? _localToolsDir;
        public bool IsReady => File.Exists(YtDlpPath) && File.Exists(FfmpegPath);
        public bool IsBundled => File.Exists(Path.Combine(_bundledToolsDir, "yt-dlp.exe")) && File.Exists(Path.Combine(_bundledToolsDir, "ffmpeg.exe"));

        private static readonly Regex ProgressRegex = new(
            @"\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?\s*(?<size>[\d\.]+[KMGTP]?i?B)\s+at\s+(?<speed>[\d\.]+[KMGTP]?i?B/s|Unknown)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly string[] IgnoredFallbackExts =
            { ".part", ".ytdl", ".srt", ".vtt", ".ass", ".ssa", ".lrc", ".json", ".webp", ".jpg", ".png", ".tmp" };

        public MediaEngine()
        {
            _bundledToolsDir = Path.Combine(AppContext.BaseDirectory, "tools");
            _localToolsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BDM", "tools");
            Directory.CreateDirectory(_localToolsDir);
        }

        public static bool IsMediaPlatformOrStream(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var lower = url.ToLowerInvariant();
            if (lower.Contains(".m3u8") || lower.Contains(".mpd")) return true;
            string[] hosts =
            {
                "youtube.com/watch", "youtube.com/playlist", "youtu.be/", "youtube.com/shorts/", "youtube.com/live/", "music.youtube.com/",
                "facebook.com/", "fb.watch/", "tiktok.com/", "instagram.com/",
                "vimeo.com/", "dailymotion.com/", "x.com/", "twitter.com/", "twitch.tv/"
            };
            foreach (var h in hosts)
                if (lower.Contains(h)) return true;
            return false;
        }

        public static bool IsPlaylistUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var lower = url.ToLowerInvariant();
            return lower.Contains("list=") ||
                   lower.Contains("/playlist") ||
                   lower.Contains("/sets/");
        }

        public static string? BuildProxyUrl(AppSettings settings)
        {
            if (settings == null ||
                string.IsNullOrWhiteSpace(settings.ProxyType) ||
                settings.ProxyType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(settings.ProxyHost))
                return null;

            string scheme = settings.ProxyType.Equals("SOCKS5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
            int port = settings.ProxyPort is > 0 and <= 65535 ? settings.ProxyPort : 8080;
            string host = settings.ProxyHost.Trim();

            if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
            {
                string user = Uri.EscapeDataString(settings.ProxyUsername.Trim());
                string pass = Uri.EscapeDataString(SecretProtector.Unprotect(settings.ProxyPasswordProtected));
                return $"{scheme}://{user}:{pass}@{host}:{port}";
            }

            return $"{scheme}://{host}:{port}";
        }

        private static HttpClient CreateToolHttpClient(AppSettings? settings, TimeSpan timeout)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(20)
            };

            if (settings != null &&
                !string.IsNullOrWhiteSpace(settings.ProxyType) &&
                !settings.ProxyType.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(settings.ProxyHost))
            {
                string scheme = settings.ProxyType.Equals("SOCKS5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
                int port = settings.ProxyPort is > 0 and <= 65535 ? settings.ProxyPort : 8080;
                var proxy = new WebProxy($"{scheme}://{settings.ProxyHost.Trim()}:{port}");
                if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
                    proxy.Credentials = new NetworkCredential(settings.ProxyUsername.Trim(), SecretProtector.Unprotect(settings.ProxyPasswordProtected));
                handler.UseProxy = true;
                handler.Proxy = proxy;
            }

            var http = new HttpClient(handler) { Timeout = timeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BDM/3.4.0");
            return http;
        }

        public async Task<string> GetYtDlpVersionAsync(string? exePath = null, CancellationToken ct = default)
        {
            string target = exePath ?? YtDlpPath;
            if (!File.Exists(target))
                return "Not installed";

            return await Task.Run(async () =>
            {
                try
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));

                    var psi = new ProcessStartInfo
                    {
                        FileName = target,
                        Arguments = "--version",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc == null) return "Unknown";
                    string output = (await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false)).Trim();
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) ? output : "Unknown";
                }
                catch
                {
                    return "Unknown";
                }
            }, ct).ConfigureAwait(false);
        }

        public async Task<YtDlpUpdateCheckResult> CheckForYtDlpUpdateAsync(AppSettings? settings = null, CancellationToken ct = default)
        {
            var res = new YtDlpUpdateCheckResult
            {
                CurrentVersion = await GetYtDlpVersionAsync(null, ct).ConfigureAwait(false)
            };

            try
            {
                using var http = CreateToolHttpClient(settings, TimeSpan.FromSeconds(20));
                using var resp = await http.GetAsync("https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest", ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("tag_name", out var tagEl))
                {
                    res.LatestVersion = (tagEl.GetString() ?? "").Trim();
                    res.HasUpdate = !string.IsNullOrWhiteSpace(res.LatestVersion) &&
                                    !string.Equals(res.CurrentVersion, res.LatestVersion, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                res.ErrorMessage = SecretProtector.RedactSecrets(ex.Message);
            }

            return res;
        }

        /// <summary>
        /// Safely updates yt-dlp: downloads to a temporary file, verifies execution via --version,
        /// then swaps into the install tools folder if writable or into %LocalAppData%\BDM\tools.
        /// If any step fails, the existing working yt-dlp binary remains untouched.
        /// </summary>
        public async Task<YtDlpUpdateResult> UpdateYtDlpAsync(AppSettings? settings = null, Action<string>? onStatus = null, CancellationToken ct = default)
        {
            var result = new YtDlpUpdateResult
            {
                OldVersion = await GetYtDlpVersionAsync(null, ct).ConfigureAwait(false)
            };

            await SetupLock.WaitAsync(ct).ConfigureAwait(false);
            string tempFile = Path.Combine(_localToolsDir, $"yt-dlp_update_{Guid.NewGuid():N}.exe");
            try
            {
                Directory.CreateDirectory(_localToolsDir);
                onStatus?.Invoke("Downloading latest yt-dlp...");

                using var http = CreateToolHttpClient(settings, TimeSpan.FromMinutes(10));
                await DownloadFileWithProgressAsync(
                    http,
                    "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
                    tempFile,
                    pct => onStatus?.Invoke($"Downloading yt-dlp ({pct}%)..."),
                    ct).ConfigureAwait(false);

                onStatus?.Invoke("Verifying downloaded yt-dlp binary...");
                string verifiedVersion = await GetYtDlpVersionAsync(tempFile, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(verifiedVersion) || verifiedVersion is "Unknown" or "Not installed")
                    throw new InvalidOperationException("Downloaded yt-dlp binary failed verification (--version did not succeed). Existing yt-dlp was kept.");

                result.NewVersion = verifiedVersion;

                // Try replacing bundled yt-dlp if install dir is writable; otherwise store in %LocalAppData%\BDM\tools
                string finalDest = Path.Combine(_localToolsDir, "yt-dlp.exe");
                bool replacedBundled = false;

                if (Directory.Exists(_bundledToolsDir) && CanWriteToDirectory(_bundledToolsDir))
                {
                    try
                    {
                        var bundledTarget = Path.Combine(_bundledToolsDir, "yt-dlp.exe");
                        File.Copy(tempFile, bundledTarget, overwrite: true);
                        File.SetLastWriteTimeUtc(bundledTarget, DateTime.UtcNow);
                        finalDest = bundledTarget;
                        replacedBundled = true;
                        // Remove stale local copy if present so bundled is unambiguous
                        var oldLocal = Path.Combine(_localToolsDir, "yt-dlp.exe");
                        if (File.Exists(oldLocal)) { try { File.Delete(oldLocal); } catch { } }
                    }
                    catch
                    {
                        replacedBundled = false;
                    }
                }

                if (!replacedBundled)
                {
                    File.Move(tempFile, finalDest, overwrite: true);
                    File.SetLastWriteTimeUtc(finalDest, DateTime.UtcNow);
                }

                result.Success = true;
                result.TargetPath = finalDest;
                result.Message = $"yt-dlp updated: {result.OldVersion} -> {result.NewVersion}";
                onStatus?.Invoke(result.Message);
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"yt-dlp update failed (previous version {result.OldVersion} kept): {SecretProtector.RedactSecrets(ex.Message)}";
                return result;
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                SetupLock.Release();
            }
        }

        private static bool CanWriteToDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, $".bdm_write_test_{Guid.NewGuid():N}");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public async Task EnsureToolsAsync(Action<string>? onStatus = null, CancellationToken ct = default)
        {
            if (IsReady)
            {
                onStatus?.Invoke("Video Engine Ready");
                return;
            }

            await SetupLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (IsReady)
                {
                    onStatus?.Invoke("Video Engine Ready");
                    return;
                }

                Directory.CreateDirectory(_localToolsDir);
                using var http = CreateToolHttpClient(null, TimeSpan.FromMinutes(15));

                var ytTarget = Path.Combine(_localToolsDir, "yt-dlp.exe");
                if (!File.Exists(YtDlpPath))
                {
                    await DownloadFileWithProgressAsync(
                        http,
                        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
                        ytTarget,
                        pct => onStatus?.Invoke($"Installing yt-dlp ({pct}%)..."),
                        ct).ConfigureAwait(false);
                }

                var ffTarget = Path.Combine(_localToolsDir, "ffmpeg.exe");
                if (!File.Exists(FfmpegPath))
                {
                    var zipPath = Path.Combine(_localToolsDir, "ffmpeg.zip");
                    await DownloadFileWithProgressAsync(
                        http,
                        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                        zipPath,
                        pct => onStatus?.Invoke($"Installing FFmpeg ({pct}%)..."),
                        ct).ConfigureAwait(false);

                    onStatus?.Invoke("Extracting FFmpeg...");
                    await Task.Run(() =>
                    {
                        using var archive = ZipFile.OpenRead(zipPath);
                        foreach (var entry in archive.Entries)
                        {
                            if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                entry.ExtractToFile(ffTarget, overwrite: true);
                                break;
                            }
                        }
                    }, ct).ConfigureAwait(false);

                    try { File.Delete(zipPath); } catch { }
                }

                onStatus?.Invoke("Video Engine Ready");
            }
            finally
            {
                SetupLock.Release();
            }
        }

        private static async Task DownloadFileWithProgressAsync(HttpClient http, string url, string destPath, Action<int> onPct, CancellationToken ct)
        {
            string tmp = destPath + ".dl";
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
            {
                byte[] buf = new byte[64 * 1024];
                long readTotal = 0;
                int lastPct = -1;
                while (true)
                {
                    int n = await src.ReadAsync(buf, ct).ConfigureAwait(false);
                    if (n == 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    readTotal += n;
                    if (total > 0)
                    {
                        int pct = (int)Math.Clamp((readTotal * 100L) / total, 0, 100);
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            onPct(pct);
                        }
                    }
                }
            }

            File.Move(tmp, destPath, overwrite: true);
        }

        public async Task<List<PlaylistEntry>> EnumeratePlaylistAsync(string url, AppSettings settings, string? cookiesBrowser = null, int maxEntries = 500, CancellationToken ct = default)
        {
            if (!IsReady)
                await EnsureToolsAsync(null, ct).ConfigureAwait(false);

            return await Task.Run(async () =>
            {
                var entries = new List<PlaylistEntry>();
                var argsSb = new StringBuilder();
                argsSb.Append($"--flat-playlist --playlist-end {maxEntries} --no-warnings --ignore-errors ");
                argsSb.Append("--print \"%(id)s\t%(title)s\t%(webpage_url)s\t%(url)s\" ");

                var proxyUrl = BuildProxyUrl(settings);
                if (!string.IsNullOrWhiteSpace(proxyUrl))
                    argsSb.Append($"--proxy \"{proxyUrl}\" ");

                string browser = string.IsNullOrWhiteSpace(cookiesBrowser) ? settings.DefaultCookiesBrowser : cookiesBrowser;
                if (!string.IsNullOrWhiteSpace(browser) && !browser.Equals("None", StringComparison.OrdinalIgnoreCase))
                    argsSb.Append($"--cookies-from-browser {browser.ToLowerInvariant()} ");

                argsSb.Append($"\"{url}\"");

                var psi = new ProcessStartInfo
                {
                    FileName = YtDlpPath,
                    Arguments = argsSb.ToString(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.Environment["PYTHONUTF8"] = "1";
                psi.Environment["PYTHONIOENCODING"] = "utf-8";

                var stderrLines = new List<string>();
                using var proc = new Process { StartInfo = psi };
                proc.Start();

                using var reg = ct.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                });

                var stderrTask = Task.Run(async () =>
                {
                    while (!proc.StandardError.EndOfStream)
                    {
                        var l = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(l)) stderrLines.Add(l.Trim());
                    }
                });

                while (!proc.StandardOutput.EndOfStream && !ct.IsCancellationRequested)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var parts = line.Split('\t');
                    if (parts.Length < 2) continue;

                    string id = parts[0].Trim();
                    string title = parts[1].Trim();
                    string webpageUrl = parts.Length > 2 ? parts[2].Trim() : "";
                    string rawUrl = parts.Length > 3 ? parts[3].Trim() : "";

                    string videoUrl = "";
                    if (Uri.TryCreate(webpageUrl, UriKind.Absolute, out _))
                        videoUrl = webpageUrl;
                    else if (Uri.TryCreate(rawUrl, UriKind.Absolute, out _))
                        videoUrl = rawUrl;
                    else if (!string.IsNullOrWhiteSpace(id) && url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase))
                        videoUrl = $"https://www.youtube.com/watch?v={id}";

                    if (!string.IsNullOrWhiteSpace(videoUrl))
                    {
                        entries.Add(new PlaylistEntry
                        {
                            Title = string.IsNullOrWhiteSpace(title) || title == "NA" ? $"Video {entries.Count + 1}" : title,
                            Url = videoUrl
                        });
                    }
                }

                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                try { await stderrTask.ConfigureAwait(false); } catch { }

                if (entries.Count == 0 && stderrLines.Count > 0)
                {
                    var cookieErr = FormatCookieErrorIfApplicable(stderrLines, browser);
                    if (cookieErr != null) throw new InvalidOperationException(cookieErr);
                    throw new InvalidOperationException(SecretProtector.RedactSecrets(stderrLines.Last()));
                }

                return entries;
            }, ct).ConfigureAwait(false);
        }

        private static string? FormatCookieErrorIfApplicable(List<string> stderrLines, string? browser)
        {
            if (string.IsNullOrWhiteSpace(browser) || browser.Equals("None", StringComparison.OrdinalIgnoreCase))
                return null;

            string joined = string.Join(" ", stderrLines);
            if (joined.Contains("Could not copy", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("cookie", StringComparison.OrdinalIgnoreCase) &&
                (joined.Contains("locked", StringComparison.OrdinalIgnoreCase) ||
                 joined.Contains("DPAPI", StringComparison.OrdinalIgnoreCase) ||
                 joined.Contains("Permission", StringComparison.OrdinalIgnoreCase) ||
                 joined.Contains("database", StringComparison.OrdinalIgnoreCase) ||
                 joined.Contains("could not find", StringComparison.OrdinalIgnoreCase)))
            {
                string displayBrowser = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(browser.ToLowerInvariant());
                return $"Could not read cookies from {displayBrowser} (the browser may be running and locking its cookie database, or the profile is unavailable). Close {displayBrowser} completely and retry, or set Cookies to None.";
            }

            return null;
        }

        public async Task DownloadMediaAsync(DownloadItem item, AppSettings settings, CancellationToken ct)
        {
            await Task.Run(async () =>
            {
                if (!IsReady)
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Connecting;
                        item.StatusNote = "Setting up Video Engine (bundled tools missing)...";
                    });
                    await EnsureToolsAsync(msg => SetOnUi(() => item.StatusNote = msg), ct).ConfigureAwait(false);
                }

                var folder = Path.GetDirectoryName(item.SavePath)!;
                Directory.CreateDirectory(folder);
                var startUtc = DateTime.UtcNow.AddSeconds(-2);
                var existingFiles = new HashSet<string>(Directory.GetFiles(folder), StringComparer.OrdinalIgnoreCase);

                bool isAudioOnly = string.Equals(item.MediaQuality, "mp3", StringComparison.OrdinalIgnoreCase);
                string formatArg = item.MediaQuality switch
                {
                    "1080p" => "-f \"bv*[height<=1080][ext=mp4]+ba[ext=m4a]/b[height<=1080][ext=mp4]/bv*[height<=1080]+ba/b\" --merge-output-format mp4",
                    "720p"  => "-f \"bv*[height<=720][ext=mp4]+ba[ext=m4a]/b[height<=720][ext=mp4]/bv*[height<=720]+ba/b\" --merge-output-format mp4",
                    "480p"  => "-f \"bv*[height<=480][ext=mp4]+ba[ext=m4a]/b[height<=480][ext=mp4]/bv*[height<=480]+ba/b\" --merge-output-format mp4",
                    "mp3"   => "-x --audio-format mp3 --audio-quality 0",
                    _       => "-f \"bv*[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/bv*+ba/b\" --merge-output-format mp4"
                };

                int limitKB = (item.UseSpeedLimiter && item.SpeedLimitKBps > 0)
                    ? item.SpeedLimitKBps
                    : settings.GlobalSpeedLimitKBps;

                // Dedicated UTF-8 file where yt-dlp writes the exact final after_move filepath
                var resultPathFile = Path.Combine(Path.GetTempPath(), $"bdm_yt_{Guid.NewGuid():N}.txt");
                var outTemplate = Path.Combine(folder, "%(title).120B.%(ext)s");
                var toolsDir = Path.GetDirectoryName(FfmpegPath) ?? ActiveToolsDir;

                string cookiesBrowser = !string.IsNullOrWhiteSpace(item.CookiesBrowser) && !item.CookiesBrowser.Equals("None", StringComparison.OrdinalIgnoreCase)
                    ? item.CookiesBrowser
                    : settings.DefaultCookiesBrowser;

                var argsSb = new StringBuilder();
                argsSb.Append("--no-simulate --no-quiet --newline --progress --no-playlist --no-mtime --no-check-certificates --retries 5 --fragment-retries 5 --concurrent-fragments 4 ");
                argsSb.Append($"--ffmpeg-location \"{toolsDir}\" ");

                var proxyUrl = BuildProxyUrl(settings);
                if (!string.IsNullOrWhiteSpace(proxyUrl))
                    argsSb.Append($"--proxy \"{proxyUrl}\" ");

                if (!string.IsNullOrWhiteSpace(cookiesBrowser) && !cookiesBrowser.Equals("None", StringComparison.OrdinalIgnoreCase))
                    argsSb.Append($"--cookies-from-browser {cookiesBrowser.ToLowerInvariant()} ");

                if (item.DownloadSubtitles)
                {
                    string langs = string.IsNullOrWhiteSpace(item.SubtitleLanguages) ? "en" : item.SubtitleLanguages.Trim().Replace("\"", "");
                    argsSb.Append($"--write-subs --write-auto-subs --sub-langs \"{langs}\" --convert-subs srt ");
                }

                if (limitKB > 0)
                    argsSb.Append($"--limit-rate {limitKB}K ");
                if (!string.IsNullOrWhiteSpace(item.UserAgent))
                    argsSb.Append($"--user-agent \"{item.UserAgent.Replace("\"", "")}\" ");

                argsSb.Append($"{formatArg} ");
                argsSb.Append($"--print-to-file after_move:filepath \"{resultPathFile}\" ");
                argsSb.Append($"-o \"{outTemplate}\" \"{item.Url}\"");

                var psi = new ProcessStartInfo
                {
                    FileName = YtDlpPath,
                    Arguments = argsSb.ToString(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.Environment["PYTHONUTF8"] = "1";
                psi.Environment["PYTHONIOENCODING"] = "utf-8";

                var stdoutTail = new Queue<string>();
                var stderrLines = new List<string>();
                string? parsedDestination = null;

                try
                {
                    using var proc = new Process { StartInfo = psi };
                    proc.Start();

                    using var reg = ct.Register(() =>
                    {
                        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    });

                    var streamSeg = new SegmentState { Index = 1, StartByte = 0, EndByte = 99, StatusText = "Connecting..." };
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Connecting;
                        item.StatusNote = "Fetching video info...";
                        item.Segments.Clear();
                        item.Segments.Add(streamSeg);
                    });

                    var stderrTask = Task.Run(async () =>
                    {
                        while (!proc.StandardError.EndOfStream)
                        {
                            var errLine = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(errLine))
                            {
                                lock (stderrLines) { stderrLines.Add(SecretProtector.RedactSecrets(errLine.Trim())); }
                            }
                        }
                    });

                    var lastUiPush = Stopwatch.StartNew();

                    while (!proc.StandardOutput.EndOfStream && !ct.IsCancellationRequested)
                    {
                        var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        if (stdoutTail.Count >= 8) stdoutTail.Dequeue();
                        stdoutTail.Enqueue(SecretProtector.RedactSecrets(line.Trim()));

                        if (line.Contains("[Merger] Merging formats into \""))
                        {
                            int start = line.IndexOf('"') + 1;
                            int end = line.LastIndexOf('"');
                            if (end > start) parsedDestination = line.Substring(start, end - start);
                            SetOnUi(() =>
                            {
                                item.Status = DownloadStatus.Merging;
                                item.StatusNote = "Merging video & audio...";
                                streamSeg.StatusText = "Merging A/V...";
                            });
                        }
                        else if (line.Contains("[ExtractAudio] Destination:"))
                        {
                            var dest = line.Split("Destination:", 2)[1].Trim();
                            if (!string.IsNullOrWhiteSpace(dest)) parsedDestination = dest;
                            SetOnUi(() =>
                            {
                                item.Status = DownloadStatus.Merging;
                                item.StatusNote = "Converting to MP3...";
                                streamSeg.StatusText = "Converting MP3...";
                            });
                        }
                        else if (line.Contains("Destination:"))
                        {
                            var dest = line.Split("Destination:", 2)[1].Trim();
                            if (!string.IsNullOrWhiteSpace(dest) &&
                                !IgnoredFallbackExts.Any(ext => dest.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                            {
                                parsedDestination = dest;
                                var nameOnly = Path.GetFileName(dest);
                                SetOnUi(() =>
                                {
                                    item.FileName = nameOnly;
                                    item.Status = DownloadStatus.Downloading;
                                    item.StatusNote = "Receiving video stream...";
                                });
                            }
                        }
                        else if (line.Contains("has already been downloaded"))
                        {
                            var clean = line.Replace("[download]", "").Replace("has already been downloaded", "").Trim();
                            if (!string.IsNullOrWhiteSpace(clean) && File.Exists(clean))
                                parsedDestination = clean;
                        }
                        else
                        {
                            var m = ProgressRegex.Match(line);
                            if (m.Success && double.TryParse(m.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
                            {
                                if (lastUiPush.ElapsedMilliseconds < 250 && pct < 100.0) continue;
                                lastUiPush.Restart();

                                string spdRaw = m.Groups["speed"].Value;
                                double speed = spdRaw.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                                    ? 0
                                    : ParseHumanBytes(spdRaw.Replace("/s", ""));
                                long total = (long)ParseHumanBytes(m.Groups["size"].Value);
                                long done = total > 0 ? (long)(total * (pct / 100.0)) : 0;

                                SetOnUi(() =>
                                {
                                    item.Status = DownloadStatus.Downloading;
                                    item.StatusNote = isAudioOnly ? "Downloading audio..." : "Receiving data...";
                                    item.OverrideProgress = pct;
                                    if (total > 0)
                                    {
                                        item.TotalBytes = total;
                                        item.DownloadedBytes = done;
                                        streamSeg.EndByte = Math.Max(0, total - 1);
                                        streamSeg.Downloaded = done;
                                    }
                                    item.SpeedBytesPerSec = speed;
                                    streamSeg.StatusText = $"Receiving ({pct:F1}%)";
                                });
                            }
                        }
                    }

                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                    try { await stderrTask.ConfigureAwait(false); } catch { }

                    if (ct.IsCancellationRequested)
                        throw new OperationCanceledException(ct);

                    if (proc.ExitCode != 0)
                    {
                        string errSummary;
                        lock (stderrLines)
                        {
                            var cookieErr = FormatCookieErrorIfApplicable(stderrLines, cookiesBrowser);
                            if (cookieErr != null)
                            {
                                errSummary = cookieErr;
                            }
                            else
                            {
                                var realErr = stderrLines.FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
                                errSummary = realErr ?? stderrLines.LastOrDefault() ?? $"yt-dlp exited ({proc.ExitCode})";
                            }
                        }
                        throw new Exception(SecretProtector.RedactSecrets(errSummary.Replace("ERROR:", "").Trim()));
                    }

                    // 3-Layer Robust Final File Resolution (ignoring subtitle/temp files):
                    string? resolvedPath = null;
                    if (File.Exists(resultPathFile))
                    {
                        var reportedLines = File.ReadAllLines(resultPathFile, Encoding.UTF8)
                            .Select(l => l.Trim().Trim('"'))
                            .Where(l => !string.IsNullOrWhiteSpace(l))
                            .ToList();
                        resolvedPath = reportedLines.LastOrDefault(File.Exists);
                    }

                    if (resolvedPath == null && !string.IsNullOrWhiteSpace(parsedDestination) && File.Exists(parsedDestination))
                        resolvedPath = parsedDestination;

                    if (resolvedPath == null && Directory.Exists(folder))
                    {
                        var candidate = Directory.GetFiles(folder)
                            .Where(f => !IgnoredFallbackExts.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                            .Select(f => new FileInfo(f))
                            .Where(fi => fi.Length > 0 && (!existingFiles.Contains(fi.FullName) || fi.LastWriteTimeUtc >= startUtc))
                            .OrderByDescending(fi => fi.LastWriteTimeUtc)
                            .FirstOrDefault();
                        if (candidate != null) resolvedPath = candidate.FullName;
                    }

                    if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                    {
                        string tailDiag = string.Join(" | ", stdoutTail.TakeLast(4));
                        string errDiag;
                        lock (stderrLines) { errDiag = string.Join(" | ", stderrLines.TakeLast(3)); }
                        throw new Exception(SecretProtector.RedactSecrets($"Output file not found. Expected: '{parsedDestination ?? folder}'. yt-dlp: {tailDiag} {errDiag}".Trim()));
                    }

                    var fiFinal = new FileInfo(resolvedPath);
                    if (fiFinal.Length == 0)
                        throw new Exception($"Downloaded media file is empty (0 bytes): '{resolvedPath}'.");

                    SetOnUi(() =>
                    {
                        item.SavePath = resolvedPath;
                        item.FileName = fiFinal.Name;
                        item.Category = isAudioOnly ? "Audio" : "Videos";
                        item.TotalBytes = fiFinal.Length;
                        item.DownloadedBytes = fiFinal.Length;
                        item.OverrideProgress = 100.0;
                        item.StatusNote = "";
                        streamSeg.EndByte = Math.Max(0, fiFinal.Length - 1);
                        streamSeg.Downloaded = fiFinal.Length;
                        streamSeg.StatusText = "Complete";
                    });
                }
                finally
                {
                    try { if (File.Exists(resultPathFile)) File.Delete(resultPathFile); } catch { }
                }
            }, ct).ConfigureAwait(false);
        }

        private static double ParseHumanBytes(string text)
        {
            var m = Regex.Match(text.Trim(), @"([\d\.]+)\s*([KMGTP]?)", RegexOptions.IgnoreCase);
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val)) return 0;
            return m.Groups[2].Value.ToUpperInvariant() switch
            {
                "K" => val * 1024,
                "M" => val * 1024 * 1024,
                "G" => val * 1024 * 1024 * 1024,
                "T" => val * 1024 * 1024 * 1024 * 1024,
                _ => val
            };
        }

        private static void SetOnUi(Action action)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
                d.BeginInvoke(action);
            else
                action();
        }
    }
}
