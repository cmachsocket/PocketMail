using System;
using System.Collections.Generic;

namespace PocketMail.Protocol
{
    public enum CalendarRecurrenceFrequency
    {
        None = 0,
        Daily = 1,
        Weekly = 2,
        Monthly = 3,
        Yearly = 4
    }

    /// <summary>Basic RRULE fields mapped from an iCalendar RRULE property.</summary>
    public sealed class CalendarRecurrenceRule
    {
        public CalendarRecurrenceFrequency Frequency { get; set; }
        public int Interval { get; set; }
        public int? Count { get; set; }
        public DateTimeOffset? Until { get; set; }
        public List<DayOfWeek> DaysOfWeek { get; set; }
        /// <summary>Ordinal weekday in a month/year, e.g. 2 for second Sunday or -1 for last Sunday.</summary>
        public int? Ordinal { get; set; }
        public int? DayOfMonth { get; set; }
        public int? Month { get; set; }
        public string Raw { get; set; }

        public CalendarRecurrenceRule()
        {
            Interval = 1;
            DaysOfWeek = new List<DayOfWeek>();
        }
    }

    public sealed class CalendarParticipant
    {
        public string Name { get; set; }
        public string Address { get; set; }

        public CalendarParticipant()
        {
            Name = string.Empty;
            Address = string.Empty;
        }
    }

    /// <summary>One VEVENT parsed from an iCalendar (.ics) file.</summary>
    public sealed class CalendarEvent
    {
        public string Uid { get; set; }
        public string RecurrenceId { get; set; }
        public string Summary { get; set; }
        public string Description { get; set; }
        public string Location { get; set; }
        public DateTimeOffset StartTime { get; set; }
        public DateTimeOffset EndTime { get; set; }
        public bool IsAllDay { get; set; }
        public string Status { get; set; }
        public bool IsCancelled { get; set; }
        public bool IsPrivate { get; set; }
        public bool IsFree { get; set; }
        public bool IsTentative { get; set; }
        public int? ReminderMinutesBefore { get; set; }
        public string Url { get; set; }
        public string OrganizerName { get; set; }
        public string OrganizerAddress { get; set; }
        public List<CalendarParticipant> Attendees { get; set; }
        public CalendarRecurrenceRule Recurrence { get; set; }

        public CalendarEvent()
        {
            Uid = string.Empty;
            RecurrenceId = string.Empty;
            Summary = string.Empty;
            Description = string.Empty;
            Location = string.Empty;
            Status = string.Empty;
            Url = string.Empty;
            OrganizerName = string.Empty;
            OrganizerAddress = string.Empty;
            Attendees = new List<CalendarParticipant>();
        }
    }
}
