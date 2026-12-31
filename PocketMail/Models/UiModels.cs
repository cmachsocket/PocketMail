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

    /// <summary>Folder entry shown in the SplitView pane.</summary>
    public sealed class FolderItem
    {
        public MailFolder Folder { get; private set; }
        public string Name { get { return Folder.DisplayName; } }
        public string Glyph { get { return FolderGlyphs.For(Folder.Kind); } }

        public FolderItem(MailFolder folder)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            Folder = folder;
        }
    }

    /// <summary>Navigation parameter for MessagePage.</summary>
    public sealed class MessagePageArgs
    {
        public MailListItem Item { get; set; }
        public MailFolder Folder { get; set; }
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
