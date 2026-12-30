using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class DownloadDialog : Window
    {
        private readonly DownloadItem _item;
        private readonly DownloadEngine _engine;
        private readonly DispatcherTimer _uiTimer;
        private bool _detailsVisible = true;
        private bool _handledComplete = false;

        public DownloadDialog(DownloadItem item, DownloadEngine engine)
        {
            InitializeComponent();
            _item = item;
            _engine = engine;
            DataContext = _item;
            UpdateWindowState();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _uiTimer.Tick += (_, _) => UpdateWindowState();
            _uiTimer.Start();
            Closed += (_, _) => { _uiTimer.Stop(); _engine.SaveState(); };
        }

        private void UpdateWindowState()
        {
            if (_item.Status == DownloadStatus.Completed)
            {
                Title = $"Complete - {_item.FileName}";
                BtnPauseResume.Visibility = Visibility.Collapsed;
                BtnOpenFile.Visibility = Visibility.Visible;
                BtnOpenFolder.Visibility = Visibility.Visible;
                BtnCancelClose.Content = "Close";

                if (!_handledComplete)
                {
                    _handledComplete = true;
                    if (ChkOpenOnComplete.IsChecked == true && File.Exists(_item.SavePath))
                    {
                        try { Process.Start(new ProcessStartInfo(_item.SavePath) { UseShellExecute = true }); } catch { }
                    }
                    if (ChkCloseOnComplete.IsChecked == true)
                    {
                        Close();
                    }
                }
            }
            else if (_item.Status == DownloadStatus.Error)
            {
                Title = $"Error - {_item.FileName}";
                BtnPauseResume.Visibility = Visibility.Visible;
                BtnPauseResume.Content = "Retry";
                BtnOpenFile.Visibility = Visibility.Collapsed;
                bool hasPartialOrDir = File.Exists(_item.SavePath + ".bdm") ||
                                       File.Exists(_item.SavePath) ||
                                       Directory.Exists(Path.GetDirectoryName(_item.SavePath));
                BtnOpenFolder.Visibility = hasPartialOrDir ? Visibility.Visible : Visibility.Collapsed;
                BtnCancelClose.Content = "Close";
            }
            else if (_item.Status == DownloadStatus.Paused)
            {
                Title = _item.ProgressPercent > 0
                    ? $"Paused ({_item.ProgressPercent:F1}%) - {_item.FileName}"
                    : $"Paused - {_item.FileName}";
                BtnPauseResume.Visibility = Visibility.Visible;
                BtnPauseResume.Content = "Resume";
                BtnOpenFile.Visibility = Visibility.Collapsed;
                BtnOpenFolder.Visibility = File.Exists(_item.SavePath + ".bdm") ? Visibility.Visible : Visibility.Collapsed;
                BtnCancelClose.Content = "Close";
            }
            else
            {
                Title = _item.ProgressPercent > 0
                    ? $"{_item.ProgressPercent:F2}% - {_item.FileName}"
                    : $"{_item.FileName} - BDM";

                BtnPauseResume.Visibility = Visibility.Visible;
                BtnPauseResume.Content = "Pause";
                BtnOpenFile.Visibility = Visibility.Collapsed;
                BtnOpenFolder.Visibility = Visibility.Collapsed;
                BtnCancelClose.Content = "Cancel";
            }
        }

        private void BtnToggleDetails_Click(object sender, RoutedEventArgs e)
        {
            _detailsVisible = !_detailsVisible;
            DetailsPanel.Visibility = _detailsVisible ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleDetails.Content = _detailsVisible ? "<< Hide details" : "Show details >>";
        }

        private void BtnPauseResume_Click(object sender, RoutedEventArgs e)
        {
            if (_item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Merging)
                _engine.Pause(_item);
            else
                _ = _engine.StartOrResumeAsync(_item);
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_item.SavePath))
                Process.Start(new ProcessStartInfo(_item.SavePath) { UseShellExecute = true });
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(_item.SavePath))
                Process.Start("explorer.exe", $"/select,\"{_item.SavePath}\"");
            else if (File.Exists(_item.SavePath + ".bdm"))
                Process.Start("explorer.exe", $"/select,\"{_item.SavePath}.bdm\"");
            else if (Directory.Exists(Path.GetDirectoryName(_item.SavePath)))
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_item.SavePath)!) { UseShellExecute = true });
        }

        private void BtnCancelClose_Click(object sender, RoutedEventArgs e)
        {
            if (_item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Merging or DownloadStatus.Queued)
                _engine.Pause(_item);
            Close();
        }
    }
}
