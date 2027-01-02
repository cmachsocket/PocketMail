using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;

namespace PocketMail.Tests
{
    public static class WebDavTests
    {
        private static readonly CancellationToken Ct = CancellationToken.None;

        private sealed class RecordingProgress : IProgress<ImportProgress>
        {
            private readonly object _sync = new object();
            public readonly List<ImportProgress> Items = new List<ImportProgress>();

            public void Report(ImportProgress value)
            {
                lock (_sync) { Items.Add(value); }
            }

            public bool HasPhase(ImportPhase phase)
            {
                lock (_sync)
                {
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (Items[i].Phase == phase) return true;
                    }
                }
                return false;
            }
        }

        private sealed class FakeCalendarWriter : ISystemCalendarWriter
        {
            public int Calls;
            public string CalendarName;
            public List<CalendarEvent> Events = new List<CalendarEvent>();
            public Exception ThrowException;
            public SystemWriteResult Result;

            public Task<SystemWriteResult> ImportAsync(IList<CalendarEvent> events, string calendarName, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Calls++;
                CalendarName = calendarName;
                Events = new List<CalendarEvent>();
                for (int i = 0; i < events.Count; i++) Events.Add(events[i]);
                if (ThrowException != null) throw ThrowException;
                if (Result != null) return Task.FromResult(Result);
                var result = new SystemWriteResult();
                result.Imported = events.Count;
                return Task.FromResult(result);
            }
        }

        private sealed class FakeContactWriter : ISystemContactWriter
        {
            public int Calls;
            public string ListName;
            public List<ContactCard> Contacts = new List<ContactCard>();
            public Exception ThrowException = null;
            public SystemWriteResult Result = null;

            public Task<SystemWriteResult> ImportAsync(IList<ContactCard> contacts, string listName, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Calls++;
                ListName = listName;
                Contacts = new List<ContactCard>();
                for (int i = 0; i < contacts.Count; i++) Contacts.Add(contacts[i]);
                if (ThrowException != null) throw ThrowException;
                if (Result != null) return Task.FromResult(Result);
                var result = new SystemWriteResult();
                result.Imported = contacts.Count;
                return Task.FromResult(result);
            }
        }

        // =====================================================================
        // iCalendar parser
        // =====================================================================

        public static async Task TestIcsParser()
        {
            await Task.FromResult(0).ConfigureAwait(false);

            string ics =
                "\uFEFFBEGIN:VCALENDAR\r\n" +
                "VERSION:2.0\r\n" +
                "PRODID:-//PocketMail Tests//EN\r\n" +
                "BEGIN:VTIMEZONE\r\n" +
                "TZID:America/New_York\r\n" +
                "BEGIN:DAYLIGHT\r\n" +
                "TZOFFSETFROM:-0500\r\n" +
                "TZOFFSETTO:-0400\r\n" +
                "DTSTART:20070311T020000\r\n" +
                "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU\r\n" +
                "END:DAYLIGHT\r\n" +
                "BEGIN:STANDARD\r\n" +
                "TZOFFSETFROM:-0400\r\n" +
                "TZOFFSETTO:-0500\r\n" +
                "DTSTART:20071104T020000\r\n" +
                "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU\r\n" +
                "END:STANDARD\r\n" +
                "END:VTIMEZONE\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:evt-1@example.com\r\n" +
                "DTSTAMP:20270101T000000Z\r\n" +
                "DTSTART:20270701T130000Z\r\n" +
                "DTEND:20270701T143000Z\r\n" +
                "SUMMARY:项目评审\\, 第二阶段\r\n" +
                "DESCRIPTION:第一行\\n第二行\r\n" +
                "LOCATION:会议室 A\r\n" +
                "ORGANIZER;CN=张伟:mailto:zhangwei@example.com\r\n" +
                "ATTENDEE;CN=李娜;PARTSTAT=ACCEPTED:mailto:lina@example.com\r\n" +
                "BEGIN:VALARM\r\n" +
                "ACTION:DISPLAY\r\n" +
                "TRIGGER:-PT15M\r\n" +
                "DESCRIPTION:提醒\r\n" +
                "END:VALARM\r\n" +
                "STATUS:TENTATIVE\r\n" +
                "CLASS:PRIVATE\r\n" +
                "TRANSP:TRANSPARENT\r\n" +
                "RRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=5;BYDAY=MO,WE,FR\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:evt-allday\r\n" +
                "DTSTART;VALUE=DATE:20270501\r\n" +
                "DTEND;VALUE=DATE:20270503\r\n" +
                "SUMMARY:折叠的\r\n" +
                " 摘要\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:evt-tz-summer\r\n" +
                "DTSTART;TZID=America/New_York:20270701T090000\r\n" +
                "DURATION:PT1H\r\n" +
                "SUMMARY:Summer meeting\r\n" +
                "END:VEVENT\r\n" +
                "BEGIN:VEVENT\r\n" +
                "UID:evt-tz-winter\r\n" +
                "DTSTART;TZID=America/New_York:20270115T090000\r\n" +
                "SUMMARY:Winter meeting\r\n" +
                "END:VEVENT\r\n" +
                "END:VCALENDAR\r\n";

            List<CalendarEvent> events = IcsParser.Parse(ics, TimeZoneInfo.Utc);
            Check.Equal(4, events.Count, "ICS: parses 4 VEVENTs and strips UTF-8 BOM");

            CalendarEvent first = events[0];
            Check.Equal("evt-1@example.com", first.Uid, "ICS: UID");
            Check.Equal("项目评审, 第二阶段", first.Summary, "ICS: unescaped SUMMARY comma");
            Check.Equal("第一行\n第二行", first.Description, "ICS: unescaped DESCRIPTION newline");
            Check.Equal("会议室 A", first.Location, "ICS: LOCATION");
            Check.Equal(new DateTimeOffset(2027, 7, 1, 13, 0, 0, TimeSpan.Zero), first.StartTime, "ICS: UTC DTSTART");
            Check.Equal(new DateTimeOffset(2027, 7, 1, 14, 30, 0, TimeSpan.Zero), first.EndTime, "ICS: UTC DTEND");
            Check.Equal(TimeSpan.FromMinutes(90), first.EndTime - first.StartTime, "ICS: event duration");
            Check.Equal("张伟", first.OrganizerName, "ICS: ORGANIZER CN");
            Check.Equal("zhangwei@example.com", first.OrganizerAddress, "ICS: ORGANIZER address");
            Check.Equal(1, first.Attendees.Count, "ICS: one ATTENDEE");
            Check.Equal("李娜", first.Attendees[0].Name, "ICS: ATTENDEE CN");
            Check.Equal("lina@example.com", first.Attendees[0].Address, "ICS: ATTENDEE mailto stripped");
            Check.Equal((int?)15, first.ReminderMinutesBefore, "ICS: VALARM TRIGGER -PT15M");
            Check.True(first.IsTentative, "ICS: STATUS:TENTATIVE");
            Check.True(first.IsPrivate, "ICS: CLASS:PRIVATE");
            Check.True(first.IsFree, "ICS: TRANSP:TRANSPARENT");
            Check.True(!first.IsCancelled, "ICS: confirmed event not cancelled");
            Check.NotNull(first.Recurrence, "ICS: RRULE parsed");
            Check.Equal(CalendarRecurrenceFrequency.Weekly, first.Recurrence.Frequency, "ICS: RRULE FREQ=WEEKLY");
            Check.Equal(2, first.Recurrence.Interval, "ICS: RRULE INTERVAL=2");
            Check.Equal((int?)5, first.Recurrence.Count, "ICS: RRULE COUNT=5");
            Check.Equal(3, first.Recurrence.DaysOfWeek.Count, "ICS: RRULE BYDAY count");
            Check.Equal(DayOfWeek.Monday, first.Recurrence.DaysOfWeek[0], "ICS: BYDAY MO");
            Check.Equal(DayOfWeek.Friday, first.Recurrence.DaysOfWeek[2], "ICS: BYDAY FR");

            CalendarEvent allDay = events[1];
            Check.True(allDay.IsAllDay, "ICS: VALUE=DATE is all-day");
            Check.Equal(new DateTimeOffset(2027, 5, 1, 0, 0, 0, TimeSpan.Zero), allDay.StartTime, "ICS: all-day start");
            Check.Equal(new DateTimeOffset(2027, 5, 3, 0, 0, 0, TimeSpan.Zero), allDay.EndTime, "ICS: all-day end");
            Check.Equal("折叠的摘要", allDay.Summary, "ICS: unfolded line continuation");

            CalendarEvent summer = events[2];
            Check.Equal(TimeSpan.FromHours(-4), summer.StartTime.Offset, "ICS: VTIMEZONE summer offset -04:00");
            Check.Equal(new DateTimeOffset(2027, 7, 1, 9, 0, 0, TimeSpan.FromHours(-4)), summer.StartTime, "ICS: TZID summer local time");
            Check.Equal(new DateTimeOffset(2027, 7, 1, 10, 0, 0, TimeSpan.FromHours(-4)), summer.EndTime, "ICS: DURATION PT1H");

            CalendarEvent winter = events[3];
            Check.Equal(TimeSpan.FromHours(-5), winter.StartTime.Offset, "ICS: VTIMEZONE winter offset -05:00");
            Check.Equal(new DateTimeOffset(2027, 1, 15, 14, 0, 0, TimeSpan.Zero), winter.StartTime.ToUniversalTime(), "ICS: TZID winter UTC instant");
            Check.Equal(winter.StartTime, winter.EndTime, "ICS: missing DTEND defaults to zero timed duration");

            // Floating time uses the supplied default zone.
            TimeZoneInfo plus8 = TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");
            List<CalendarEvent> floating = IcsParser.Parse(
                "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:f1\r\nDTSTART:20270601T100000\r\nSUMMARY:Floating\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", plus8);
            Check.Equal(1, floating.Count, "ICS: floating-time event parsed");
            Check.Equal(TimeSpan.FromHours(8), floating[0].StartTime.Offset, "ICS: floating time uses default zone offset");
            Check.Equal(new DateTimeOffset(2027, 6, 1, 2, 0, 0, TimeSpan.Zero), floating[0].StartTime.ToUniversalTime(), "ICS: floating time instant");
            Check.Equal(new DateTimeOffset(2027, 6, 2, 0, 0, 0, TimeSpan.FromHours(8)),
                IcsParser.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nDTSTART:20270601\r\nSUMMARY:Day\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", plus8)[0].EndTime,
                "ICS: date-only event without DTEND spans one day in the default zone");

            // More recurrence shapes and edge cases.
            string rules =
                "BEGIN:VCALENDAR\r\n" +
                "BEGIN:VEVENT\r\nUID:m1\r\nDTSTART:20270101T090000Z\r\nDTEND:20270101T100000Z\r\nSUMMARY:Monthly ordinal\r\nRRULE:FREQ=MONTHLY;BYDAY=-1SU\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:m2\r\nDTSTART:20270115T090000Z\r\nSUMMARY:Monthly day\r\nRRULE:FREQ=MONTHLY;BYMONTHDAY=15\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:y1\r\nDTSTART:20271225T090000Z\r\nSUMMARY:Yearly day\r\nRRULE:FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=25\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:d1\r\nDTSTART:20270101T090000Z\r\nSUMMARY:Daily until\r\nRRULE:FREQ=DAILY;INTERVAL=3;UNTIL=20270110T000000Z\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:override\r\nRECURRENCE-ID:20270102T100000Z\r\nDTSTART:20270102T110000Z\r\nSUMMARY:Override\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:cancelled\r\nDTSTART:20270103T090000Z\r\nSTATUS:CANCELLED\r\nSUMMARY:Cancelled\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:no-start\r\nSUMMARY:No DTSTART\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:bad-start\r\nDTSTART:20271340T999999Z\r\nSUMMARY:Bad DTSTART\r\nEND:VEVENT\r\n" +
                "BEGIN:VEVENT\r\nUID:absolute-alarm\r\nDTSTART:20270701T130000Z\r\nSUMMARY:Absolute alarm\r\nBEGIN:VALARM\r\nACTION:DISPLAY\r\nTRIGGER;VALUE=DATE-TIME:20270701T120000Z\r\nEND:VALARM\r\nEND:VEVENT\r\n" +
                "END:VCALENDAR\r\n";
            List<CalendarEvent> ruleEvents = IcsParser.Parse(rules, TimeZoneInfo.Utc);
            Check.Equal(7, ruleEvents.Count, "ICS: skips events without valid DTSTART");
            Check.Equal((int?)-1, IntegerOf(ruleEvents, "m1").Recurrence.Ordinal, "ICS: BYDAY=-1SU ordinal");
            Check.Equal(DayOfWeek.Sunday, IntegerOf(ruleEvents, "m1").Recurrence.DaysOfWeek[0], "ICS: BYDAY=-1SU weekday");
            Check.Equal((int?)15, IntegerOf(ruleEvents, "m2").Recurrence.DayOfMonth, "ICS: BYMONTHDAY=15");
            Check.Equal((int?)12, IntegerOf(ruleEvents, "y1").Recurrence.Month, "ICS: BYMONTH=12");
            Check.Equal((int?)25, IntegerOf(ruleEvents, "y1").Recurrence.DayOfMonth, "ICS: BYMONTHDAY=25");
            Check.Equal(3, IntegerOf(ruleEvents, "d1").Recurrence.Interval, "ICS: DAILY INTERVAL=3");
            Check.Equal(new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero), IntegerOf(ruleEvents, "d1").Recurrence.Until.Value, "ICS: UNTIL UTC");
            Check.Equal("20270102T100000Z", IntegerOf(ruleEvents, "override").RecurrenceId, "ICS: RECURRENCE-ID");
            Check.True(IntegerOf(ruleEvents, "cancelled").IsCancelled, "ICS: STATUS:CANCELLED");
            Check.Equal((int?)60, IntegerOf(ruleEvents, "absolute-alarm").ReminderMinutesBefore, "ICS: absolute TRIGGER alarm");

            Check.Equal(0, IcsParser.Parse("not an ics at all").Count, "ICS: garbage text returns no events");
            Check.Equal(0, IcsParser.Parse(null, TimeZoneInfo.Utc).Count, "ICS: null returns no events");
        }

        private static CalendarEvent IntegerOf(List<CalendarEvent> events, string uid)
        {
            for (int i = 0; i < events.Count; i++)
            {
                if (string.Equals(events[i].Uid, uid, StringComparison.Ordinal)) return events[i];
            }
            throw new InvalidOperationException("event not found: " + uid);
        }

        // =====================================================================
        // vCard parser
        // =====================================================================

        public static async Task TestVCardParser()
        {
            await Task.FromResult(0).ConfigureAwait(false);

            string vcf =
                "\uFEFFBEGIN:VCARD\r\n" +
                "VERSION:3.0\r\n" +
                "UID:contact-1\r\n" +
                "FN:张伟\r\n" +
                "N:张;伟;明;先生;Jr.\r\n" +
                "NICKNAME:阿伟\r\n" +
                "ORG:轻邮科技;研发部\r\n" +
                "TITLE:工程师\r\n" +
                "TEL;TYPE=CELL:13800138000\r\n" +
                "TEL;TYPE=WORK,VOICE:+86-10-12345678\r\n" +
                "TEL;TYPE=HOME:010-11111111\r\n" +
                "TEL;TYPE=WORK,FAX:010-22222222\r\n" +
                "EMAIL;TYPE=WORK:zhangwei@example.com\r\n" +
                "EMAIL;TYPE=HOME:zw@example.com\r\n" +
                "ADR;TYPE=WORK:PO1;Suite 5;中关村大街1号;北京;北京;100080;中国\r\n" +
                "URL:https://example.com/zhangwei\r\n" +
                "NOTE:第一行\\n第二行\\, 含逗号\r\n" +
                "BDAY:19900102\r\n" +
                "PHOTO;ENCODING=BASE64;TYPE=JPEG:AAAA\r\n" +
                "END:VCARD\r\n" +
                "BEGIN:VCARD\r\n" +
                "VERSION:2.1\r\n" +
                "N:王;小;;;\r\n" +
                "FN;ENCODING=QUOTED-PRINTABLE;CHARSET=UTF-8:=E7=8E=8B=E5=B0=8F=\r\n" +
                "=E6=98=8E\r\n" +
                "TEL;CELL:13900139000\r\n" +
                "TEL;WORK;VOICE:021-12345678\r\n" +
                "EMAIL;INTERNET:wang@example.com\r\n" +
                "NOTE;ENCODING=QUOTED-PRINTABLE;CHARSET=UTF-8:Line1=0D=0ALine2\r\n" +
                "item1.URL:https://example.org/wang\r\n" +
                "END:VCARD\r\n" +
                "BEGIN:VCARD\r\n" +
                "VERSION:4.0\r\n" +
                "N:李;雷;;;\r\n" +
                "TEL;TYPE=\"mobile\":13700137000\r\n" +
                "END:VCARD\r\n";

            List<ContactCard> cards = VCardParser.Parse(vcf);
            Check.Equal(3, cards.Count, "VCF: parses 3 cards in one file and strips BOM");

            ContactCard first = cards[0];
            Check.Equal("contact-1", first.Uid, "VCF: UID");
            Check.Equal("张伟", first.FormattedName, "VCF: FN");
            Check.Equal("伟", first.FirstName, "VCF: N given name");
            Check.Equal("张", first.LastName, "VCF: N family name");
            Check.Equal("明", first.MiddleName, "VCF: N additional name");
            Check.Equal("先生", first.NamePrefix, "VCF: N prefix");
            Check.Equal("Jr.", first.NameSuffix, "VCF: N suffix");
            Check.Equal("阿伟", first.Nickname, "VCF: NICKNAME");
            Check.Equal("轻邮科技", first.Company, "VCF: ORG company");
            Check.Equal("研发部", first.Department, "VCF: ORG department");
            Check.Equal("工程师", first.JobTitle, "VCF: TITLE");
            Check.Equal(4, first.Phones.Count, "VCF: 4 phone numbers");
            Check.Equal("13800138000", first.Phones[0].Number, "VCF: TEL number");
            Check.Equal(ContactPhoneKind.Mobile, first.Phones[0].Kind, "VCF: TEL CELL kind");
            Check.Equal(ContactPhoneKind.Work, first.Phones[1].Kind, "VCF: TEL WORK kind");
            Check.Equal(ContactPhoneKind.Home, first.Phones[2].Kind, "VCF: TEL HOME kind");
            Check.Equal(ContactPhoneKind.BusinessFax, first.Phones[3].Kind, "VCF: TEL FAX kind");
            Check.Equal(2, first.Emails.Count, "VCF: 2 e-mails");
            Check.Equal("zhangwei@example.com", first.Emails[0].Address, "VCF: EMAIL address");
            Check.Equal(ContactEmailKind.Work, first.Emails[0].Kind, "VCF: EMAIL WORK kind");
            Check.Equal(ContactEmailKind.Personal, first.Emails[1].Kind, "VCF: EMAIL HOME kind");
            Check.Equal(1, first.Addresses.Count, "VCF: 1 postal address");
            Check.Equal(ContactAddressKind.Work, first.Addresses[0].Kind, "VCF: ADR WORK kind");
            Check.Equal("PO1\nSuite 5\n中关村大街1号", first.Addresses[0].StreetAddress, "VCF: ADR street components");
            Check.Equal("北京", first.Addresses[0].Locality, "VCF: ADR locality");
            Check.Equal("北京", first.Addresses[0].Region, "VCF: ADR region");
            Check.Equal("100080", first.Addresses[0].PostalCode, "VCF: ADR postal code");
            Check.Equal("中国", first.Addresses[0].Country, "VCF: ADR country");
            Check.Equal(1, first.Websites.Count, "VCF: URL");
            Check.Equal("https://example.com/zhangwei", first.Websites[0].Url, "VCF: URL value");
            Check.Equal("第一行\n第二行, 含逗号", first.Notes, "VCF: NOTE unescaped newline/comma");
            Check.True(first.Birthday.HasValue, "VCF: BDAY parsed");
            Check.Equal(new DateTime(1990, 1, 2), first.Birthday.Value, "VCF: BDAY date");

            ContactCard second = cards[1];
            Check.Equal("王小明", second.FormattedName, "VCF 2.1: quoted-printable soft break decodes UTF-8");
            Check.Equal("王", second.LastName, "VCF 2.1: N family");
            Check.Equal("小", second.FirstName, "VCF 2.1: N given");
            Check.Equal(2, second.Phones.Count, "VCF 2.1: phones");
            Check.Equal(ContactPhoneKind.Mobile, second.Phones[0].Kind, "VCF 2.1: bare CELL flag");
            Check.Equal(ContactPhoneKind.Work, second.Phones[1].Kind, "VCF 2.1: bare WORK flag");
            Check.Equal("wang@example.com", second.Emails[0].Address, "VCF 2.1: EMAIL");
            Check.Contains("Line1", second.Notes, "VCF 2.1: QP note line 1");
            Check.Contains("Line2", second.Notes, "VCF 2.1: QP note line 2");
            Check.Equal("https://example.org/wang", second.Websites[0].Url, "VCF: grouped item1.URL");

            ContactCard third = cards[2];
            Check.Equal(ContactPhoneKind.Mobile, third.Phones[0].Kind, "VCF 4.0: quoted TYPE=mobile");
            Check.Equal("雷 李", third.GetDisplayName(), "VCF: display name derived from N when FN missing");

            byte[] gbkBytes = Encoding.GetEncoding(936).GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:中文测试\r\nEND:VCARD\r\n");
            List<ContactCard> gbkCards = VCardParser.ParseBytes(gbkBytes, "gbk");
            Check.Equal(1, gbkCards.Count, "VCF: ParseBytes with GBK charset");
            Check.Equal("中文测试", gbkCards[0].FormattedName, "VCF: ParseBytes GBK text");

            List<ContactCard> escaped = VCardParser.Parse(
                "BEGIN:VCARD\r\nVERSION:3.0\r\nN:张;伟\\;小;;;\r\nFN:Escaped\r\nADR;HOME:;;A\\;B;City;;;\r\nBEGIN:X-UNKNOWN\r\nEND:X-UNKNOWN\r\nEND:VCARD\r\n");
            Check.Equal("伟;小", escaped[0].FirstName, "VCF: escaped semicolon in N");
            Check.Equal("A;B", escaped[0].Addresses[0].StreetAddress, "VCF: escaped semicolon in ADR");
            Check.Equal(ContactAddressKind.Home, escaped[0].Addresses[0].Kind, "VCF: ADR HOME kind");
            Check.Equal(0, VCardParser.Parse("garbage text").Count, "VCF: garbage returns no cards");
        }

        // =====================================================================
        // WebDAV XML parsing + client against fake server
        // =====================================================================

        public static async Task TestWebDavParsing()
        {
            await Task.FromResult(0).ConfigureAwait(false);
            string xml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<d:multistatus xmlns:d=\"DAV:\">" +
                "<d:response><d:href>/dav/cal/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype><d:displayname>A &amp; B</d:displayname></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>" +
                "<d:response><d:href>event%201.ics</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontenttype>text/calendar; charset=utf-8</d:getcontenttype><d:getcontentlength>123</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>" +
                "<d:response><d:href>http://example.com/dav/cal/%E4%B8%AD%E6%96%87.vcf</d:href><d:propstat><d:prop><d:resourcetype/><d:getcontenttype>text/vcard</d:getcontenttype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>" +
                "<d:response><d:href>/dav/cal/missing.ics</d:href><d:propstat><d:prop><d:resourcetype/></d:prop><d:status>HTTP/1.1 404 Not Found</d:status></d:propstat></d:response>" +
                "</d:multistatus>";
            IList<WebDavResource> resources = WebDavClient.ParseMultiStatus(xml, new Uri("http://example.com/dav/cal/"));
            Check.Equal(3, resources.Count, "WebDAV: 404 propstat response skipped");
            Check.True(resources[0].IsCollection, "WebDAV: collection resourcetype detected");
            Check.Equal("http://example.com/dav/cal/", resources[0].Href, "WebDAV: absolute collection href resolved");
            Check.Equal("A & B", resources[0].DisplayName, "WebDAV: XML entity displayname decoded");
            Check.Equal("http://example.com/dav/cal/event%201.ics", resources[1].Href, "WebDAV: relative href resolved");
            Check.Equal("event 1.ics", resources[1].DisplayName, "WebDAV: fallback displayname URL-decoded");
            Check.Equal("text/calendar; charset=utf-8", resources[1].ContentType, "WebDAV: getcontenttype");
            Check.Equal((long)123, resources[1].ContentLength, "WebDAV: getcontentlength");
            Check.True(!resources[1].IsCollection, "WebDAV: file not collection");
            Check.Equal("中文.vcf", resources[2].DisplayName, "WebDAV: percent-encoded UTF-8 displayname");
            Check.Equal("中文.vcf", WebDavClient.GetLastPathSegment(new Uri("http://example.com/a/%E4%B8%AD%E6%96%87.vcf")), "WebDAV: last path segment decode");
            Check.Equal(0, WebDavClient.ParseMultiStatus("", new Uri("http://example.com/")).Count, "WebDAV: empty XML returns no resources");

            bool threw = false;
            try { WebDavClient.ParseMultiStatus("<not-xml", new Uri("http://example.com/")); }
            catch (WebDavException ex)
            {
                threw = true;
                Check.Equal(WebDavErrorKind.Protocol, ex.Kind, "WebDAV: malformed XML error kind");
            }
            Check.True(threw, "WebDAV: malformed XML throws WebDavException");
        }

        public static async Task TestWebDavClientIntegration()
        {
            var options = new FakeWebDavServer.ServerOptions { UserName = "alice", Password = "secret" };
            using (var server = new FakeWebDavServer(options))
            using (var client = new WebDavClient("alice", "secret"))
            {
                server.AddFile("/dav/cal/event1.ics", "ICS1", "text/calendar; charset=utf-8");
                server.AddFile("/dav/cal/sub/event2.ics", "ICS2", "text/calendar");
                server.AddFile("/dav/cal/中文 文件.ics", "中文内容", "text/calendar; charset=utf-8");
                server.AddFile("/dav/cal/readme.txt", "hello", "text/plain");
                server.AddRedirect("/dav/redirect", "/dav/cal/", 302);

                IList<WebDavResource> resources = await client.ListRecursiveAsync(server.BaseUrl + "/dav/cal/", 100, Ct).ConfigureAwait(false);
                Check.Equal(4, resources.Count, "WebDAV integration: recursive listing finds nested + unicode files");
                bool foundNested = false;
                bool foundUnicode = false;
                for (int i = 0; i < resources.Count; i++)
                {
                    if (resources[i].Href.EndsWith("/sub/event2.ics", StringComparison.Ordinal)) foundNested = true;
                    if (resources[i].DisplayName == "中文 文件.ics") foundUnicode = true;
                }
                Check.True(foundNested, "WebDAV integration: nested collection traversed");
                Check.True(foundUnicode, "WebDAV integration: unicode display name");

                IList<FakeWebDavServer.RecordedRequest> requests = server.GetRequests();
                Check.True(requests.Count >= 2, "WebDAV integration: PROPFIND requests sent");
                bool depthOk = true;
                bool authOk = true;
                string expectedAuth = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:secret"));
                for (int i = 0; i < requests.Count; i++)
                {
                    if (requests[i].Method != "PROPFIND") depthOk = false;
                    if (requests[i].Depth != "1") depthOk = false;
                    if (requests[i].Authorization != expectedAuth) authOk = false;
                }
                Check.True(depthOk, "WebDAV integration: Depth: 1 PROPFIND on every collection");
                Check.True(authOk, "WebDAV integration: Basic auth header sent");

                byte[] downloaded = await client.DownloadBytesAsync(server.BaseUrl + "/dav/cal/event1.ics", Ct).ConfigureAwait(false);
                Check.Equal("ICS1", Encoding.UTF8.GetString(downloaded), "WebDAV integration: GET download bytes");
                IList<WebDavResource> unicodeList = await client.ListAsync(server.BaseUrl + "/dav/cal/", Ct).ConfigureAwait(false);
                string unicodeHref = null;
                for (int i = 0; i < unicodeList.Count; i++)
                {
                    if (unicodeList[i].DisplayName == "中文 文件.ics") unicodeHref = unicodeList[i].Href;
                }
                Check.NotNull(unicodeHref, "WebDAV integration: encoded unicode href listed");
                byte[] unicodeBytes = await client.DownloadBytesAsync(unicodeHref, Ct).ConfigureAwait(false);
                Check.Equal("中文内容", Encoding.UTF8.GetString(unicodeBytes), "WebDAV integration: GET encoded unicode path");

                server.ClearRequests();
                IList<WebDavResource> redirected = await client.ListAsync(server.BaseUrl + "/dav/redirect", Ct).ConfigureAwait(false);
                Check.True(redirected.Count >= 2, "WebDAV integration: PROPFIND redirect followed");
                IList<FakeWebDavServer.RecordedRequest> redirectRequests = server.GetRequests();
                Check.Equal(2, redirectRequests.Count, "WebDAV integration: redirect kept WebDAV method");
                Check.Equal("PROPFIND", redirectRequests[0].Method, "WebDAV integration: first redirected request method");
                Check.Equal("/dav/redirect", redirectRequests[0].Path, "WebDAV integration: first redirect path");
                Check.Equal("PROPFIND", redirectRequests[1].Method, "WebDAV integration: second redirected request method");
                Check.Equal("/dav/cal", redirectRequests[1].Path, "WebDAV integration: redirected target path");
                Check.Equal(expectedAuth, redirectRequests[1].Authorization, "WebDAV integration: auth header kept after redirect");

                IList<WebDavResource> limited = await client.ListRecursiveAsync(server.BaseUrl + "/dav/cal/", 2, Ct).ConfigureAwait(false);
                Check.Equal(2, limited.Count, "WebDAV integration: maxResources limit");

                using (var wrong = new WebDavClient("alice", "wrong"))
                {
                    bool authThrew = false;
                    try { await wrong.ListAsync(server.BaseUrl + "/dav/cal/", Ct).ConfigureAwait(false); }
                    catch (WebDavException ex)
                    {
                        authThrew = true;
                        Check.Equal(WebDavErrorKind.Authentication, ex.Kind, "WebDAV integration: 401 kind");
                        Check.Equal(401, ex.StatusCode, "WebDAV integration: 401 status");
                    }
                    Check.True(authThrew, "WebDAV integration: wrong password throws");
                }
                using (var missing = new WebDavClient("alice", "secret"))
                {
                    bool missingThrew = false;
                    try { await missing.ListAsync(server.BaseUrl + "/dav/nope/", Ct).ConfigureAwait(false); }
                    catch (WebDavException ex)
                    {
                        missingThrew = true;
                        Check.Equal(WebDavErrorKind.NotFound, ex.Kind, "WebDAV integration: 404 kind");
                        Check.Equal(404, ex.StatusCode, "WebDAV integration: 404 status");
                    }
                    Check.True(missingThrew, "WebDAV integration: missing collection throws");
                }
            }
        }

        // =====================================================================
        // Import service integration
        // =====================================================================

        private static string CalendarIcs(string uid, string summary, string startUtc)
        {
            return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:" + uid +
                   "\r\nDTSTART:" + startUtc + "\r\nDURATION:PT1H\r\nSUMMARY:" + summary + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        }

        private static string ContactVcf(string uid, string name, string email)
        {
            return "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:" + uid + "\r\nFN:" + name + "\r\nN:" + name +
                   ";;;;\r\nEMAIL;TYPE=INTERNET:" + email + "\r\nTEL;TYPE=CELL:13800000000\r\nEND:VCARD\r\n";
        }

        public static async Task TestWebDavImportServiceIntegration()
        {
            var options = new FakeWebDavServer.ServerOptions { UserName = "dav", Password = "pass123" };
            using (var server = new FakeWebDavServer(options))
            {
                server.AddFile("/dav/cal/event1.ics", CalendarIcs("e1", "会议一", "20270801T100000Z"), null);
                server.AddFile("/dav/cal/sub/event2.ics", CalendarIcs("e2", "会议二", "20270802T100000Z"), null);
                server.AddFile("/dav/card/alice.vcf", ContactVcf("c1", "Alice", "alice@example.com"), null);
                server.AddFile("/dav/card/sub/bob.vcf", ContactVcf("c2", "Bob", "bob@example.com"), null);
                server.AddFile("/dav/card/bad.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nEND:VCARD\r\n", null);
                server.AddFile("/dav/all/both.ics", CalendarIcs("all1", "All folder event", "20270803T100000Z"), null);
                server.AddFile("/dav/all/contact.vcf", ContactVcf("allc", "All folder contact", "all@example.com"), null);
                server.AddFile("/dav/all/ignore.txt", "not imported", "text/plain");
                server.AddFile("/dav/direct/single.ics", CalendarIcs("direct1", "Direct event", "20270804T100000Z"), null);
                server.AddFile("/dav/direct/single.vcf", ContactVcf("directc", "Direct contact", "direct@example.com"), null);
                server.AddFile("/dav/empty/readme.txt", "nothing here", "text/plain");
                server.AddFile("/dav/dup/a.ics", CalendarIcs("dup", "First version", "20270805T100000Z"), null);
                server.AddFile("/dav/dup/b.ics", CalendarIcs("dup", "Second version", "20270805T100000Z"), null);

                // --- Scenario A: separate calendar/contact roots + custom names ---
                var calendarWriter = new FakeCalendarWriter();
                var contactWriter = new FakeContactWriter();
                var progress = new RecordingProgress();
                ImportSummary summary;
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest
                    {
                        ServerUrl = server.BaseUrl + "/dav/cal/",
                        ContactsUrl = server.BaseUrl + "/dav/card/",
                        CalendarName = "我的日历",
                        ContactListName = "我的联系人"
                    };
                    summary = await service.ImportAsync(request, progress, Ct).ConfigureAwait(false);
                }
                Check.Equal(5, summary.FilesFound, "Import A: found 2 ics + 3 vcf files");
                Check.Equal(5, summary.FilesProcessed, "Import A: processed 5 files");
                Check.Equal(2, summary.CalendarFiles, "Import A: calendar files");
                Check.Equal(3, summary.ContactFiles, "Import A: contact files");
                Check.Equal(2, summary.EventsFound, "Import A: parsed events");
                Check.Equal(2, summary.ContactsFound, "Import A: parsed contacts");
                Check.Equal(2, summary.EventsImported, "Import A: events imported");
                Check.Equal(2, summary.ContactsImported, "Import A: contacts imported");
                Check.Equal(0, summary.EventsFailed, "Import A: no event failures");
                Check.Equal(0, summary.ContactsFailed, "Import A: no contact failures");
                Check.Equal(1, summary.Warnings.Count, "Import A: warning for empty vCard file");
                Check.True(summary.Warnings.Count > 0 && summary.Warnings[0].IndexOf("bad.vcf", StringComparison.Ordinal) >= 0, "Import A: warning names bad.vcf");
                Check.Equal(1, calendarWriter.Calls, "Import A: calendar writer called once");
                Check.Equal("我的日历", calendarWriter.CalendarName, "Import A: custom calendar name passed");
                Check.Equal(1, contactWriter.Calls, "Import A: contact writer called once");
                Check.Equal("我的联系人", contactWriter.ListName, "Import A: custom contact list name passed");
                Check.Equal(2, calendarWriter.Events.Count, "Import A: writer received 2 events");
                Check.Equal(2, contactWriter.Contacts.Count, "Import A: writer received 2 contacts");
                bool sawMeetingOne = false;
                bool sawMeetingTwo = false;
                for (int i = 0; i < calendarWriter.Events.Count; i++)
                {
                    if (calendarWriter.Events[i].Summary == "会议一") sawMeetingOne = true;
                    if (calendarWriter.Events[i].Summary == "会议二") sawMeetingTwo = true;
                }
                Check.True(sawMeetingOne && sawMeetingTwo, "Import A: events include nested calendar file");
                bool sawAlice = false;
                bool sawBob = false;
                for (int i = 0; i < contactWriter.Contacts.Count; i++)
                {
                    if (contactWriter.Contacts[i].FormattedName == "Alice") sawAlice = true;
                    if (contactWriter.Contacts[i].FormattedName == "Bob") sawBob = true;
                }
                Check.True(sawAlice && sawBob, "Import A: contacts include nested vCard file");
                Check.True(progress.HasPhase(ImportPhase.Discovering), "Import A: progress discovering");
                Check.True(progress.HasPhase(ImportPhase.Downloading), "Import A: progress downloading");
                Check.True(progress.HasPhase(ImportPhase.Parsing), "Import A: progress parsing");
                Check.True(progress.HasPhase(ImportPhase.WritingCalendar), "Import A: progress writing calendar");
                Check.True(progress.HasPhase(ImportPhase.WritingContacts), "Import A: progress writing contacts");
                Check.True(progress.HasPhase(ImportPhase.Completed), "Import A: progress completed");

                // --- Scenario B: one shared folder containing both .ics and .vcf, discovered once ---
                server.ClearRequests();
                calendarWriter = new FakeCalendarWriter();
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest { ServerUrl = server.BaseUrl + "/dav/all/" };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(2, summary.FilesFound, "Import B: both files found, txt ignored");
                Check.Equal(1, summary.EventsImported, "Import B: event imported");
                Check.Equal(1, summary.ContactsImported, "Import B: contact imported");
                Check.Equal(1, calendarWriter.Calls, "Import B: calendar writer called");
                Check.Equal(1, contactWriter.Calls, "Import B: contact writer called");
                IList<FakeWebDavServer.RecordedRequest> requestsB = server.GetRequests();
                int propfindCount = 0;
                for (int i = 0; i < requestsB.Count; i++) if (requestsB[i].Method == "PROPFIND") propfindCount++;
                Check.Equal(1, propfindCount, "Import B: shared root discovered only once");

                // --- Scenario C: direct .ics and .vcf file URLs (no PROPFIND) ---
                server.ClearRequests();
                calendarWriter = new FakeCalendarWriter();
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest
                    {
                        ServerUrl = server.BaseUrl,
                        CalendarUrl = server.BaseUrl + "/dav/direct/single.ics",
                        ContactsUrl = server.BaseUrl + "/dav/direct/single.vcf"
                    };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(2, summary.FilesFound, "Import C: 2 direct files");
                Check.Equal(1, summary.EventsImported, "Import C: direct ics imported");
                Check.Equal(1, summary.ContactsImported, "Import C: direct vcf imported");
                IList<FakeWebDavServer.RecordedRequest> requestsC = server.GetRequests();
                bool sawPropfind = false;
                for (int i = 0; i < requestsC.Count; i++) if (requestsC[i].Method == "PROPFIND") sawPropfind = true;
                Check.True(!sawPropfind, "Import C: direct file URLs skip PROPFIND");

                // --- Scenario D: empty folder -> warnings, writers untouched ---
                calendarWriter = new FakeCalendarWriter();
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest { ServerUrl = server.BaseUrl + "/dav/empty/" };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(0, summary.FilesFound, "Import D: no files found");
                Check.Equal(2, summary.Warnings.Count, "Import D: one warning per requested type");
                Check.Equal(0, calendarWriter.Calls, "Import D: calendar writer not called");
                Check.Equal(0, contactWriter.Calls, "Import D: contact writer not called");

                // --- Scenario E: duplicate UIDs deduplicated before writing ---
                calendarWriter = new FakeCalendarWriter();
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest
                    {
                        ServerUrl = server.BaseUrl + "/dav/dup/",
                        ImportCalendar = true,
                        ImportContacts = false
                    };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(1, summary.EventsFound, "Import E: duplicate UID counted once");
                Check.Equal(1, summary.EventsSkipped, "Import E: duplicate counted as skipped");
                Check.Equal(1, calendarWriter.Events.Count, "Import E: writer received one event");

                // --- Scenario F: wrong credentials propagate a WebDavException ---
                calendarWriter = new FakeCalendarWriter();
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "wrong", calendarWriter, contactWriter))
                {
                    bool threw = false;
                    try
                    {
                        await service.ImportAsync(new WebDavImportRequest
                        {
                            ServerUrl = server.BaseUrl + "/dav/cal/",
                            ImportContacts = false
                        }, null, Ct).ConfigureAwait(false);
                    }
                    catch (WebDavException ex)
                    {
                        threw = true;
                        Check.Equal(WebDavErrorKind.Authentication, ex.Kind, "Import F: auth error kind");
                    }
                    Check.True(threw, "Import F: auth failure throws WebDavException");
                }
                Check.Equal(0, calendarWriter.Calls, "Import F: writer not called after auth failure");

                // --- Scenario G: writer exception is captured into summary errors ---
                calendarWriter = new FakeCalendarWriter();
                calendarWriter.ThrowException = new InvalidOperationException("store denied");
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest
                    {
                        ServerUrl = server.BaseUrl + "/dav/cal/",
                        ImportContacts = false
                    };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(2, summary.EventsFailed, "Import G: all events marked failed when writer throws");
                Check.Equal(0, summary.EventsImported, "Import G: no events imported");
                Check.True(summary.Errors.Count == 1 && summary.Errors[0].IndexOf("store denied", StringComparison.Ordinal) >= 0,
                    "Import G: writer exception message in errors");

                // --- Scenario H: partial writer result aggregated ---
                calendarWriter = new FakeCalendarWriter();
                var partial = new SystemWriteResult();
                partial.Updated = 1;
                partial.Failed = 1;
                partial.Errors.Add("bad event");
                calendarWriter.Result = partial;
                contactWriter = new FakeContactWriter();
                using (var service = new WebDavImportService("dav", "pass123", calendarWriter, contactWriter))
                {
                    var request = new WebDavImportRequest
                    {
                        ServerUrl = server.BaseUrl + "/dav/cal/",
                        ImportContacts = false
                    };
                    summary = await service.ImportAsync(request, null, Ct).ConfigureAwait(false);
                }
                Check.Equal(1, summary.EventsUpdated, "Import H: updated count from writer result");
                Check.Equal(1, summary.EventsFailed, "Import H: failed count from writer result");
                Check.True(summary.Errors.Count == 1 && summary.Errors[0].IndexOf("bad event", StringComparison.Ordinal) >= 0,
                    "Import H: writer error entries prefixed and copied");

                // --- Scenario I: validation and cancellation ---
                using (var service = new WebDavImportService("dav", "pass123", new FakeCalendarWriter(), new FakeContactWriter()))
                {
                    await Check.ThrowsAsync<InvalidOperationException>(delegate
                    {
                        return service.ImportAsync(new WebDavImportRequest { ImportCalendar = false, ImportContacts = false }, null, Ct);
                    }, "Import I: neither type selected throws InvalidOperationException");
                    await Check.ThrowsAsync<InvalidOperationException>(delegate
                    {
                        return service.ImportAsync(new WebDavImportRequest { ServerUrl = "", ImportCalendar = true, ImportContacts = false }, null, Ct);
                    }, "Import I: empty URL throws InvalidOperationException");
                    await Check.ThrowsAsync<ArgumentException>(delegate
                    {
                        return service.ImportAsync(new WebDavImportRequest { ServerUrl = "ftp://example.com/dav", ImportCalendar = true, ImportContacts = false }, null, Ct);
                    }, "Import I: non-http URL throws ArgumentException");
                    var canceled = new CancellationTokenSource();
                    canceled.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(delegate
                    {
                        return service.ImportAsync(new WebDavImportRequest
                        {
                            ServerUrl = server.BaseUrl + "/dav/cal/",
                            ImportCalendar = true,
                            ImportContacts = false
                        }, null, canceled.Token);
                    }, "Import I: pre-canceled token cancels import");
                }
            }
        }

        public static async Task TestImportIdentity()
        {
            await Task.FromResult(0).ConfigureAwait(false);
            var ev = new CalendarEvent { Uid = "abc", Summary = "x", StartTime = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) };
            CalendarEvent overrideEv = new CalendarEvent { Uid = "abc", RecurrenceId = "20270101T000000Z", Summary = "x" };
            Check.True(ImportIdentity.CalendarRemoteId(ev).StartsWith("pocketmail.cal.", StringComparison.Ordinal), "Identity: calendar remote id prefix");
            Check.Equal(ImportIdentity.CalendarRemoteId(ev), ImportIdentity.CalendarRemoteId(ev), "Identity: deterministic calendar id");
            Check.True(ImportIdentity.CalendarRemoteId(ev) != ImportIdentity.CalendarRemoteId(overrideEv), "Identity: recurrence override gets distinct id");
            Check.Equal(16, ImportIdentity.HashHex("abc").Length, "Identity: FNV hash is 16 hex chars");

            var card = new ContactCard { Uid = "card-1", FormattedName = "Alice" };
            Check.True(ImportIdentity.ContactRemoteId(card).StartsWith("pocketmail.con.", StringComparison.Ordinal), "Identity: contact remote id prefix");
            Check.Equal(ImportIdentity.ContactRemoteId(card), ImportIdentity.ContactRemoteId(new ContactCard { Uid = "card-1" }), "Identity: contact id stable by UID");
            Check.True(ImportIdentity.ContactRemoteId(card).Length < 64, "Identity: contact remote id compact");
        }
    }
}
