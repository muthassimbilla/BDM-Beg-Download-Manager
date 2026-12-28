using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BDM.Services
{
    public class TrayService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;

        public TrayService(Action onShow, Action onAddUrl, Action onPauseAll, Action onExit)
        {
            Icon appIcon = LoadAppIcon();

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open BDM", null, (_, _) => onShow());
            menu.Items.Add("Add New URL...", null, (_, _) => onAddUrl());
            menu.Items.Add("Pause All Downloads", null, (_, _) => onPauseAll());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => onExit());

            _notifyIcon = new NotifyIcon
            {
                Icon = appIcon,
                Text = "BDM — Beg Download Manager",
                Visible = true,
                ContextMenuStrip = menu
            };
            _notifyIcon.DoubleClick += (_, _) => onShow();
        }

        private static Icon LoadAppIcon()
        {
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/icon.ico", UriKind.Absolute);
                var streamInfo = System.Windows.Application.GetResourceStream(uri);
                if (streamInfo != null)
                    return new Icon(streamInfo.Stream);
            }
            catch { }

            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    return Icon.ExtractAssociatedIcon(exePath) ?? SystemIcons.Application;
            }
            catch { }

            return SystemIcons.Application;
        }

        public void ShowNotification(string title, string message)
        {
            try { _notifyIcon.ShowBalloonTip(3000, title, message, ToolTipIcon.Info); } catch { }
        }

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }
}
