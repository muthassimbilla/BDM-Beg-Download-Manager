using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class SettingsDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly MediaEngine _media;

        public SettingsDialog(AppSettings settings, MediaEngine media)
        {
            InitializeComponent();
            _settings = settings;
            _media = media;

            // Tab 1: General
            TxtFolder.Text = _settings.DefaultDownloadFolder;
            TxtSegments.Text = _settings.DefaultSegments.ToString();
            TxtMaxConcurrent.Text = _settings.MaxConcurrentDownloads.ToString();
            TxtSpeedLimit.Text = _settings.GlobalSpeedLimitKBps.ToString();
            TxtRepoUrl.Text = _settings.UpdateRepoUrl;
            ChkAutoCat.IsChecked = _settings.AutoCategorize;
            ChkInfoPopup.IsChecked = _settings.ShowDownloadInfoPopup;
            ChkClipboard.IsChecked = _settings.MonitorClipboard;
            ChkStartup.IsChecked = _settings.StartWithWindows;

            // Tab 2: Video Engine
            ChkAutoCheckYtDlp.IsChecked = _settings.AutoCheckYtDlpUpdate;
            SelectComboByTag(CmbCookiesBrowser, _settings.DefaultCookiesBrowser);
            ChkDefaultSubs.IsChecked = _settings.DefaultDownloadSubtitles;
            TxtDefaultSubLangs.Text = string.IsNullOrWhiteSpace(_settings.DefaultSubtitleLanguages) ? "en" : _settings.DefaultSubtitleLanguages;

            // Tab 3: Proxy
            SelectComboByTag(CmbProxyType, _settings.ProxyType);
            TxtProxyHost.Text = _settings.ProxyHost;
            TxtProxyPort.Text = (_settings.ProxyPort > 0 ? _settings.ProxyPort : 8080).ToString();
            TxtProxyUser.Text = _settings.ProxyUsername;
            PwdProxyPass.Password = SecretProtector.Unprotect(_settings.ProxyPasswordProtected);
            UpdateProxyFieldsEnabled();

            Loaded += async (_, _) => await RefreshYtDlpVersionAsync();
        }

        private async System.Threading.Tasks.Task RefreshYtDlpVersionAsync()
        {
            LblYtDlpVersion.Text = "Checking...";
            string ver = await _media.GetYtDlpVersionAsync();
            string loc = _media.YtDlpPath.StartsWith(_media.BundledToolsDir, StringComparison.OrdinalIgnoreCase)
                ? "Bundled"
                : "LocalAppData";
            LblYtDlpVersion.Text = File.Exists(_media.YtDlpPath) ? $"{ver} ({loc})" : "Not installed";
        }

        private static void SelectComboByTag(ComboBox combo, string? tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            combo.SelectedIndex = 0;
        }

        private static string GetSelectedTag(ComboBox combo, string fallback)
            => (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

        private void CmbProxyType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) UpdateProxyFieldsEnabled();
        }

        private void UpdateProxyFieldsEnabled()
        {
            bool enabled = !GetSelectedTag(CmbProxyType, "None").Equals("None", StringComparison.OrdinalIgnoreCase);
            TxtProxyHost.IsEnabled = enabled;
            TxtProxyPort.IsEnabled = enabled;
            TxtProxyUser.IsEnabled = enabled;
            PwdProxyPass.IsEnabled = enabled;
        }

        private async void BtnCheckYtDlp_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckYtDlp.IsEnabled = false;
            BtnUpdateYtDlp.IsEnabled = false;
            LblYtDlpStatus.Text = "Checking GitHub for latest yt-dlp release...";
            try
            {
                var check = await _media.CheckForYtDlpUpdateAsync(_settings);
                if (!string.IsNullOrWhiteSpace(check.ErrorMessage))
                {
                    LblYtDlpStatus.Text = $"Check failed: {check.ErrorMessage}";
                }
                else if (check.HasUpdate)
                {
                    LblYtDlpStatus.Text = $"Update available: {check.CurrentVersion} -> {check.LatestVersion}. Click 'Update yt-dlp' to install.";
                }
                else
                {
                    LblYtDlpStatus.Text = $"yt-dlp is up to date ({check.CurrentVersion}).";
                }
            }
            finally
            {
                BtnCheckYtDlp.IsEnabled = true;
                BtnUpdateYtDlp.IsEnabled = true;
            }
        }

        private async void BtnUpdateYtDlp_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckYtDlp.IsEnabled = false;
            BtnUpdateYtDlp.IsEnabled = false;
            LblYtDlpStatus.Text = "Starting yt-dlp update...";
            try
            {
                var res = await _media.UpdateYtDlpAsync(_settings, status =>
                    Dispatcher.BeginInvoke(() => LblYtDlpStatus.Text = status));
                await RefreshYtDlpVersionAsync();
                LblYtDlpStatus.Text = res.Message;
                MessageBox.Show(res.Message, res.Success ? "yt-dlp Updated" : "yt-dlp Update Failed",
                    MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            finally
            {
                BtnCheckYtDlp.IsEnabled = true;
                BtnUpdateYtDlp.IsEnabled = true;
            }
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "Select Default Download Folder",
                InitialDirectory = Directory.Exists(TxtFolder.Text) ? TxtFolder.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (dlg.ShowDialog() == true)
                TxtFolder.Text = dlg.FolderName;
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var folder = TxtFolder.Text.Trim();
            if (!string.IsNullOrWhiteSpace(folder))
            {
                try { Directory.CreateDirectory(folder); _settings.DefaultDownloadFolder = folder; }
                catch (Exception ex)
                {
                    MessageBox.Show($"Invalid download folder: {ex.Message}", "Invalid Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            if (int.TryParse(TxtSegments.Text, out int segs)) _settings.DefaultSegments = Math.Clamp(segs, 1, 16);
            if (int.TryParse(TxtMaxConcurrent.Text, out int conc)) _settings.MaxConcurrentDownloads = Math.Clamp(conc, 1, 10);
            if (int.TryParse(TxtSpeedLimit.Text, out int lim)) _settings.GlobalSpeedLimitKBps = Math.Max(0, lim);
            _settings.UpdateRepoUrl = TxtRepoUrl.Text.Trim();
            _settings.AutoCategorize = ChkAutoCat.IsChecked == true;
            _settings.ShowDownloadInfoPopup = ChkInfoPopup.IsChecked == true;
            _settings.MonitorClipboard = ChkClipboard.IsChecked == true;
            _settings.StartWithWindows = ChkStartup.IsChecked == true;

            // Tab 2: Video Engine
            _settings.AutoCheckYtDlpUpdate = ChkAutoCheckYtDlp.IsChecked == true;
            _settings.DefaultCookiesBrowser = GetSelectedTag(CmbCookiesBrowser, "None");
            _settings.DefaultDownloadSubtitles = ChkDefaultSubs.IsChecked == true;
            _settings.DefaultSubtitleLanguages = string.IsNullOrWhiteSpace(TxtDefaultSubLangs.Text) ? "en" : TxtDefaultSubLangs.Text.Trim();

            // Tab 3: Proxy
            string proxyType = GetSelectedTag(CmbProxyType, "None");
            _settings.ProxyType = proxyType;
            _settings.ProxyHost = TxtProxyHost.Text.Trim();
            if (int.TryParse(TxtProxyPort.Text, out int pPort) && pPort is > 0 and <= 65535)
                _settings.ProxyPort = pPort;
            else
                _settings.ProxyPort = 8080;

            if (!proxyType.Equals("None", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(_settings.ProxyHost))
            {
                MessageBox.Show("Please enter a Proxy Host or set Proxy Type to None.", "Invalid Proxy", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _settings.ProxyUsername = TxtProxyUser.Text.Trim();
            _settings.ProxyPasswordProtected = string.IsNullOrEmpty(PwdProxyPass.Password)
                ? ""
                : SecretProtector.Protect(PwdProxyPass.Password);

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
