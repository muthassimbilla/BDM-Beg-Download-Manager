using System;
using System.Windows;
using BDM.Models;
using BDM.Services;
using BDM.Views;

namespace BDM
{
    public partial class App : Application
    {
        public static AppSettings Settings { get; private set; } = new AppSettings();
        public static DownloadStore Store { get; private set; } = new DownloadStore();
        public static MediaEngine Media { get; private set; } = null!;
        public static DownloadEngine Engine { get; private set; } = null!;
        public static SchedulerService Scheduler { get; private set; } = null!;
        public static LocalBridgeServer Bridge { get; private set; } = null!;
        public static TrayService Tray { get; private set; } = null!;
        public static MainWindow MainWin { get; private set; } = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            Settings = Store.LoadSettings();
            ApplyTheme(Settings.IsDarkMode);

            Media = new MediaEngine();
            Engine = new DownloadEngine(Store, Settings, Media);
            Scheduler = new SchedulerService(Engine, Settings);
            MainWin = new MainWindow(Engine, Settings, Scheduler, Media);
            MainWindow = MainWin;

            Bridge = new LocalBridgeServer(Settings.BridgePort);
            Bridge.DownloadRequested += req => Dispatcher.BeginInvoke(() => MainWin.HandleExternalDownload(req));
            Bridge.BatchDownloadRequested += req => Dispatcher.BeginInvoke(() => MainWin.HandleExternalBatchDownload(req));
            Bridge.FocusRequested += () => Dispatcher.BeginInvoke(() => MainWin.BringToFront());
            Bridge.Start();

            Scheduler.Start();

            Tray = new TrayService(
                onShow: () => Dispatcher.BeginInvoke(() => MainWin.BringToFront()),
                onAddUrl: () => Dispatcher.BeginInvoke(() => MainWin.OpenAddUrlDialog()),
                onPauseAll: () => Engine.PauseAll(),
                onExit: () => Dispatcher.BeginInvoke(ShutdownApplication)
            );

            MainWin.Show();
        }

        public static void ApplyTheme(bool dark)
        {
            var merged = Current.Resources.MergedDictionaries;
            if (merged.Count > 0)
            {
                merged[0] = new ResourceDictionary
                {
                    Source = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative)
                };
            }
        }

        public void ShutdownApplication()
        {
            try { Scheduler.Dispose(); } catch { }
            try { Engine.PauseAll(); } catch { }
            try { Engine.SaveState(synchronous: true); } catch { }
            try { Store.SaveSettings(Settings); } catch { }
            try { Bridge.Dispose(); } catch { }
            try { Tray.Dispose(); } catch { }
            Shutdown();
        }
    }
}
