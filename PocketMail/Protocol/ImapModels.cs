using System;
using System.Collections.Generic;

namespace PocketMail.Protocol
{
    /// <summary>How the connection is protected.</summary>
    public enum MailSecurity
    {
        /// <summary>Implicit TLS from the first byte (IMAP 993 / SMTP 465).</summary>
        SslTls = 0,
        /// <summary>Plain connection upgraded with STARTTLS (IMAP 143 / SMTP 587).</summary>
        StartTls = 1,
        /// <summary>No encryption (not recommended).</summary>
        None = 2
    }

    public sealed class ImapConnectionOptions
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public MailSecurity Security { get; set; }
        public string UserName { get; set; }
        public string Password { get; set; }
        /// <summary>OAuth2 bearer token (XOAUTH2). When non-empty it is used instead of LOGIN.</summary>
        public string AccessToken { get; set; }
    }

    public sealed class ImapCapabilities
    {
        private readonly HashSet<string> _items;

        public ImapCapabilities(IEnumerable<string> items)
        {
            _items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (items != null)
            {
                foreach (string item in items)
                {
                    if (!string.IsNullOrEmpty(item)) _items.Add(item.Trim());
                }
            }
        }

        public bool Has(string capability)
        {
            return !string.IsNullOrEmpty(capability) && _items.Contains(capability);
        }

        public IEnumerable<string> All { get { return _items; } }
    }

    public enum MailFolderKind
    {
        Other = 0,
        Inbox = 1,
        Sent = 2,
        Drafts = 3,
        Trash = 4,
        Junk = 5,
        Archive = 6
    }

    public sealed class ImapMailboxInfo
    {
        /// <summary>Name as returned by the server (modified UTF-7 for non ASCII names).</summary>
        public string EncodedName { get; set; }
        /// <summary>Human readable name (modified UTF-7 decoded).</summary>
        public string Name { get; set; }
        public string Delimiter { get; set; }
        public IList<string> Attributes { get; set; }
        public MailFolderKind Kind { get; set; }

        public ImapMailboxInfo()
        {
            Attributes = new List<string>();
        }

        public bool IsSelectable
        {
            get
            {
                for (int i = 0; i < Attributes.Count; i++)
                {
                    string a = Attributes[i] ?? "";
                    if (a.Equals("\\Noselect", StringComparison.OrdinalIgnoreCase) ||
                        a.Equals("\\NonExistent", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            }
        }
    }

    public sealed class SelectResult
    {
        public int Exists { get; set; }
        public uint UidValidity { get; set; }
        public uint UidNext { get; set; }
        public bool ReadOnly { get; set; }
    }

    /// <summary>Header level information of one message (used by the message list).</summary>
    public sealed class MailSummary
    {
        public uint SequenceNumber { get; set; }
        public uint Uid { get; set; }
        public string FromName { get; set; }
        public string FromAddress { get; set; }
        public string Subject { get; set; }
        public DateTimeOffset Date { get; set; }
        public bool IsRead { get; set; }
        public bool IsFlagged { get; set; }
        public bool IsAnswered { get; set; }
        public bool IsDraft { get; set; }
        public bool IsDeleted { get; set; }
        public long Size { get; set; }
    }

    /// <summary>Maps IMAP special-use attributes and common folder names to a folder kind.</summary>
    public static class ImapFolderKinds
    {
        public static MailFolderKind Determine(string decodedName, IList<string> attributes)
        {
            if (attributes != null)
            {
                for (int i = 0; i < attributes.Count; i++)
                {
                    string a = (attributes[i] ?? "").ToLowerInvariant();
                    if (a == "\\inbox") return MailFolderKind.Inbox;
                    if (a == "\\sent") return MailFolderKind.Sent;
                    if (a == "\\drafts") return MailFolderKind.Drafts;
                    if (a == "\\trash") return MailFolderKind.Trash;
                    if (a == "\\junk") return MailFolderKind.Junk;
                    if (a == "\\archive" || a == "\\all") return MailFolderKind.Archive;
                }
            }

            string n = (decodedName ?? "").Trim().ToLowerInvariant();
            if (n == "inbox" || n == "收件箱") return MailFolderKind.Inbox;
            if (n.StartsWith("sent", StringComparison.Ordinal) || n.Contains("已发送") || n == "发送" || n.Contains("发件箱")) return MailFolderKind.Sent;
            if (n.StartsWith("draft", StringComparison.Ordinal) || n.Contains("草稿")) return MailFolderKind.Drafts;
            if (n.StartsWith("trash", StringComparison.Ordinal) || n.Contains("deleted") || n.Contains("已删除") || n.Contains("废纸篓")) return MailFolderKind.Trash;
            if (n.StartsWith("junk", StringComparison.Ordinal) || n.Contains("spam") || n.Contains("垃圾")) return MailFolderKind.Junk;
            if (n.StartsWith("archive", StringComparison.Ordinal) || n.Contains("归档") || n.Contains("存档")) return MailFolderKind.Archive;
            return MailFolderKind.Other;
        }
    }
}
