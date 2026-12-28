using System;
using System.Threading;
using BDM.Services;
using Velopack;

namespace BDM
{
    public static class Program
    {
        private static Mutex? _singleInstanceMutex;

        [STAThread]
        public static void Main(string[] args)
        {
            VelopackApp.Build()
                .OnAfterInstallFastCallback(_ => BrowserExtensionService.RegisterStoreExtensions())
                .OnBeforeUninstallFastCallback(_ => BrowserExtensionService.UnregisterStoreExtensions())
                .Run();

            _singleInstanceMutex = new Mutex(true, "BDM_SingleInstance_Mutex_v2", out bool isNewInstance);
            if (!isNewInstance)
            {
                try
                {
                    using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
                    client.PostAsync("http://127.0.0.1:47892/api/focus", null).GetAwaiter().GetResult();
                }
                catch { }
                return;
            }

            try
            {
                var app = new App();
                app.InitializeComponent();
                app.Run();
            }
            finally
            {
                _singleInstanceMutex?.ReleaseMutex();
                _singleInstanceMutex?.Dispose();
            }
        }
    }
}
