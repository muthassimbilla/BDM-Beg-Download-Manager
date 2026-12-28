using System;
using System.Windows;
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
            TxtSpeedLimit.Text = _settings.GlobalSpeedLimitKBps.ToString();
            TxtRepoUrl.Text = _settings.UpdateRepoUrl;
            ChkAutoCat.IsChecked = _settings.AutoCategorize;
            ChkClipboard.IsChecked = _settings.MonitorClipboard;
            ChkStartup.IsChecked = _settings.StartWithWindows;
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            _settings.DefaultDownloadFolder = TxtFolder.Text.Trim();
            if (int.TryParse(TxtSegments.Text, out int segs)) _settings.DefaultSegments = Math.Clamp(segs, 1, 16);
            if (int.TryParse(TxtSpeedLimit.Text, out int lim)) _settings.GlobalSpeedLimitKBps = Math.Max(0, lim);
            _settings.UpdateRepoUrl = TxtRepoUrl.Text.Trim();
            _settings.AutoCategorize = ChkAutoCat.IsChecked == true;
            _settings.MonitorClipboard = ChkClipboard.IsChecked == true;
            _settings.StartWithWindows = ChkStartup.IsChecked == true;
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
