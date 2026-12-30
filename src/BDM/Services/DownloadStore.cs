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
        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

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
                        return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile)) ?? new AppSettings();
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
                        var items = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(_downloadsFile)) ?? new List<DownloadItem>();
                        foreach (var item in items)
                        {
                            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Merging)
                                item.Status = DownloadStatus.Paused;
                            // Ensure raw atomic counters match persisted Downloaded offsets
                            foreach (var seg in item.Segments)
                                seg.Downloaded = seg.Downloaded;
                        }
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
