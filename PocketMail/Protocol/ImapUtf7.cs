using System;
using System.IO;
using System.Text;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Modified UTF-7 (RFC 3501 section 5.1.3) used for IMAP mailbox names.
    /// Printable ASCII except '&amp;' is kept; other characters are encoded as
    /// UTF-16BE in modified BASE64, wrapped in '&amp;' ... '-'.
    /// </summary>
    public static class ImapUtf7
    {
        public static string Encode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length + 8);
            var pending = new MemoryStream();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 0x20 && c <= 0x7E)
                {
                    FlushPending(sb, pending);
                    if (c == '&') sb.Append("&-");
                    else sb.Append(c);
                }
                else
                {
                    pending.WriteByte((byte)(c >> 8));
                    pending.WriteByte((byte)(c & 0xFF));
                }
            }
            FlushPending(sb, pending);
            return sb.ToString();
        }

        public static string Decode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (c != '&')
                {
                    sb.Append(c);
                    i++;
                    continue;
                }
                int dash = text.IndexOf('-', i + 1);
                if (dash < 0)
                {
                    sb.Append('&');
                    i++;
                    continue;
                }
                if (dash == i + 1)
                {
                    sb.Append('&');
                    i = dash + 1;
                    continue;
                }
                string b64 = text.Substring(i + 1, dash - i - 1).Replace(',', '/');
                int rem = b64.Length % 4;
                if (rem == 1)
                {
                    sb.Append('&');
                    i++;
                    continue;
                }
                if (rem > 0) b64 = b64.PadRight(b64.Length + (4 - rem), '=');
                try
                {
                    byte[] bytes = Convert.FromBase64String(b64);
                    sb.Append(Encoding.BigEndianUnicode.GetString(bytes, 0, bytes.Length));
                }
                catch (FormatException)
                {
                    sb.Append(text, i, dash - i + 1);
                }
                i = dash + 1;
            }
            return sb.ToString();
        }

        private static void FlushPending(StringBuilder sb, MemoryStream pending)
        {
            if (pending.Length == 0) return;
            string b64 = Convert.ToBase64String(pending.ToArray()).Replace('/', ',').TrimEnd('=');
            sb.Append('&').Append(b64).Append('-');
            pending.SetLength(0);
        }
    }
}
