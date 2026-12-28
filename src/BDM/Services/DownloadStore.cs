using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using BDM.Models;

namespace BDM.Services
{
    public class DownloadStore
    {
        private readonly string _dataDir;
        private readonly string _downloadsFile;
        private readonly string _settingsFile;
        private readonly object _lock = new();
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
            lock (_lock)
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
            lock (_lock)
            {
                try { File.WriteAllText(_settingsFile, JsonSerializer.Serialize(settings, JsonOpts)); }
                catch { }
            }
        }

        public List<DownloadItem> LoadDownloads()
        {
            lock (_lock)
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
                        }
                        return items;
                    }
                }
                catch { }
                return new List<DownloadItem>();
            }
        }

        public void SaveDownloads(ObservableCollection<DownloadItem> downloads)
        {
            lock (_lock)
            {
                try { File.WriteAllText(_downloadsFile, JsonSerializer.Serialize(new List<DownloadItem>(downloads), JsonOpts)); }
                catch { }
            }
        }
    }
}
