using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Robust MIME message parser: headers (RFC 2047 / raw 8-bit), multipart trees, transfer encodings,
    /// charsets (UTF-8 / GBK / GB18030 / Big5 / ...), RFC 2231 parameters and inline cid: images.
    /// </summary>
    public static class MimeParser
    {
        private const int MaxDepth = 30;
        private const int MaxInlineImageBytes = 1024 * 1024;

        private sealed class ContentTypeInfo
        {
            public string Type;
            public string SubType;
            public Dictionary<string, string> Parameters;
            public string Charset;
            public string Boundary;
            public string Name;
        }

        private sealed class ContentDispositionInfo
        {
            public string Disposition;
            public string FileName;
        }

        private sealed class MimePart
        {
            public MimeHeaders Headers;
            public byte[] Body;
        }

        // ---------------------------------------------------------------------
        // Public entry points
        // ---------------------------------------------------------------------

        public static MimeMessage Parse(byte[] raw)
        {
            if (raw == null) throw new ArgumentNullException("raw");
            var message = new MimeMessage();
            MimeHeaders headers;
            byte[] body;
            SplitHeaderBody(raw, out headers, out body);
            FillMessageHeaders(message, headers);
            ParseEntity(message, headers, body, 0);
            InlineContentIds(message);
            return message;
        }

        /// <summary>Fills the header-derived fields of a list item from a HEADER.FIELDS fetch result.</summary>
        public static void FillSummaryFromHeaders(byte[] headerBytes, MailSummary summary)
        {
            if (summary == null) return;
            MimeHeaders headers = MimeHeaders.Parse(headerBytes ?? new byte[0]);
            summary.Subject = headers.GetDecoded("Subject");
            List<MailAddressInfo> from = ParseAddressList(headers.GetRawText("From"));
            if (from.Count > 0)
            {
                summary.FromName = from[0].DisplayName;
                summary.FromAddress = from[0].Address;
            }
            DateTimeOffset date;
            if (TextUtil.TryParseMailDate(headers.GetRawText("Date"), out date)) summary.Date = date;
        }

        // ---------------------------------------------------------------------
        // Header block helpers
        // ---------------------------------------------------------------------

        private static void SplitHeaderBody(byte[] raw, out MimeHeaders headers, out byte[] body)
        {
            int headerEnd = raw.Length;
            int bodyStart = raw.Length;
            int pos = 0;
            while (pos < raw.Length)
            {
                int lineEnd = pos;
                while (lineEnd < raw.Length && raw[lineEnd] != (byte)'\n') lineEnd++;
                int contentEnd = lineEnd;
                if (contentEnd > pos && raw[contentEnd - 1] == (byte)'\r') contentEnd--;
                int next = lineEnd < raw.Length ? lineEnd + 1 : raw.Length;
                if (contentEnd == pos)
                {
                    headerEnd = pos;
                    bodyStart = next;
                    break;
                }
                pos = next;
            }
            byte[] headerBytes = new byte[headerEnd];
            if (headerEnd > 0) Buffer.BlockCopy(raw, 0, headerBytes, 0, headerEnd);
            headers = MimeHeaders.Parse(headerBytes);
            int bodyLength = raw.Length - bodyStart;
            body = new byte[bodyLength];
            if (bodyLength > 0) Buffer.BlockCopy(raw, bodyStart, body, 0, bodyLength);
        }

        private static void FillMessageHeaders(MimeMessage message, MimeHeaders headers)
        {
            message.Subject = headers.GetDecoded("Subject");
            message.From.AddRange(ParseAddressList(headers.GetRawText("From")));
            message.To.AddRange(ParseAddressList(headers.GetRawText("To")));
            message.Cc.AddRange(ParseAddressList(headers.GetRawText("Cc")));
            message.Bcc.AddRange(ParseAddressList(headers.GetRawText("Bcc")));
            message.ReplyTo.AddRange(ParseAddressList(headers.GetRawText("Reply-To")));

            DateTimeOffset date;
            if (TextUtil.TryParseMailDate(headers.GetRawText("Date"), out date)) message.Date = date;
            else message.Date = DateTimeOffset.MinValue;

            message.MessageId = CleanId(headers.GetRawText("Message-ID"));
            message.InReplyTo = CleanId(headers.GetRawText("In-Reply-To"));
            message.References = TextUtil.StripCrLf(headers.GetRawText("References") ?? string.Empty).Trim();
        }

        private static string CleanId(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return TextUtil.StripCrLf(value).Trim();
        }

        // ---------------------------------------------------------------------
        // MIME entity tree
        // ---------------------------------------------------------------------

        private static void ParseEntity(MimeMessage message, MimeHeaders headers, byte[] body, int depth)
        {
            if (depth > MaxDepth) return;

            ContentTypeInfo ct = ParseContentType(headers.GetRawText("Content-Type"));
            ContentDispositionInfo cd = ParseContentDisposition(headers.GetRawText("Content-Disposition"));
            string cte = (headers.GetRawText("Content-Transfer-Encoding") ?? string.Empty).Trim().ToLowerInvariant();

            string fileName = !string.IsNullOrEmpty(cd.FileName) ? cd.FileName : ct.Name;
            fileName = CleanFileNamePart(fileName);

            bool isMultipart = ct.Type == "multipart" && !string.IsNullOrEmpty(ct.Boundary);
            bool isAttachment = !string.IsNullOrEmpty(fileName) || cd.Disposition == "attachment";

            if (isMultipart)
            {
                if (isAttachment)
                {
                    AddAttachment(message, string.IsNullOrEmpty(fileName) ? "附件" : fileName,
                        ct.Type + "/" + ct.SubType, DecodeTransfer(body, cte), false, null);
                    return;
                }
                if (ct.SubType == "encrypted")
                {
                    if (string.IsNullOrEmpty(message.TextBody) && string.IsNullOrEmpty(message.HtmlBody))
                        message.TextBody = "这封邮件使用了加密保护，当前版本暂不支持解密。";
                    return;
                }

                List<MimePart> parts = SplitMultipart(body, ct.Boundary);
                if (ct.SubType == "signed" && parts.Count > 0)
                {
                    // Only the first part is the signed content; the remaining part(s) are signatures.
                    ParseEntity(message, parts[0].Headers, parts[0].Body, depth + 1);
                    return;
                }
                for (int i = 0; i < parts.Count; i++)
                    ParseEntity(message, parts[i].Headers, parts[i].Body, depth + 1);
                return;
            }

            byte[] decoded = DecodeTransfer(body, cte);
            bool isTextPlain = ct.Type == "text" && ct.SubType == "plain";
            bool isTextHtml = ct.Type == "text" && ct.SubType == "html";

            if (isAttachment || (!isTextPlain && !isTextHtml))
            {
                string contentId = null;
                string cidRaw = headers.GetRawText("Content-ID");
                if (!string.IsNullOrEmpty(cidRaw)) contentId = cidRaw.Trim().Trim('<', '>');
                bool isInline = !isAttachment && (cd.Disposition == "inline" || contentId != null);
                string name = fileName;
                if (string.IsNullOrEmpty(name)) name = SuggestAttachmentName(ct, message.Attachments.Count + 1);
                AddAttachment(message, name, ct.Type + "/" + ct.SubType, decoded, isInline, contentId);
                return;
            }

            if (isTextPlain)
            {
                message.TextBody = TextUtil.NormalizeNewlines(DecodeTextPart(decoded, ct.Charset, false), "\r\n");
            }
            else
            {
                message.HtmlBody = DecodeTextPart(decoded, ct.Charset, true);
            }
        }

        private static void AddAttachment(MimeMessage message, string fileName, string contentType, byte[] data, bool isInline, string contentId)
        {
            message.Attachments.Add(new MimeAttachment
            {
                FileName = CleanFileNamePart(fileName),
                ContentType = contentType,
                Data = data ?? new byte[0],
                IsInline = isInline,
                ContentId = contentId
            });
        }

        private static string SuggestAttachmentName(ContentTypeInfo ct, int index)
        {
            if (ct.Type == "message" && ct.SubType == "rfc822") return "邮件.eml";
            if (ct.Type == "text" && ct.SubType == "calendar") return "日历邀请.ics";
            if (ct.Type == "text" && ct.SubType == "vcard") return "联系人.vcf";
            if (ct.Type == "image")
            {
                string ext = ct.SubType == "jpeg" ? "jpg" : ct.SubType;
                if (ext == "svg+xml") ext = "svg";
                return "图片" + index + "." + ext;
            }
            return "附件" + index;
        }

        private static byte[] DecodeTransfer(byte[] body, string cte)
        {
            if (body == null) return new byte[0];
            if (cte.IndexOf("base64", StringComparison.Ordinal) >= 0) return TextUtil.DecodeBase64Lenient(body);
            if (cte.IndexOf("quoted-printable", StringComparison.Ordinal) >= 0) return TextUtil.DecodeQuotedPrintable(body);
            return body;
        }

        private static string DecodeTextPart(byte[] bytes, string charset, bool isHtml)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            if (string.IsNullOrEmpty(charset) && isHtml) charset = SniffHtmlCharset(bytes);
            Encoding encoding = TextUtil.GetEncoding(charset);
            if (encoding != null)
            {
                try
                {
                    return encoding.GetString(bytes, 0, bytes.Length);
                }
                catch
                {
                    // fall through
                }
            }
            return TextUtil.FallbackDecode(bytes);
        }

        private static string SniffHtmlCharset(byte[] data)
        {
            int len = Math.Min(data.Length, 4096);
            string head = TextUtil.Latin1String(data, 0, len);
            Match m = Regex.Match(head, @"<meta[^>]+charset\s*=\s*[""']?\s*([a-zA-Z0-9_\-]+)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            return null;
        }

        private static string CleanFileNamePart(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            string s = TextUtil.StripCrLf(name).Trim().Trim('"');
            int slash = s.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) s = s.Substring(slash + 1);
            s = s.Trim();
            if (s.Length > 180) s = s.Substring(0, 180);
            return s;
        }

        // ---------------------------------------------------------------------
        // multipart splitting
        // ---------------------------------------------------------------------

        private static List<MimePart> SplitMultipart(byte[] body, string boundary)
        {
            var parts = new List<MimePart>();
            if (body == null || body.Length == 0 || string.IsNullOrEmpty(boundary)) return parts;
            byte[] boundaryBytes = TextUtil.Latin1Bytes(boundary);

            int pos = 0;
            int partStart = -1;
            while (pos < body.Length)
            {
                int lineEnd = pos;
                while (lineEnd < body.Length && body[lineEnd] != (byte)'\n') lineEnd++;
                int contentEnd = lineEnd;
                if (contentEnd > pos && body[contentEnd - 1] == (byte)'\r') contentEnd--;
                int next = lineEnd < body.Length ? lineEnd + 1 : body.Length;

                bool closing;
                if (IsBoundaryLine(body, pos, contentEnd, boundaryBytes, out closing))
                {
                    if (partStart >= 0)
                    {
                        AddPart(parts, body, partStart, pos, true);
                        partStart = -1;
                    }
                    if (closing) break;
                    partStart = next;
                }
                pos = next;
            }
            if (partStart >= 0 && partStart <= body.Length)
                AddPart(parts, body, partStart, body.Length, false);
            return parts;
        }

        private static bool IsBoundaryLine(byte[] body, int lineStart, int contentEnd, byte[] boundary, out bool closing)
        {
            closing = false;
            int p = lineStart;
            if (contentEnd - p < 2 + boundary.Length) return false;
            if (body[p] != (byte)'-' || body[p + 1] != (byte)'-') return false;
            p += 2;
            for (int i = 0; i < boundary.Length; i++)
            {
                if (body[p + i] != boundary[i]) return false;
            }
            p += boundary.Length;
            if (p + 1 < contentEnd && body[p] == (byte)'-' && body[p + 1] == (byte)'-')
            {
                closing = true;
                p += 2;
            }
            // Only transport padding (spaces / tabs) may follow.
            for (; p < contentEnd; p++)
            {
                if (body[p] != (byte)' ' && body[p] != (byte)'\t') return false;
            }
            return true;
        }

        private static void AddPart(List<MimePart> parts, byte[] body, int start, int end, bool stripTrailingLineBreak)
        {
            if (stripTrailingLineBreak)
            {
                // The CRLF in front of the boundary delimiter belongs to the delimiter, not the part.
                if (end - start >= 2 && body[end - 2] == (byte)'\r' && body[end - 1] == (byte)'\n') end -= 2;
                else if (end - start >= 1 && body[end - 1] == (byte)'\n') end -= 1;
            }
            if (end < start) end = start;

            // split part headers / body at the first empty line
            int headerEnd = end;
            int bodyStart = end;
            int pos = start;
            while (pos < end)
            {
                int lineEnd = pos;
                while (lineEnd < end && body[lineEnd] != (byte)'\n') lineEnd++;
                int contentEnd = lineEnd;
                if (contentEnd > pos && body[contentEnd - 1] == (byte)'\r') contentEnd--;
                int next = lineEnd < end ? lineEnd + 1 : end;
                if (contentEnd == pos)
                {
                    headerEnd = pos;
                    bodyStart = next;
                    break;
                }
                pos = next;
            }

            int headerLen = headerEnd - start;
            byte[] headerBytes = new byte[Math.Max(0, headerLen)];
            if (headerLen > 0) Buffer.BlockCopy(body, start, headerBytes, 0, headerLen);
            int bodyLen = end - bodyStart;
            byte[] bodyBytes = new byte[Math.Max(0, bodyLen)];
            if (bodyLen > 0) Buffer.BlockCopy(body, bodyStart, bodyBytes, 0, bodyLen);

            parts.Add(new MimePart { Headers = MimeHeaders.Parse(headerBytes), Body = bodyBytes });
        }

        // ---------------------------------------------------------------------
        // Content-Type / Content-Disposition parameters (RFC 2045 + RFC 2231)
        // ---------------------------------------------------------------------

        private static ContentTypeInfo ParseContentType(string raw)
        {
            var info = new ContentTypeInfo
            {
                Type = "text",
                SubType = "plain",
                Parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };
            if (string.IsNullOrEmpty(raw)) return info;

            int semi = IndexOfOutsideQuotes(raw, ';');
            string media = semi >= 0 ? raw.Substring(0, semi) : raw;
            media = Regex.Replace(media, @"\([^)]*\)", string.Empty).Trim();
            int slash = media.IndexOf('/');
            if (slash > 0 && slash < media.Length - 1)
            {
                info.Type = media.Substring(0, slash).Trim().ToLowerInvariant();
                info.SubType = media.Substring(slash + 1).Trim().ToLowerInvariant();
            }
            if (info.Type.Length == 0) info.Type = "text";
            if (info.SubType.Length == 0) info.SubType = "plain";

            if (semi >= 0)
            {
                Dictionary<string, string> parameters = ParseParameters(raw.Substring(semi + 1));
                foreach (KeyValuePair<string, string> kv in parameters) info.Parameters[kv.Key] = kv.Value;
            }

            string value;
            if (info.Parameters.TryGetValue("charset", out value)) info.Charset = value;
            if (info.Parameters.TryGetValue("boundary", out value) && value.Length > 0) info.Boundary = value;
            if (info.Parameters.TryGetValue("name", out value)) info.Name = value;
            return info;
        }

        private static ContentDispositionInfo ParseContentDisposition(string raw)
        {
            var info = new ContentDispositionInfo { Disposition = string.Empty, FileName = null };
            if (string.IsNullOrEmpty(raw)) return info;

            int semi = IndexOfOutsideQuotes(raw, ';');
            string disposition = semi >= 0 ? raw.Substring(0, semi) : raw;
            disposition = Regex.Replace(disposition, @"\([^)]*\)", string.Empty).Trim().ToLowerInvariant();
            info.Disposition = disposition;

            if (semi >= 0)
            {
                Dictionary<string, string> parameters = ParseParameters(raw.Substring(semi + 1));
                string fileName;
                if (parameters.TryGetValue("filename", out fileName) && !string.IsNullOrEmpty(fileName))
                    info.FileName = fileName;
            }
            return info;
        }

        private static int IndexOfOutsideQuotes(string text, char target)
        {
            bool inQuote = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuote)
                {
                    if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                    if (c == '"') inQuote = false;
                    continue;
                }
                if (c == '"') { inQuote = true; continue; }
                if (c == target) return i;
            }
            return -1;
        }

        private static List<KeyValuePair<string, string>> ParseRawParameters(string input)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(input)) return list;
            int i = 0;
            int len = input.Length;
            while (i < len)
            {
                while (i < len && (char.IsWhiteSpace(input[i]) || input[i] == ';')) i++;
                if (i >= len) break;

                int keyStart = i;
                while (i < len && input[i] != '=' && input[i] != ';') i++;
                string key = input.Substring(keyStart, i - keyStart).Trim().ToLowerInvariant();
                if (i >= len || input[i] == ';')
                {
                    if (key.Length > 0) list.Add(new KeyValuePair<string, string>(key, string.Empty));
                    if (i < len) i++;
                    continue;
                }
                i++; // skip '='
                while (i < len && (input[i] == ' ' || input[i] == '\t')) i++;

                string value;
                if (i < len && input[i] == '"')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < len)
                    {
                        char c = input[i++];
                        if (c == '\\' && i < len) sb.Append(input[i++]);
                        else if (c == '"') break;
                        else sb.Append(c);
                    }
                    value = sb.ToString();
                }
                else
                {
                    int valueStart = i;
                    while (i < len && input[i] != ';') i++;
                    value = input.Substring(valueStart, i - valueStart).Trim();
                }
                if (key.Length > 0) list.Add(new KeyValuePair<string, string>(key, value));
            }
            return list;
        }

        private sealed class ContinuationValue
        {
            public bool Encoded;
            public string Text;
        }

        /// <summary>Parses MIME parameters including RFC 2231 extended values and continuations.</summary>
        public static Dictionary<string, string> ParseParameters(string input)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(input)) return result;

            List<KeyValuePair<string, string>> raw = ParseRawParameters(input);

            // 1) plain key=value parameters
            for (int i = 0; i < raw.Count; i++)
            {
                string key = raw[i].Key;
                if (key.IndexOf('*') >= 0) continue;
                string value = raw[i].Value;
                if (key == "filename" || key == "name") value = TextUtil.DecodeRawText(value);
                result[key] = value;
            }

            // 2) RFC 2231: name*=charset'lang'value  and  name*0*=...; name*1*=...
            var continuations = new Dictionary<string, SortedDictionary<int, ContinuationValue>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < raw.Count; i++)
            {
                string key = raw[i].Key;
                int star = key.IndexOf('*');
                if (star <= 0) continue;
                string baseKey = key.Substring(0, star);
                string suffix = key.Substring(star + 1);

                if (suffix.Length == 0)
                {
                    result[baseKey] = DecodeExtendedParameter(raw[i].Value);
                    continue;
                }

                bool encoded = suffix.EndsWith("*", StringComparison.Ordinal);
                string numberPart = encoded ? suffix.Substring(0, suffix.Length - 1) : suffix;
                int index;
                if (!int.TryParse(numberPart, NumberStyles.None, CultureInfo.InvariantCulture, out index)) continue;

                SortedDictionary<int, ContinuationValue> segments;
                if (!continuations.TryGetValue(baseKey, out segments))
                {
                    segments = new SortedDictionary<int, ContinuationValue>();
                    continuations[baseKey] = segments;
                }
                segments[index] = new ContinuationValue { Encoded = encoded, Text = raw[i].Value };
            }

            foreach (KeyValuePair<string, SortedDictionary<int, ContinuationValue>> entry in continuations)
            {
                string charset = null;
                bool hasEncoded = false;
                bool firstSegment = true;
                using (var bytes = new MemoryStream())
                {
                    foreach (ContinuationValue segment in entry.Value.Values)
                    {
                        string text = segment.Text;
                        if (segment.Encoded)
                        {
                            hasEncoded = true;
                            if (firstSegment)
                            {
                                int q1 = text.IndexOf('\'');
                                int q2 = q1 >= 0 ? text.IndexOf('\'', q1 + 1) : -1;
                                if (q1 >= 0 && q2 > q1)
                                {
                                    charset = text.Substring(0, q1);
                                    text = text.Substring(q2 + 1);
                                }
                            }
                            byte[] part = TextUtil.PercentDecode(text);
                            bytes.Write(part, 0, part.Length);
                        }
                        else
                        {
                            byte[] part = TextUtil.Latin1Bytes(text);
                            bytes.Write(part, 0, part.Length);
                        }
                        firstSegment = false;
                    }
                    byte[] all = bytes.ToArray();
                    result[entry.Key] = hasEncoded ? TextUtil.DecodeText(all, charset) : TextUtil.DecodeHeaderValue(all);
                }
            }

            return result;
        }

        private static string DecodeExtendedParameter(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string charset = null;
            string text = value;
            int q1 = value.IndexOf('\'');
            int q2 = q1 >= 0 ? value.IndexOf('\'', q1 + 1) : -1;
            if (q1 >= 0 && q2 > q1)
            {
                charset = value.Substring(0, q1);
                text = value.Substring(q2 + 1);
            }
            byte[] bytes = TextUtil.PercentDecode(text);
            return TextUtil.DecodeText(bytes, charset);
        }

        // ---------------------------------------------------------------------
        // Address parsing
        // ---------------------------------------------------------------------

        /// <summary>Parses a raw address header (From / To / Cc / Reply-To ...) into addresses.</summary>
        public static List<MailAddressInfo> ParseAddressList(string rawHeader)
        {
            var result = new List<MailAddressInfo>();
            if (string.IsNullOrWhiteSpace(rawHeader)) return result;
            List<string> segments = SplitAddressSegments(rawHeader, false);
            for (int i = 0; i < segments.Count; i++)
            {
                string s = segments[i].Trim();
                if (s.Length == 0) continue;
                int colon = FindTopLevelColon(s);
                if (colon >= 0)
                {
                    if (colon == s.Length - 1) continue; // empty group, e.g. "undisclosed-recipients:;"
                    if (s.IndexOf('@') > colon)
                    {
                        // group syntax: "Group name: member@example.com"
                        s = s.Substring(colon + 1).Trim();
                        if (s.Length == 0) continue;
                    }
                }
                MailAddressInfo info = ParseSingleAddress(s, true);
                if (info != null) result.Add(info);
            }
            return result;
        }

        /// <summary>
        /// Parses addresses typed by the user (comma / semicolon / full-width separators).
        /// Invalid entries are returned in <paramref name="invalid"/>.
        /// </summary>
        public static List<MailAddressInfo> ParseUserAddressList(string text, out List<string> invalid)
        {
            var result = new List<MailAddressInfo>();
            invalid = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            List<string> segments = SplitAddressSegments(text, true);
            for (int i = 0; i < segments.Count; i++)
            {
                string segment = segments[i].Trim();
                if (segment.Length == 0) continue;
                int colon = FindTopLevelColon(segment);
                if (colon >= 0)
                {
                    if (colon == segment.Length - 1) { invalid.Add(segment); continue; }
                    if (segment.IndexOf('@') > colon) segment = segment.Substring(colon + 1).Trim();
                }
                if (segment.Length == 0) continue;

                MailAddressInfo info = ParseSingleAddress(segment, false);
                if (info == null) continue;
                if (!TextUtil.IsValidEmailAddress(info.Address))
                {
                    invalid.Add(info.Address.Length > 0 ? info.Address : segment);
                    continue;
                }
                result.Add(info);
            }
            return result;
        }

        private static List<string> SplitAddressSegments(string text, bool fullWidthSeparators)
        {
            var segments = new List<string>();
            if (string.IsNullOrEmpty(text)) return segments;
            int start = 0;
            bool inQuote = false;
            int angle = 0;
            int paren = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuote)
                {
                    if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                    if (c == '"') inQuote = false;
                    continue;
                }
                if (angle == 0 && paren == 0 && c == '=' && i + 1 < text.Length && text[i + 1] == '?')
                {
                    int end = text.IndexOf("?=", i + 2, StringComparison.Ordinal);
                    if (end > 0) { i = end + 1; continue; }
                }
                if (c == '"') { inQuote = true; continue; }
                if (c == '(') { paren++; continue; }
                if (c == ')' && paren > 0) { paren--; continue; }
                if (c == '<' && paren == 0) { angle++; continue; }
                if (c == '>' && paren == 0 && angle > 0) { angle--; continue; }

                bool isSeparator = c == ',' || c == ';' || (fullWidthSeparators && (c == '，' || c == '；'));
                if (isSeparator && angle == 0 && paren == 0)
                {
                    segments.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }
            segments.Add(text.Substring(start));
            return segments;
        }

        private static int FindTopLevelColon(string s)
        {
            bool inQuote = false;
            int angle = 0;
            int paren = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (inQuote)
                {
                    if (c == '\\' && i + 1 < s.Length) { i++; continue; }
                    if (c == '"') inQuote = false;
                    continue;
                }
                if (angle == 0 && paren == 0 && c == '=' && i + 1 < s.Length && s[i + 1] == '?')
                {
                    int end = s.IndexOf("?=", i + 2, StringComparison.Ordinal);
                    if (end > 0) { i = end + 1; continue; }
                }
                if (c == '"') { inQuote = true; continue; }
                if (c == '(') { paren++; continue; }
                if (c == ')' && paren > 0) { paren--; continue; }
                if (c == '<' && paren == 0) { angle++; continue; }
                if (c == '>' && paren == 0 && angle > 0) { angle--; continue; }
                if (c == ':' && angle == 0 && paren == 0) return i;
            }
            return -1;
        }

        private static MailAddressInfo ParseSingleAddress(string segment, bool decodeWords)
        {
            string s = segment.Trim();
            if (s.Length == 0) return null;

            string display = string.Empty;
            string address = string.Empty;

            int lt = FindTopLevelAngleStart(s);
            if (lt >= 0)
            {
                int gt = s.IndexOf('>', lt + 1);
                address = (gt > lt ? s.Substring(lt + 1, gt - lt - 1) : s.Substring(lt + 1)).Trim();
                display = s.Substring(0, lt).Trim();
            }
            else
            {
                string comment;
                string body = StripComments(s, out comment).Trim();
                int lastSpace = body.LastIndexOfAny(new[] { ' ', '\t' });
                if (lastSpace > 0)
                {
                    string tail = body.Substring(lastSpace + 1).Trim();
                    if (tail.IndexOf('@') > 0)
                    {
                        address = tail;
                        display = body.Substring(0, lastSpace).Trim();
                    }
                    else
                    {
                        address = body;
                    }
                }
                else
                {
                    address = body;
                }
                if (display.Length == 0 && !string.IsNullOrEmpty(comment)) display = comment;
            }

            display = UnquoteDisplay(display.Trim());
            address = address.Trim();
            if (address.StartsWith("<", StringComparison.Ordinal) && address.EndsWith(">", StringComparison.Ordinal) && address.Length >= 2)
                address = address.Substring(1, address.Length - 2).Trim();

            if (decodeWords)
            {
                display = TextUtil.DecodeRawText(display).Trim();
                address = TextUtil.DecodeRawText(address).Trim();
            }

            if (address.IndexOf('@') < 0)
            {
                if (display.Length == 0) display = address.Length > 0 ? address : s;
                address = string.Empty;
            }
            if (display.Length == 0 && address.Length == 0) return null;
            return new MailAddressInfo(display, address);
        }

        private static int FindTopLevelAngleStart(string s)
        {
            bool inQuote = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (inQuote)
                {
                    if (c == '\\' && i + 1 < s.Length) { i++; continue; }
                    if (c == '"') inQuote = false;
                    continue;
                }
                if (c == '=' && i + 1 < s.Length && s[i + 1] == '?')
                {
                    int end = s.IndexOf("?=", i + 2, StringComparison.Ordinal);
                    if (end > 0) { i = end + 1; continue; }
                }
                if (c == '"') { inQuote = true; continue; }
                if (c == '<') return i;
            }
            return -1;
        }

        private static string UnquoteDisplay(string s)
        {
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                var sb = new StringBuilder(s.Length);
                for (int i = 1; i < s.Length - 1; i++)
                {
                    char c = s[i];
                    if (c == '\\' && i + 1 < s.Length - 1) sb.Append(s[++i]);
                    else sb.Append(c);
                }
                return sb.ToString();
            }
            return s;
        }

        private static string StripComments(string s, out string firstComment)
        {
            firstComment = null;
            var sb = new StringBuilder(s.Length);
            bool inQuote = false;
            int depth = 0;
            var comment = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (depth > 0)
                {
                    if (c == '\\' && i + 1 < s.Length) { comment.Append(s[++i]); continue; }
                    if (c == '(') { depth++; comment.Append(c); continue; }
                    if (c == ')')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            if (firstComment == null) firstComment = comment.ToString().Trim();
                            comment.Length = 0;
                        }
                        continue;
                    }
                    comment.Append(c);
                    continue;
                }
                if (inQuote)
                {
                    sb.Append(c);
                    if (c == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
                    if (c == '"') inQuote = false;
                    continue;
                }
                if (c == '"') { inQuote = true; sb.Append(c); continue; }
                if (c == '(') { depth = 1; comment.Length = 0; continue; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------------
        // cid: image inlining
        // ---------------------------------------------------------------------

        private static void InlineContentIds(MimeMessage message)
        {
            if (string.IsNullOrEmpty(message.HtmlBody) || message.Attachments.Count == 0) return;

            var remaining = new List<MimeAttachment>();
            for (int a = 0; a < message.Attachments.Count; a++)
            {
                MimeAttachment attachment = message.Attachments[a];
                bool consumed = false;
                if (!string.IsNullOrEmpty(attachment.ContentId) && attachment.Data != null &&
                    attachment.Data.Length > 0 && attachment.Data.Length <= MaxInlineImageBytes)
                {
                    string contentType = string.IsNullOrEmpty(attachment.ContentType) ? "application/octet-stream" : attachment.ContentType;
                    string dataUri = "data:" + contentType + ";base64," + Convert.ToBase64String(attachment.Data);
                    string id = attachment.ContentId.Trim().Trim('<', '>');
                    if (id.Length > 0)
                    {
                        string replaced = ReplaceCid(message.HtmlBody, id, dataUri);
                        if (replaced == message.HtmlBody)
                        {
                            string encoded = Uri.EscapeDataString(id);
                            if (encoded != id) replaced = ReplaceCid(message.HtmlBody, encoded, dataUri);
                        }
                        if (replaced != message.HtmlBody)
                        {
                            message.HtmlBody = replaced;
                            consumed = true;
                        }
                    }
                }
                if (!consumed) remaining.Add(attachment);
            }
            if (remaining.Count != message.Attachments.Count)
            {
                message.Attachments.Clear();
                message.Attachments.AddRange(remaining);
            }
        }

        private static string ReplaceCid(string html, string id, string dataUri)
        {
            string pattern = "cid:" + Regex.Escape(id);
            return Regex.Replace(html, pattern, delegate(Match m) { return dataUri; }, RegexOptions.IgnoreCase);
        }
    }
}
