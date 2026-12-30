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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using BDM.Models;

namespace BDM.Services
{
    public enum QueueMoveDirection
    {
        Top,
        Up,
        Down,
        Bottom
    }

    public class ProbeResult
    {
        public string FileName { get; set; } = "download.bin";
        public long ContentLength { get; set; } = -1;
        public bool SupportsRange { get; set; }
        public string FinalUrl { get; set; } = "";
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;
        public string? ErrorMessage { get; set; }
    }

    public class DownloadEngine
    {
        private readonly DownloadStore _store;
        private readonly AppSettings _settings;
        private readonly MediaEngine _media;
        private volatile HttpClient _http = null!;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCts = new();
        private readonly object _listLock = new();
        private readonly List<DownloadItem> _threadSafeList = new();
        private volatile bool _queueStopped = false;

        public ObservableCollection<DownloadItem> Downloads { get; } = new();
        public event Action<DownloadItem>? DownloadCompleted;
        public event Action? AllQueuedCompleted;

        public DownloadEngine(DownloadStore store, AppSettings settings, MediaEngine media)
        {
            _store = store;
            _settings = settings;
            _media = media;

            RebuildHttpClient();

            foreach (var item in _store.LoadDownloads())
            {
                Downloads.Add(item);
                _threadSafeList.Add(item);
            }
        }

        public void RebuildHttpClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                AutomaticDecompression = DecompressionMethods.None,
                MaxConnectionsPerServer = 32,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectTimeout = TimeSpan.FromSeconds(20)
            };

            if (!string.IsNullOrWhiteSpace(_settings.ProxyType) &&
                !_settings.ProxyType.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(_settings.ProxyHost))
            {
                string scheme = _settings.ProxyType.Equals("SOCKS5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
                int port = _settings.ProxyPort is > 0 and <= 65535 ? _settings.ProxyPort : 8080;
                var proxy = new WebProxy($"{scheme}://{_settings.ProxyHost.Trim()}:{port}");
                if (!string.IsNullOrWhiteSpace(_settings.ProxyUsername))
                {
                    string pass = SecretProtector.Unprotect(_settings.ProxyPasswordProtected);
                    proxy.Credentials = new NetworkCredential(_settings.ProxyUsername.Trim(), pass);
                }
                handler.UseProxy = true;
                handler.Proxy = proxy;
            }
            else
            {
                handler.UseProxy = false;
                handler.Proxy = null;
            }

            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");

            _http = client;
        }

        public List<DownloadItem> GetDownloadsSnapshot()
        {
            lock (_listLock) { return _threadSafeList.ToList(); }
        }

        public void SaveState(bool synchronous = false)
        {
            _store.SaveDownloads(GetDownloadsSnapshot(), synchronous);
        }

        public async Task<ProbeResult> ProbeUrlAsync(string url, string? referrer = null, string? cookies = null,
            string? userAgent = null, string? authUsername = null, string? authPasswordPlain = null, CancellationToken ct = default)
        {
            return await Task.Run(async () =>
            {
                var result = new ProbeResult { FinalUrl = url, FileName = ExtractFileNameFromUrl(url) };
                try
                {
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    probeCts.CancelAfter(TimeSpan.FromSeconds(15));

                    var http = _http;
                    using var req = BuildRequest(HttpMethod.Get, url, referrer, cookies, userAgent, authUsername, authPasswordPlain);
                    req.Headers.Range = new RangeHeaderValue(0, 0);
                    using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);

                    result.StatusCode = resp.StatusCode;
                    result.FinalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? url;

                    if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        using var fallbackReq = BuildRequest(HttpMethod.Head, result.FinalUrl, referrer, cookies, userAgent, authUsername, authPasswordPlain);
                        using var fbResp = await http.SendAsync(fallbackReq, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);
                        result.StatusCode = fbResp.StatusCode;
                        result.FinalUrl = fbResp.RequestMessage?.RequestUri?.ToString() ?? result.FinalUrl;
                        if (fbResp.IsSuccessStatusCode)
                        {
                            result.SupportsRange = false;
                            result.ContentLength = fbResp.Content.Headers.ContentLength ?? -1;
                            result.FileName = ExtractFileName(fbResp, result.FinalUrl);
                        }
                        else
                        {
                            result.ErrorMessage = FormatHttpError(fbResp.StatusCode);
                        }
                        return result;
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        result.ErrorMessage = FormatHttpError(resp.StatusCode);
                        return result;
                    }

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
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    result.ErrorMessage = "Server timed out while probing URL.";
                }
                catch (HttpRequestException ex)
                {
                    result.ErrorMessage = $"Network error: {SecretProtector.RedactSecrets(ex.Message)}";
                }
                catch (Exception ex)
                {
                    result.ErrorMessage = SecretProtector.RedactSecrets(ex.Message);
                }
                return result;
            }, ct).ConfigureAwait(false);
        }

        public DownloadItem AddDownload(string url, string? customFileName = null, string? customFolder = null, int? segments = null,
            string? referrer = null, string? cookies = null, string? userAgent = null, bool startImmediately = true,
            string? customCategory = null, string? description = null, string? mediaQuality = null,
            string? cookiesBrowser = null, bool? downloadSubtitles = null, string? subtitleLanguages = null,
            string? authUsername = null, string? authPasswordPlain = null)
        {
            var existingActive = GetDownloadsSnapshot().FirstOrDefault(d =>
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

            int nextOrder;
            lock (_listLock)
            {
                nextOrder = _threadSafeList.Count > 0 ? _threadSafeList.Max(x => x.QueueOrder) + 1 : 1;
            }

            var item = new DownloadItem
            {
                Url = url,
                FileName = Path.GetFileName(savePath),
                SavePath = savePath,
                Category = category,
                Description = description ?? "",
                MediaQuality = string.IsNullOrWhiteSpace(mediaQuality) ? "best" : mediaQuality,
                CookiesBrowser = string.IsNullOrWhiteSpace(cookiesBrowser) ? _settings.DefaultCookiesBrowser : cookiesBrowser,
                DownloadSubtitles = downloadSubtitles ?? _settings.DefaultDownloadSubtitles,
                SubtitleLanguages = string.IsNullOrWhiteSpace(subtitleLanguages) ? _settings.DefaultSubtitleLanguages : subtitleLanguages,
                AuthUsername = string.IsNullOrWhiteSpace(authUsername) ? null : authUsername.Trim(),
                AuthPasswordProtected = string.IsNullOrEmpty(authPasswordPlain) ? null : SecretProtector.Protect(authPasswordPlain),
                QueueOrder = nextOrder,
                IsMediaStream = isMedia,
                MaxSegments = Math.Clamp(segments ?? _settings.DefaultSegments, 1, 16),
                Referrer = referrer,
                Cookies = cookies,
                UserAgent = userAgent,
                Status = DownloadStatus.Queued
            };

            lock (_listLock) { _threadSafeList.Add(item); }
            SetOnUi(() => Downloads.Add(item));
            SaveState();

            if (startImmediately)
                TryStartNextQueued(item);

            return item;
        }

        public bool MoveQueueItem(DownloadItem item, QueueMoveDirection direction)
        {
            List<DownloadItem> ordered;
            lock (_listLock)
            {
                int idx = _threadSafeList.IndexOf(item);
                if (idx < 0) return false;

                int targetIdx = direction switch
                {
                    QueueMoveDirection.Top => 0,
                    QueueMoveDirection.Up => Math.Max(0, idx - 1),
                    QueueMoveDirection.Down => Math.Min(_threadSafeList.Count - 1, idx + 1),
                    QueueMoveDirection.Bottom => _threadSafeList.Count - 1,
                    _ => idx
                };

                if (targetIdx == idx) return false;

                _threadSafeList.RemoveAt(idx);
                _threadSafeList.Insert(targetIdx, item);

                for (int i = 0; i < _threadSafeList.Count; i++)
                    _threadSafeList[i].QueueOrder = i + 1;

                ordered = _threadSafeList.ToList();
            }

            SetOnUi(() =>
            {
                int currentIdx = Downloads.IndexOf(item);
                int desiredIdx = ordered.IndexOf(item);
                if (currentIdx >= 0 && desiredIdx >= 0 && currentIdx != desiredIdx)
                    Downloads.Move(currentIdx, desiredIdx);
            });

            SaveState();
            return true;
        }

        private void RenumberQueueOrders()
        {
            lock (_listLock)
            {
                for (int i = 0; i < _threadSafeList.Count; i++)
                    _threadSafeList[i].QueueOrder = i + 1;
            }
        }

        public void TryStartNextQueued(DownloadItem? preferred = null)
        {
            int max = Math.Clamp(_settings.MaxConcurrentDownloads, 1, 10);

            if (preferred != null && _activeCts.Count < max && preferred.Status != DownloadStatus.Completed)
            {
                _queueStopped = false;
                _ = StartOrResumeAsync(preferred);
                return;
            }

            if (_queueStopped) return;

            while (_activeCts.Count < max)
            {
                var next = GetDownloadsSnapshot()
                    .Where(d => d.Status == DownloadStatus.Queued && !_activeCts.ContainsKey(d.Id))
                    .OrderBy(d => d.QueueOrder)
                    .FirstOrDefault();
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
            SaveState();
            _ = StartOrResumeAsync(item);
        }

        public Task StartOrResumeAsync(DownloadItem item)
        {
            if (_activeCts.ContainsKey(item.Id)) return Task.CompletedTask;

            var cts = new CancellationTokenSource();
            if (!_activeCts.TryAdd(item.Id, cts)) return Task.CompletedTask;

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
                        await _media.DownloadMediaAsync(item, _settings, cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        string? plainPass = string.IsNullOrWhiteSpace(item.AuthPasswordProtected)
                            ? null
                            : SecretProtector.Unprotect(item.AuthPasswordProtected);

                        if (item.TotalBytes <= 0 || item.Segments.Count == 0)
                        {
                            var probe = await ProbeUrlAsync(item.Url, item.Referrer, item.Cookies, item.UserAgent, item.AuthUsername, plainPass, cts.Token).ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(probe.ErrorMessage) && IsPermanentHttpStatus(probe.StatusCode))
                                throw new InvalidOperationException(probe.ErrorMessage);

                            if (!string.IsNullOrWhiteSpace(probe.FinalUrl))
                                item.Url = probe.FinalUrl;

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

                            item.SupportsRange = probe.SupportsRange;
                            item.TotalBytes = probe.ContentLength;

                            SetOnUi(() =>
                            {
                                if (updatedName != null && updatedPath != null && updatedCat != null &&
                                    (item.FileName.StartsWith("download_", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Path.GetExtension(item.FileName))))
                                {
                                    item.FileName = Path.GetFileName(updatedPath);
                                    item.Category = updatedCat;
                                    item.SavePath = updatedPath;
                                }
                            });
                        }

                        var dir = Path.GetDirectoryName(item.SavePath);
                        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                        var partPath = item.SavePath + ".bdm";

                        if (item.SupportsRange && item.TotalBytes > 256 * 1024)
                            await DownloadSegmentedAsync(item, partPath, plainPass, cts.Token).ConfigureAwait(false);
                        else
                            await DownloadSingleStreamAsync(item, partPath, plainPass, cts.Token).ConfigureAwait(false);

                        if (!File.Exists(partPath))
                            throw new IOException("Temporary download file is missing on disk.");

                        var partInfo = new FileInfo(partPath);
                        if (item.TotalBytes > 0 && partInfo.Length != item.TotalBytes)
                            throw new IOException($"Incomplete download: expected {DownloadItem.FormatBytes(item.TotalBytes)}, got {DownloadItem.FormatBytes(partInfo.Length)}.");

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

                    SaveState();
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
                    SaveState();
                }
                catch (Exception ex)
                {
                    SetOnUi(() =>
                    {
                        item.Status = DownloadStatus.Error;
                        item.StatusNote = "";
                        item.ErrorMessage = SecretProtector.RedactSecrets(ex.Message);
                        item.SpeedBytesPerSec = 0;
                    });
                    SaveState();
                }
                finally
                {
                    _activeCts.TryRemove(item.Id, out _);
                    cts.Dispose();
                    TryStartNextQueued();

                    bool anyQueued = GetDownloadsSnapshot().Any(d => d.Status == DownloadStatus.Queued);
                    if (_activeCts.IsEmpty && !anyQueued)
                        AllQueuedCompleted?.Invoke();
                }
            });
        }

        private async Task DownloadSegmentedAsync(DownloadItem item, string partPath, string? plainPass, CancellationToken ct)
        {
            int segCount = Math.Clamp(item.MaxSegments, 1, 16);
            long total = item.TotalBytes;
            List<SegmentState> trackedSegments;

            if (item.Segments.Count == 0)
            {
                long chunkSize = total / segCount;
                trackedSegments = new List<SegmentState>(segCount);
                for (int i = 0; i < segCount; i++)
                {
                    long start = i * chunkSize;
                    long end = (i == segCount - 1) ? (total - 1) : (start + chunkSize - 1);
                    trackedSegments.Add(new SegmentState { Index = i + 1, StartByte = start, EndByte = end, Downloaded = 0, StatusText = "Connecting..." });
                }
                var initCopy = trackedSegments.ToList();
                SetOnUi(() =>
                {
                    item.Segments.Clear();
                    foreach (var s in initCopy) item.Segments.Add(s);
                });
            }
            else
            {
                trackedSegments = item.Segments.ToList();
            }

            if (!File.Exists(partPath))
            {
                foreach (var s in trackedSegments) s.ResetRawBytes();
                SetOnUi(() => item.DownloadedBytes = 0);
                using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                fs.SetLength(total);
            }
            else
            {
                var fi = new FileInfo(partPath);
                if (fi.Length != total)
                {
                    using var fs = new FileStream(partPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    fs.SetLength(total);
                }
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
                        SaveState();
                    }
                }
            });

            async Task RunWorkerAsync(SegmentState initialSeg)
            {
                SegmentState? seg = initialSeg;
                while (seg != null && !ct.IsCancellationRequested)
                {
                    await DownloadSegmentRangeAsync(item, seg, handle, segLock, plainPass, n => Interlocked.Add(ref bytesSinceLastTick, n), ct).ConfigureAwait(false);
                    seg = TryStealHalfOfLargestSegment(item, trackedSegments, segLock);
                }
            }

            try
            {
                await Task.WhenAll(trackedSegments.ToList().Select(RunWorkerAsync)).ConfigureAwait(false);
            }
            finally
            {
                reporterCts.Cancel();
                try { await reporterTask.ConfigureAwait(false); } catch { }

                List<SegmentState> finalSegs;
                long finalDone;
                lock (segLock)
                {
                    finalSegs = trackedSegments.ToList();
                    finalDone = finalSegs.Sum(s => s.RawDownloaded);
                }
                foreach (var s in finalSegs) s.SyncUiFromRaw();
                SetOnUi(() => item.DownloadedBytes = finalDone);
            }

            long verifiedBytes;
            lock (segLock) { verifiedBytes = trackedSegments.Sum(s => s.RawDownloaded); }
            if (verifiedBytes < total)
                throw new IOException($"Incomplete segmented download: received {DownloadItem.FormatBytes(verifiedBytes)} of {DownloadItem.FormatBytes(total)}.");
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
            object segLock, string? plainPass, Action<long> onBytes, CancellationToken ct)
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
                    SetOnUi(() => seg.StatusText = attempt == 0 ? "Receiving data..." : $"Retry {attempt}/{maxRetries}...");
                    var http = _http;
                    using var req = BuildRequest(HttpMethod.Get, item.Url, item.Referrer, item.Cookies, item.UserAgent, item.AuthUsername, plainPass);
                    req.Headers.Range = new RangeHeaderValue(startFrom, endAt);

                    using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        var err = FormatHttpError(resp.StatusCode);
                        if (IsPermanentHttpStatus(resp.StatusCode))
                            throw new InvalidOperationException(err);
                        throw new HttpRequestException(err);
                    }
                    if (startFrom > 0 && resp.StatusCode != HttpStatusCode.PartialContent)
                        throw new InvalidOperationException("Server ignored HTTP Range header (expected 206 Partial Content).");

                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    byte[] buffer = new byte[64 * 1024];
                    long writePos = startFrom;
                    var paceSw = Stopwatch.StartNew();

                    while (!ct.IsCancellationRequested)
                    {
                        long currentEnd;
                        lock (segLock) { currentEnd = seg.EndByte; }
                        long remaining = currentEnd - writePos + 1;
                        if (remaining <= 0) break;

                        int limitKB = (item.UseSpeedLimiter && item.SpeedLimitKBps > 0)
                            ? item.SpeedLimitKBps
                            : _settings.GlobalSpeedLimitKBps;
                        int maxChunk = limitKB > 0 ? (limitKB < 512 ? 8 * 1024 : 32 * 1024) : buffer.Length;
                        int toRead = (int)Math.Min(maxChunk, remaining);

                        paceSw.Restart();
                        int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                        if (read == 0) break;

                        await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), writePos, ct).ConfigureAwait(false);
                        writePos += read;

                        seg.AddRawBytes(read);
                        onBytes(read);

                        if (limitKB > 0)
                        {
                            double perWorkerBps = (limitKB * 1024.0) / Math.Max(1, item.MaxSegments);
                            double expectedMs = (read / perWorkerBps) * 1000.0;
                            int delayMs = (int)(expectedMs - paceSw.Elapsed.TotalMilliseconds);
                            if (delayMs > 5) await Task.Delay(Math.Min(delayMs, 2000), ct).ConfigureAwait(false);
                        }
                    }

                    long afterPos, afterEnd;
                    lock (segLock)
                    {
                        afterPos = seg.StartByte + seg.RawDownloaded;
                        afterEnd = seg.EndByte;
                    }
                    if (afterPos > afterEnd)
                    {
                        SetOnUi(() => seg.StatusText = "Complete");
                        return;
                    }
                    throw new IOException("Connection closed prematurely before segment finished.");
                }
                catch (OperationCanceledException)
                {
                    SetOnUi(() => seg.StatusText = "Paused");
                    throw;
                }
                catch (InvalidOperationException)
                {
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

        private async Task DownloadSingleStreamAsync(DownloadItem item, string partPath, string? plainPass, CancellationToken ct)
        {
            var seg = new SegmentState { Index = 1, StartByte = 0, EndByte = Math.Max(0, item.TotalBytes - 1), Downloaded = 0, StatusText = "Receiving data..." };
            SetOnUi(() =>
            {
                item.Segments.Clear();
                item.Segments.Add(seg);
                item.Status = DownloadStatus.Downloading;
                item.StatusNote = "Receiving data...";
            });

            var http = _http;
            using var req = BuildRequest(HttpMethod.Get, item.Url, item.Referrer, item.Cookies, item.UserAgent, item.AuthUsername, plainPass);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(FormatHttpError(resp.StatusCode));

            if (item.TotalBytes <= 0 && resp.Content.Headers.ContentLength is long cl && cl > 0)
            {
                item.TotalBytes = cl;
                seg.EndByte = cl - 1;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, true);

            byte[] buffer = new byte[64 * 1024];
            long totalRead = 0;
            long tickBytes = 0;
            var sw = Stopwatch.StartNew();

            var paceSw = Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                int limitKB = (item.UseSpeedLimiter && item.SpeedLimitKBps > 0)
                    ? item.SpeedLimitKBps
                    : _settings.GlobalSpeedLimitKBps;
                int maxChunk = limitKB > 0 ? (limitKB < 512 ? 8 * 1024 : 32 * 1024) : buffer.Length;

                paceSw.Restart();
                int read = await stream.ReadAsync(buffer.AsMemory(0, maxChunk), ct).ConfigureAwait(false);
                if (read == 0) break;
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                totalRead += read;
                tickBytes += read;
                seg.AddRawBytes(read);

                if (limitKB > 0)
                {
                    double expectedMs = (read / (limitKB * 1024.0)) * 1000.0;
                    int delayMs = (int)(expectedMs - paceSw.Elapsed.TotalMilliseconds);
                    if (delayMs > 5) await Task.Delay(Math.Min(delayMs, 2000), ct).ConfigureAwait(false);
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

            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            if (item.TotalBytes > 0 && totalRead < item.TotalBytes)
                throw new IOException($"Connection interrupted early: received {DownloadItem.FormatBytes(totalRead)} of {DownloadItem.FormatBytes(item.TotalBytes)}.");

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
            else if (item.Status == DownloadStatus.Queued)
                SetOnUi(() => item.Status = DownloadStatus.Paused);
        }

        public void PauseAll()
        {
            foreach (var kv in _activeCts)
                kv.Value.Cancel();
        }

        public void StopQueue()
        {
            _queueStopped = true;
            foreach (var d in GetDownloadsSnapshot())
            {
                if (d.Status == DownloadStatus.Queued)
                    d.Status = DownloadStatus.Paused;
            }
            PauseAll();
            SaveState();
        }

        public void StartAllQueued()
        {
            _queueStopped = false;
            foreach (var d in GetDownloadsSnapshot())
            {
                if (d.Status is DownloadStatus.Paused or DownloadStatus.Error)
                    d.Status = DownloadStatus.Queued;
            }
            TryStartNextQueued();
        }

        public void Delete(DownloadItem item, bool deleteFileFromDisk = false)
        {
            Pause(item);
            lock (_listLock) { _threadSafeList.Remove(item); }
            RenumberQueueOrders();
            SetOnUi(() => Downloads.Remove(item));
            try
            {
                var part = item.SavePath + ".bdm";
                if (File.Exists(part)) File.Delete(part);
                if (deleteFileFromDisk && File.Exists(item.SavePath)) File.Delete(item.SavePath);
            }
            catch { }
            SaveState();
        }

        public void DeleteCompleted()
        {
            var done = GetDownloadsSnapshot().Where(d => d.Status == DownloadStatus.Completed).ToList();
            lock (_listLock)
            {
                foreach (var d in done) _threadSafeList.Remove(d);
            }
            RenumberQueueOrders();
            SetOnUi(() =>
            {
                foreach (var d in done) Downloads.Remove(d);
            });
            SaveState();
        }

        public double GetGlobalSpeed() => GetDownloadsSnapshot().Where(d => d.Status == DownloadStatus.Downloading).Sum(d => d.SpeedBytesPerSec);

        private static bool IsPermanentHttpStatus(HttpStatusCode code) =>
            code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone;

        private static string FormatHttpError(HttpStatusCode code) => code switch
        {
            HttpStatusCode.Unauthorized => "HTTP 401 Unauthorized — enter Username/Password or cookies.",
            HttpStatusCode.Forbidden => "HTTP 403 Forbidden — server denied access (try Refresh Download Address).",
            HttpStatusCode.NotFound => "HTTP 404 Not Found — file does not exist at this URL.",
            HttpStatusCode.Gone => "HTTP 410 Gone — download link expired (use Refresh Download Address).",
            HttpStatusCode.TooManyRequests => "HTTP 429 Too Many Requests — server rate-limited downloads.",
            HttpStatusCode.ProxyAuthenticationRequired => "HTTP 407 Proxy Authentication Required — check Proxy Username/Password in Options.",
            _ => $"HTTP {(int)code} {code}"
        };

        private static HttpRequestMessage BuildRequest(HttpMethod method, string url, string? referrer, string? cookies,
            string? userAgent, string? authUsername = null, string? authPasswordPlain = null)
        {
            var req = new HttpRequestMessage(method, url);
            if (!string.IsNullOrWhiteSpace(referrer) && Uri.TryCreate(referrer, UriKind.Absolute, out var refUri))
                req.Headers.Referrer = refUri;
            if (!string.IsNullOrWhiteSpace(cookies))
                req.Headers.TryAddWithoutValidation("Cookie", cookies);
            if (!string.IsNullOrWhiteSpace(userAgent))
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            if (!string.IsNullOrWhiteSpace(authUsername))
            {
                var raw = $"{authUsername}:{authPasswordPlain ?? ""}";
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", b64);
            }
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
    }
}
