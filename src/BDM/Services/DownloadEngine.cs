using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using BDM.Models;

namespace BDM.Services
{
    public class ProbeResult
    {
        public string FileName { get; set; } = "download.bin";
        public long ContentLength { get; set; } = -1;
        public bool SupportsRange { get; set; }
        public string FinalUrl { get; set; } = "";
    }

    public class DownloadEngine
    {
        private readonly DownloadStore _store;
        private readonly AppSettings _settings;
        private readonly MediaEngine _media;
        private readonly HttpClient _http;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCts = new();

        public ObservableCollection<DownloadItem> Downloads { get; } = new();
        public event Action<DownloadItem>? DownloadCompleted;
        public event Action? AllQueuedCompleted;

        public DownloadEngine(DownloadStore store, AppSettings settings, MediaEngine media)
        {
            _store = store;
            _settings = settings;
            _media = media;

            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                AutomaticDecompression = DecompressionMethods.None,
                MaxConnectionsPerServer = 32,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(20)
            };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");

            foreach (var item in _store.LoadDownloads())
                Downloads.Add(item);
        }

        public async Task<ProbeResult> ProbeUrlAsync(string url, string? referrer = null, string? cookies = null, string? userAgent = null, CancellationToken ct = default)
        {
            return await Task.Run(async () =>
            {
                var result = new ProbeResult { FinalUrl = url };
                try
                {
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probeCts.CancelAfter(TimeSpan.FromSeconds(15));

                    using var req = BuildRequest(HttpMethod.Get, url, referrer, cookies, userAgent);
                    req.Headers.Range = new RangeHeaderValue(0, 0);
                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);

                    result.FinalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;
                    if (resp.StatusCode == HttpStatusCode.PartialContent && resp.Content.Headers.ContentRange?.Length is long total)
                    {
                        result.SupportsRange = true;
                        result.ContentLength = total;
                    }
                    else
                    {
                        result.SupportsRange = resp.Headers.AcceptRanges.Contains("bytes");
                        result.ContentLength = resp.Content.Headers.ContentLength ?? -1;
                    }

                    result.FileName = ExtractFileName(resp, result.FinalUrl);
                }
                catch
                {
                    result.FileName = ExtractFileNameFromUrl(url);
                }
                return result;
            }, ct).ConfigureAwait(false);
        }

        public DownloadItem AddDownload(string url, string? customFileName = null, string? customFolder = null, int? segments = null,
            string? referrer = null, string? cookies = null, string? userAgent = null, bool startImmediately = true,
            string? customCategory = null, string? description = null, string? mediaQuality = null)
        {
            var existingActive = Downloads.FirstOrDefault(d =>
                string.Equals(d.Url, url, StringComparison.OrdinalIgnoreCase) &&
                d.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Queued or DownloadStatus.Merging);
            if (existingActive != null)
                return existingActive;

            bool isMedia = MediaEngine.IsMediaPlatformOrStream(url);
            var fileName = SanitizeFileName(string.IsNullOrWhiteSpace(customFileName)
                ? (isMedia ? $"video_{DateTime.Now:yyyyMMdd_HHmmss}.mp4" : ExtractFileNameFromUrl(url))
                : customFileName);

            var category = !string.IsNullOrWhiteSpace(customCategory)
                ? customCategory
                : (isMedia ? (string.Equals(mediaQuality, "mp3", StringComparison.OrdinalIgnoreCase) ? "Audio" : "Videos") : DownloadItem.DetectCategory(fileName));

            var folder = !string.IsNullOrWhiteSpace(customFolder)
                ? customFolder
                : (_settings.AutoCategorize ? Path.Combine(_settings.DefaultDownloadFolder, category) : _settings.DefaultDownloadFolder);
            Directory.CreateDirectory(folder);

            var savePath = GetUniquePath(Path.Combine(folder, fileName));
            var item = new DownloadItem
            {
                Url = url,
                FileName = Path.GetFileName(savePath),
                SavePath = savePath,
                Category = category,
                Description = description ?? "",
                MediaQuality = string.IsNullOrWhiteSpace(mediaQuality) ? "best" : mediaQuality,
                IsMediaStream = isMedia,
                MaxSegments = segments ?? _settings.DefaultSegments,
                Referrer = referrer,
                Cookies = cookies,
                UserAgent = userAgent,
                Status = DownloadStatus.Queued
            };

            SetOnUiSync(() => Downloads.Insert(0, item));
            _store.SaveDownloads(Downloads);

            if (startImmediately)
                TryStartNextQueued(item);

            return item;
        }

        public void TryStartNextQueued(DownloadItem? preferred = null)
        {
            int activeCount = _activeCts.Count;
            int max = Math.Clamp(_settings.MaxConcurrentDownloads, 1, 10);

            if (preferred != null && activeCount < max && preferred.Status != DownloadStatus.Completed)
            {
                _ = StartOrResumeAsync(preferred);
                return;
            }

            while (_activeCts.Count < max)
            {
                DownloadItem? next = null;
                SetOnUiSync(() =>
                {
                    next = Downloads.FirstOrDefault(d => d.Status == DownloadStatus.Queued && !_activeCts.ContainsKey(d.Id));
                });
                if (next == null) break;
                _ = StartOrResumeAsync(next);
            }
        }

        public void RefreshDownloadAddress(DownloadItem item, string newUrl, string? newCookies = null)
        {
            Pause(item);
            item.Url = newUrl.Trim();
            if (!string.IsNullOrWhiteSpace(newCookies))
                item.Cookies = newCookies.Trim();
            item.ErrorMessage = "";
            _store.SaveDownloads(Downloads);
            _ = StartOrResumeAsync(item);
        }

        public Task StartOrResumeAsync(DownloadItem item)
        {
            if (_activeCts.ContainsKey(item.Id)) return Task.CompletedTask;

            var cts = new CancellationTokenSource();
            if (!_activeCts.TryAdd(item.Id, cts)) return Task.CompletedTask;

            // Run the ENTIRE download pipeline on ThreadPool — NEVER block WPF UI thread!
            return Task.Run(async () =>
            {
                try
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Connecting;
                        item.StatusNote = "Connecting to server...";
                        item.ErrorMessage = "";
                    });

                    if (item.IsMediaStream || MediaEngine.IsMediaPlatformOrStream(item.Url))
                    {
                        item.IsMediaStream = true;
                        await _media.DownloadMediaAsync(item, cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        if (item.TotalBytes <= 0 || item.Segments.Count == 0)
                        {
                            var probe = await ProbeUrlAsync(item.Url, item.Referrer, item.Cookies, item.UserAgent, cts.Token).ConfigureAwait(false);
                            string? updatedPath = null;
                            string? updatedName = null;
                            string? updatedCat = null;

                            if (item.DownloadedBytes == 0 && !string.IsNullOrWhiteSpace(probe.FileName))
                            {
                                updatedName = SanitizeFileName(probe.FileName);
                                updatedCat = DownloadItem.DetectCategory(updatedName);
                                var existingDir = Path.GetDirectoryName(item.SavePath);
                                var targetFolder = !string.IsNullOrWhiteSpace(existingDir)
                                    ? existingDir
                                    : (_settings.AutoCategorize ? Path.Combine(_settings.DefaultDownloadFolder, updatedCat) : _settings.DefaultDownloadFolder);
                                Directory.CreateDirectory(targetFolder);
                                updatedPath = GetUniquePath(Path.Combine(targetFolder, updatedName));
                            }

                            SetOnUiSync(() =>
                            {
                                item.SupportsRange = probe.SupportsRange;
                                item.TotalBytes = probe.ContentLength;
                                if (updatedName != null && updatedPath != null && updatedCat != null &&
                                    (item.FileName.StartsWith("download_", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Path.GetExtension(item.FileName))))
                                {
                                    item.FileName = Path.GetFileName(updatedPath);
                                    item.Category = updatedCat;
                                    item.SavePath = updatedPath;
                                }
                            });
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(item.SavePath)!);
                        var partPath = item.SavePath + ".bdm";

                        if (item.SupportsRange && item.TotalBytes > 256 * 1024)
                            await DownloadSegmentedAsync(item, partPath, cts.Token).ConfigureAwait(false);
                        else
                            await DownloadSingleStreamAsync(item, partPath, cts.Token).ConfigureAwait(false);

                        SetOnUi(() =>
                        {
                            item.Status = DownloadStatus.Merging;
                            item.StatusNote = "Finalizing file...";
                        });

                        if (File.Exists(item.SavePath)) File.Delete(item.SavePath);
                        File.Move(partPath, item.SavePath);
                    }

                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Completed;
                        item.StatusNote = "";
                        item.SpeedBytesPerSec = 0;
                        if (item.TotalBytes > 0) item.DownloadedBytes = item.TotalBytes;
                    });

                    _store.SaveDownloads(Downloads);
                    DownloadCompleted?.Invoke(item);
                }
                catch (OperationCanceledException)
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Paused;
                        item.StatusNote = "";
                        item.SpeedBytesPerSec = 0;
                    });
                    _store.SaveDownloads(Downloads);
                }
                catch (Exception ex)
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Error;
                        item.StatusNote = "";
                        item.ErrorMessage = ex.Message;
                        item.SpeedBytesPerSec = 0;
                    });
                    _store.SaveDownloads(Downloads);
                }
                finally
                {
                    _activeCts.TryRemove(item.Id, out _);
                    cts.Dispose();
                    TryStartNextQueued();

                    bool anyQueued = false;
                    SetOnUiSync(() => { anyQueued = Downloads.Any(d => d.Status == DownloadStatus.Queued); });
                    if (_activeCts.IsEmpty && !anyQueued)
                        AllQueuedCompleted?.Invoke();
                }
            });
        }

        private async Task DownloadSegmentedAsync(DownloadItem item, string partPath, CancellationToken ct)
        {
            int segCount = Math.Clamp(item.MaxSegments, 1, 16);
            long total = item.TotalBytes;

            if (item.Segments.Count == 0)
            {
                long chunkSize = total / segCount;
                var segList = new List<SegmentState>();
                for (int i = 0; i < segCount; i++)
                {
                    long start = i * chunkSize;
                    long end = (i == segCount - 1) ? (total - 1) : (start + chunkSize - 1);
                    segList.Add(new SegmentState { Index = i + 1, StartByte = start, EndByte = end, Downloaded = 0, StatusText = "Connecting..." });
                }
                SetOnUiSync(() =>
                {
                    item.Segments.Clear();
                    foreach (var s in segList) item.Segments.Add(s);
                });
            }

            if (!File.Exists(partPath))
            {
                SetOnUiSync(() =>
                {
                    foreach (var s in item.Segments) s.ResetRawBytes();
                    item.DownloadedBytes = 0;
                });
                using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                fs.SetLength(total);
            }

            SetOnUi(() =>
            {
                item.Status = DownloadStatus.Downloading;
                item.StatusNote = "Receiving data...";
            });

            using SafeFileHandle handle = File.OpenHandle(partPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, FileOptions.Asynchronous);

            var segLock = new object();
            long bytesSinceLastTick = 0;
            var speedTimer = Stopwatch.StartNew();
            var lastSavedUtc = DateTime.UtcNow;

            List<SegmentState> trackedSegments = new();
            SetOnUiSync(() => { trackedSegments = item.Segments.ToList(); });

            using var reporterCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var reporterTask = Task.Run(async () =>
            {
                while (!reporterCts.IsCancellationRequested)
                {
                    try { await Task.Delay(250, reporterCts.Token).ConfigureAwait(false); } catch { break; }
                    double elapsed = speedTimer.Elapsed.TotalSeconds;
                    if (elapsed <= 0.05) continue;
                    long delta = Interlocked.Exchange(ref bytesSinceLastTick, 0);
                    speedTimer.Restart();
                    double speed = delta / elapsed;

                    List<SegmentState> snapSegs;
                    long totalDone;
                    lock (segLock)
                    {
                        snapSegs = trackedSegments.ToList();
                        totalDone = snapSegs.Sum(s => s.RawDownloaded);
                    }

                    SetOnUi(() =>
                    {
                        foreach (var s in snapSegs) s.SyncUiFromRaw();
                        item.DownloadedBytes = totalDone;
                        item.SpeedBytesPerSec = speed;
                    });

                    if ((DateTime.UtcNow - lastSavedUtc).TotalSeconds >= 5)
                    {
                        lastSavedUtc = DateTime.UtcNow;
                        _store.SaveDownloads(Downloads);
                    }
                }
            });

            async Task RunWorkerAsync(SegmentState initialSeg)
            {
                SegmentState? seg = initialSeg;
                while (seg != null && !ct.IsCancellationRequested)
                {
                    await DownloadSegmentRangeAsync(item, seg, handle, segLock, n => Interlocked.Add(ref bytesSinceLastTick, n), ct).ConfigureAwait(false);
                    seg = TryStealHalfOfLargestSegment(item, trackedSegments, segLock);
                }
            }

            await Task.WhenAll(trackedSegments.ToList().Select(RunWorkerAsync)).ConfigureAwait(false);

            reporterCts.Cancel();
            try { await reporterTask.ConfigureAwait(false); } catch { }

            List<SegmentState> finalSegs;
            long finalDone;
            lock (segLock)
            {
                finalSegs = trackedSegments.ToList();
                finalDone = finalSegs.Sum(s => s.RawDownloaded);
            }
            SetOnUi(() =>
            {
                foreach (var s in finalSegs) s.SyncUiFromRaw();
                item.DownloadedBytes = finalDone;
            });
        }

        private SegmentState? TryStealHalfOfLargestSegment(DownloadItem item, List<SegmentState> trackedSegments, object segLock)
        {
            lock (segLock)
            {
                if (trackedSegments.Count >= 16) return null;
                var largest = trackedSegments
                    .Where(s => s.Remaining > 512 * 1024)
                    .OrderByDescending(s => s.Remaining)
                    .FirstOrDefault();

                if (largest == null) return null;

                long currentPos = largest.StartByte + largest.RawDownloaded;
                long mid = currentPos + (largest.EndByte - currentPos) / 2;
                if (mid <= currentPos || mid >= largest.EndByte) return null;

                var stolen = new SegmentState
                {
                    Index = trackedSegments.Count + 1,
                    StartByte = mid + 1,
                    EndByte = largest.EndByte,
                    Downloaded = 0,
                    StatusText = "Connecting..."
                };
                largest.EndByte = mid;
                trackedSegments.Add(stolen);

                SetOnUi(() => item.Segments.Add(stolen));
                return stolen;
            }
        }

        private async Task DownloadSegmentRangeAsync(DownloadItem item, SegmentState seg, SafeFileHandle handle,
            object segLock, Action<long> onBytes, CancellationToken ct)
        {
            const int maxRetries = 4;
            int attempt = 0;

            while (attempt <= maxRetries && !ct.IsCancellationRequested)
            {
                long startFrom, endAt;
                lock (segLock)
                {
                    startFrom = seg.StartByte + seg.RawDownloaded;
                    endAt = seg.EndByte;
                }
                if (startFrom > endAt)
                {
                    SetOnUi(() => seg.StatusText = "Complete");
                    return;
                }

                try
                {
                    SetOnUi(() => seg.StatusText = attempt == 0 ? "Receiving data..." : $"Retry {attempt}...");
                    using var req = BuildRequest(HttpMethod.Get, item.Url, item.Referrer, item.Cookies, item.UserAgent);
                    req.Headers.Range = new RangeHeaderValue(startFrom, endAt);

                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    if (startFrom > 0 && resp.StatusCode != HttpStatusCode.PartialContent)
                        throw new InvalidOperationException("Server ignored HTTP Range header (expected 206 Partial Content).");

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    byte[] buffer = new byte[64 * 1024];
                    long writePos = startFrom;

                    while (!ct.IsCancellationRequested)
                    {
                        long currentEnd;
                        lock (segLock) { currentEnd = seg.EndByte; }
                        long remaining = currentEnd - writePos + 1;
                        if (remaining <= 0) break;

                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                        if (read == 0) break;

                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), writePos, ct).ConfigureAwait(false);
                        writePos += read;

                        // Pure atomic increment — ZERO UI thread calls inside hot read loop!
                        seg.AddRawBytes(read);
                        onBytes(read);

                        int limitKB = (item.UseSpeedLimiter && item.SpeedLimitKBps > 0)
                            ? item.SpeedLimitKBps
                            : _settings.GlobalSpeedLimitKBps;
                        if (limitKB > 0)
                        {
                            double perWorkerBps = (limitKB * 1024.0) / Math.Max(1, item.MaxSegments);
                            int delayMs = (int)((read / perWorkerBps) * 1000);
                            if (delayMs > 0) await Task.Delay(Math.Min(delayMs, 500), ct).ConfigureAwait(false);
                        }
                    }

                    SetOnUi(() => seg.StatusText = "Complete");
                    return;
                }
                catch (OperationCanceledException)
                {
                    SetOnUi(() => seg.StatusText = "Paused");
                    throw;
                }
                catch
                {
                    attempt++;
                    if (attempt > maxRetries) throw;
                    await Task.Delay(attempt * 1000, ct).ConfigureAwait(false);
                }
            }
        }

        private async Task DownloadSingleStreamAsync(DownloadItem item, string partPath, CancellationToken ct)
        {
            var seg = new SegmentState { Index = 1, StartByte = 0, EndByte = Math.Max(0, item.TotalBytes - 1), Downloaded = 0, StatusText = "Receiving data..." };
            SetOnUiSync(() =>
            {
                item.Segments.Clear();
                item.Segments.Add(seg);
                item.Status = DownloadStatus.Downloading;
                item.StatusNote = "Receiving data...";
            });

            using var req = BuildRequest(HttpMethod.Get, item.Url, item.Referrer, item.Cookies, item.UserAgent);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, true);

            byte[] buffer = new byte[64 * 1024];
            long totalRead = 0;
            long tickBytes = 0;
            var sw = Stopwatch.StartNew();

            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                totalRead += read;
                tickBytes += read;
                seg.AddRawBytes(read);

                int limitKB = (item.UseSpeedLimiter && item.SpeedLimitKBps > 0)
                    ? item.SpeedLimitKBps
                    : _settings.GlobalSpeedLimitKBps;
                if (limitKB > 0)
                {
                    int delayMs = (int)((read / (limitKB * 1024.0)) * 1000);
                    if (delayMs > 0) await Task.Delay(Math.Min(delayMs, 500), ct).ConfigureAwait(false);
                }

                if (sw.ElapsedMilliseconds >= 250)
                {
                    double speed = tickBytes / sw.Elapsed.TotalSeconds;
                    tickBytes = 0;
                    sw.Restart();
                    long snap = totalRead;
                    SetOnUi(() =>
                    {
                        item.DownloadedBytes = snap;
                        item.SpeedBytesPerSec = speed;
                        seg.SyncUiFromRaw();
                    });
                }
            }

            SetOnUi(() =>
            {
                item.DownloadedBytes = totalRead;
                if (item.TotalBytes <= 0) item.TotalBytes = totalRead;
                seg.EndByte = Math.Max(0, totalRead - 1);
                seg.Downloaded = totalRead;
                seg.StatusText = "Complete";
            });
        }

        public void Pause(DownloadItem item)
        {
            if (_activeCts.TryGetValue(item.Id, out var cts))
                cts.Cancel();
        }

        public void PauseAll()
        {
            foreach (var kv in _activeCts)
                kv.Value.Cancel();
        }

        public void StartAllQueued()
        {
            SetOnUiSync(() =>
            {
                foreach (var d in Downloads.Where(x => x.Status == DownloadStatus.Paused))
                    d.Status = DownloadStatus.Queued;
            });
            TryStartNextQueued();
        }

        public void Delete(DownloadItem item, bool deleteFileFromDisk = false)
        {
            Pause(item);
            SetOnUiSync(() => Downloads.Remove(item));
            try
            {
                var part = item.SavePath + ".bdm";
                if (File.Exists(part)) File.Delete(part);
                if (deleteFileFromDisk && File.Exists(item.SavePath)) File.Delete(item.SavePath);
            }
            catch { }
            _store.SaveDownloads(Downloads);
        }

        public void DeleteCompleted()
        {
            SetOnUiSync(() =>
            {
                var done = Downloads.Where(d => d.Status == DownloadStatus.Completed).ToList();
                foreach (var d in done) Downloads.Remove(d);
            });
            _store.SaveDownloads(Downloads);
        }

        public double GetGlobalSpeed() => Downloads.Where(d => d.Status == DownloadStatus.Downloading).Sum(d => d.SpeedBytesPerSec);

        private static HttpRequestMessage BuildRequest(HttpMethod method, string url, string? referrer, string? cookies, string? userAgent)
        {
            var req = new HttpRequestMessage(method, url);
            if (!string.IsNullOrWhiteSpace(referrer) && Uri.TryCreate(referrer, UriKind.Absolute, out var refUri))
                req.Headers.Referrer = refUri;
            if (!string.IsNullOrWhiteSpace(cookies))
                req.Headers.TryAddWithoutValidation("Cookie", cookies);
            if (!string.IsNullOrWhiteSpace(userAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            return req;
        }

        private static string ExtractFileName(HttpResponseMessage resp, string url)
        {
            var cd = resp.Content.Headers.ContentDisposition;
            var name = cd?.FileNameStar ?? cd?.FileName;
            if (!string.IsNullOrWhiteSpace(name))
                return SanitizeFileName(name.Trim('"'));
            return ExtractFileNameFromUrl(url);
        }

        public static string ExtractFileNameFromUrl(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var seg = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (!string.IsNullOrWhiteSpace(seg))
                    return SanitizeFileName(seg);
            }
            return $"download_{DateTime.Now:yyyyMMdd_HHmmss}.bin";
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? "download.bin" : name;
        }

        private static string GetUniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path)!;
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            int i = 1;
            while (File.Exists(Path.Combine(dir, $"{stem} ({i}){ext}"))) i++;
            return Path.Combine(dir, $"{stem} ({i}){ext}");
        }

        private static void SetOnUi(Action action)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
                d.BeginInvoke(action);
            else
                action();
        }

        private static void SetOnUiSync(Action action)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
                d.Invoke(action);
            else
                action();
        }
    }
}
