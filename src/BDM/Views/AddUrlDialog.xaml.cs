using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class AddUrlDialog : Window
    {
        private readonly DownloadEngine _engine;
        private readonly AppSettings _settings;
        private readonly string? _referrer;
        private readonly string? _cookies;
        private readonly string? _userAgent;
        private CancellationTokenSource? _probeCts;
        private bool _updatingPath = false;

        public DownloadItem? CreatedItem { get; private set; }
        public bool StartImmediately { get; private set; }

        public AddUrlDialog(DownloadEngine engine, AppSettings settings, string? prefillUrl = null,
            string? suggestedFileName = null, string? referrer = null, string? cookies = null, string? userAgent = null)
        {
            InitializeComponent();
            _engine = engine;
            _settings = settings;
            _referrer = referrer;
            _cookies = cookies;
            _userAgent = userAgent;

            string initialUrl = prefillUrl ?? "";
            if (string.IsNullOrWhiteSpace(initialUrl))
            {
                try
                {
                    var clip = Clipboard.GetText().Trim();
                    if (clip.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        clip.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        initialUrl = clip;
                }
                catch { }
            }

            TxtUrl.Text = initialUrl;

            string fileName = !string.IsNullOrWhiteSpace(suggestedFileName)
                ? suggestedFileName
                : (!string.IsNullOrWhiteSpace(initialUrl) ? DownloadEngine.ExtractFileNameFromUrl(initialUrl) : "download.bin");

            bool isMedia = MediaEngine.IsMediaPlatformOrStream(initialUrl);
            string cat = isMedia ? "Videos" : DownloadItem.DetectCategory(fileName);
            SelectCategory(cat);
            UpdateSaveAsPath(cat, isMedia ? "video.mp4" : fileName);
            ToggleMediaUi(isMedia);

            Loaded += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(TxtUrl.Text))
                    StartBackgroundProbe(TxtUrl.Text.Trim());
            };
            Closed += (_, _) => _probeCts?.Cancel();
        }

        private void SelectCategory(string category)
        {
            foreach (ComboBoxItem item in CmbCategory.Items)
            {
                if (string.Equals(item.Content?.ToString(), category, StringComparison.OrdinalIgnoreCase))
                {
                    CmbCategory.SelectedItem = item;
                    return;
                }
            }
            CmbCategory.SelectedIndex = 0;
        }

        private string GetSelectedCategory()
            => (CmbCategory.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "General";

        private string GetSelectedQuality()
            => (CmbQuality.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "best";

        private void ToggleMediaUi(bool isMedia)
        {
            var vis = isMedia ? Visibility.Visible : Visibility.Collapsed;
            LblQuality.Visibility = vis;
            CmbQuality.Visibility = vis;
            if (isMedia)
            {
                LblFileType.Text = "Online Video";
                LblFileSize.Text = "YouTube / Media";
                LblResumeInfo.Text = "yt-dlp + FFmpeg";
            }
        }

        private void UpdateSaveAsPath(string category, string fileName)
        {
            _updatingPath = true;
            try
            {
                string folder = _settings.AutoCategorize
                    ? Path.Combine(_settings.DefaultDownloadFolder, category)
                    : _settings.DefaultDownloadFolder;
                TxtSaveAs.Text = Path.Combine(folder, fileName);
            }
            finally
            {
                _updatingPath = false;
            }
        }

        private void TxtUrl_TextChanged(object sender, TextChangedEventArgs e)
        {
            var url = TxtUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return;
            bool isMedia = MediaEngine.IsMediaPlatformOrStream(url);
            ToggleMediaUi(isMedia);
            if (isMedia)
            {
                SelectCategory(GetSelectedQuality() == "mp3" ? "Audio" : "Videos");
                return;
            }
            StartBackgroundProbe(url);
        }

        private async void StartBackgroundProbe(string url)
        {
            if (MediaEngine.IsMediaPlatformOrStream(url))
            {
                ToggleMediaUi(true);
                return;
            }

            _probeCts?.Cancel();
            _probeCts = new CancellationTokenSource();
            var ct = _probeCts.Token;

            LblFileType.Text = "Direct File";
            LblFileSize.Text = "Checking...";
            LblResumeInfo.Text = "";

            try
            {
                await Task.Delay(350, ct);
                var probe = await _engine.ProbeUrlAsync(url, _referrer, _cookies, _userAgent, ct);
                if (ct.IsCancellationRequested) return;

                if (!string.IsNullOrWhiteSpace(probe.ErrorMessage))
                {
                    LblFileSize.Text = "Error";
                    LblResumeInfo.Text = probe.ErrorMessage;
                    return;
                }

                var cat = DownloadItem.DetectCategory(probe.FileName);
                SelectCategory(cat);
                UpdateSaveAsPath(cat, probe.FileName);
                LblFileSize.Text = probe.ContentLength > 0 ? DownloadItem.FormatBytes(probe.ContentLength) : "Unknown size";
                LblResumeInfo.Text = probe.SupportsRange ? "Resume: Yes" : "Resume: No";
            }
            catch { }
        }

        private void CmbCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingPath || !IsLoaded) return;
            var currentFile = Path.GetFileName(TxtSaveAs.Text);
            if (string.IsNullOrWhiteSpace(currentFile)) currentFile = "download.bin";
            UpdateSaveAsPath(GetSelectedCategory(), currentFile);
        }

        private void CmbQuality_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            bool isMp3 = GetSelectedQuality() == "mp3";
            string cat = isMp3 ? "Audio" : "Videos";
            SelectCategory(cat);
            UpdateSaveAsPath(cat, isMp3 ? "audio.mp3" : "video.mp4");
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                FileName = Path.GetFileName(TxtSaveAs.Text),
                InitialDirectory = Directory.Exists(Path.GetDirectoryName(TxtSaveAs.Text))
                    ? Path.GetDirectoryName(TxtSaveAs.Text)
                    : _settings.DefaultDownloadFolder
            };
            if (dlg.ShowDialog() == true)
                TxtSaveAs.Text = dlg.FileName;
        }

        private void Create(bool startNow)
        {
            var url = TxtUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                MessageBox.Show("Please enter a valid HTTP/HTTPS URL.", "Invalid URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string saveAs = TxtSaveAs.Text.Trim();
            string? folder = Path.GetDirectoryName(saveAs);
            string? fileName = Path.GetFileName(saveAs);
            string category = GetSelectedCategory();
            string quality = GetSelectedQuality();

            CreatedItem = _engine.AddDownload(
                url: url,
                customFileName: fileName,
                customFolder: folder,
                segments: _settings.DefaultSegments,
                referrer: _referrer,
                cookies: _cookies,
                userAgent: _userAgent,
                startImmediately: startNow,
                customCategory: category,
                description: TxtDescription.Text.Trim(),
                mediaQuality: quality);

            StartImmediately = startNow;
            DialogResult = true;
            Close();
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e) => Create(true);
        private void BtnQueue_Click(object sender, RoutedEventArgs e) => Create(false);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
