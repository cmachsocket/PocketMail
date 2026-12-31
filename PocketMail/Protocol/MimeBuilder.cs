using System;
using System.Collections.Generic;
using System.Text;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Builds RFC 5322 / MIME messages for new mail, replies, forwards and drafts.
    /// The produced bytes are 7-bit clean, use CRLF line endings and end with CRLF.
    /// </summary>
    public static class MimeBuilder
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static byte[] Build(ComposeRequest request, string fromEmail, string fromName, bool includeBcc = false)
        {
            if (request == null) throw new ArgumentNullException("request");

            string fromAddress = (fromEmail ?? string.Empty).Trim();
            if (!TextUtil.IsValidEmailAddress(fromAddress) || !TextUtil.IsAscii(fromAddress))
                throw new MailException("发件人邮箱地址无效，请检查账户设置。");

            var sb = new StringBuilder(2048);

            AppendHeader(sb, "From", FormatAddress(new MailAddressInfo(fromName ?? string.Empty, fromAddress)));
            AppendHeader(sb, "To", FormatAddressList(request.To));
            if (request.Cc != null && request.Cc.Count > 0) AppendHeader(sb, "Cc", FormatAddressList(request.Cc));
            if (includeBcc && request.Bcc != null && request.Bcc.Count > 0) AppendHeader(sb, "Bcc", FormatAddressList(request.Bcc));
            AppendHeader(sb, "Subject", TextUtil.EncodeHeaderText(request.Subject ?? string.Empty));
            AppendHeader(sb, "Date", TextUtil.FormatRfc2822Date(DateTimeOffset.Now));

            string domain = fromAddress.Substring(fromAddress.LastIndexOf('@') + 1);
            if (!TextUtil.IsAscii(domain) || domain.Length == 0) domain = "localhost";
            AppendHeader(sb, "Message-ID", "<" + Guid.NewGuid().ToString("N") + "@" + domain + ">");

            if (!string.IsNullOrWhiteSpace(request.InReplyTo))
                AppendHeader(sb, "In-Reply-To", CleanHeaderToken(request.InReplyTo));
            if (!string.IsNullOrWhiteSpace(request.References))
                AppendHeader(sb, "References", CleanHeaderToken(request.References));
            AppendHeader(sb, "MIME-Version", "1.0");
            AppendHeader(sb, "X-Mailer", "PocketMail 1.0");

            string bodyText = TextUtil.NormalizeNewlines(request.TextBody ?? string.Empty, "\r\n");
            byte[] bodyBytes = Utf8.GetBytes(bodyText);

            var attachments = new List<MimeAttachment>();
            if (request.Attachments != null)
            {
                for (int i = 0; i < request.Attachments.Count; i++)
                {
                    if (request.Attachments[i] != null) attachments.Add(request.Attachments[i]);
                }
            }

            if (attachments.Count == 0)
            {
                AppendHeader(sb, "Content-Type", "text/plain; charset=utf-8");
                AppendHeader(sb, "Content-Transfer-Encoding", "base64");
                sb.Append("\r\n");
                AppendBase64(sb, bodyBytes);
            }
            else
            {
                string boundary = "----=_PocketMail_" + Guid.NewGuid().ToString("N");
                AppendHeader(sb, "Content-Type", "multipart/mixed; boundary=\"" + boundary + "\"");
                sb.Append("\r\n");

                sb.Append("--").Append(boundary).Append("\r\n");
                sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
                sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
                AppendBase64(sb, bodyBytes);
                sb.Append("\r\n");

                for (int i = 0; i < attachments.Count; i++)
                {
                    MimeAttachment attachment = attachments[i];
                    string fileName = SanitizeFileName(attachment.FileName);
                    if (fileName.Length == 0) fileName = "附件";
                    string contentType = NormalizeContentType(attachment.ContentType, fileName);
                    string asciiName = MakeAsciiFileName(fileName);
                    string extendedName = TextUtil.EncodeRfc2231(fileName);

                    sb.Append("--").Append(boundary).Append("\r\n");
                    sb.Append("Content-Type: ").Append(contentType).Append("; name=\"").Append(asciiName)
                      .Append("\"; name*=").Append(extendedName).Append("\r\n");
                    sb.Append("Content-Disposition: attachment; filename=\"").Append(asciiName)
                      .Append("\"; filename*=").Append(extendedName).Append("\r\n");
                    sb.Append("Content-Transfer-Encoding: base64\r\n\r\n");
                    AppendBase64(sb, attachment.Data ?? new byte[0]);
                    sb.Append("\r\n");
                }

                sb.Append("--").Append(boundary).Append("--\r\n");
            }

            // Everything appended above is 7-bit ASCII (Base64, RFC 2047 words, RFC 2231 values).
            return Latin1.GetBytes(sb.ToString());
        }

        private static void AppendHeader(StringBuilder sb, string name, string value)
        {
            sb.Append(name).Append(": ").Append(value ?? string.Empty).Append("\r\n");
        }

        /// <summary>Formats one address for a header (RFC 2047 display name, ASCII names are quoted).</summary>
        public static string FormatAddress(MailAddressInfo address)
        {
            if (address == null) return string.Empty;
            string addr = (address.Address ?? string.Empty).Trim();
            if (addr.Length == 0) return string.Empty;
            string name = TextUtil.StripCrLf(address.DisplayName ?? string.Empty).Trim();
            if (name.Length == 0 || string.Equals(name, addr, StringComparison.OrdinalIgnoreCase)) return addr;
            if (TextUtil.IsPlainAscii(name) && name.IndexOf("=?", StringComparison.Ordinal) < 0)
            {
                return "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\" <" + addr + ">";
            }
            return TextUtil.EncodeHeaderText(name) + " <" + addr + ">";
        }

        private static string FormatAddressList(IList<MailAddressInfo> addresses)
        {
            var items = new List<string>();
            if (addresses != null)
            {
                for (int i = 0; i < addresses.Count; i++)
                {
                    MailAddressInfo a = addresses[i];
                    if (a == null) continue;
                    if (!TextUtil.IsValidEmailAddress(a.Address) || !TextUtil.IsAscii(a.Address)) continue;
                    string formatted = FormatAddress(a);
                    if (formatted.Length > 0) items.Add(formatted);
                }
            }
            return string.Join(",\r\n ", items.ToArray());
        }

        private static void AppendBase64(StringBuilder sb, byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                sb.Append("\r\n");
                return;
            }
            string b64 = Convert.ToBase64String(data);
            for (int i = 0; i < b64.Length; i += 76)
            {
                sb.Append(b64, i, Math.Min(76, b64.Length - i)).Append("\r\n");
            }
        }

        private static string CleanHeaderToken(string value)
        {
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c >= 0x20 && c <= 0x7E) sb.Append(c == '\t' ? ' ' : c);
                else if (c == '\t') sb.Append(' ');
            }
            return sb.ToString().Trim();
        }

        private static string SanitizeFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return string.Empty;
            string s = TextUtil.StripCrLf(fileName).Trim().Trim('"');
            int slash = s.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) s = s.Substring(slash + 1);
            s = s.Trim();
            if (s.Length > 180) s = s.Substring(0, 180);
            return s;
        }

        private static string MakeAsciiFileName(string fileName)
        {
            var sb = new StringBuilder(fileName.Length);
            for (int i = 0; i < fileName.Length; i++)
            {
                char c = fileName[i];
                if (c >= 0x20 && c <= 0x7E && c != '"' && c != '\\' && c != ';') sb.Append(c);
                else sb.Append('_');
            }
            string result = sb.ToString().Trim();
            if (result.Length == 0 || result.Trim('_', '.').Length == 0) result = "attachment" + result;
            return result;
        }

        private static string NormalizeContentType(string contentType, string fileName)
        {
            string type = (contentType ?? string.Empty).Trim();
            int semi = type.IndexOf(';');
            if (semi >= 0) type = type.Substring(0, semi).Trim();
            type = type.ToLowerInvariant();
            if (IsValidContentType(type)) return type;
            return TextUtil.GuessContentType(fileName);
        }

        private static bool IsValidContentType(string type)
        {
            int slash = type.IndexOf('/');
            if (slash <= 0 || slash != type.LastIndexOf('/') || slash == type.Length - 1) return false;
            for (int i = 0; i < type.Length; i++)
            {
                char c = type[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '/' || c == '-' || c == '+' || c == '.' || c == '_';
                if (!ok) return false;
            }
            return true;
        }
    }
}
