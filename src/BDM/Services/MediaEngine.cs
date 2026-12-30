using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BDM.Models;

namespace BDM.Services
{
    public class MediaEngine
    {
        private readonly string _toolsDir;
        private static readonly SemaphoreSlim SetupLock = new(1, 1);

        public string YtDlpPath => Path.Combine(_toolsDir, "yt-dlp.exe");
        public string FfmpegPath => Path.Combine(_toolsDir, "ffmpeg.exe");
        public bool IsReady => File.Exists(YtDlpPath) && File.Exists(FfmpegPath);

        private static readonly Regex ProgressRegex = new(
            @"\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?\s*(?<size>[\d\.]+[KMGTP]?i?B)\s+at\s+(?<speed>[\d\.]+[KMGTP]?i?B/s|Unknown)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public MediaEngine()
        {
            _toolsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BDM", "tools");
            Directory.CreateDirectory(_toolsDir);
        }

        public static bool IsMediaPlatformOrStream(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var lower = url.ToLowerInvariant();
            if (lower.Contains(".m3u8") || lower.Contains(".mpd")) return true;
            string[] hosts =
            {
                "youtube.com/watch", "youtu.be/", "youtube.com/shorts/", "youtube.com/live/", "music.youtube.com/",
                "facebook.com/", "fb.watch/", "tiktok.com/", "instagram.com/",
                "vimeo.com/", "dailymotion.com/", "x.com/", "twitter.com/", "twitch.tv/"
            };
            foreach (var h in hosts)
                if (lower.Contains(h)) return true;
            return false;
        }

        public async Task EnsureToolsAsync(Action<string>? onStatus = null, CancellationToken ct = default)
        {
            await SetupLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var handler = new SocketsHttpHandler { AllowAutoRedirect = true, ConnectTimeout = TimeSpan.FromSeconds(20) };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("BDM/3.3");

                if (!File.Exists(YtDlpPath))
                {
                    await DownloadFileWithProgressAsync(
                        http,
                        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
                        YtDlpPath,
                        pct => onStatus?.Invoke($"Installing yt-dlp ({pct}%)..."),
                        ct).ConfigureAwait(false);
                }

                if (!File.Exists(FfmpegPath))
                {
                    var zipPath = Path.Combine(_toolsDir, "ffmpeg.zip");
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
                                entry.ExtractToFile(FfmpegPath, overwrite: true);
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
            string tmp = destPath + ".tmp";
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

        public async Task DownloadMediaAsync(DownloadItem item, AppSettings settings, CancellationToken ct)
        {
            await Task.Run(async () =>
            {
                if (!IsReady)
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Connecting;
                        item.StatusNote = "Setting up Video Engine (first-time)...";
                    });
                    await EnsureToolsAsync(msg => SetOnUi(() => item.StatusNote = msg), ct).ConfigureAwait(false);
                }

                var folder = Path.GetDirectoryName(item.SavePath)!;
                Directory.CreateDirectory(folder);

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

                var outTemplate = Path.Combine(folder, "%(title).120B.%(ext)s");
                var argsSb = new StringBuilder();
                argsSb.Append("--no-simulate --newline --progress --no-playlist --no-mtime --no-check-certificates --retries 5 --fragment-retries 5 --concurrent-fragments 4 ");
                argsSb.Append($"--ffmpeg-location \"{_toolsDir}\" ");
                if (limitKB > 0)
                    argsSb.Append($"--limit-rate {limitKB}K ");
                if (!string.IsNullOrWhiteSpace(item.UserAgent))
                    argsSb.Append($"--user-agent \"{item.UserAgent.Replace("\"", "")}\" ");
                argsSb.Append($"{formatArg} ");
                argsSb.Append("--print after_move:BDM_FINAL_FILE:%(filepath)s ");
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

                // Drain stdout and stderr concurrently to guarantee zero pipe deadlock
                var stderrLines = new List<string>();
                var stderrTask = Task.Run(async () =>
                {
                    while (!proc.StandardError.EndOfStream)
                    {
                        var errLine = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(errLine))
                        {
                            lock (stderrLines) { stderrLines.Add(errLine.Trim()); }
                        }
                    }
                });

                string? finalDestination = null;
                var lastUiPush = Stopwatch.StartNew();

                while (!proc.StandardOutput.EndOfStream && !ct.IsCancellationRequested)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    if (line.StartsWith("BDM_FINAL_FILE:", StringComparison.Ordinal))
                    {
                        var p = line.Substring("BDM_FINAL_FILE:".Length).Trim();
                        if (!string.IsNullOrWhiteSpace(p)) finalDestination = p;
                        continue;
                    }

                    if (line.Contains("[Merger] Merging formats into \""))
                    {
                        int start = line.IndexOf('"') + 1;
                        int end = line.LastIndexOf('"');
                        if (end > start) finalDestination = line.Substring(start, end - start);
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
                        if (!string.IsNullOrWhiteSpace(dest)) finalDestination = dest;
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
                        if (!string.IsNullOrWhiteSpace(dest))
                        {
                            finalDestination = dest;
                            var nameOnly = Path.GetFileName(dest);
                            SetOnUi(() =>
                            {
                                item.FileName = nameOnly;
                                item.Status = DownloadStatus.Downloading;
                                item.StatusNote = "Receiving video stream...";
                            });
                        }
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
                        var realErr = stderrLines.FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
                        errSummary = realErr ?? stderrLines.LastOrDefault() ?? $"yt-dlp exited ({proc.ExitCode})";
                    }
                    throw new Exception(errSummary.Replace("ERROR:", "").Trim());
                }

                if (string.IsNullOrWhiteSpace(finalDestination) || !File.Exists(finalDestination))
                    throw new Exception("Video download finished but output file was not found on disk.");

                var fi = new FileInfo(finalDestination);
                if (fi.Length == 0)
                    throw new Exception("Downloaded media file is empty (0 bytes).");

                SetOnUi(() =>
                {
                    item.SavePath = finalDestination;
                    item.FileName = fi.Name;
                    item.Category = isAudioOnly ? "Audio" : "Videos";
                    item.TotalBytes = fi.Length;
                    item.DownloadedBytes = fi.Length;
                    item.OverrideProgress = 100.0;
                    item.StatusNote = "";
                    streamSeg.EndByte = Math.Max(0, fi.Length - 1);
                    streamSeg.Downloaded = fi.Length;
                    streamSeg.StatusText = "Complete";
                });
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
