using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Lenient iCalendar (RFC 5545) parser for VEVENT components: line unfolding, parameters,
    /// DATE / DATE-TIME / UTC / TZID (with VTIMEZONE support), DURATION, RRULE, VALARM and participants.
    /// </summary>
    public static class IcsParser
    {
        private static readonly Regex DurationRegex = new Regex(
            @"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Dictionary<string, string> IanaToWindows = CreateIanaMap();

        public static List<CalendarEvent> Parse(string text)
        {
            return Parse(text, TimeZoneInfo.Local);
        }

        public static List<CalendarEvent> Parse(string text, TimeZoneInfo defaultTimeZone)
        {
            if (defaultTimeZone == null) defaultTimeZone = TimeZoneInfo.Utc;
            var result = new List<CalendarEvent>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            if (text[0] == '\uFEFF') text = text.Substring(1);

            List<Component> roots = ParseComponents(text);
            var timeZones = new Dictionary<string, VTimeZone>(StringComparer.OrdinalIgnoreCase);
            CollectTimeZones(roots, timeZones);
            var resolver = new TimeZoneResolver(timeZones, defaultTimeZone);

            var events = new List<Component>();
            CollectEvents(roots, events);
            for (int i = 0; i < events.Count; i++)
            {
                CalendarEvent parsed = ParseEvent(events[i], resolver, defaultTimeZone);
                if (parsed != null) result.Add(parsed);
            }
            return result;
        }

        // ---------------------------------------------------------------------
        // Component tree
        // ---------------------------------------------------------------------

        private sealed class PropertyLine
        {
            public string Name { get; set; }
            public Dictionary<string, List<string>> Parameters { get; set; }
            public string Value { get; set; }
        }

        private sealed class Component
        {
            public string Name { get; set; }
            public List<PropertyLine> Properties { get; set; }
            public List<Component> Children { get; set; }

            public Component()
            {
                Properties = new List<PropertyLine>();
                Children = new List<Component>();
            }

            public PropertyLine Find(string name)
            {
                for (int i = 0; i < Properties.Count; i++)
                {
                    if (string.Equals(Properties[i].Name, name, StringComparison.OrdinalIgnoreCase)) return Properties[i];
                }
                return null;
            }

            public List<PropertyLine> FindAll(string name)
            {
                var list = new List<PropertyLine>();
                for (int i = 0; i < Properties.Count; i++)
                {
                    if (string.Equals(Properties[i].Name, name, StringComparison.OrdinalIgnoreCase)) list.Add(Properties[i]);
                }
                return list;
            }
        }

        private static List<string> UnfoldLines(string text)
        {
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] raw = normalized.Split('\n');
            var lines = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string line = raw[i];
                if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && lines.Count > 0)
                {
                    lines[lines.Count - 1] = lines[lines.Count - 1] + line.Substring(1);
                }
                else if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }
            return lines;
        }

        private static List<Component> ParseComponents(string text)
        {
            var roots = new List<Component>();
            var stack = new Stack<Component>();
            List<string> lines = UnfoldLines(text);
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = line.Substring(6).Trim().ToUpperInvariant();
                    var component = new Component { Name = name };
                    if (stack.Count > 0) stack.Peek().Children.Add(component);
                    else roots.Add(component);
                    stack.Push(component);
                }
                else if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
                {
                    string name = line.Substring(4).Trim().ToUpperInvariant();
                    if (stack.Count > 0)
                    {
                        if (string.Equals(stack.Peek().Name, name, StringComparison.OrdinalIgnoreCase)) stack.Pop();
                        else
                        {
                            // Recover from malformed nesting: pop until matching component if present.
                            bool exists = false;
                            foreach (Component c in stack) { if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) { exists = true; break; } }
                            if (exists)
                            {
                                while (stack.Count > 0)
                                {
                                    Component top = stack.Pop();
                                    if (string.Equals(top.Name, name, StringComparison.OrdinalIgnoreCase)) break;
                                }
                            }
                        }
                    }
                }
                else if (stack.Count > 0)
                {
                    PropertyLine property = ParsePropertyLine(line);
                    if (property != null) stack.Peek().Properties.Add(property);
                }
            }
            return roots;
        }

        private static void CollectTimeZones(List<Component> roots, Dictionary<string, VTimeZone> map)
        {
            for (int i = 0; i < roots.Count; i++)
            {
                CollectTimeZonesIn(roots[i], map);
            }
        }

        private static void CollectTimeZonesIn(Component component, Dictionary<string, VTimeZone> map)
        {
            if (string.Equals(component.Name, "VTIMEZONE", StringComparison.OrdinalIgnoreCase))
            {
                VTimeZone zone = ParseTimeZone(component);
                if (zone != null && !string.IsNullOrEmpty(zone.Id)) map[zone.Id] = zone;
                return;
            }
            for (int i = 0; i < component.Children.Count; i++) CollectTimeZonesIn(component.Children[i], map);
        }

        private static void CollectEvents(List<Component> roots, List<Component> events)
        {
            for (int i = 0; i < roots.Count; i++) CollectEventsIn(roots[i], events);
        }

        private static void CollectEventsIn(Component component, List<Component> events)
        {
            if (string.Equals(component.Name, "VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                events.Add(component);
                return;
            }
            for (int i = 0; i < component.Children.Count; i++) CollectEventsIn(component.Children[i], events);
        }

        // ---------------------------------------------------------------------
        // Content line parsing
        // ---------------------------------------------------------------------

        private static PropertyLine ParsePropertyLine(string line)
        {
            int colon = IndexOfOutsideQuotes(line, ':');
            if (colon <= 0) return null;
            string left = line.Substring(0, colon);
            string value = line.Substring(colon + 1);

            List<string> parts = SplitOutsideQuotes(left, ';');
            if (parts.Count == 0) return null;
            string name = parts[0].Trim();
            int dot = name.LastIndexOf('.');
            if (dot >= 0) name = name.Substring(dot + 1);
            name = name.ToUpperInvariant();
            if (name.Length == 0) return null;

            var parameters = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < parts.Count; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0)
                {
                    AddParameterValue(parameters, part.ToUpperInvariant(), string.Empty);
                    continue;
                }
                string paramName = part.Substring(0, eq).Trim().ToUpperInvariant();
                string paramValue = part.Substring(eq + 1).Trim();
                List<string> values = SplitOutsideQuotes(paramValue, ',');
                for (int k = 0; k < values.Count; k++)
                    AddParameterValue(parameters, paramName, DecodeParameterValue(values[k]));
            }

            return new PropertyLine { Name = name, Parameters = parameters, Value = value };
        }

        private static void AddParameterValue(Dictionary<string, List<string>> parameters, string name, string value)
        {
            List<string> list;
            if (!parameters.TryGetValue(name, out list))
            {
                list = new List<string>();
                parameters[name] = list;
            }
            list.Add(value);
        }

        private static string GetParameter(PropertyLine property, string name)
        {
            if (property == null || property.Parameters == null) return null;
            List<string> values;
            if (!property.Parameters.TryGetValue(name, out values) || values.Count == 0) return null;
            return values[0];
        }

        private static bool HasParameterValue(PropertyLine property, string name, string value)
        {
            if (property == null || property.Parameters == null) return false;
            List<string> values;
            if (!property.Parameters.TryGetValue(name, out values)) return false;
            for (int i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static int IndexOfOutsideQuotes(string text, char target)
        {
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"') quoted = !quoted;
                else if (c == target && !quoted) return i;
            }
            return -1;
        }

        private static List<string> SplitOutsideQuotes(string text, char separator)
        {
            var parts = new List<string>();
            if (text == null) return parts;
            bool quoted = false;
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"') quoted = !quoted;
                else if (c == separator && !quoted)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(text.Substring(start));
            return parts;
        }

        private static string DecodeParameterValue(string text)
        {
            if (text == null) return string.Empty;
            string value = text.Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2);
            // RFC 6868 parameter value encoding: ^n newline, ^' quote, ^^ caret.
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '^' && i + 1 < value.Length)
                {
                    char next = value[i + 1];
                    if (next == 'n' || next == 'N') { sb.Append('\n'); i++; continue; }
                    if (next == '\'') { sb.Append('"'); i++; continue; }
                    if (next == '^') { sb.Append('^'); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string UnescapeText(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\\' && i + 1 < value.Length)
                {
                    char next = value[i + 1];
                    if (next == 'n' || next == 'N') { sb.Append('\n'); i++; continue; }
                    if (next == '\\' || next == ',' || next == ';' || next == ':') { sb.Append(next); i++; continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------------
        // Event parsing
        // ---------------------------------------------------------------------

        private static CalendarEvent ParseEvent(Component component, TimeZoneResolver resolver, TimeZoneInfo defaultZone)
        {
            PropertyLine startProp = component.Find("DTSTART");
            if (startProp == null) return null;
            ParsedDate startDate;
            if (!TryParseDateProperty(startProp, out startDate)) return null;

            var ev = new CalendarEvent();
            ev.IsAllDay = startDate.IsAllDay;
            ev.StartTime = resolver.Resolve(startDate);

            PropertyLine endProp = component.Find("DTEND");
            PropertyLine durationProp = component.Find("DURATION");
            ParsedDate endDate;
            if (endProp != null && TryParseDateProperty(endProp, out endDate))
            {
                ev.EndTime = resolver.Resolve(endDate);
            }
            else if (durationProp != null)
            {
                TimeSpan duration;
                bool negative;
                if (TryParseDuration(durationProp.Value, out duration, out negative) && !negative)
                    ev.EndTime = ev.StartTime.Add(duration);
                else
                    ev.EndTime = DefaultEnd(ev.StartTime, ev.IsAllDay);
            }
            else
            {
                ev.EndTime = DefaultEnd(ev.StartTime, ev.IsAllDay);
            }
            if (ev.EndTime < ev.StartTime) ev.EndTime = ev.IsAllDay ? ev.StartTime.AddDays(1) : ev.StartTime;

            PropertyLine prop = component.Find("UID");
            if (prop != null) ev.Uid = UnescapeText(prop.Value.Trim());
            prop = component.Find("RECURRENCE-ID");
            if (prop != null) ev.RecurrenceId = prop.Value.Trim();
            prop = component.Find("SUMMARY");
            if (prop != null) ev.Summary = UnescapeText(prop.Value).Trim();
            prop = component.Find("DESCRIPTION");
            if (prop != null) ev.Description = UnescapeText(prop.Value).Trim();
            prop = component.Find("LOCATION");
            if (prop != null) ev.Location = UnescapeText(prop.Value).Trim();
            prop = component.Find("URL");
            if (prop != null) ev.Url = UnescapeText(prop.Value).Trim();
            prop = component.Find("STATUS");
            if (prop != null)
            {
                ev.Status = prop.Value.Trim().ToUpperInvariant();
                ev.IsCancelled = ev.Status == "CANCELLED";
                ev.IsTentative = ev.Status == "TENTATIVE";
            }
            prop = component.Find("CLASS");
            if (prop != null)
            {
                string cls = prop.Value.Trim().ToUpperInvariant();
                ev.IsPrivate = cls == "PRIVATE" || cls == "CONFIDENTIAL";
            }
            prop = component.Find("TRANSP");
            if (prop != null) ev.IsFree = string.Equals(prop.Value.Trim(), "TRANSPARENT", StringComparison.OrdinalIgnoreCase);

            prop = component.Find("ORGANIZER");
            if (prop != null)
            {
                CalendarParticipant organizer = ParseParticipant(prop);
                ev.OrganizerName = organizer.Name;
                ev.OrganizerAddress = organizer.Address;
            }
            List<PropertyLine> attendees = component.FindAll("ATTENDEE");
            for (int i = 0; i < attendees.Count; i++)
            {
                CalendarParticipant attendee = ParseParticipant(attendees[i]);
                if (!string.IsNullOrEmpty(attendee.Address) || !string.IsNullOrEmpty(attendee.Name)) ev.Attendees.Add(attendee);
            }

            prop = component.Find("RRULE");
            if (prop != null)
            {
                CalendarRecurrenceRule rule = ParseRecurrence(prop, resolver);
                if (rule != null)
                {
                    if (rule.Frequency == CalendarRecurrenceFrequency.Weekly && rule.DaysOfWeek.Count == 0)
                        rule.DaysOfWeek.Add(ev.StartTime.DayOfWeek);
                    ev.Recurrence = rule;
                }
            }

            ParseAlarm(component, ev, resolver, defaultZone);
            return ev;
        }

        private static DateTimeOffset DefaultEnd(DateTimeOffset start, bool allDay)
        {
            return allDay ? start.AddDays(1) : start;
        }

        private static CalendarParticipant ParseParticipant(PropertyLine prop)
        {
            var participant = new CalendarParticipant();
            participant.Name = GetParameter(prop, "CN") ?? string.Empty;
            string value = (prop.Value ?? string.Empty).Trim();
            if (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) value = value.Substring(7);
            participant.Address = UnescapeText(value);
            return participant;
        }

        private static void ParseAlarm(Component vevent, CalendarEvent ev, TimeZoneResolver resolver, TimeZoneInfo defaultZone)
        {
            for (int i = 0; i < vevent.Children.Count; i++)
            {
                Component child = vevent.Children[i];
                if (!string.Equals(child.Name, "VALARM", StringComparison.OrdinalIgnoreCase)) continue;
                PropertyLine action = child.Find("ACTION");
                if (action != null && string.Equals(action.Value.Trim(), "NONE", StringComparison.OrdinalIgnoreCase)) continue;
                PropertyLine trigger = child.Find("TRIGGER");
                if (trigger == null) continue;
                string related = GetParameter(trigger, "RELATED");
                if (!string.IsNullOrEmpty(related) && string.Equals(related, "END", StringComparison.OrdinalIgnoreCase)) continue;
                string valueType = GetParameter(trigger, "VALUE");
                if (!string.IsNullOrEmpty(valueType) && string.Equals(valueType, "DATE-TIME", StringComparison.OrdinalIgnoreCase))
                {
                    ParsedDate when;
                    if (!TryParseDate(trigger.Value, null, null, out when)) continue;
                    DateTimeOffset triggerTime = resolver.Resolve(when);
                    double minutes = (ev.StartTime - triggerTime).TotalMinutes;
                    if (minutes >= 0 && minutes <= 7 * 24 * 60)
                    {
                        ev.ReminderMinutesBefore = (int)Math.Round(minutes);
                        return;
                    }
                    continue;
                }
                TimeSpan duration;
                bool negative;
                if (!TryParseDuration(trigger.Value, out duration, out negative)) continue;
                if (!negative && duration > TimeSpan.Zero) continue; // alarms after the start are not supported
                double before = Math.Abs(duration.TotalMinutes);
                if (before >= 0 && before <= 7 * 24 * 60)
                {
                    ev.ReminderMinutesBefore = (int)Math.Round(before);
                    return;
                }
            }
        }

        // ---------------------------------------------------------------------
        // Dates, durations, RRULE
        // ---------------------------------------------------------------------

        private sealed class ParsedDate
        {
            public DateTime Local;
            public bool IsAllDay;
            public bool IsUtc;
            public string TimeZoneId;
        }

        private static bool TryParseDateProperty(PropertyLine property, out ParsedDate value)
        {
            return TryParseDate(property.Value, GetParameter(property, "TZID"), GetParameter(property, "VALUE"), out value);
        }

        private static bool TryParseDate(string rawValue, string tzid, string valueType, out ParsedDate value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(rawValue)) return false;
            string text = rawValue.Trim();
            bool allDay = !string.IsNullOrEmpty(valueType) && string.Equals(valueType.Trim(), "DATE", StringComparison.OrdinalIgnoreCase);
            bool utc = false;
            if (text.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
            {
                utc = true;
                text = text.Substring(0, text.Length - 1);
            }
            string datePart = text;
            string timePart = string.Empty;
            int t = text.IndexOf('T');
            if (t >= 0)
            {
                datePart = text.Substring(0, t);
                timePart = text.Substring(t + 1);
            }
            datePart = datePart.Replace("-", string.Empty);
            if (datePart.Length != 8) return false;
            int year, month, day;
            if (!int.TryParse(datePart.Substring(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out year)) return false;
            if (!int.TryParse(datePart.Substring(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out month)) return false;
            if (!int.TryParse(datePart.Substring(6, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out day)) return false;

            int hour = 0, minute = 0, second = 0;
            if (timePart.Length > 0)
            {
                timePart = timePart.Replace(":", string.Empty);
                if (timePart.Length != 4 && timePart.Length != 6) return false;
                if (!int.TryParse(timePart.Substring(0, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out hour)) return false;
                if (!int.TryParse(timePart.Substring(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out minute)) return false;
                if (timePart.Length == 6 && !int.TryParse(timePart.Substring(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out second)) return false;
                if (second == 60) second = 59;
                if (hour > 23 || minute > 59 || second > 59) return false;
            }
            else
            {
                allDay = true;
            }

            try
            {
                DateTime local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
                value = new ParsedDate
                {
                    Local = local,
                    IsAllDay = allDay,
                    IsUtc = utc && !allDay,
                    TimeZoneId = string.IsNullOrEmpty(tzid) ? null : tzid.Trim().Trim('"')
                };
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        private static bool TryParseDuration(string raw, out TimeSpan duration, out bool negative)
        {
            duration = TimeSpan.Zero;
            negative = false;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            Match match = DurationRegex.Match(raw.Trim());
            if (!match.Success) return false;
            bool any = false;
            double totalSeconds = 0;
            try
            {
                if (match.Groups[2].Success) { totalSeconds += double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) * 7 * 86400; any = true; }
                if (match.Groups[3].Success) { totalSeconds += double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) * 86400; any = true; }
                if (match.Groups[4].Success) { totalSeconds += double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) * 3600; any = true; }
                if (match.Groups[5].Success) { totalSeconds += double.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture) * 60; any = true; }
                if (match.Groups[6].Success) { totalSeconds += double.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture); any = true; }
            }
            catch (OverflowException)
            {
                return false;
            }
            if (!any) return false;
            negative = match.Groups[1].Success && match.Groups[1].Value == "-";
            try
            {
                duration = TimeSpan.FromSeconds(Math.Min(totalSeconds, TimeSpan.MaxValue.TotalSeconds));
            }
            catch (OverflowException)
            {
                return false;
            }
            return true;
        }

        private static CalendarRecurrenceRule ParseRecurrence(PropertyLine property, TimeZoneResolver resolver)
        {
            if (property == null) return null;
            var rule = new CalendarRecurrenceRule();
            rule.Raw = property.Value.Trim();
            string[] parts = rule.Raw.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim().ToUpperInvariant();
                string value = part.Substring(eq + 1).Trim();
                if (key == "FREQ")
                {
                    switch (value.ToUpperInvariant())
                    {
                        case "DAILY": rule.Frequency = CalendarRecurrenceFrequency.Daily; break;
                        case "WEEKLY": rule.Frequency = CalendarRecurrenceFrequency.Weekly; break;
                        case "MONTHLY": rule.Frequency = CalendarRecurrenceFrequency.Monthly; break;
                        case "YEARLY": rule.Frequency = CalendarRecurrenceFrequency.Yearly; break;
                    }
                }
                else if (key == "INTERVAL")
                {
                    int interval;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out interval) && interval > 0)
                        rule.Interval = interval;
                }
                else if (key == "COUNT")
                {
                    int count;
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) && count > 0)
                        rule.Count = count;
                }
                else if (key == "UNTIL")
                {
                    ParsedDate until;
                    if (TryParseDate(value, null, null, out until)) rule.Until = resolver.Resolve(until);
                }
                else if (key == "BYDAY")
                {
                    string[] tokens = value.Split(',');
                    for (int k = 0; k < tokens.Length; k++)
                    {
                        DayOfWeek weekday;
                        int ordinal;
                        if (TryParseWeekdayToken(tokens[k], out weekday, out ordinal))
                        {
                            if (!rule.DaysOfWeek.Contains(weekday)) rule.DaysOfWeek.Add(weekday);
                            if (ordinal != 0 && !rule.Ordinal.HasValue) rule.Ordinal = ordinal;
                        }
                    }
                }
                else if (key == "BYMONTHDAY")
                {
                    string[] tokens = value.Split(',');
                    for (int k = 0; k < tokens.Length; k++)
                    {
                        int day;
                        if (int.TryParse(tokens[k].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out day) && day != 0)
                        {
                            rule.DayOfMonth = day;
                            break;
                        }
                    }
                }
                else if (key == "BYMONTH")
                {
                    string[] tokens = value.Split(',');
                    for (int k = 0; k < tokens.Length; k++)
                    {
                        int month;
                        if (int.TryParse(tokens[k].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out month) && month >= 1 && month <= 12)
                        {
                            rule.Month = month;
                            break;
                        }
                    }
                }
            }
            if (rule.Frequency == CalendarRecurrenceFrequency.None) return null;
            return rule;
        }

        private static bool TryParseWeekdayToken(string token, out DayOfWeek weekday, out int ordinal)
        {
            weekday = DayOfWeek.Monday;
            ordinal = 0;
            if (string.IsNullOrWhiteSpace(token)) return false;
            string text = token.Trim().ToUpperInvariant();
            if (text.Length < 2) return false;
            string code = text.Substring(text.Length - 2);
            string prefix = text.Substring(0, text.Length - 2);
            if (prefix.Length > 0)
            {
                int parsed;
                if (!int.TryParse(prefix, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed)) return false;
                if (parsed == 0) return false;
                ordinal = parsed;
            }
            switch (code)
            {
                case "SU": weekday = DayOfWeek.Sunday; return true;
                case "MO": weekday = DayOfWeek.Monday; return true;
                case "TU": weekday = DayOfWeek.Tuesday; return true;
                case "WE": weekday = DayOfWeek.Wednesday; return true;
                case "TH": weekday = DayOfWeek.Thursday; return true;
                case "FR": weekday = DayOfWeek.Friday; return true;
                case "SA": weekday = DayOfWeek.Saturday; return true;
                default: return false;
            }
        }

        // ---------------------------------------------------------------------
        // Time zones (VTIMEZONE + system fallback)
        // ---------------------------------------------------------------------

        private sealed class TimeZoneResolver
        {
            private readonly Dictionary<string, VTimeZone> _zones;
            private readonly TimeZoneInfo _defaultZone;

            public TimeZoneResolver(Dictionary<string, VTimeZone> zones, TimeZoneInfo defaultZone)
            {
                _zones = zones;
                _defaultZone = defaultZone;
            }

            public DateTimeOffset Resolve(ParsedDate date)
            {
                if (date.IsAllDay)
                {
                    TimeSpan offset = SafeOffset(_defaultZone.GetUtcOffset(date.Local));
                    return new DateTimeOffset(date.Local, offset);
                }
                if (date.IsUtc)
                {
                    return new DateTimeOffset(DateTime.SpecifyKind(date.Local, DateTimeKind.Utc));
                }
                if (!string.IsNullOrEmpty(date.TimeZoneId))
                {
                    return new DateTimeOffset(date.Local, SafeOffset(GetTimeZoneOffset(date.TimeZoneId, date.Local)));
                }
                return new DateTimeOffset(date.Local, SafeOffset(_defaultZone.GetUtcOffset(date.Local)));
            }

            private TimeSpan GetTimeZoneOffset(string tzid, DateTime local)
            {
                VTimeZone zone;
                if (_zones != null && _zones.TryGetValue(tzid, out zone) && zone != null)
                    return zone.GetOffset(local);

                TimeZoneInfo system = FindSystemTimeZone(tzid);
                if (system != null)
                {
                    try { return system.GetUtcOffset(local); }
                    catch { }
                }
                return _defaultZone.GetUtcOffset(local);
            }

            private static TimeSpan SafeOffset(TimeSpan offset)
            {
                double minutes = Math.Round(offset.TotalMinutes);
                if (minutes > 14 * 60) minutes = 14 * 60;
                if (minutes < -14 * 60) minutes = -14 * 60;
                return TimeSpan.FromMinutes(minutes);
            }
        }

        private static Dictionary<string, string> CreateIanaMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            map["UTC"] = "UTC";
            map["Etc/UTC"] = "UTC";
            map["GMT"] = "GMT Standard Time";
            map["Asia/Shanghai"] = "China Standard Time";
            map["Asia/Chongqing"] = "China Standard Time";
            map["Asia/Hong_Kong"] = "Hong Kong Standard Time";
            map["Asia/Macau"] = "China Standard Time";
            map["Asia/Taipei"] = "Taipei Standard Time";
            map["Asia/Tokyo"] = "Tokyo Standard Time";
            map["Asia/Seoul"] = "Korea Standard Time";
            map["Asia/Singapore"] = "Singapore Standard Time";
            map["Asia/Kolkata"] = "India Standard Time";
            map["Asia/Calcutta"] = "India Standard Time";
            map["Asia/Dubai"] = "Arabian Standard Time";
            map["Asia/Bangkok"] = "SE Asia Standard Time";
            map["Europe/London"] = "GMT Standard Time";
            map["Europe/Dublin"] = "GMT Standard Time";
            map["Europe/Paris"] = "Romance Standard Time";
            map["Europe/Berlin"] = "W. Europe Standard Time";
            map["Europe/Madrid"] = "Romance Standard Time";
            map["Europe/Rome"] = "W. Europe Standard Time";
            map["Europe/Moscow"] = "Russian Standard Time";
            map["America/New_York"] = "Eastern Standard Time";
            map["America/Chicago"] = "Central Standard Time";
            map["America/Denver"] = "Mountain Standard Time";
            map["America/Los_Angeles"] = "Pacific Standard Time";
            map["America/Toronto"] = "Eastern Standard Time";
            map["America/Vancouver"] = "Pacific Standard Time";
            map["America/Sao_Paulo"] = "E. South America Standard Time";
            map["Australia/Sydney"] = "AUS Eastern Standard Time";
            map["Australia/Melbourne"] = "AUS Eastern Standard Time";
            map["Pacific/Auckland"] = "New Zealand Standard Time";
            map["Africa/Cairo"] = "Egypt Standard Time";
            map["Africa/Johannesburg"] = "South Africa Standard Time";
            return map;
        }

        private static TimeZoneInfo FindSystemTimeZone(string tzid)
        {
            if (string.IsNullOrWhiteSpace(tzid)) return null;
            string cleaned = tzid.Trim();
            if (cleaned.StartsWith("/", StringComparison.Ordinal)) cleaned = cleaned.TrimStart('/');
            try { return TimeZoneInfo.FindSystemTimeZoneById(cleaned); }
            catch { }

            string mapped;
            if (IanaToWindows.TryGetValue(cleaned, out mapped))
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(mapped); }
                catch { }
            }
            foreach (KeyValuePair<string, string> pair in IanaToWindows)
            {
                if (cleaned.EndsWith("/" + pair.Key, StringComparison.OrdinalIgnoreCase))
                {
                    try { return TimeZoneInfo.FindSystemTimeZoneById(pair.Value); }
                    catch { }
                }
            }
            // Some servers use the Windows ID directly with spaces replaced or different case.
            try
            {
                foreach (TimeZoneInfo zone in TimeZoneInfo.GetSystemTimeZones())
                {
                    if (string.Equals(zone.Id, cleaned, StringComparison.OrdinalIgnoreCase)) return zone;
                }
            }
            catch { }
            return null;
        }

        private sealed class VTimeZone
        {
            public string Id { get; set; }
            public List<VTimeZoneObservance> Observances { get; set; }

            public VTimeZone()
            {
                Observances = new List<VTimeZoneObservance>();
            }

            public TimeSpan GetOffset(DateTime local)
            {
                if (Observances.Count == 0) return TimeSpan.Zero;
                bool foundBefore = false;
                DateTime bestLocal = DateTime.MinValue;
                TimeSpan bestOffset = TimeSpan.Zero;

                for (int i = 0; i < Observances.Count; i++)
                {
                    VTimeZoneObservance observance = Observances[i];
                    List<DateTime> transitions = observance.GetTransitions(local.Year);
                    for (int k = 0; k < transitions.Count; k++)
                    {
                        DateTime transition = transitions[k];
                        if (transition <= local)
                        {
                            if (!foundBefore || transition > bestLocal)
                            {
                                foundBefore = true;
                                bestLocal = transition;
                                bestOffset = observance.OffsetTo;
                            }
                        }
                    }
                }
                if (foundBefore) return bestOffset;

                VTimeZoneObservance earliest = Observances[0];
                for (int i = 1; i < Observances.Count; i++)
                {
                    if (Observances[i].LocalStart < earliest.LocalStart) earliest = Observances[i];
                }
                return earliest.OffsetFrom;
            }
        }

        private sealed class VTimeZoneObservance
        {
            public DateTime LocalStart { get; set; }
            public TimeSpan OffsetFrom { get; set; }
            public TimeSpan OffsetTo { get; set; }
            public string RRule { get; set; }
            public List<DateTime> RDates { get; set; }

            public VTimeZoneObservance()
            {
                RDates = new List<DateTime>();
            }

            public List<DateTime> GetTransitions(int targetYear)
            {
                var result = new List<DateTime>();
                result.Add(LocalStart);
                if (RDates != null)
                {
                    for (int i = 0; i < RDates.Count; i++) result.Add(RDates[i]);
                }
                if (string.IsNullOrEmpty(RRule)) return result;

                Dictionary<string, string> fields = ParseRuleFields(RRule);
                string freq;
                if (!fields.TryGetValue("FREQ", out freq) || !string.Equals(freq, "YEARLY", StringComparison.OrdinalIgnoreCase)) return result;
                int interval = 1;
                string intervalText;
                if (fields.TryGetValue("INTERVAL", out intervalText)) int.TryParse(intervalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out interval);
                if (interval <= 0) interval = 1;
                string untilText;
                DateTime? until = null;
                if (fields.TryGetValue("UNTIL", out untilText))
                {
                    ParsedDate untilDate;
                    if (TryParseDate(untilText, null, null, out untilDate)) until = untilDate.Local.Date;
                }

                int fromYear = Math.Max(LocalStart.Year, targetYear - 1);
                int toYear = targetYear + 1;
                for (int year = fromYear; year <= toYear; year++)
                {
                    if ((year - LocalStart.Year) % interval != 0) continue;
                    DateTime? transition = ComputeAnnualTransition(fields, year);
                    if (!transition.HasValue) continue;
                    if (transition.Value < LocalStart) continue;
                    if (until.HasValue && transition.Value.Date > until.Value) continue;
                    result.Add(transition.Value);
                }
                return result;
            }

            private DateTime? ComputeAnnualTransition(Dictionary<string, string> fields, int year)
            {
                int month = LocalStart.Month;
                string text;
                if (fields.TryGetValue("BYMONTH", out text))
                {
                    int parsed;
                    if (int.TryParse(text.Split(',')[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed >= 1 && parsed <= 12)
                        month = parsed;
                }
                int daysInMonth = DateTime.DaysInMonth(year, month);
                int day = Math.Min(LocalStart.Day, daysInMonth);

                if (fields.TryGetValue("BYMONTHDAY", out text))
                {
                    int parsed;
                    if (int.TryParse(text.Split(',')[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed != 0)
                    {
                        day = parsed > 0 ? Math.Min(parsed, daysInMonth) : daysInMonth + 1 + parsed;
                        if (day < 1) day = 1;
                    }
                }
                else if (fields.TryGetValue("BYDAY", out text))
                {
                    string token = text.Split(',')[0].Trim();
                    DayOfWeek weekday;
                    int ordinal;
                    if (TryParseWeekdayToken(token, out weekday, out ordinal))
                    {
                        int nth = ordinal == 0 ? 1 : ordinal;
                        day = NthWeekdayOfMonth(year, month, weekday, nth);
                        if (day < 1) return null;
                    }
                }
                try
                {
                    return new DateTime(year, month, day, LocalStart.Hour, LocalStart.Minute, LocalStart.Second, DateTimeKind.Unspecified);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return null;
                }
            }

            private static int NthWeekdayOfMonth(int year, int month, DayOfWeek weekday, int ordinal)
            {
                int daysInMonth = DateTime.DaysInMonth(year, month);
                if (ordinal > 0)
                {
                    DateTime first = new DateTime(year, month, 1);
                    int delta = ((int)weekday - (int)first.DayOfWeek + 7) % 7;
                    int day = 1 + delta + (ordinal - 1) * 7;
                    return day <= daysInMonth ? day : -1;
                }
                if (ordinal < 0)
                {
                    DateTime last = new DateTime(year, month, daysInMonth);
                    int delta = ((int)last.DayOfWeek - (int)weekday + 7) % 7;
                    int day = daysInMonth - delta - ((-ordinal) - 1) * 7;
                    return day >= 1 ? day : -1;
                }
                return -1;
            }

            private static Dictionary<string, string> ParseRuleFields(string rrule)
            {
                var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string[] parts = rrule.Split(';');
                for (int i = 0; i < parts.Length; i++)
                {
                    int eq = parts[i].IndexOf('=');
                    if (eq <= 0) continue;
                    fields[parts[i].Substring(0, eq).Trim()] = parts[i].Substring(eq + 1).Trim();
                }
                return fields;
            }
        }

        private static VTimeZone ParseTimeZone(Component component)
        {
            PropertyLine tzidProp = component.Find("TZID");
            if (tzidProp == null || string.IsNullOrWhiteSpace(tzidProp.Value)) return null;
            var zone = new VTimeZone { Id = tzidProp.Value.Trim() };
            for (int i = 0; i < component.Children.Count; i++)
            {
                Component child = component.Children[i];
                if (!string.Equals(child.Name, "STANDARD", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(child.Name, "DAYLIGHT", StringComparison.OrdinalIgnoreCase)) continue;
                PropertyLine startProp = child.Find("DTSTART");
                PropertyLine toProp = child.Find("TZOFFSETTO");
                if (startProp == null || toProp == null) continue;
                ParsedDate startDate;
                if (!TryParseDate(startProp.Value, null, null, out startDate)) continue;
                TimeSpan offsetTo;
                if (!TryParseUtcOffset(toProp.Value, out offsetTo)) continue;
                TimeSpan offsetFrom = offsetTo;
                PropertyLine fromProp = child.Find("TZOFFSETFROM");
                if (fromProp != null) TryParseUtcOffset(fromProp.Value, out offsetFrom);

                var observance = new VTimeZoneObservance
                {
                    LocalStart = startDate.Local,
                    OffsetFrom = offsetFrom,
                    OffsetTo = offsetTo
                };
                PropertyLine rrule = child.Find("RRULE");
                if (rrule != null) observance.RRule = rrule.Value.Trim();
                List<PropertyLine> rdates = child.FindAll("RDATE");
                for (int r = 0; r < rdates.Count; r++)
                {
                    string[] values = rdates[r].Value.Split(',');
                    for (int v = 0; v < values.Length; v++)
                    {
                        ParsedDate parsed;
                        if (TryParseDate(values[v], null, null, out parsed)) observance.RDates.Add(parsed.Local);
                    }
                }
                zone.Observances.Add(observance);
            }
            return zone.Observances.Count > 0 ? zone : null;
        }

        private static bool TryParseUtcOffset(string raw, out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string text = raw.Trim().Replace(":", string.Empty);
            if (text.Length < 5) return false;
            int sign = text[0] == '-' ? -1 : 1;
            if (text[0] != '+' && text[0] != '-') return false;
            int hours, minutes;
            if (!int.TryParse(text.Substring(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out hours)) return false;
            if (!int.TryParse(text.Substring(3, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes)) return false;
            if (hours > 14 || minutes > 59) return false;
            offset = TimeSpan.FromMinutes(sign * (hours * 60 + minutes));
            return true;
        }
    }
}
