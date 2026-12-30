using System;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using BDM.Models;

namespace BDM.Views
{
    public partial class SettingsDialog : Window
    {
        private readonly AppSettings _settings;

        public SettingsDialog(AppSettings settings)
        {
            InitializeComponent();
            _settings = settings;
            TxtFolder.Text = _settings.DefaultDownloadFolder;
            TxtSegments.Text = _settings.DefaultSegments.ToString();
            TxtMaxConcurrent.Text = _settings.MaxConcurrentDownloads.ToString();
            TxtSpeedLimit.Text = _settings.GlobalSpeedLimitKBps.ToString();
            TxtRepoUrl.Text = _settings.UpdateRepoUrl;
            ChkAutoCat.IsChecked = _settings.AutoCategorize;
            ChkInfoPopup.IsChecked = _settings.ShowDownloadInfoPopup;
            ChkClipboard.IsChecked = _settings.MonitorClipboard;
            ChkStartup.IsChecked = _settings.StartWithWindows;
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
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
