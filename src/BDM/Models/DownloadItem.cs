using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace BDM.Models
{
    public enum DownloadStatus
    {
        Queued,
        Connecting,
        Downloading,
        Merging,
        Paused,
        Completed,
        Error
    }

    public class SegmentState : INotifyPropertyChanged
    {
        private long _downloaded;
        private long _endByte;
        private string _statusText = "Waiting";

        public int Index { get; set; }
        public long StartByte { get; set; }

        public long EndByte
        {
            get => _endByte;
            set { _endByte = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressPercent)); }
        }

        public long Downloaded
        {
            get => _downloaded;
            set { _downloaded = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressPercent)); }
        }

        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        [JsonIgnore]
        public long Length => EndByte >= StartByte ? (EndByte - StartByte + 1) : 0;

        [JsonIgnore]
        public long Remaining => Math.Max(0, Length - Downloaded);

        [JsonIgnore]
        public double ProgressPercent => Length > 0 ? Math.Min(100.0, (Downloaded * 100.0) / Length) : 0;

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class DownloadItem : INotifyPropertyChanged
    {
        private string _fileName = "";
        private string _savePath = "";
        private string _category = "General";
        private long _totalBytes = -1;
        private long _downloadedBytes;
        private double _speedBytesPerSec;
        private double _overrideProgress = -1;
        private DownloadStatus _status = DownloadStatus.Queued;
        private string _errorMessage = "";
        private bool _supportsRange;
        private int _maxSegments = 8;
        private int _speedLimitKBps = 0;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Url { get; set; } = "";
        public string? Referrer { get; set; }
        public string? Cookies { get; set; }
        public string? UserAgent { get; set; }
        public bool IsMediaStream { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public string FileName
        {
            get => _fileName;
            set { _fileName = value; OnPropertyChanged(); }
        }

        public string SavePath
        {
            get => _savePath;
            set { _savePath = value; OnPropertyChanged(); }
        }

        public string Category
        {
            get => _category;
            set { _category = value; OnPropertyChanged(); }
        }

        public long TotalBytes
        {
            get => _totalBytes;
            set
            {
                _totalBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeDisplay));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(EtaDisplay));
            }
        }

        public long DownloadedBytes
        {
            get => _downloadedBytes;
            set
            {
                _downloadedBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeDisplay));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(EtaDisplay));
            }
        }

        [JsonIgnore]
        public double OverrideProgress
        {
            get => _overrideProgress;
            set
            {
                _overrideProgress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
            }
        }

        [JsonIgnore]
        public double SpeedBytesPerSec
        {
            get => _speedBytesPerSec;
            set
            {
                _speedBytesPerSec = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SpeedDisplay));
                OnPropertyChanged(nameof(EtaDisplay));
            }
        }

        public DownloadStatus Status
        {
            get => _status;
            set
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusDisplay));
            }
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set { _errorMessage = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusDisplay)); }
        }

        public bool SupportsRange
        {
            get => _supportsRange;
            set { _supportsRange = value; OnPropertyChanged(); }
        }

        public int MaxSegments
        {
            get => _maxSegments;
            set { _maxSegments = Math.Clamp(value, 1, 16); OnPropertyChanged(); }
        }

        public int SpeedLimitKBps
        {
            get => _speedLimitKBps;
            set { _speedLimitKBps = Math.Max(0, value); OnPropertyChanged(); }
        }

        public ObservableCollection<SegmentState> Segments { get; set; } = new();

        [JsonIgnore]
        public double ProgressPercent
        {
            get
            {
                if (Status == DownloadStatus.Completed) return 100.0;
                if (OverrideProgress >= 0) return Math.Clamp(OverrideProgress, 0.0, 100.0);
                return TotalBytes > 0 ? Math.Min(100.0, (DownloadedBytes * 100.0) / TotalBytes) : 0.0;
            }
        }

        [JsonIgnore]
        public string ProgressText => Status == DownloadStatus.Completed
            ? "100%"
            : (ProgressPercent > 0 ? $"{ProgressPercent:F1}%" : "...");

        [JsonIgnore]
        public string SizeDisplay => TotalBytes > 0
            ? $"{FormatBytes(DownloadedBytes)} / {FormatBytes(TotalBytes)}"
            : (DownloadedBytes > 0 ? FormatBytes(DownloadedBytes) : (IsMediaStream ? "Stream" : "Unknown"));

        [JsonIgnore]
        public string SpeedDisplay => Status == DownloadStatus.Downloading && SpeedBytesPerSec > 0
            ? $"{FormatBytes((long)SpeedBytesPerSec)}/s"
            : "-";

        [JsonIgnore]
        public string EtaDisplay
        {
            get
            {
                if (Status != DownloadStatus.Downloading || SpeedBytesPerSec <= 0 || TotalBytes <= 0) return "-";
                var rem = Math.Max(0, TotalBytes - DownloadedBytes);
                var secs = rem / SpeedBytesPerSec;
                if (secs > 86400 * 7) return ">7d";
                var ts = TimeSpan.FromSeconds(secs);
                return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m" : $"{ts.Minutes}m {ts.Seconds:D2}s";
            }
        }

        [JsonIgnore]
        public string StatusDisplay => Status switch
        {
            DownloadStatus.Downloading => IsMediaStream ? "Media Stream" : $"Downloading ({Segments.Count}x)",
            DownloadStatus.Merging => "Merging A/V...",
            DownloadStatus.Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "Error" : $"Error: {ErrorMessage}",
            _ => Status.ToString()
        };

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "Unknown";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double val = bytes;
            int idx = 0;
            while (val >= 1024 && idx < units.Length - 1)
            {
                val /= 1024;
                idx++;
            }
            return idx == 0 ? $"{val:F0} {units[idx]}" : $"{val:F2} {units[idx]}";
        }

        [JsonIgnore]
        public string LastTryDisplay => CreatedAt.ToString("MMM dd, HH:mm");

        public static string DetectCategory(string fileName)
        {
            var ext = System.IO.Path.GetExtension(fileName).ToLowerInvariant();
            return ext switch
            {
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" or ".flv" or ".m4v" or ".ts" or ".m3u8" or ".wmv" or ".3gp" => "Videos",
                ".mp3" or ".flac" or ".wav" or ".aac" or ".ogg" or ".m4a" or ".opus" or ".wma" or ".alac" => "Audio",
                ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" or ".svg" or ".ico" or ".heic" or ".tif" or ".tiff" or ".psd" or ".raw" => "Photos",
                ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".epub" or ".csv" or ".rtf" => "Documents",
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".xz" or ".bz2" or ".zst" => "Compressed",
                ".exe" or ".msi" or ".apk" or ".iso" or ".dmg" or ".deb" or ".msix" or ".appx" or ".bat" or ".cmd" or ".dll" => "Programs",
                _ => "General"
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
