using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using BDM.Models;

namespace BDM.Services
{
    public class SchedulerService : IDisposable
    {
        private readonly DownloadEngine _engine;
        private readonly AppSettings _settings;
        private Timer? _timer;
        private string _lastTriggeredMinute = "";

        public SchedulerService(DownloadEngine engine, AppSettings settings)
        {
            _engine = engine;
            _settings = settings;
            _engine.AllQueuedCompleted += HandleQueueCompleted;
        }

        public void Start()
        {
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
        }

        private void Tick()
        {
            if (!_settings.SchedulerEnabled) return;
            var now = DateTime.Now;
            var nowHm = now.ToString("HH:mm");
            if (nowHm == _lastTriggeredMinute) return;

            if (TimeSpan.TryParse(_settings.ScheduleStartTime, out var startTs) &&
                startTs.Hours == now.Hour && startTs.Minutes == now.Minute)
            {
                _lastTriggeredMinute = nowHm;
                _engine.StartAllQueued();
            }
            else if (TimeSpan.TryParse(_settings.ScheduleStopTime, out var stopTs) &&
                     stopTs.Hours == now.Hour && stopTs.Minutes == now.Minute)
            {
                _lastTriggeredMinute = nowHm;
                _engine.StopQueue();
            }
        }

        private void HandleQueueCompleted()
        {
            if (!_settings.SchedulerEnabled) return;
            switch (_settings.OnQueueComplete)
            {
                case QueueCompleteAction.CloseApp:
                    Application.Current?.Dispatcher.BeginInvoke(() => ((App)Application.Current).ShutdownApplication());
                    break;
                case QueueCompleteAction.SleepPc:
                    Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { CreateNoWindow = true, UseShellExecute = false });
                    break;
                case QueueCompleteAction.ShutdownPc:
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 30") { CreateNoWindow = true, UseShellExecute = false });
                    break;
            }
        }

        public void Dispose() => _timer?.Dispose();
    }
}
