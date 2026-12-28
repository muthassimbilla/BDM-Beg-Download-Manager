using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace BDM.Services
{
    public static class BrowserExtensionService
    {
        // Once published to Chrome Web Store / Edge Add-ons, put your real Extension IDs here
        // so Velopack automatically registers them on install (just like IDM).
        public const string ChromeStoreExtensionId = "";
        public const string EdgeStoreExtensionId = "";

        public static string GetBundledExtensionFolder()
        {
            var baseDir = AppContext.BaseDirectory;
            var bundled = Path.Combine(baseDir, "extension");
            return Directory.Exists(bundled) ? bundled : baseDir;
        }

        public static void RegisterStoreExtensions(string? chromeId = null, string? edgeId = null)
        {
            var cId = string.IsNullOrWhiteSpace(chromeId) ? ChromeStoreExtensionId : chromeId.Trim();
            var eId = string.IsNullOrWhiteSpace(edgeId) ? EdgeStoreExtensionId : edgeId.Trim();

            if (!string.IsNullOrWhiteSpace(cId))
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey($@"Software\Google\Chrome\Extensions\{cId}");
                    key?.SetValue("update_url", "https://clients2.google.com/service/update2/crx");
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(eId))
            {
                try
                {
                    using var key = Registry.CurrentUser.CreateSubKey($@"Software\Microsoft\Edge\Extensions\{eId}");
                    key?.SetValue("update_url", "https://edge.microsoft.com/extensionwebstorebase/v1/crx");
                }
                catch { }
            }
        }

        public static void UnregisterStoreExtensions()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(ChromeStoreExtensionId))
                    Registry.CurrentUser.DeleteSubKeyTree($@"Software\Google\Chrome\Extensions\{ChromeStoreExtensionId}", false);
                if (!string.IsNullOrWhiteSpace(EdgeStoreExtensionId))
                    Registry.CurrentUser.DeleteSubKeyTree($@"Software\Microsoft\Edge\Extensions\{EdgeStoreExtensionId}", false);
            }
            catch { }
        }

        public static void OpenLocalExtensionSetup()
        {
            var folder = GetBundledExtensionFolder();
            try
            {
                System.Windows.Clipboard.SetText(folder);
            }
            catch { }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch { }

            // Try opening Chrome extensions page, fallback to Edge
            string[] browsers =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
            };

            foreach (var exe in browsers)
            {
                if (File.Exists(exe))
                {
                    var url = exe.Contains("msedge", StringComparison.OrdinalIgnoreCase)
                        ? "edge://extensions/"
                        : "chrome://extensions/";
                    try
                    {
                        Process.Start(new ProcessStartInfo(exe, url) { UseShellExecute = true });
                        return;
                    }
                    catch { }
                }
            }
        }
    }
}
