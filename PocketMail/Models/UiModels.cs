using System;
using System.Globalization;
using PocketMail.Common;
using PocketMail.Protocol;
using Windows.UI.Text;
using Windows.UI.Xaml;

namespace PocketMail.Models
{
    /// <summary>Maps folder kinds to Segoe MDL2 Assets glyphs (all available since Windows 10 10240).</summary>
    public static class FolderGlyphs
    {
        public static string For(MailFolderKind kind)
        {
            switch (kind)
            {
                case MailFolderKind.Inbox: return "\uE715";
                case MailFolderKind.Sent: return "\uE724";
                case MailFolderKind.Drafts: return "\uE70F";
                case MailFolderKind.Trash: return "\uE74D";
                case MailFolderKind.Junk: return "\uE7BA";
                case MailFolderKind.Archive: return "\uE7B8";
                default: return "\uE8B7";
            }
        }
    }

    public enum FolderItemKind
    {
        Aggregate = 0,
        AccountHeader = 1,
        Folder = 2
    }

    /// <summary>Entry shown in the SplitView pane: unified inbox, account header, or a folder of one account.</summary>
    public sealed class FolderItem
    {
        public FolderItemKind Kind { get; private set; }
        public MailFolder Folder { get; private set; }
        public string AccountEmail { get; private set; }
        public string AccountLabel { get; private set; }
        public string Name { get; private set; }
        public string Glyph { get; private set; }
        public bool IsSelectable { get { return Kind != FolderItemKind.AccountHeader; } }
        public bool IsAggregate { get { return Kind == FolderItemKind.Aggregate; } }

        public FontWeight NameWeight
        {
            get
            {
                if (Kind == FolderItemKind.AccountHeader) return FontWeights.SemiBold;
                if (Kind == FolderItemKind.Aggregate) return FontWeights.SemiBold;
                return FontWeights.Normal;
            }
        }

        public double Opacity { get { return Kind == FolderItemKind.AccountHeader ? 0.75 : 1.0; } }

        public static FolderItem CreateAggregate(string title)
        {
            return new FolderItem
            {
                Kind = FolderItemKind.Aggregate,
                Name = string.IsNullOrEmpty(title) ? "聚合收件箱" : title,
                Glyph = "\uE8A9"
            };
        }

        public static FolderItem CreateHeader(string accountEmail, string accountLabel)
        {
            return new FolderItem
            {
                Kind = FolderItemKind.AccountHeader,
                AccountEmail = accountEmail ?? string.Empty,
                AccountLabel = accountLabel ?? string.Empty,
                Name = accountLabel ?? string.Empty,
                Glyph = "\uE77B"
            };
        }

        public static FolderItem CreateFolder(string accountEmail, string accountLabel, MailFolder folder)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            return new FolderItem
            {
                Kind = FolderItemKind.Folder,
                AccountEmail = accountEmail ?? string.Empty,
                AccountLabel = accountLabel ?? string.Empty,
                Folder = folder,
                Name = folder.DisplayName,
                Glyph = FolderGlyphs.For(folder.Kind)
            };
        }
    }

    /// <summary>Navigation parameter for MessagePage.</summary>
    public sealed class MessagePageArgs
    {
        public MailListItem Item { get; set; }
        public MailFolder Folder { get; set; }
        public string AccountEmail { get; set; }
    }

    /// <summary>One row in the message list (bindable, raises change notifications when read/flag state changes).</summary>
    public sealed class MailListItem : ObservableObject
    {
        private bool _isRead;
        private bool _isFlagged;

        public uint Uid { get; set; }
        public string SenderName { get; set; }
        public string SenderAddress { get; set; }
        public string Subject { get; set; }
        public DateTimeOffset Date { get; set; }
        public string DateText { get; set; }
        public string FullDateText { get; set; }
        public string Initial { get; set; }
        public string AccountEmail { get; set; }
        public string AccountLabel { get; set; }
        public MailFolder Folder { get; set; }
        public bool ShowAccountBadge { get; set; }

        public Visibility AccountBadgeVisibility { get { return ShowAccountBadge ? Visibility.Visible : Visibility.Collapsed; } }
        public string AccountBadgeText { get { return AccountLabel ?? string.Empty; } }

        public bool IsRead
        {
            get { return _isRead; }
            set
            {
                if (!SetProperty(ref _isRead, value)) return;
                OnPropertyChanged("UnreadBarVisibility");
                OnPropertyChanged("SenderWeight");
                OnPropertyChanged("SubjectWeight");
                OnPropertyChanged("ItemOpacity");
            }
        }

        public bool IsFlagged
        {
            get { return _isFlagged; }
            set
            {
                if (!SetProperty(ref _isFlagged, value)) return;
                OnPropertyChanged("StarVisibility");
            }
        }

        public Visibility UnreadBarVisibility { get { return _isRead ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility StarVisibility { get { return _isFlagged ? Visibility.Visible : Visibility.Collapsed; } }
        public FontWeight SenderWeight { get { return _isRead ? FontWeights.Normal : FontWeights.SemiBold; } }
        public FontWeight SubjectWeight { get { return _isRead ? FontWeights.Normal : FontWeights.SemiBold; } }
        public double ItemOpacity { get { return _isRead ? 0.78 : 1.0; } }

        public static MailListItem FromSummary(MailSummary summary)
        {
            return Create(summary, string.Empty, string.Empty, null, false);
        }

        public static MailListItem Create(MailSummary summary, string accountEmail, string accountLabel, MailFolder folder, bool showAccountBadge)
        {
            if (summary == null) throw new ArgumentNullException("summary");
            string sender = string.Empty;
            if (!string.IsNullOrEmpty(summary.FromName)) sender = summary.FromName.Trim();
            else if (!string.IsNullOrEmpty(summary.FromAddress)) sender = summary.FromAddress.Trim();
            if (sender.Length == 0) sender = "未知发件人";

            string subject = summary.Subject ?? string.Empty;
            subject = subject.Trim();
            if (subject.Length == 0) subject = "(无主题)";

            return new MailListItem
            {
                Uid = summary.Uid,
                SenderName = sender,
                SenderAddress = summary.FromAddress ?? string.Empty,
                Subject = subject,
                Date = summary.Date,
                DateText = FormatListDate(summary.Date),
                FullDateText = FormatFullDate(summary.Date),
                Initial = UiFormat.InitialOf(sender),
                AccountEmail = accountEmail ?? string.Empty,
                AccountLabel = accountLabel ?? string.Empty,
                Folder = folder,
                ShowAccountBadge = showAccountBadge,
                IsRead = summary.IsRead,
                IsFlagged = summary.IsFlagged
            };
        }

        public static string FormatListDate(DateTimeOffset date)
        {
            if (date == DateTimeOffset.MinValue) return string.Empty;
            DateTimeOffset local = date.ToLocalTime();
            DateTimeOffset now = DateTimeOffset.Now;
            if (local.Date == now.Date) return local.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (local.Year == now.Year) return local.ToString("M/d", CultureInfo.InvariantCulture);
            return local.ToString("yyyy/M/d", CultureInfo.InvariantCulture);
        }

        public static string FormatFullDate(DateTimeOffset date)
        {
            if (date == DateTimeOffset.MinValue) return string.Empty;
            return date.ToLocalTime().ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
