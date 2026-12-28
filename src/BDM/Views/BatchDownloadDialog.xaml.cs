using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class BatchDownloadDialog : Window
    {
        private readonly DownloadEngine _engine;
        private readonly AppSettings _settings;
        private static readonly Regex RangePattern = new(@"\[(\d+)-(\d+)\]", RegexOptions.Compiled);

        public BatchDownloadDialog(DownloadEngine engine, AppSettings settings)
        {
            InitializeComponent();
            _engine = engine;
            _settings = settings;
        }

        private void BtnAddAll_Click(object sender, RoutedEventArgs e)
        {
            var lines = TxtUrls.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var urls = new List<string>();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                var m = RangePattern.Match(line);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int start) && int.TryParse(m.Groups[2].Value, out int end) && end >= start && (end - start) <= 200)
                {
                    int pad = m.Groups[1].Value.Length;
                    for (int i = start; i <= end; i++)
                        urls.Add(RangePattern.Replace(line, i.ToString().PadLeft(pad, '0'), 1));
                }
                else if (Uri.TryCreate(line, UriKind.Absolute, out _))
                {
                    urls.Add(line);
                }
            }

            if (urls.Count == 0)
            {
                MessageBox.Show("No valid URLs found.", "Batch Download", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool startNow = ChkStartNow.IsChecked == true;
            foreach (var u in urls)
                _engine.AddDownload(u, null, null, _settings.DefaultSegments, startImmediately: false);

            if (startNow)
                _engine.TryStartNextQueued();

            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
