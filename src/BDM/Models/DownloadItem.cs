using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading;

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
        private long _rawDownloaded;
        private long _endByte;
        private string _statusText = "Waiting";

        public int Index { get; set; }
        public long StartByte { get; set; }

        public long EndByte
        {
            get => _endByte;
            set
            {
                if (_endByte == value) return;
                _endByte = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressPercent));
            }
        }

        public long Downloaded
        {
            get => _downloaded;
            set
            {
                Interlocked.Exchange(ref _rawDownloaded, value);
                if (_downloaded == value) return;
                _downloaded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(DownloadedDisplay));
            }
        }

        [JsonIgnore]
        public long RawDownloaded => Interlocked.Read(ref _rawDownloaded);

        public void AddRawBytes(long bytes) => Interlocked.Add(ref _rawDownloaded, bytes);

        public void ResetRawBytes()
        {
            Interlocked.Exchange(ref _rawDownloaded, 0);
            Downloaded = 0;
        }

        public void SyncUiFromRaw()
        {
            long val = Interlocked.Read(ref _rawDownloaded);
            if (_downloaded != val)
            {
                _downloaded = val;
                OnPropertyChanged(nameof(Downloaded));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(DownloadedDisplay));
            }
        }

        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText == value) return;
                _statusText = value;
                OnPropertyChanged();
            }
        }

        [JsonIgnore]
        public long Length => EndByte >= StartByte ? (EndByte - StartByte + 1) : 0;

        [JsonIgnore]
        public long Remaining => Math.Max(0, Length - RawDownloaded);

        [JsonIgnore]
        public double ProgressPercent => Length > 0 ? Math.Min(100.0, (Downloaded * 100.0) / Length) : 0;

        [JsonIgnore]
        public string DownloadedDisplay => DownloadItem.FormatBytes(Downloaded);

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class DownloadItem : INotifyPropertyChanged
    {
        private string _fileName = "";
        private string _savePath = "";
        private string _category = "General";
        private string _description = "";
        private string _mediaQuality = "best";
        private string _cookiesBrowser = "None";
        private bool _downloadSubtitles = false;
        private string _subtitleLanguages = "en";
        private int _queueOrder = 0;
        private long _totalBytes = -1;
        private long _downloadedBytes;
        private double _speedBytesPerSec;
        private double _overrideProgress = -1;
        private DownloadStatus _status = DownloadStatus.Queued;
        private string _statusNote = "";
        private string _errorMessage = "";
        private bool _supportsRange;
        private int _maxSegments = 8;
        private int _speedLimitKBps = 0;
        private bool _useSpeedLimiter = false;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Url { get; set; } = "";
        public string? Referrer { get; set; }
        public string? Cookies { get; set; }
        public string? UserAgent { get; set; }
        public string? AuthUsername { get; set; }
        public string? AuthPasswordProtected { get; set; } // DPAPI-encrypted at rest
        public bool IsMediaStream { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public string FileName
        {
            get => _fileName;
            set { if (_fileName == value) return; _fileName = value; OnPropertyChanged(); }
        }

        public string SavePath
        {
            get => _savePath;
            set { if (_savePath == value) return; _savePath = value; OnPropertyChanged(); }
        }

        public string Category
        {
            get => _category;
            set { if (_category == value) return; _category = value; OnPropertyChanged(); }
        }

        public string Description
        {
            get => _description;
            set { if (_description == value) return; _description = value; OnPropertyChanged(); }
        }

        public string MediaQuality
        {
            get => _mediaQuality;
            set { if (_mediaQuality == value) return; _mediaQuality = value; OnPropertyChanged(); }
        }

        public string CookiesBrowser
        {
            get => _cookiesBrowser;
            set { if (_cookiesBrowser == value) return; _cookiesBrowser = string.IsNullOrWhiteSpace(value) ? "None" : value; OnPropertyChanged(); }
        }

        public bool DownloadSubtitles
        {
            get => _downloadSubtitles;
            set { if (_downloadSubtitles == value) return; _downloadSubtitles = value; OnPropertyChanged(); }
        }

        public string SubtitleLanguages
        {
            get => _subtitleLanguages;
            set { if (_subtitleLanguages == value) return; _subtitleLanguages = string.IsNullOrWhiteSpace(value) ? "en" : value; OnPropertyChanged(); }
        }

        public int QueueOrder
        {
            get => _queueOrder;
            set
            {
                if (_queueOrder == value) return;
                _queueOrder = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(QueueColumnDisplay));
            }
        }

        public long TotalBytes
        {
            get => _totalBytes;
            set
            {
                if (_totalBytes == value) return;
                _totalBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeDisplay));
                OnPropertyChanged(nameof(SizeSortKey));
                OnPropertyChanged(nameof(FileSizeOnlyDisplay));
                OnPropertyChanged(nameof(DownloadedWithPercentDisplay));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(EtaDisplay));
                OnPropertyChanged(nameof(EtaSortKey));
            }
        }

        public long DownloadedBytes
        {
            get => _downloadedBytes;
            set
            {
                if (_downloadedBytes == value) return;
                _downloadedBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SizeDisplay));
                OnPropertyChanged(nameof(SizeSortKey));
                OnPropertyChanged(nameof(DownloadedWithPercentDisplay));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(EtaDisplay));
                OnPropertyChanged(nameof(EtaSortKey));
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
                OnPropertyChanged(nameof(DownloadedWithPercentDisplay));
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
                OnPropertyChanged(nameof(SpeedSortKey));
                OnPropertyChanged(nameof(EtaDisplay));
                OnPropertyChanged(nameof(EtaSortKey));
            }
        }

        public DownloadStatus Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(QueueColumnDisplay));
                OnPropertyChanged(nameof(SpeedDisplay));
                OnPropertyChanged(nameof(SpeedSortKey));
                OnPropertyChanged(nameof(EtaDisplay));
                OnPropertyChanged(nameof(EtaSortKey));
            }
        }

        [JsonIgnore]
        public string StatusNote
        {
            get => _statusNote;
            set { if (_statusNote == value) return; _statusNote = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusDisplay)); }
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set { if (_errorMessage == value) return; _errorMessage = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusDisplay)); }
        }

        public bool SupportsRange
        {
            get => _supportsRange;
            set { if (_supportsRange == value) return; _supportsRange = value; OnPropertyChanged(); OnPropertyChanged(nameof(ResumeCapabilityDisplay)); }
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

        public bool UseSpeedLimiter
        {
            get => _useSpeedLimiter;
            set { _useSpeedLimiter = value; OnPropertyChanged(); }
        }

        public ObservableCollection<SegmentState> Segments { get; set; } = new();

        [JsonIgnore]
        public long SizeSortKey => TotalBytes > 0 ? TotalBytes : DownloadedBytes;

        [JsonIgnore]
        public double SpeedSortKey => Status == DownloadStatus.Downloading ? SpeedBytesPerSec : -1;

        [JsonIgnore]
        public double EtaSortKey
        {
            get
            {
                if (Status != DownloadStatus.Downloading || SpeedBytesPerSec <= 0 || TotalBytes <= 0)
                    return double.MaxValue;
                return Math.Max(0, TotalBytes - DownloadedBytes) / SpeedBytesPerSec;
            }
        }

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
            : (ProgressPercent > 0 ? $"{ProgressPercent:F2}%" : "0.00%");

        [JsonIgnore]
        public string FileSizeOnlyDisplay => TotalBytes > 0
            ? FormatBytes(TotalBytes)
            : (IsMediaStream ? "Video Stream" : "Unknown");

        [JsonIgnore]
        public string DownloadedWithPercentDisplay => TotalBytes > 0
            ? $"{FormatBytes(DownloadedBytes)} ({ProgressPercent:F2}%)"
            : (DownloadedBytes > 0 ? $"{FormatBytes(DownloadedBytes)} ({ProgressPercent:F1}%)" : "0 B");

        [JsonIgnore]
        public string SizeDisplay => TotalBytes > 0
            ? FormatBytes(TotalBytes)
            : (DownloadedBytes > 0 ? FormatBytes(DownloadedBytes) : (IsMediaStream ? "Stream" : "Unknown"));

        [JsonIgnore]
        public string SpeedDisplay => Status == DownloadStatus.Downloading && SpeedBytesPerSec > 0
            ? $"{FormatBytes((long)SpeedBytesPerSec)}/sec"
            : "-";

        [JsonIgnore]
        public string ResumeCapabilityDisplay => IsMediaStream
            ? "Yes (yt-dlp)"
            : (SupportsRange ? "Yes" : "No");

        [JsonIgnore]
        public string QueueColumnDisplay => QueueOrder > 0 ? $"#{QueueOrder}" : "";

        [JsonIgnore]
        public string EtaDisplay
        {
            get
            {
                if (Status != DownloadStatus.Downloading || SpeedBytesPerSec <= 0 || TotalBytes <= 0) return "-";
                var rem = Math.Max(0, TotalBytes - DownloadedBytes);
                var secs = rem / SpeedBytesPerSec;
                if (secs > 86400 * 7) return ">7 days";
                var ts = TimeSpan.FromSeconds(secs);
                if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours} hr {ts.Minutes} min";
                if (ts.TotalMinutes >= 1) return $"{ts.Minutes} min {ts.Seconds} sec";
                return $"{ts.Seconds} sec";
            }
        }

        [JsonIgnore]
        public string StatusDisplay => Status switch
        {
            DownloadStatus.Connecting => string.IsNullOrWhiteSpace(StatusNote) ? "Connecting..." : StatusNote,
            DownloadStatus.Downloading => !string.IsNullOrWhiteSpace(StatusNote)
                ? StatusNote
                : (ProgressPercent > 0 ? $"{ProgressPercent:F2}%" : "Receiving data..."),
            DownloadStatus.Merging => string.IsNullOrWhiteSpace(StatusNote) ? "Rebuilding / Merging..." : StatusNote,
            DownloadStatus.Completed => "Complete",
            DownloadStatus.Paused => ProgressPercent > 0 ? $"Paused ({ProgressPercent:F1}%)" : "Paused",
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
        public string LastTryDisplay => CreatedAt.ToString("MMM dd yyyy");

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
