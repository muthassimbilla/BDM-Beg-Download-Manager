using System;
using System.Diagnostics;
using System.Windows;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class RefreshLinkDialog : Window
    {
        private readonly DownloadItem _item;
        private readonly DownloadEngine _engine;

        public RefreshLinkDialog(DownloadItem item, DownloadEngine engine)
        {
            InitializeComponent();
            _item = item;
            _engine = engine;
            TxtNewUrl.Text = _item.Url;
            TxtCookies.Text = _item.Cookies ?? "";
        }

        private void BtnOpenPage_Click(object sender, RoutedEventArgs e)
        {
            var page = !string.IsNullOrWhiteSpace(_item.Referrer) ? _item.Referrer : _item.Url;
            if (Uri.TryCreate(page, UriKind.Absolute, out _))
                Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }

        private void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            var url = TxtNewUrl.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                MessageBox.Show("Please enter a valid URL.", "Invalid URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _engine.RefreshDownloadAddress(_item, url, TxtCookies.Text.Trim());
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
