using System;
using System.Collections.Generic;
using System.Text;

namespace PocketMail.Protocol
{
    /// <summary>A single mailbox address with optional display name.</summary>
    public sealed class MailAddressInfo
    {
        public string DisplayName { get; set; }
        public string Address { get; set; }

        public MailAddressInfo()
        {
            DisplayName = string.Empty;
            Address = string.Empty;
        }

        public MailAddressInfo(string address) : this(string.Empty, address) { }

        public MailAddressInfo(string displayName, string address)
        {
            DisplayName = displayName ?? string.Empty;
            Address = address ?? string.Empty;
        }

        public string Display
        {
            get { return string.IsNullOrEmpty(DisplayName) ? Address : DisplayName; }
        }

        public override string ToString()
        {
            if (string.IsNullOrEmpty(DisplayName)) return Address ?? string.Empty;
            if (string.IsNullOrEmpty(Address)) return DisplayName;
            string name = DisplayName;
            if (name.IndexOfAny(new[] { ',', ';', '<', '>', '@', ':', '"', '(', ')' }) >= 0)
                name = "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            return name + " <" + Address + ">";
        }
    }

    /// <summary>An attachment (or inline resource) extracted from a MIME entity.</summary>
    public sealed class MimeAttachment
    {
        public string FileName { get; set; }
        public string ContentType { get; set; }
        public byte[] Data { get; set; }
        public bool IsInline { get; set; }
        public string ContentId { get; set; }

        public long Size
        {
            get { return Data == null ? 0L : (long)Data.Length; }
        }
    }

    /// <summary>A fully parsed RFC 822 / MIME message.</summary>
    public sealed class MimeMessage
    {
        public string Subject { get; set; }
        public List<MailAddressInfo> From { get; private set; }
        public List<MailAddressInfo> To { get; private set; }
        public List<MailAddressInfo> Cc { get; private set; }
        public List<MailAddressInfo> Bcc { get; private set; }
        public List<MailAddressInfo> ReplyTo { get; private set; }
        public DateTimeOffset Date { get; set; }
        public string MessageId { get; set; }
        public string InReplyTo { get; set; }
        public string References { get; set; }
        /// <summary>Decoded text/plain body (CRLF line endings) or null.</summary>
        public string TextBody { get; set; }
        /// <summary>Decoded text/html body or null. cid: references are replaced by data: URIs when possible.</summary>
        public string HtmlBody { get; set; }
        public List<MimeAttachment> Attachments { get; private set; }

        public MimeMessage()
        {
            Subject = string.Empty;
            From = new List<MailAddressInfo>();
            To = new List<MailAddressInfo>();
            Cc = new List<MailAddressInfo>();
            Bcc = new List<MailAddressInfo>();
            ReplyTo = new List<MailAddressInfo>();
            MessageId = string.Empty;
            InReplyTo = string.Empty;
            References = string.Empty;
            Attachments = new List<MimeAttachment>();
        }
    }

    /// <summary>Data needed to compose a new message, reply, reply-all, forward or draft.</summary>
    public sealed class ComposeRequest
    {
        public List<MailAddressInfo> To { get; set; }
        public List<MailAddressInfo> Cc { get; set; }
        public List<MailAddressInfo> Bcc { get; set; }
        public string Subject { get; set; }
        public string TextBody { get; set; }
        public string InReplyTo { get; set; }
        public string References { get; set; }
        public List<MimeAttachment> Attachments { get; set; }

        public ComposeRequest()
        {
            To = new List<MailAddressInfo>();
            Cc = new List<MailAddressInfo>();
            Bcc = new List<MailAddressInfo>();
            Subject = string.Empty;
            TextBody = string.Empty;
            InReplyTo = string.Empty;
            References = string.Empty;
            Attachments = new List<MimeAttachment>();
        }
    }
}
