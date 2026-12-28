using System;
using System.Windows;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class SchedulerDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly DownloadEngine _engine;

        public SchedulerDialog(AppSettings settings, DownloadEngine engine)
        {
            InitializeComponent();
            _settings = settings;
            _engine = engine;
            ChkEnabled.IsChecked = _settings.SchedulerEnabled;
            TxtStart.Text = _settings.ScheduleStartTime;
            TxtStop.Text = _settings.ScheduleStopTime;
            TxtConcurrent.Text = _settings.MaxConcurrentDownloads.ToString();
            CmbAction.SelectedIndex = (int)_settings.OnQueueComplete;
        }

        private void BtnStartQueue_Click(object sender, RoutedEventArgs e)
        {
            _engine.StartAllQueued();
            MessageBox.Show("Queued downloads started!", "Queue", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            _settings.SchedulerEnabled = ChkEnabled.IsChecked == true;
            _settings.ScheduleStartTime = TxtStart.Text.Trim();
            _settings.ScheduleStopTime = TxtStop.Text.Trim();
            if (int.TryParse(TxtConcurrent.Text, out int c)) _settings.MaxConcurrentDownloads = Math.Clamp(c, 1, 10);
            _settings.OnQueueComplete = (QueueCompleteAction)Math.Max(0, CmbAction.SelectedIndex);
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
