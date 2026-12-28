using System;
using System.Windows;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class AddUrlDialog : Window
    {
        private readonly DownloadEngine _engine;
        private readonly AppSettings _settings;
        public DownloadItem? CreatedItem { get; private set; }

        public AddUrlDialog(DownloadEngine engine, AppSettings settings, string? prefillUrl = null)
        {
            InitializeComponent();
            _engine = engine;
            _settings = settings;
            TxtFolder.Text = _settings.DefaultDownloadFolder;
            TxtSegments.Text = _settings.DefaultSegments.ToString();

            if (!string.IsNullOrWhiteSpace(prefillUrl))
                TxtUrl.Text = prefillUrl;
            else
            {
                try
                {
                    var clip = Clipboard.GetText().Trim();
                    if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        TxtUrl.Text = clip;
                }
                catch { }
            }
        }

        private async void BtnProbe_Click(object sender, RoutedEventArgs e)
        {
            var url = TxtUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return;
            if (MediaEngine.IsMediaPlatformOrStream(url))
            {
                LblProbeInfo.Text = "Media Stream / Video Platform detected — will use yt-dlp + FFmpeg muxer.";
                return;
            }
            LblProbeInfo.Text = "Checking server...";
            var probe = await _engine.ProbeUrlAsync(url);
            if (string.IsNullOrWhiteSpace(TxtFileName.Text))
                TxtFileName.Text = probe.FileName;
            LblProbeInfo.Text = $"Size: {DownloadItem.FormatBytes(probe.ContentLength)}  •  Resume: {(probe.SupportsRange ? "Supported" : "Single-stream")}";
        }

        private void Create(bool startNow)
        {
            var url = TxtUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                MessageBox.Show("Please enter a valid HTTP/HTTPS URL.", "Invalid URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            int segs = int.TryParse(TxtSegments.Text, out int parsed) ? Math.Clamp(parsed, 1, 16) : _settings.DefaultSegments;
            CreatedItem = _engine.AddDownload(url, TxtFileName.Text.Trim(), TxtFolder.Text.Trim(), segs, startImmediately: startNow);
            DialogResult = true;
            Close();
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e) => Create(true);
        private void BtnQueue_Click(object sender, RoutedEventArgs e) => Create(false);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
