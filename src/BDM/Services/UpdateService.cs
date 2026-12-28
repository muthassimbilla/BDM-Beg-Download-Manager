using System;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace BDM.Services
{
    public class UpdateService
    {
        public async Task<(bool HasUpdate, string Message)> CheckAndApplyAsync(string repoUrl, Action<int>? onProgress = null)
        {
            if (string.IsNullOrWhiteSpace(repoUrl) || repoUrl.Contains("YOUR_USERNAME"))
                return (false, "Configure your GitHub repo URL in Settings to enable Velopack auto-updates.");

            try
            {
                var mgr = new UpdateManager(new GithubSource(repoUrl, null, false));
                if (!mgr.IsInstalled)
                    return (false, "Running in portable/dev mode. Install via BDM-win-Setup.exe to enable Velopack auto-updates.");

                var info = await mgr.CheckForUpdatesAsync();
                if (info == null)
                    return (false, "You are on the latest version.");

                await mgr.DownloadUpdatesAsync(info, progress => onProgress?.Invoke(progress));
                mgr.ApplyUpdatesAndRestart(info);
                return (true, $"Updating to v{info.TargetFullRelease.Version}...");
            }
            catch (Exception ex)
            {
                return (false, $"Update check failed: {ex.Message}");
            }
        }
    }
}
