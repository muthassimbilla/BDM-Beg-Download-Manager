using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class MainWindow : Window
    {
        private readonly DownloadEngine _engine;
        private readonly AppSettings _settings;
        private readonly SchedulerService _scheduler;
        private readonly MediaEngine _media;
        private readonly ICollectionView _downloadsView;
        private readonly DispatcherTimer _uiTimer;
        private string _activeFilter = "All";
        private string _lastClipboardUrl = "";

        public MainWindow(DownloadEngine engine, AppSettings settings, SchedulerService scheduler, MediaEngine media)
        {
            InitializeComponent();
            _engine = engine;
            _settings = settings;
            _scheduler = scheduler;
            _media = media;

            _downloadsView = CollectionViewSource.GetDefaultView(_engine.Downloads);
            _downloadsView.Filter = FilterDownload;
            DownloadListView.ItemsSource = _downloadsView;

            _engine.DownloadCompleted += item =>
            {
                Dispatcher.BeginInvoke(() => App.Tray.ShowNotification("Download Complete", item.FileName));
            };

            UpdateMediaButtonLabel();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _uiTimer.Tick += UiTimer_Tick;
            _uiTimer.Start();
        }

        private void UpdateMediaButtonLabel()
        {
            TxtMediaLabel.Text = _media.IsReady ? "Video Ready" : "Video Engine";
        }

        private void UiTimer_Tick(object? sender, EventArgs e)
        {
            int active = _engine.Downloads.Count(d => d.Status is DownloadStatus.Downloading or DownloadStatus.Merging or DownloadStatus.Connecting);
            double speed = _engine.GetGlobalSpeed();
            string sched = _settings.SchedulerEnabled ? $"  |  Scheduler: {_settings.ScheduleStartTime}-{_settings.ScheduleStopTime}" : "";
            LblGlobalSpeed.Text = $"Total: {_engine.Downloads.Count}  |  Active: {active}  |  Transfer Rate: {DownloadItem.FormatBytes((long)speed)}/sec{sched}";
            LblBridgeStatus.Text = App.Bridge.IsRunning
                ? $"Browser Integration: Active (Port {_settings.BridgePort})"
                : "Browser Integration: Offline";

            if (_settings.MonitorClipboard)
                CheckClipboardForUrl();
        }

        private void CheckClipboardForUrl()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                var text = Clipboard.GetText().Trim();
                if (text == _lastClipboardUrl || text.Length > 2048) return;
                if ((text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                    Uri.TryCreate(text, UriKind.Absolute, out var uri))
                {
                    var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
                    string[] watchExts = { ".zip", ".rar", ".7z", ".exe", ".msi", ".iso", ".mp4", ".mkv", ".mp3", ".wav", ".flac", ".jpg", ".png", ".webp", ".pdf", ".apk", ".m3u8" };
                    if (watchExts.Contains(ext) || MediaEngine.IsMediaPlatformOrStream(text))
                    {
                        _lastClipboardUrl = text;
                        OpenAddUrlDialog(text);
                    }
                }
            }
            catch { }
        }

        private bool FilterDownload(object obj)
        {
            if (obj is not DownloadItem item) return false;
            var query = TxtSearch?.Text?.Trim() ?? "";
            if (!string.IsNullOrEmpty(query) &&
                !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;

            return _activeFilter switch
            {
                "All" => true,
                "Active" => item.Status is DownloadStatus.Downloading or DownloadStatus.Connecting or DownloadStatus.Merging or DownloadStatus.Queued or DownloadStatus.Paused or DownloadStatus.Error,
                "Completed" => item.Status == DownloadStatus.Completed,
                _ => string.Equals(item.Category, _activeFilter, StringComparison.OrdinalIgnoreCase)
            };
        }

        public void BringToFront()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        public void HandleExternalDownload(ExternalDownloadRequest req)
        {
            if (_settings.ShowDownloadInfoPopup)
            {
                var dlg = new AddUrlDialog(_engine, _settings, req.Url, req.FileName, req.Referrer, req.Cookies, req.UserAgent);
                if (IsVisible) dlg.Owner = this;
                dlg.Topmost = true;
                dlg.Loaded += (_, _) => dlg.Topmost = false;
                if (dlg.ShowDialog() == true && dlg.CreatedItem != null && dlg.StartImmediately)
                {
                    var prog = new DownloadDialog(dlg.CreatedItem, _engine);
                    if (IsVisible) prog.Owner = this;
                    prog.Show();
                }
            }
            else
            {
                var item = _engine.AddDownload(req.Url, req.FileName, null, _settings.DefaultSegments, req.Referrer, req.Cookies, req.UserAgent, true);
                var prog = new DownloadDialog(item, _engine);
                if (IsVisible) prog.Owner = this;
                prog.Show();
            }
        }

        public void OpenAddUrlDialog(string? prefillUrl = null)
        {
            BringToFront();
            var dlg = new AddUrlDialog(_engine, _settings, prefillUrl) { Owner = this };
            if (dlg.ShowDialog() == true && dlg.CreatedItem != null && dlg.StartImmediately)
                new DownloadDialog(dlg.CreatedItem, _engine) { Owner = this }.Show();
        }

        private void BtnAddUrl_Click(object sender, RoutedEventArgs e) => OpenAddUrlDialog();

        private void BtnBatch_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new BatchDownloadDialog(_engine, _settings) { Owner = this };
            dlg.ShowDialog();
        }

        private void BtnResume_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item && item.Status != DownloadStatus.Completed)
            {
                _ = _engine.StartOrResumeAsync(item);
                new DownloadDialog(item, _engine) { Owner = this }.Show();
            }
        }

        private void BtnStartQueue_Click(object sender, RoutedEventArgs e) => _engine.StartAllQueued();

        private void BtnStopQueue_Click(object sender, RoutedEventArgs e) => _engine.StopQueue();

        private void BtnStopAll_Click(object sender, RoutedEventArgs e) => _engine.PauseAll();

        private void BtnDeleteCompleted_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Remove all completed items from the list? (Downloaded files on disk will be kept)",
                "Delete Completed", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                _engine.DeleteCompleted();
        }

        private void MenuExit_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShutdownApplication();

        private void BtnPause_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item)
                _engine.Pause(item);
        }

        private void BtnRefreshLink_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is not DownloadItem item) return;
            var dlg = new RefreshLinkDialog(item, _engine) { Owner = this };
            dlg.ShowDialog();
        }

        private void BtnDetails_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item)
                new DownloadDialog(item, _engine) { Owner = this }.Show();
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item && File.Exists(item.SavePath))
                Process.Start(new ProcessStartInfo(item.SavePath) { UseShellExecute = true });
        }

        private void DownloadListView_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (DownloadListView.SelectedItem is not DownloadItem item) return;
            if (item.Status == DownloadStatus.Completed && File.Exists(item.SavePath))
                Process.Start(new ProcessStartInfo(item.SavePath) { UseShellExecute = true });
            else
                new DownloadDialog(item, _engine) { Owner = this }.Show();
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item)
            {
                if (File.Exists(item.SavePath))
                    Process.Start("explorer.exe", $"/select,\"{item.SavePath}\"");
                else if (Directory.Exists(Path.GetDirectoryName(item.SavePath)))
                    Process.Start(new ProcessStartInfo(Path.GetDirectoryName(item.SavePath)!) { UseShellExecute = true });
            }
        }

        private void MenuCopyUrl_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is DownloadItem item)
                Clipboard.SetText(item.Url);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadListView.SelectedItem is not DownloadItem item) return;
            var res = MessageBox.Show($"Remove '{item.FileName}' from list?\n\nClick YES to also delete the file from disk, NO to keep the file.",
                "Remove Download", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) return;
            _engine.Delete(item, deleteFileFromDisk: res == MessageBoxResult.Yes);
        }

        private void Category_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                _activeFilter = tag;
                _downloadsView?.Refresh();
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => _downloadsView?.Refresh();

        private void BtnTheme_Click(object sender, RoutedEventArgs e)
        {
            _settings.IsDarkMode = !_settings.IsDarkMode;
            App.ApplyTheme(_settings.IsDarkMode);
            App.Store.SaveSettings(_settings);
        }

        private void BtnScheduler_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SchedulerDialog(_settings, _engine) { Owner = this };
            if (dlg.ShowDialog() == true)
                App.Store.SaveSettings(_settings);
        }

        private void BtnExtension_Click(object sender, RoutedEventArgs e)
        {
            BrowserExtensionService.OpenLocalExtensionSetup();
            MessageBox.Show(
                "1. Chrome/Edge Extensions page & the bundled 'extension' folder are now open.\n" +
                "2. Turn ON 'Developer mode' (top-right).\n" +
                "3. Click 'Load unpacked' and paste the folder path (already copied to clipboard!).",
                "Install BDM Browser Extension", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsDialog(_settings) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                StartupService.SetStartWithWindows(_settings.StartWithWindows);
                App.Store.SaveSettings(_settings);
            }
        }

        private async void BtnMediaTools_Click(object sender, RoutedEventArgs e)
        {
            BtnMediaTools.IsEnabled = false;
            try
            {
                await _media.EnsureToolsAsync(status => Dispatcher.BeginInvoke(() => TxtMediaLabel.Text = status.Length > 14 ? "Installing..." : status));
                UpdateMediaButtonLabel();
                MessageBox.Show("yt-dlp & FFmpeg are installed and ready for YouTube, Facebook, TikTok, HLS & DASH downloads!",
                    "Video Engine Ready", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                UpdateMediaButtonLabel();
                MessageBox.Show($"Failed to install video engine: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                BtnMediaTools.IsEnabled = true;
            }
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            BtnUpdate.IsEnabled = false;
            BtnUpdate.Content = "Checking...";
            var updater = new UpdateService();
            var (_, msg) = await updater.CheckAndApplyAsync(_settings.UpdateRepoUrl, pct =>
                Dispatcher.BeginInvoke(() => BtnUpdate.Content = $"Updating {pct}%"));
            BtnUpdate.Content = "Check for Updates";
            BtnUpdate.IsEnabled = true;
            MessageBox.Show(msg, "BDM Update", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            e.Cancel = true;
            Hide();
        }
    }
}
