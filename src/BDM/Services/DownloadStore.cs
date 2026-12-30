using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BDM.Models;

namespace BDM.Services
{
    public class DownloadStore
    {
        private readonly string _dataDir;
        private readonly string _downloadsFile;
        private readonly string _settingsFile;
        private readonly object _fileLock = new();
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public DownloadStore()
        {
            _dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BDM");
            Directory.CreateDirectory(_dataDir);
            _downloadsFile = Path.Combine(_dataDir, "downloads.json");
            _settingsFile = Path.Combine(_dataDir, "settings.json");
        }

        public AppSettings LoadSettings()
        {
            lock (_fileLock)
            {
                try
                {
                    if (File.Exists(_settingsFile))
                    {
                        var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile), JsonOpts) ?? new AppSettings();
                        // Normalize safe defaults for settings upgraded from v3.3.x
                        if (string.IsNullOrWhiteSpace(loaded.DefaultCookiesBrowser)) loaded.DefaultCookiesBrowser = "None";
                        if (string.IsNullOrWhiteSpace(loaded.DefaultSubtitleLanguages)) loaded.DefaultSubtitleLanguages = "en";
                        if (string.IsNullOrWhiteSpace(loaded.ProxyType)) loaded.ProxyType = "None";
                        if (loaded.ProxyPort <= 0 || loaded.ProxyPort > 65535) loaded.ProxyPort = 8080;
                        loaded.DefaultSegments = Math.Clamp(loaded.DefaultSegments, 1, 16);
                        loaded.MaxConcurrentDownloads = Math.Clamp(loaded.MaxConcurrentDownloads, 1, 10);
                        return loaded;
                    }
                }
                catch { }
                return new AppSettings();
            }
        }

        public void SaveSettings(AppSettings settings)
        {
            string json = JsonSerializer.Serialize(settings, JsonOpts);
            Task.Run(() =>
            {
                lock (_fileLock)
                {
                    try
                    {
                        string tmp = _settingsFile + ".tmp";
                        File.WriteAllText(tmp, json);
                        File.Move(tmp, _settingsFile, overwrite: true);
                    }
                    catch { }
                }
            });
        }

        public List<DownloadItem> LoadDownloads()
        {
            lock (_fileLock)
            {
                try
                {
                    if (File.Exists(_downloadsFile))
                    {
                        var items = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(_downloadsFile), JsonOpts) ?? new List<DownloadItem>();
                        bool needsQueueMigration = items.Any(i => i.QueueOrder <= 0);

                        for (int idx = 0; idx < items.Count; idx++)
                        {
                            var item = items[idx];
                            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Merging)
                                item.Status = DownloadStatus.Paused;

                            // Safe defaults for v3.3.x downloads.json items
                            if (string.IsNullOrWhiteSpace(item.CookiesBrowser)) item.CookiesBrowser = "None";
                            if (string.IsNullOrWhiteSpace(item.SubtitleLanguages)) item.SubtitleLanguages = "en";
                            if (needsQueueMigration && item.QueueOrder <= 0)
                                item.QueueOrder = idx + 1;

                            // Ensure raw atomic counters match persisted Downloaded offsets
                            foreach (var seg in item.Segments)
                                seg.Downloaded = seg.Downloaded;
                        }

                        // Order by persisted QueueOrder ascending and normalize 1..N
                        items = items.OrderBy(i => i.QueueOrder).ToList();
                        for (int idx = 0; idx < items.Count; idx++)
                            items[idx].QueueOrder = idx + 1;

                        return items;
                    }
                }
                catch { }
                return new List<DownloadItem>();
            }
        }

        public void SaveDownloads(IEnumerable<DownloadItem> snapshot, bool synchronous = false)
        {
            var copy = snapshot.ToList();
            void WriteNow()
            {
                lock (_fileLock)
                {
                    try
                    {
                        string json = JsonSerializer.Serialize(copy, JsonOpts);
                        string tmp = _downloadsFile + ".tmp";
                        File.WriteAllText(tmp, json);
                        File.Move(tmp, _downloadsFile, overwrite: true);
                    }
                    catch { }
                }
            }

            if (synchronous) WriteNow();
            else Task.Run(WriteNow);
        }
    }
}
