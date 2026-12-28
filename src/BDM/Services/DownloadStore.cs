using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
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
            Task.Run(() =>
            {
                lock (_lock)
                {
                    try { File.WriteAllText(_settingsFile, JsonSerializer.Serialize(settings, JsonOpts)); }
                    catch { }
                }
            });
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
            List<DownloadItem> snapshot;
            try
            {
                if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
                    snapshot = d.Invoke(() => downloads.ToList());
                else
                    snapshot = downloads.ToList();
            }
            catch
            {
                return;
            }

            Task.Run(() =>
            {
                lock (_lock)
                {
                    try
                    {
                        string tmp = _downloadsFile + ".tmp";
                        File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOpts));
                        File.Move(tmp, _downloadsFile, overwrite: true);
                    }
                    catch { }
                }
            });
        }
    }
}
