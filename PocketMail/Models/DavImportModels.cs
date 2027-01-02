using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Protocol;

namespace PocketMail.Models
{
    /// <summary>Result of writing a batch of parsed items into the system calendar or contacts store.</summary>
    public sealed class SystemWriteResult
    {
        public int Imported { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public int Failed { get; set; }
        public List<string> Errors { get; set; }

        public SystemWriteResult()
        {
            Errors = new List<string>();
        }
    }

    /// <summary>Platform adapter that writes parsed calendar events into the Windows appointment store.</summary>
    public interface ISystemCalendarWriter
    {
        Task<SystemWriteResult> ImportAsync(IList<CalendarEvent> events, string calendarName, CancellationToken ct);
    }

    /// <summary>Platform adapter that writes parsed contacts into a Windows contact list.</summary>
    public interface ISystemContactWriter
    {
        Task<SystemWriteResult> ImportAsync(IList<ContactCard> contacts, string listName, CancellationToken ct);
    }

    public sealed class WebDavImportRequest
    {
        public string ServerUrl { get; set; }
        /// <summary>Optional separate calendar folder URL; falls back to ServerUrl.</summary>
        public string CalendarUrl { get; set; }
        /// <summary>Optional separate contacts folder URL; falls back to ServerUrl.</summary>
        public string ContactsUrl { get; set; }
        public string UserName { get; set; }
        public string Password { get; set; }
        public string CalendarName { get; set; }
        public string ContactListName { get; set; }
        public bool ImportCalendar { get; set; }
        public bool ImportContacts { get; set; }
        public int MaxResources { get; set; }
        public int MaxFileBytes { get; set; }

        public WebDavImportRequest()
        {
            ServerUrl = string.Empty;
            CalendarUrl = string.Empty;
            ContactsUrl = string.Empty;
            UserName = string.Empty;
            Password = string.Empty;
            CalendarName = "轻邮导入";
            ContactListName = "轻邮导入";
            ImportCalendar = true;
            ImportContacts = true;
            MaxResources = WebDavClient.DefaultMaxResources;
            MaxFileBytes = 5 * 1024 * 1024;
        }
    }

    public enum ImportPhase
    {
        Preparing = 0,
        Discovering = 1,
        Downloading = 2,
        Parsing = 3,
        WritingCalendar = 4,
        WritingContacts = 5,
        Completed = 6
    }

    public sealed class ImportProgress
    {
        public ImportPhase Phase { get; set; }
        public string Message { get; set; }
        public int Current { get; set; }
        public int Total { get; set; }
    }

    public sealed class ImportSummary
    {
        public int FilesFound { get; set; }
        public int FilesProcessed { get; set; }
        public int CalendarFiles { get; set; }
        public int ContactFiles { get; set; }
        public int FilesFailed { get; set; }
        public int EventsFound { get; set; }
        public int EventsImported { get; set; }
        public int EventsUpdated { get; set; }
        public int EventsSkipped { get; set; }
        public int EventsFailed { get; set; }
        public int ContactsFound { get; set; }
        public int ContactsImported { get; set; }
        public int ContactsUpdated { get; set; }
        public int ContactsSkipped { get; set; }
        public int ContactsFailed { get; set; }
        public List<string> Warnings { get; set; }
        public List<string> Errors { get; set; }

        public ImportSummary()
        {
            Warnings = new List<string>();
            Errors = new List<string>();
        }
    }

    /// <summary>Deterministic remote IDs and dedupe keys so re-importing updates instead of duplicating.</summary>
    public static class ImportIdentity
    {
        public static string CalendarKey(CalendarEvent ev)
        {
            if (ev == null) return string.Empty;
            string uid = (ev.Uid ?? string.Empty).Trim();
            string recurrenceId = (ev.RecurrenceId ?? string.Empty).Trim();
            if (uid.Length > 0)
                return recurrenceId.Length > 0 ? (uid + "|" + recurrenceId) : uid;
            return "fallback|" + (ev.Summary ?? string.Empty).Trim() + "|" +
                   ev.StartTime.UtcTicks.ToString(CultureInfo.InvariantCulture) + "|" + (ev.Location ?? string.Empty).Trim();
        }

        public static string ContactKey(ContactCard card)
        {
            if (card == null) return string.Empty;
            string uid = (card.Uid ?? string.Empty).Trim();
            if (uid.Length > 0) return uid;
            string email = card.Emails.Count > 0 ? (card.Emails[0].Address ?? string.Empty).Trim() : string.Empty;
            string phone = card.Phones.Count > 0 ? (card.Phones[0].Number ?? string.Empty).Trim() : string.Empty;
            return "fallback|" + (card.GetDisplayName() ?? string.Empty).Trim() + "|" + email.ToLowerInvariant() + "|" + phone;
        }

        public static string CalendarRemoteId(CalendarEvent ev)
        {
            return "pocketmail.cal." + HashHex(CalendarKey(ev));
        }

        public static string ContactRemoteId(ContactCard card)
        {
            return "pocketmail.con." + HashHex(ContactKey(card));
        }

        /// <summary>Stable 64-bit FNV-1a hash in lowercase hex (available on UWP 5.1 without extra packages).</summary>
        public static string HashHex(string text)
        {
            string value = text ?? string.Empty;
            ulong hash = 14695981039346656037UL;
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash = unchecked(hash * 1099511628211UL);
            }
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }
    }
}
