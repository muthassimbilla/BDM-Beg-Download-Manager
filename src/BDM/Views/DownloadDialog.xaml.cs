using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BDM.Models;
using BDM.Services;

namespace BDM.Views
{
    public partial class DownloadDialog : Window
    {
        private readonly DownloadItem _item;
        private readonly DownloadEngine _engine;
        private readonly DispatcherTimer _graphTimer;
        private readonly Queue<double> _speedHistory = new();
        private const int MaxPoints = 50;

        public DownloadDialog(DownloadItem item, DownloadEngine engine)
        {
            InitializeComponent();
            _item = item;
            _engine = engine;
            DataContext = _item;
            Title = $"{_item.FileName} - BDM";

            _graphTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _graphTimer.Tick += (_, _) => UpdateGraph();
            _graphTimer.Start();
            Closed += (_, _) => _graphTimer.Stop();
        }

        private void UpdateGraph()
        {
            _speedHistory.Enqueue(_item.SpeedBytesPerSec);
            while (_speedHistory.Count > MaxPoints) _speedHistory.Dequeue();

            double w = SpeedCanvas.ActualWidth;
            double h = SpeedCanvas.ActualHeight;
            if (w <= 10 || h <= 10) return;

            double max = Math.Max(1024.0, _speedHistory.Max());
            var pts = new PointCollection();
            int i = 0;
            foreach (var v in _speedHistory)
            {
                double x = (i / (double)(MaxPoints - 1)) * w;
                double y = h - (v / max) * (h - 6) - 3;
                pts.Add(new Point(x, y));
                i++;
            }
            SpeedLine.Points = pts;
        }

        private void BtnPause_Click(object sender, RoutedEventArgs e) => _engine.Pause(_item);
        private void BtnResume_Click(object sender, RoutedEventArgs e) => _ = _engine.StartOrResumeAsync(_item);
        private void BtnHide_Click(object sender, RoutedEventArgs e) => Close();
    }
}
