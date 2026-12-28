using System;
using System.IO;

namespace BDM.Models
{
    public enum QueueCompleteAction
    {
        None,
        CloseApp,
        SleepPc,
        ShutdownPc
    }

    public class AppSettings
    {
        public string DefaultDownloadFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "BDM");

        public int DefaultSegments { get; set; } = 8;
        public int MaxConcurrentDownloads { get; set; } = 3;
        public int GlobalSpeedLimitKBps { get; set; } = 0; // 0 = Unlimited
        public bool IsDarkMode { get; set; } = false; // Classic IDM Light look by default
        public bool MonitorClipboard { get; set; } = true;
        public bool AutoCategorize { get; set; } = true;
        public bool ShowDownloadInfoPopup { get; set; } = true;
        public bool StartWithWindows { get; set; } = false;
        public int BridgePort { get; set; } = 47892;
        public string UpdateRepoUrl { get; set; } = "https://github.com/muthassimbilla/BDM-Beg-Download-Manager";

        // Scheduler settings
        public bool SchedulerEnabled { get; set; } = false;
        public string ScheduleStartTime { get; set; } = "02:00"; // HH:mm
        public string ScheduleStopTime { get; set; } = "06:00";  // HH:mm
        public QueueCompleteAction OnQueueComplete { get; set; } = QueueCompleteAction.None;
    }
}
