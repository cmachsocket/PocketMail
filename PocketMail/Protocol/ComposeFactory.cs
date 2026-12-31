using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PocketMail.Protocol
{
    public enum ComposeMode
    {
        New = 0,
        Reply = 1,
        ReplyAll = 2,
        Forward = 3
    }

    public sealed class ComposeArgs
    {
        public ComposeMode Mode { get; set; }
        public MimeMessage Original { get; set; }
        /// <summary>Email address of the account used as sender; empty means the first/default account.</summary>
        public string AccountEmail { get; set; }
    }

    /// <summary>Creates prefilled compose data for replies, reply-all and forwards.</summary>
    public static class ComposeFactory
    {
        public static ComposeRequest Create(ComposeArgs args, string ownEmail, string ownDisplayName)
        {
            var request = new ComposeRequest();
            if (args == null || args.Original == null || args.Mode == ComposeMode.New) return request;

            MimeMessage original = args.Original;
            string originalText = GetPlainText(original);

            if (args.Mode == ComposeMode.Reply || args.Mode == ComposeMode.ReplyAll)
            {
                List<MailAddressInfo> targets = original.ReplyTo.Count > 0 ? original.ReplyTo : original.From;
                if (args.Mode == ComposeMode.Reply)
                {
                    AddUnique(request.To, targets, null);
                }
                else
                {
                    var exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (TextUtil.IsValidEmailAddress(ownEmail)) exclude.Add(ownEmail.Trim());
                    AddUnique(request.To, targets, exclude);
                    if (request.To.Count == 0) AddUnique(request.To, original.To, exclude);
                    AddUnique(request.Cc, original.To, exclude);
                    AddUnique(request.Cc, original.Cc, exclude);
                }

                request.Subject = AddPrefix(original.Subject, "Re: ", new[] { "re", "回复", "答复" });
                request.TextBody = BuildQuotedReply(original, originalText);
                request.InReplyTo = original.MessageId ?? string.Empty;
                request.References = BuildReferences(original);
            }
            else if (args.Mode == ComposeMode.Forward)
            {
                request.Subject = AddPrefix(original.Subject, "Fwd: ", new[] { "fwd", "fw", "转发" });
                request.TextBody = BuildForwardText(original, originalText);
                for (int i = 0; i < original.Attachments.Count; i++)
                {
                    MimeAttachment att = original.Attachments[i];
                    if (att == null) continue;
                    request.Attachments.Add(new MimeAttachment
                    {
                        FileName = att.FileName,
                        ContentType = att.ContentType,
                        Data = att.Data,
                        IsInline = att.IsInline,
                        ContentId = att.ContentId
                    });
                }
            }
            return request;
        }

        public static string BuildReferences(MimeMessage original)
        {
            if (original == null) return string.Empty;
            string refs = ((original.References ?? string.Empty).Trim() + " " + (original.MessageId ?? string.Empty).Trim()).Trim();
            return refs;
        }

        private static string GetPlainText(MimeMessage message)
        {
            string text = message.TextBody;
            if (string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(message.HtmlBody))
                text = TextUtil.HtmlToText(message.HtmlBody);
            text = TextUtil.NormalizeNewlines(text ?? string.Empty, "\r\n");
            return text.TrimEnd('\r', '\n');
        }

        private static void AddUnique(List<MailAddressInfo> destination, IList<MailAddressInfo> source, HashSet<string> exclude)
        {
            if (source == null) return;
            for (int i = 0; i < source.Count; i++)
            {
                MailAddressInfo a = source[i];
                if (a == null || !TextUtil.IsValidEmailAddress(a.Address)) continue;
                string key = a.Address.Trim();
                if (exclude != null)
                {
                    if (exclude.Contains(key)) continue;
                    exclude.Add(key);
                }
                bool duplicate = false;
                for (int k = 0; k < destination.Count; k++)
                {
                    if (string.Equals(destination[k].Address, key, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                }
                if (duplicate) continue;
                destination.Add(new MailAddressInfo(a.DisplayName, key));
            }
        }

        private static string AddPrefix(string subject, string prefix, string[] existingPrefixes)
        {
            string s = (subject ?? string.Empty).Trim();
            for (int i = 0; i < existingPrefixes.Length; i++)
            {
                string p = existingPrefixes[i];
                if (!s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) continue;
                int index = p.Length;
                while (index < s.Length && s[index] == ' ') index++;
                if (index < s.Length && (s[index] == ':' || s[index] == '：')) return s;
            }
            return (prefix + s).Trim();
        }

        private static string BuildQuotedReply(MimeMessage original, string originalText)
        {
            var sb = new StringBuilder();
            sb.Append("\r\n\r\n");
            string from = original.From.Count > 0 ? original.From[0].ToString() : "未知发件人";
            string dateText = original.Date == DateTimeOffset.MinValue
                ? string.Empty
                : original.Date.ToLocalTime().ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
            sb.Append("在 ").Append(dateText).Append("，").Append(from).Append(" 写道：\r\n");
            AppendQuoted(sb, originalText);
            return sb.ToString();
        }

        private static string BuildForwardText(MimeMessage original, string originalText)
        {
            var sb = new StringBuilder();
            sb.Append("\r\n\r\n---------- 转发的邮件 ----------\r\n");
            sb.Append("发件人: ").Append(original.From.Count > 0 ? original.From[0].ToString() : "未知发件人").Append("\r\n");
            string dateText = original.Date == DateTimeOffset.MinValue
                ? string.Empty
                : original.Date.ToLocalTime().ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
            sb.Append("日期: ").Append(dateText).Append("\r\n");
            sb.Append("主题: ").Append(original.Subject ?? string.Empty).Append("\r\n");
            sb.Append("收件人: ").Append(JoinAddresses(original.To)).Append("\r\n");
            if (original.Cc.Count > 0) sb.Append("抄送: ").Append(JoinAddresses(original.Cc)).Append("\r\n");
            sb.Append("\r\n");
            string text = TextUtil.NormalizeNewlines(originalText, "\r\n");
            sb.Append(text).Append("\r\n");
            return sb.ToString();
        }

        private static void AppendQuoted(StringBuilder sb, string text)
        {
            string normalized = TextUtil.NormalizeNewlines(text ?? string.Empty, "\n");
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                sb.Append("> ").Append(lines[i]).Append("\r\n");
            }
        }

        private static string JoinAddresses(IList<MailAddressInfo> addresses)
        {
            if (addresses == null || addresses.Count == 0) return string.Empty;
            var parts = new List<string>();
            for (int i = 0; i < addresses.Count; i++)
            {
                if (addresses[i] != null && addresses[i].Address.Length > 0) parts.Add(addresses[i].ToString());
            }
            return string.Join(", ", parts.ToArray());
        }
    }
}
