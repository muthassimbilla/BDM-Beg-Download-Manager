using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BDM.Services
{
    /// <summary>
    /// Encrypts and decrypts secrets at rest using Windows DPAPI (CurrentUser scope).
    /// Passwords are never written in plain text to settings.json, downloads.json, or error logs.
    /// </summary>
    public static class SecretProtector
    {
        private const string Prefix = "dpapi:";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BDM-BegDownloadManager-DPAPI-v1");
        private static readonly Regex UrlCredsRegex = new(@"(https?|socks5h?)://[^/\s:@]+:[^/\s@]+@", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string Protect(string? plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return "";

            try
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
                byte[] cipherBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
                return Prefix + Convert.ToBase64String(cipherBytes);
            }
            catch
            {
                return "";
            }
        }

        public static string Unprotect(string? protectedText)
        {
            if (string.IsNullOrWhiteSpace(protectedText))
                return "";

            if (!protectedText.StartsWith(Prefix, StringComparison.Ordinal))
                return "";

            try
            {
                byte[] cipherBytes = Convert.FromBase64String(protectedText.Substring(Prefix.Length));
                byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                return "";
            }
        }

        public static string RedactSecrets(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            return UrlCredsRegex.Replace(text, "$1://***:***@");
        }
    }
}
