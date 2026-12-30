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
        private readonly MediaEngine _media;
        private readonly string? _referrer;
        private readonly string? _cookies;
        private readonly string? _userAgent;
        private CancellationTokenSource? _probeCts;
        private bool _updatingPath = false;

        public DownloadItem? CreatedItem { get; private set; }
        public int AddedPlaylistCount { get; private set; }
        public bool StartImmediately { get; private set; }

        public AddUrlDialog(DownloadEngine engine, AppSettings settings, MediaEngine media, string? prefillUrl = null,
            string? suggestedFileName = null, string? referrer = null, string? cookies = null, string? userAgent = null)
        {
            InitializeComponent();
            _engine = engine;
            _settings = settings;
            _media = media;
            _referrer = referrer;
            _cookies = cookies;
            _userAgent = userAgent;

            // Pre-populate media defaults from Options
            SelectComboByTag(CmbCookiesBrowser, _settings.DefaultCookiesBrowser);
            ChkSubtitles.IsChecked = _settings.DefaultDownloadSubtitles;
            CmbSubLang.Text = string.IsNullOrWhiteSpace(_settings.DefaultSubtitleLanguages) ? "en" : _settings.DefaultSubtitleLanguages;
            CmbSubLang.IsEnabled = ChkSubtitles.IsChecked == true;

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
            ToggleMediaUi(isMedia, initialUrl);

            Loaded += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(TxtUrl.Text))
                    StartBackgroundProbe(TxtUrl.Text.Trim());
            };
            Closed += (_, _) => _probeCts?.Cancel();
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

        private string GetSelectedCookiesBrowser()
            => (CmbCookiesBrowser.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "None";

        private void ChkSubtitles_Changed(object sender, RoutedEventArgs e)
        {
            if (CmbSubLang != null)
                CmbSubLang.IsEnabled = ChkSubtitles.IsChecked == true;
        }

        private void ToggleMediaUi(bool isMedia, string url)
        {
            MediaOptionsPanel.Visibility = isMedia ? Visibility.Visible : Visibility.Collapsed;
            DirectAuthPanel.Visibility = isMedia ? Visibility.Collapsed : Visibility.Visible;

            bool isPlaylist = isMedia && MediaEngine.IsPlaylistUrl(url);
            PlaylistPanel.Visibility = isPlaylist ? Visibility.Visible : Visibility.Collapsed;
            if (!isPlaylist) RdoSingleVideo.IsChecked = true;

            if (isMedia)
            {
                LblFileType.Text = isPlaylist ? "Video / Playlist" : "Online Video";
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
            ToggleMediaUi(isMedia, url);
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
                ToggleMediaUi(true, url);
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
                var probe = await _engine.ProbeUrlAsync(url, _referrer, _cookies, _userAgent,
                    TxtAuthUser.Text.Trim(), PwdAuthPass.Password, ct);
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

        private async Task CreateAsync(bool startNow)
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
            string cookiesBrowser = GetSelectedCookiesBrowser();
            bool downloadSubs = ChkSubtitles.IsChecked == true;
            string subLangs = string.IsNullOrWhiteSpace(CmbSubLang.Text) ? "en" : CmbSubLang.Text.Trim();
            string description = TxtDescription.Text.Trim();

            bool isWholePlaylist = PlaylistPanel.Visibility == Visibility.Visible && RdoWholePlaylist.IsChecked == true;

            if (isWholePlaylist)
            {
                BtnStart.IsEnabled = false;
                BtnQueue.IsEnabled = false;
                LblFileSize.Text = "Fetching playlist...";
                LblResumeInfo.Text = "Enumerating entries via yt-dlp";

                try
                {
                    const int maxPlaylistEntries = 500;
                    var entries = await _media.EnumeratePlaylistAsync(url, _settings, cookiesBrowser, maxPlaylistEntries);
                    if (entries.Count == 0)
                    {
                        MessageBox.Show("No videos were found in this playlist.", "Playlist Empty", MessageBoxButton.OK, MessageBoxImage.Warning);
                        BtnStart.IsEnabled = true;
                        BtnQueue.IsEnabled = true;
                        LblFileSize.Text = "YouTube / Media";
                        return;
                    }

                    string capNote = entries.Count >= maxPlaylistEntries
                        ? $" (capped at first {maxPlaylistEntries} entries)"
                        : "";
                    var confirm = MessageBox.Show(
                        $"Found {entries.Count} videos in this playlist{capNote}.\n\nAdd all {entries.Count} videos as individual items to the queue?",
                        "Whole Playlist Download",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (confirm != MessageBoxResult.Yes)
                    {
                        BtnStart.IsEnabled = true;
                        BtnQueue.IsEnabled = true;
                        LblFileSize.Text = "YouTube / Media";
                        return;
                    }

                    string ext = string.Equals(quality, "mp3", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".mp4";
                    foreach (var entry in entries)
                    {
                        _engine.AddDownload(
                            url: entry.Url,
                            customFileName: entry.Title + ext,
                            customFolder: folder,
                            segments: _settings.DefaultSegments,
                            referrer: url,
                            cookies: _cookies,
                            userAgent: _userAgent,
                            startImmediately: false,
                            customCategory: category,
                            description: string.IsNullOrWhiteSpace(description) ? "Playlist item" : description,
                            mediaQuality: quality,
                            cookiesBrowser: cookiesBrowser,
                            downloadSubtitles: downloadSubs,
                            subtitleLanguages: subLangs);
                    }

                    AddedPlaylistCount = entries.Count;
                    if (startNow)
                        _engine.TryStartNextQueued();

                    MessageBox.Show($"Added {entries.Count} videos from the playlist to the queue.", "Playlist Added", MessageBoxButton.OK, MessageBoxImage.Information);
                    DialogResult = true;
                    Close();
                    return;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to read playlist: {ex.Message}", "Playlist Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    BtnStart.IsEnabled = true;
                    BtnQueue.IsEnabled = true;
                    LblFileSize.Text = "Error";
                    LblResumeInfo.Text = ex.Message;
                    return;
                }
            }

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
                description: description,
                mediaQuality: quality,
                cookiesBrowser: cookiesBrowser,
                downloadSubtitles: downloadSubs,
                subtitleLanguages: subLangs,
                authUsername: TxtAuthUser.Text.Trim(),
                authPasswordPlain: PwdAuthPass.Password);

            StartImmediately = startNow;
            DialogResult = true;
            Close();
        }

        private async void BtnStart_Click(object sender, RoutedEventArgs e) => await CreateAsync(true);
        private async void BtnQueue_Click(object sender, RoutedEventArgs e) => await CreateAsync(false);
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
