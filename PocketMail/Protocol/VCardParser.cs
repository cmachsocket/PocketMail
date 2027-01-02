using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Lenient vCard parser (2.1 / 3.0 / 4.0): folded lines, quoted-printable values, escaped
    /// structured fields (N, ADR, ORG), phone/e-mail/address type parameters and multiple cards per file.
    /// </summary>
    public static class VCardParser
    {
        public static List<ContactCard> Parse(string text)
        {
            var result = new List<ContactCard>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            if (text[0] == '\uFEFF') text = text.Substring(1);

            List<string> lines = UnfoldLines(text);
            ContactCard current = null;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                if (line.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
                {
                    current = new ContactCard();
                    continue;
                }
                if (line.StartsWith("END:VCARD", StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null)
                    {
                        if (HasAnyData(current))
                        {
                            FinalizeCard(current);
                            result.Add(current);
                        }
                        current = null;
                    }
                    continue;
                }
                if (current == null) continue;
                PropertyLine property = ParsePropertyLine(line);
                if (property != null) ApplyProperty(current, property);
            }
            // Tolerate a missing END:VCARD at EOF.
            if (current != null && HasAnyData(current))
            {
                FinalizeCard(current);
                result.Add(current);
            }
            return result;
        }

        public static List<ContactCard> ParseBytes(byte[] data, string charset)
        {
            if (data == null || data.Length == 0) return new List<ContactCard>();
            return Parse(TextUtil.DecodeText(data, charset));
        }

        // ---------------------------------------------------------------------
        // Parsing helpers
        // ---------------------------------------------------------------------

        private sealed class PropertyLine
        {
            public string Name { get; set; }
            public Dictionary<string, List<string>> Parameters { get; set; }
            public string Value { get; set; }
        }

        private static bool IsQuotedPrintableLine(string line)
        {
            return line.IndexOf("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static List<string> UnfoldLines(string text)
        {
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] raw = normalized.Split('\n');
            var lines = new List<string>();
            int i = 0;
            while (i < raw.Length)
            {
                string line = raw[i];
                i++;
                if (line.Length == 0) continue;

                while (i < raw.Length)
                {
                    string next = raw[i];
                    if (next.Length > 0 && (next[0] == ' ' || next[0] == '\t'))
                    {
                        string continuation = next.Substring(1);
                        if (line.EndsWith("=", StringComparison.Ordinal) && IsQuotedPrintableLine(line))
                            line = line.Substring(0, line.Length - 1) + continuation;
                        else
                            line = line + continuation;
                        i++;
                    }
                    else if (line.EndsWith("=", StringComparison.Ordinal) && IsQuotedPrintableLine(line))
                    {
                        // Some vCard 2.1 writers fold quoted-printable with a soft "=" break and no leading space.
                        line = line.Substring(0, line.Length - 1) + next;
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }
                if (line.Length > 0) lines.Add(line);
            }
            return lines;
        }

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
                    // vCard 2.1 bare type flags: TEL;CELL;VOICE:...
                    AddParameter(parameters, "TYPE", part.Trim('"').ToUpperInvariant());
                    continue;
                }
                string paramName = part.Substring(0, eq).Trim().ToUpperInvariant();
                string paramValue = part.Substring(eq + 1).Trim();
                List<string> values = SplitOutsideQuotes(paramValue, ',');
                for (int k = 0; k < values.Count; k++)
                    AddParameter(parameters, paramName, DecodeParameterValue(values[k]));
            }
            return new PropertyLine { Name = name, Parameters = parameters, Value = value };
        }

        private static void AddParameter(Dictionary<string, List<string>> parameters, string name, string value)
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
            List<string> values;
            if (property.Parameters == null || !property.Parameters.TryGetValue(name, out values) || values.Count == 0) return null;
            return values[0];
        }

        private static bool HasType(PropertyLine property, string type)
        {
            List<string> values;
            if (property.Parameters == null || !property.Parameters.TryGetValue("TYPE", out values)) return false;
            for (int i = 0; i < values.Count; i++)
            {
                if (string.Equals(values[i], type, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string DecodeParameterValue(string text)
        {
            if (text == null) return string.Empty;
            string value = text.Trim();
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                value = value.Substring(1, value.Length - 2);
            return value;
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

        private static List<string> SplitUnescaped(string text, char separator)
        {
            var parts = new List<string>();
            if (text == null) return parts;
            var current = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    current.Append(c);
                    current.Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (c == separator)
                {
                    parts.Add(current.ToString());
                    current.Length = 0;
                }
                else
                {
                    current.Append(c);
                }
            }
            parts.Add(current.ToString());
            return parts;
        }

        private static string DecodeValue(PropertyLine property)
        {
            if (property == null) return string.Empty;
            string value = property.Value ?? string.Empty;
            string encoding = GetParameter(property, "ENCODING") ?? string.Empty;
            string charset = GetParameter(property, "CHARSET");

            if (encoding.IndexOf("BASE64", StringComparison.OrdinalIgnoreCase) >= 0 ||
                encoding.Trim().Equals("B", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty; // binary properties (PHOTO, LOGO, SOUND) are not imported
            }
            if (encoding.IndexOf("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                HasType(property, "QUOTED-PRINTABLE"))
            {
                byte[] raw = TextUtil.Latin1Bytes(value);
                byte[] decoded = TextUtil.DecodeQuotedPrintable(raw);
                return TextUtil.DecodeText(decoded, charset);
            }
            return value;
        }

        private static string DecodeSingleValue(PropertyLine property)
        {
            string value = DecodeValue(property);
            return Unescape(value).Trim();
        }

        private static string Unescape(string value)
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
        // Property application
        // ---------------------------------------------------------------------

        private static void ApplyProperty(ContactCard card, PropertyLine property)
        {
            string name = property.Name;
            if (name == "FN")
            {
                if (string.IsNullOrEmpty(card.FormattedName)) card.FormattedName = DecodeSingleValue(property);
            }
            else if (name == "N")
            {
                ApplyStructuredName(card, property);
            }
            else if (name == "NICKNAME")
            {
                if (string.IsNullOrEmpty(card.Nickname)) card.Nickname = DecodeSingleValue(property);
            }
            else if (name == "UID")
            {
                if (string.IsNullOrEmpty(card.Uid)) card.Uid = DecodeSingleValue(property);
            }
            else if (name == "NOTE")
            {
                string note = DecodeSingleValue(property);
                if (note.Length > 0)
                {
                    if (card.Notes.Length > 0) card.Notes = card.Notes + "\n" + note;
                    else card.Notes = note;
                }
            }
            else if (name == "ORG")
            {
                ApplyOrganization(card, property);
            }
            else if (name == "TITLE" || name == "ROLE")
            {
                if (string.IsNullOrEmpty(card.JobTitle)) card.JobTitle = DecodeSingleValue(property);
            }
            else if (name == "TEL")
            {
                string number = DecodeSingleValue(property);
                if (number.Length == 0) return;
                var phone = new ContactPhoneNumber { Number = number, Kind = MapPhoneKind(property) };
                card.Phones.Add(phone);
            }
            else if (name == "EMAIL")
            {
                string address = DecodeSingleValue(property);
                if (address.Length == 0) return;
                var email = new ContactEmailAddress { Address = address, Kind = MapEmailKind(property) };
                card.Emails.Add(email);
            }
            else if (name == "ADR")
            {
                ContactPostalAddress address = ParseAddress(property);
                if (address != null) card.Addresses.Add(address);
            }
            else if (name == "URL")
            {
                string url = DecodeSingleValue(property);
                if (url.Length == 0) return;
                card.Websites.Add(new ContactWebsiteLink { Url = url });
            }
            else if (name == "BDAY")
            {
                string raw = DecodeSingleValue(property);
                if (raw.Length == 0) return;
                card.BirthdayRaw = raw;
                card.Birthday = ParseBirthday(raw);
            }
        }

        private static void ApplyStructuredName(ContactCard card, PropertyLine property)
        {
            string raw = DecodeValue(property);
            List<string> parts = SplitUnescaped(raw, ';');
            card.LastName = NameComponent(parts, 0);
            card.FirstName = NameComponent(parts, 1);
            card.MiddleName = NameComponent(parts, 2);
            card.NamePrefix = NameComponent(parts, 3);
            card.NameSuffix = NameComponent(parts, 4);
        }

        private static string NameComponent(List<string> parts, int index)
        {
            if (index >= parts.Count) return string.Empty;
            string raw = parts[index];
            List<string> values = SplitUnescaped(raw, ',');
            var cleaned = new List<string>();
            for (int i = 0; i < values.Count; i++)
            {
                string v = Unescape(values[i]).Trim();
                if (v.Length > 0) cleaned.Add(v);
            }
            return string.Join(" ", cleaned.ToArray());
        }

        private static void ApplyOrganization(ContactCard card, PropertyLine property)
        {
            string raw = DecodeValue(property);
            List<string> parts = SplitUnescaped(raw, ';');
            if (parts.Count > 0) card.Company = Unescape(parts[0]).Trim();
            var departments = new List<string>();
            for (int i = 1; i < parts.Count; i++)
            {
                string v = Unescape(parts[i]).Trim();
                if (v.Length > 0) departments.Add(v);
            }
            if (departments.Count > 0) card.Department = string.Join(" / ", departments.ToArray());
        }

        private static ContactPostalAddress ParseAddress(PropertyLine property)
        {
            string raw = DecodeValue(property);
            List<string> parts = SplitUnescaped(raw, ';');
            var address = new ContactPostalAddress();
            string pobox = Component(parts, 0);
            string extended = Component(parts, 1);
            string street = Component(parts, 2);
            address.Locality = Component(parts, 3);
            address.Region = Component(parts, 4);
            address.PostalCode = Component(parts, 5);
            address.Country = Component(parts, 6);

            var streetParts = new List<string>();
            if (pobox.Length > 0) streetParts.Add(pobox);
            if (extended.Length > 0) streetParts.Add(extended);
            if (street.Length > 0) streetParts.Add(street);
            address.StreetAddress = string.Join("\n", streetParts.ToArray());

            if (HasType(property, "WORK")) address.Kind = ContactAddressKind.Work;
            else if (HasType(property, "HOME")) address.Kind = ContactAddressKind.Home;
            else address.Kind = ContactAddressKind.Other;

            if (address.StreetAddress.Length == 0 && address.Locality.Length == 0 && address.Region.Length == 0 &&
                address.PostalCode.Length == 0 && address.Country.Length == 0)
                return null;
            return address;
        }

        private static string Component(List<string> parts, int index)
        {
            if (index >= parts.Count) return string.Empty;
            return Unescape(parts[index]).Trim();
        }

        private static ContactPhoneKind MapPhoneKind(PropertyLine property)
        {
            if (HasType(property, "CELL") || HasType(property, "MOBILE")) return ContactPhoneKind.Mobile;
            if (HasType(property, "FAX"))
            {
                if (HasType(property, "HOME")) return ContactPhoneKind.HomeFax;
                return ContactPhoneKind.BusinessFax;
            }
            if (HasType(property, "PAGER")) return ContactPhoneKind.Pager;
            if (HasType(property, "WORK")) return ContactPhoneKind.Work;
            if (HasType(property, "HOME")) return ContactPhoneKind.Home;
            if (HasType(property, "COMPANY")) return ContactPhoneKind.Company;
            if (HasType(property, "ASSISTANT")) return ContactPhoneKind.Assistant;
            if (HasType(property, "RADIO")) return ContactPhoneKind.Radio;
            return ContactPhoneKind.Other;
        }

        private static ContactEmailKind MapEmailKind(PropertyLine property)
        {
            if (HasType(property, "WORK")) return ContactEmailKind.Work;
            if (HasType(property, "HOME")) return ContactEmailKind.Personal;
            if (HasType(property, "OTHER")) return ContactEmailKind.Other;
            return ContactEmailKind.Personal;
        }

        private static DateTime? ParseBirthday(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string text = raw.Trim();
            // Strip time/zone suffixes (vCard 4.0 allows date-and-or-time).
            int t = text.IndexOf('T');
            if (t > 0) text = text.Substring(0, t);
            string[] formats = { "yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd" };
            DateTime parsed;
            if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) return parsed;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) return parsed;
            return null;
        }

        private static bool HasAnyData(ContactCard card)
        {
            return !string.IsNullOrWhiteSpace(card.FormattedName) ||
                   !string.IsNullOrWhiteSpace(card.FirstName) ||
                   !string.IsNullOrWhiteSpace(card.LastName) ||
                   !string.IsNullOrWhiteSpace(card.Nickname) ||
                   !string.IsNullOrWhiteSpace(card.Company) ||
                   !string.IsNullOrWhiteSpace(card.Notes) ||
                   card.Phones.Count > 0 || card.Emails.Count > 0 || card.Addresses.Count > 0;
        }

        private static void FinalizeCard(ContactCard card)
        {
            if (string.IsNullOrEmpty(card.FormattedName))
                card.FormattedName = card.GetDisplayName();
        }
    }
}
