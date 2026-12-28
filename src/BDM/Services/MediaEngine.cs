using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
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
        public string YtDlpPath => Path.Combine(_toolsDir, "yt-dlp.exe");
        public string FfmpegPath => Path.Combine(_toolsDir, "ffmpeg.exe");
        public bool IsReady => File.Exists(YtDlpPath) && File.Exists(FfmpegPath);

        private static readonly Regex ProgressRegex = new(
            @"\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?(?<size>[\d\.]+[KMGTP]?i?B)\s+at\s+(?<speed>[\d\.]+[KMGTP]?i?B/s)",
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
                "youtube.com/watch", "youtu.be/", "youtube.com/shorts/",
                "facebook.com/", "fb.watch/", "tiktok.com/", "instagram.com/",
                "vimeo.com/", "dailymotion.com/", "x.com/", "twitter.com/", "twitch.tv/"
            };
            foreach (var h in hosts)
                if (lower.Contains(h)) return true;
            return false;
        }

        public async Task EnsureToolsAsync(Action<string>? onStatus = null, CancellationToken ct = default)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BDM/2.0");

            if (!File.Exists(YtDlpPath))
            {
                onStatus?.Invoke("Downloading yt-dlp engine...");
                var bytes = await http.GetByteArrayAsync(
                    "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", ct);
                await File.WriteAllBytesAsync(YtDlpPath, bytes, ct);
            }

            if (!File.Exists(FfmpegPath))
            {
                onStatus?.Invoke("Downloading FFmpeg muxer...");
                var zipPath = Path.Combine(_toolsDir, "ffmpeg.zip");
                await using (var s = await http.GetStreamAsync(
                    "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", ct))
                await using (var fs = File.Create(zipPath))
                {
                    await s.CopyToAsync(fs, ct);
                }

                onStatus?.Invoke("Extracting FFmpeg...");
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            entry.ExtractToFile(FfmpegPath, overwrite: true);
                            break;
                        }
                    }
                }
                try { File.Delete(zipPath); } catch { }
            }
            onStatus?.Invoke("Media engine ready (yt-dlp + FFmpeg).");
        }

        public async Task DownloadMediaAsync(DownloadItem item, CancellationToken ct)
        {
            if (!IsReady)
            {
                SetOnUi(() => item.Status = DownloadStatus.Connecting);
                await EnsureToolsAsync(msg => SetOnUi(() => item.ErrorMessage = msg), ct);
            }

            var folder = Path.GetDirectoryName(item.SavePath)!;
            Directory.CreateDirectory(folder);
            var outTemplate = Path.Combine(folder, "%(title).120B.%(ext)s");

            var args = $"--newline --no-playlist --ffmpeg-location \"{_toolsDir}\" " +
                       $"-f \"bestvideo+bestaudio/best\" --merge-output-format mp4 " +
                       $"-o \"{outTemplate}\" \"{item.Url}\"";

            var psi = new ProcessStartInfo
            {
                FileName = YtDlpPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = new Process { StartInfo = psi };
            proc.Start();

            using var reg = ct.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            SetOnUi(() =>
            {
                item.Status = DownloadStatus.Downloading;
                item.Segments.Clear();
                item.Segments.Add(new SegmentState { Index = 1, StartByte = 0, EndByte = 100, StatusText = "Stream" });
            });

            string? finalDestination = null;
            while (!proc.StandardOutput.EndOfStream && !ct.IsCancellationRequested)
            {
                var line = await proc.StandardOutput.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (line.Contains("[Merger] Merging formats into \""))
                {
                    int start = line.IndexOf('"') + 1;
                    int end = line.LastIndexOf('"');
                    if (end > start) finalDestination = line.Substring(start, end - start);
                    SetOnUi(() => item.Status = DownloadStatus.Merging);
                }
                else if (line.Contains("Destination:"))
                {
                    var dest = line.Split("Destination:", 2)[1].Trim();
                    if (!string.IsNullOrWhiteSpace(dest))
                    {
                        finalDestination = dest;
                        SetOnUi(() => item.FileName = Path.GetFileName(dest));
                    }
                }
                else
                {
                    var m = ProgressRegex.Match(line);
                    if (m.Success && double.TryParse(m.Groups["pct"].Value, out double pct))
                    {
                        double speed = ParseHumanBytes(m.Groups["speed"].Value.Replace("/s", ""));
                        long total = (long)ParseHumanBytes(m.Groups["size"].Value);
                        SetOnUi(() =>
                        {
                            item.OverrideProgress = pct;
                            if (total > 0)
                            {
                                item.TotalBytes = total;
                                item.DownloadedBytes = (long)(total * (pct / 100.0));
                            }
                            item.SpeedBytesPerSec = speed;
                            if (item.Segments.Count > 0)
                            {
                                item.Segments[0].Downloaded = (long)pct;
                                item.Segments[0].StatusText = $"{pct:F0}%";
                            }
                        });
                    }
                }
            }

            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0 && !ct.IsCancellationRequested)
            {
                var err = await proc.StandardError.ReadToEndAsync();
                throw new Exception(string.IsNullOrWhiteSpace(err) ? $"Media engine exited ({proc.ExitCode})" : err.Split('\n')[0]);
            }

            if (!string.IsNullOrWhiteSpace(finalDestination) && File.Exists(finalDestination))
            {
                var fi = new FileInfo(finalDestination);
                SetOnUi(() =>
                {
                    item.SavePath = finalDestination;
                    item.FileName = fi.Name;
                    item.TotalBytes = fi.Length;
                    item.DownloadedBytes = fi.Length;
                });
            }
        }

        private static double ParseHumanBytes(string text)
        {
            var m = Regex.Match(text.Trim(), @"([\d\.]+)\s*([KMGTP]?)", RegexOptions.IgnoreCase);
            if (!m.Success || !double.TryParse(m.Groups[1].Value, out double val)) return 0;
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
