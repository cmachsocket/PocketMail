using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;
using Windows.ApplicationModel.Appointments;

namespace PocketMail.Services
{
    /// <summary>
    /// Writes parsed calendar events into a dedicated Windows appointment calendar (visible in the
    /// system Calendar app). Re-importing updates existing events by stable RoamingId.
    /// </summary>
    public sealed class SystemCalendarWriter : ISystemCalendarWriter
    {
        public async Task<SystemWriteResult> ImportAsync(IList<CalendarEvent> events, string calendarName, CancellationToken ct)
        {
            var result = new SystemWriteResult();
            if (events == null || events.Count == 0) return result;
            if (string.IsNullOrWhiteSpace(calendarName)) calendarName = "轻邮导入";
            calendarName = calendarName.Trim();

            AppointmentStore store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadWrite);
            AppointmentCalendar calendar = await GetOrCreateCalendarAsync(store, calendarName);

            for (int i = 0; i < events.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                CalendarEvent ev = events[i];
                string label = string.IsNullOrWhiteSpace(ev.Summary) ? "未命名日程" : ev.Summary;
                try
                {
                    string remoteId = ImportIdentity.CalendarRemoteId(ev);
                    Appointment appointment = null;
                    IReadOnlyList<string> localIds = await store.FindLocalIdsFromRoamingIdAsync(remoteId);
                    if (localIds != null && localIds.Count > 0)
                    {
                        for (int k = 0; k < localIds.Count; k++)
                        {
                            Appointment candidate = await calendar.GetAppointmentAsync(localIds[k]);
                            if (candidate != null) { appointment = candidate; break; }
                        }
                    }
                    bool isUpdate = appointment != null;
                    if (appointment == null) appointment = new Appointment();
                    if (string.IsNullOrEmpty(appointment.RoamingId)) appointment.RoamingId = remoteId;
                    ApplyFields(appointment, ev);
                    await calendar.SaveAppointmentAsync(appointment);
                    if (isUpdate) result.Updated++;
                    else result.Imported++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add(label + "：" + ex.Message);
                }
            }
            return result;
        }

        private static async Task<AppointmentCalendar> GetOrCreateCalendarAsync(AppointmentStore store, string calendarName)
        {
            IReadOnlyList<AppointmentCalendar> calendars = await store.FindAppointmentCalendarsAsync();
            AppointmentCalendar found = null;
            if (calendars != null)
            {
                for (int i = 0; i < calendars.Count; i++)
                {
                    if (string.Equals(calendars[i].DisplayName, calendarName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = calendars[i];
                        break;
                    }
                }
            }
            if (found == null)
            {
                found = await store.CreateAppointmentCalendarAsync(calendarName);
            }
            try
            {
                if (found.OtherAppReadAccess != AppointmentCalendarOtherAppReadAccess.Full)
                {
                    found.OtherAppReadAccess = AppointmentCalendarOtherAppReadAccess.Full;
                    await found.SaveAsync();
                }
            }
            catch
            {
                // Visibility adjustment is best-effort; the calendar itself still works.
            }
            return found;
        }

        private static void ApplyFields(Appointment appointment, CalendarEvent ev)
        {
            appointment.Subject = string.IsNullOrWhiteSpace(ev.Summary) ? "未命名日程" : ev.Summary.Trim();
            appointment.Location = ev.Location ?? string.Empty;
            appointment.Details = ev.Description ?? string.Empty;
            try { appointment.DetailsKind = AppointmentDetailsKind.PlainText; } catch { }
            appointment.StartTime = ev.StartTime;
            TimeSpan duration = ev.EndTime - ev.StartTime;
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            appointment.Duration = duration;
            appointment.AllDay = ev.IsAllDay;
            if (ev.IsFree) appointment.BusyStatus = AppointmentBusyStatus.Free;
            else if (ev.IsTentative) appointment.BusyStatus = AppointmentBusyStatus.Tentative;
            else appointment.BusyStatus = AppointmentBusyStatus.Busy;
            appointment.Sensitivity = ev.IsPrivate ? AppointmentSensitivity.Private : AppointmentSensitivity.Public;
            appointment.Reminder = ev.ReminderMinutesBefore.HasValue
                ? (TimeSpan?)TimeSpan.FromMinutes(ev.ReminderMinutesBefore.Value)
                : null;
            appointment.IsCanceledMeeting = ev.IsCancelled;

            if (!string.IsNullOrWhiteSpace(ev.OrganizerAddress) || !string.IsNullOrWhiteSpace(ev.OrganizerName))
            {
                appointment.Organizer = new AppointmentOrganizer
                {
                    DisplayName = ev.OrganizerName ?? string.Empty,
                    Address = ev.OrganizerAddress ?? string.Empty
                };
            }
            else
            {
                appointment.Organizer = null;
            }

            appointment.Invitees.Clear();
            if (ev.Attendees != null)
            {
                for (int i = 0; i < ev.Attendees.Count; i++)
                {
                    CalendarParticipant attendee = ev.Attendees[i];
                    if (string.IsNullOrWhiteSpace(attendee.Address) && string.IsNullOrWhiteSpace(attendee.Name)) continue;
                    appointment.Invitees.Add(new AppointmentInvitee
                    {
                        DisplayName = attendee.Name ?? string.Empty,
                        Address = attendee.Address ?? string.Empty
                    });
                }
            }

            appointment.Recurrence = BuildRecurrence(ev);
            appointment.Uri = TryCreateUri(ev.Url);
        }

        private static Uri TryCreateUri(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            Uri uri;
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) &&
                (string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(uri.Scheme, "mailto", StringComparison.OrdinalIgnoreCase)))
                return uri;
            return null;
        }

        private static AppointmentRecurrence BuildRecurrence(CalendarEvent ev)
        {
            CalendarRecurrenceRule rule = ev.Recurrence;
            if (rule == null || rule.Frequency == CalendarRecurrenceFrequency.None) return null;
            var recurrence = new AppointmentRecurrence();
            recurrence.Interval = (uint)(rule.Interval > 0 ? rule.Interval : 1);
            if (rule.Count.HasValue && rule.Count.Value > 0) recurrence.Occurrences = (uint?)rule.Count.Value;
            if (rule.Until.HasValue) recurrence.Until = rule.Until;

            switch (rule.Frequency)
            {
                case CalendarRecurrenceFrequency.Daily:
                    recurrence.Unit = AppointmentRecurrenceUnit.Daily;
                    break;

                case CalendarRecurrenceFrequency.Weekly:
                    recurrence.Unit = AppointmentRecurrenceUnit.Weekly;
                    if (rule.DaysOfWeek != null && rule.DaysOfWeek.Count > 0)
                        recurrence.DaysOfWeek = ToDaysOfWeek(rule.DaysOfWeek);
                    else
                        recurrence.DaysOfWeek = ToDayFlag(ev.StartTime.DayOfWeek);
                    break;

                case CalendarRecurrenceFrequency.Monthly:
                    if (rule.Ordinal.HasValue && rule.DaysOfWeek != null && rule.DaysOfWeek.Count > 0)
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.Monthly;
                        recurrence.WeekOfMonth = ToWeekOfMonth(rule.Ordinal.Value);
                        recurrence.DaysOfWeek = ToDayFlag(rule.DaysOfWeek[0]);
                    }
                    else if (rule.DayOfMonth.HasValue && rule.DayOfMonth.Value > 0)
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.MonthlyOnDay;
                        recurrence.Day = (uint)rule.DayOfMonth.Value;
                    }
                    else
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.Monthly;
                    }
                    break;

                case CalendarRecurrenceFrequency.Yearly:
                    if (rule.Month.HasValue || (rule.DayOfMonth.HasValue && rule.DayOfMonth.Value > 0))
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.YearlyOnDay;
                        recurrence.Month = (uint)(rule.Month.HasValue ? rule.Month.Value : ev.StartTime.Month);
                        if (rule.DayOfMonth.HasValue && rule.DayOfMonth.Value > 0)
                            recurrence.Day = (uint)rule.DayOfMonth.Value;
                        else
                            recurrence.Day = (uint)ev.StartTime.Day;
                    }
                    else if (rule.Ordinal.HasValue && rule.DaysOfWeek != null && rule.DaysOfWeek.Count > 0)
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.Yearly;
                        recurrence.Month = (uint)(rule.Month.HasValue ? rule.Month.Value : ev.StartTime.Month);
                        recurrence.WeekOfMonth = ToWeekOfMonth(rule.Ordinal.Value);
                        recurrence.DaysOfWeek = ToDayFlag(rule.DaysOfWeek[0]);
                    }
                    else
                    {
                        recurrence.Unit = AppointmentRecurrenceUnit.Yearly;
                    }
                    break;
            }
            return recurrence;
        }

        private static AppointmentDaysOfWeek ToDaysOfWeek(List<DayOfWeek> days)
        {
            AppointmentDaysOfWeek flags = AppointmentDaysOfWeek.None;
            for (int i = 0; i < days.Count; i++) flags |= ToDayFlag(days[i]);
            return flags;
        }

        private static AppointmentDaysOfWeek ToDayFlag(DayOfWeek day)
        {
            switch (day)
            {
                case DayOfWeek.Sunday: return AppointmentDaysOfWeek.Sunday;
                case DayOfWeek.Monday: return AppointmentDaysOfWeek.Monday;
                case DayOfWeek.Tuesday: return AppointmentDaysOfWeek.Tuesday;
                case DayOfWeek.Wednesday: return AppointmentDaysOfWeek.Wednesday;
                case DayOfWeek.Thursday: return AppointmentDaysOfWeek.Thursday;
                case DayOfWeek.Friday: return AppointmentDaysOfWeek.Friday;
                case DayOfWeek.Saturday: return AppointmentDaysOfWeek.Saturday;
                default: return AppointmentDaysOfWeek.None;
            }
        }

        private static AppointmentWeekOfMonth ToWeekOfMonth(int ordinal)
        {
            if (ordinal < 0) return AppointmentWeekOfMonth.Last;
            switch (ordinal)
            {
                case 1: return AppointmentWeekOfMonth.First;
                case 2: return AppointmentWeekOfMonth.Second;
                case 3: return AppointmentWeekOfMonth.Third;
                case 4: return AppointmentWeekOfMonth.Fourth;
                default: return AppointmentWeekOfMonth.Last;
            }
        }
    }
}
