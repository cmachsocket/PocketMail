using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using PocketMail.Protocol;

namespace PocketMail.Common
{
    /// <summary>Small formatting helpers shared by the pages.</summary>
    public static class UiFormat
    {
        /// <summary>First text element (Chinese character, letter, emoji, ...) used for the avatar circle.</summary>
        public static string InitialOf(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            string trimmed = name.Trim();
            try
            {
                string element = StringInfo.GetNextTextElement(trimmed);
                if (!string.IsNullOrEmpty(element)) return element.Length > 2 ? element.Substring(0, 1) : element;
            }
            catch
            {
                // fall through
            }
            return trimmed.Substring(0, 1);
        }

        public static string FileSize(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.##", CultureInfo.InvariantCulture) + " MB";
            return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        public static string JoinAddresses(IList<MailAddressInfo> addresses)
        {
            if (addresses == null || addresses.Count == 0) return string.Empty;
            var parts = new List<string>();
            for (int i = 0; i < addresses.Count; i++)
            {
                MailAddressInfo address = addresses[i];
                if (address == null) continue;
                if (string.IsNullOrEmpty(address.Address) && string.IsNullOrEmpty(address.DisplayName)) continue;
                parts.Add(address.ToString());
            }
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>Removes characters that are not allowed in Windows file names and guarantees a non-empty name.</summary>
        public static string SafeFileName(string fileName, string fallback)
        {
            if (string.IsNullOrWhiteSpace(fileName)) fileName = fallback;
            string trimmed = fileName.Trim();
            int slash = trimmed.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) trimmed = trimmed.Substring(slash + 1);
            var sb = new StringBuilder(trimmed.Length);
            char[] invalid = { '<', '>', ':', '"', '|', '?', '*', '/', '\\' };
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c < 0x20 || Array.IndexOf(invalid, c) >= 0) sb.Append('_');
                else sb.Append(c);
            }
            string result = sb.ToString().Trim().TrimEnd('.');
            if (result.Length == 0) result = fallback;
            if (result.Length > 120) result = result.Substring(0, 120);
            return result;
        }

        /// <summary>Returns a lower-case file extension starting with '.', or ".bin".</summary>
        public static string GetExtension(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return ".bin";
            int dot = fileName.LastIndexOf('.');
            if (dot < 0 || dot == fileName.Length - 1) return ".bin";
            string ext = fileName.Substring(dot).ToLowerInvariant();
            if (ext.Length > 12) return ".bin";
            for (int i = 1; i < ext.Length; i++)
            {
                char c = ext[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))) return ".bin";
            }
            return ext;
        }
    }
}
