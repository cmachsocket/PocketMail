using System.Collections.Generic;
using PocketMail.Protocol;

namespace PocketMail.Models
{
    /// <summary>A selectable mail folder shown in the folder pane.</summary>
    public sealed class MailFolder
    {
        /// <summary>Name as used on the wire (modified UTF-7 for non ASCII names).</summary>
        public string FullName { get; set; }
        /// <summary>Friendly localized name shown in the UI.</summary>
        public string DisplayName { get; set; }
        public MailFolderKind Kind { get; set; }

        public MailFolder()
        {
            FullName = string.Empty;
            DisplayName = string.Empty;
        }
    }

    /// <summary>One page of message summaries returned by <see cref="Services.MailSession.LoadMessagesAsync"/>.</summary>
    public sealed class MailPage
    {
        public MailFolder Folder { get; set; }
        public IList<MailSummary> Messages { get; set; }
        public int TotalCount { get; set; }
        public bool HasMore { get; set; }

        public MailPage()
        {
            Messages = new List<MailSummary>();
        }
    }
}
