using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PocketMail.Protocol
{
    /// <summary>
    /// Text helpers shared by the IMAP/SMTP clients and the MIME parser:
    /// charset resolution, RFC 2047 encoded words, address validation, HTML helpers and date formats.
    /// </summary>
    public static class TextUtil
    {
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Regex NumericEntityRegex = new Regex("&#(x[0-9a-fA-F]+|[0-9]+);", RegexOptions.CultureInvariant);
        private static readonly Regex NamedEntityRegex = new Regex("&([a-zA-Z][a-zA-Z0-9]{1,10});", RegexOptions.CultureInvariant);
        private static readonly IDictionary<string, string> NamedEntities = CreateEntities();

        static TextUtil()
        {
            try
            {
                // Needed for GBK / GB2312 / GB18030 / Big5 and other legacy code pages.
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            }
            catch
            {
                // If the provider cannot be registered we still fall back gracefully.
            }
        }

        // ---------------------------------------------------------------------
        // Byte / string helpers
        // ---------------------------------------------------------------------

        /// <summary>Maps each byte to the character with the same code point (never changes bytes).</summary>
        public static string Latin1String(byte[] data, int offset, int count)
        {
            if (data == null) return string.Empty;
            if (offset < 0 || count < 0 || offset + count > data.Length) count = Math.Max(0, data.Length - offset);
            return Latin1.GetString(data, offset, count);
        }

        public static byte[] Latin1Bytes(string text)
        {
            if (string.IsNullOrEmpty(text)) return new byte[0];
            return Latin1.GetBytes(text);
        }

        public static string TrimAsciiWhitespace(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            int start = 0;
            int end = value.Length - 1;
            while (start <= end && IsWsp(value[start])) start++;
            while (end >= start && IsWsp(value[end])) end--;
            if (end < start) return string.Empty;
            return value.Substring(start, end - start + 1);
        }

        public static bool IsWsp(char c)
        {
            return c == ' ' || c == '\t' || c == '\r' || c == '\n';
        }

        public static bool IsAscii(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 0x7F) return false;
            }
            return true;
        }

        public static bool IsPlainAscii(string value)
        {
            if (value == null) return true;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < 0x20 || c > 0x7E) return false;
            }
            return true;
        }

        public static string NormalizeNewlines(string text, string newline)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (newline == "\n") return normalized;
            return normalized.Replace("\n", newline);
        }

        public static string StripCrLf(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }

        // ---------------------------------------------------------------------
        // Charsets and RFC 2047 encoded words
        // ---------------------------------------------------------------------

        /// <summary>Returns a .NET Encoding for a MIME charset name, or null when it is unknown/unsupported.</summary>
        public static Encoding GetEncoding(string charset)
        {
            if (string.IsNullOrEmpty(charset)) return null;
            string name = charset.Trim().Trim('"', '\'').Trim().ToLowerInvariant();
            if (name.Length == 0) return null;
            int semi = name.IndexOf(';');
            if (semi >= 0) name = name.Substring(0, semi).Trim();

            switch (name)
            {
                case "gb2312":
                case "gbk":
                case "x-gbk":
                case "gb_2312-80":
                case "gb_2312":
                case "csgb2312":
                case "gb18030":
                case "cp936":
                case "windows-936":
                case "ms936":
                    name = "gb18030";
                    break;
                case "utf8":
                case "unicode-1-1-utf-8":
                case "utf-7": // UTF-7 is unsafe; treat as UTF-8 (superset for ASCII text)
                    name = "utf-8";
                    break;
                case "us-ascii":
                case "ascii":
                case "ansi_x3.4-1968":
                case "unknown-8bit":
                case "x-user-defined":
                case "x-unknown":
                    return null; // let the fallback heuristics decide
                case "big-5":
                case "big5":
                case "cp950":
                case "x-x-big5":
                    name = "big5";
                    break;
                case "shift-jis":
                case "sjis":
                case "x-sjis":
                case "csshiftjis":
                case "ms_kanji":
                case "cp932":
                case "windows-31j":
                    name = "shift_jis";
                    break;
                case "ks_c_5601-1987":
                case "ksc5601":
                case "cp949":
                case "windows-949":
                case "euc-kr":
                    name = "euc-kr";
                    break;
                case "latin1":
                case "latin-1":
                case "iso8859-1":
                case "8859-1":
                case "iso_8859-1":
                    name = "iso-8859-1";
                    break;
                case "windows-1252":
                case "cp1252":
                    name = "windows-1252";
                    break;
                case "utf-16":
                case "utf-16le":
                case "unicode":
                    name = "utf-16";
                    break;
                case "utf-16be":
                case "unicodefffe":
                    name = "utf-16BE";
                    break;
            }

            try
            {
                return Encoding.GetEncoding(name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Decodes bytes with the given charset; unknown charsets use UTF-8-then-GBK heuristics.</summary>
        public static string DecodeText(byte[] data, string charset)
        {
            if (data == null || data.Length == 0) return string.Empty;
            Encoding encoding = GetEncoding(charset);
            if (encoding != null)
            {
                try
                {
                    return encoding.GetString(data, 0, data.Length);
                }
                catch
                {
                    // fall through to heuristic decode
                }
            }
            return FallbackDecode(data);
        }

        /// <summary>Decodes bytes without a reliable charset: strict UTF-8, then GB18030, then Latin-1.</summary>
        public static string FallbackDecode(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            try
            {
                return StrictUtf8.GetString(data, 0, data.Length);
            }
            catch (DecoderFallbackException)
            {
                // not valid UTF-8
            }
            Encoding gb = GetEncoding("gb18030");
            if (gb != null)
            {
                try
                {
                    return gb.GetString(data, 0, data.Length);
                }
                catch
                {
                    // ignore
                }
            }
            return Latin1.GetString(data, 0, data.Length);
        }

        /// <summary>
        /// Decodes a header value that may contain RFC 2047 encoded words (B or Q) and/or raw 8-bit bytes.
        /// </summary>
        public static string DecodeHeaderValue(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var result = new StringBuilder(data.Length);
            var plain = new MemoryStream();
            bool sawEncodedWord = false;
            int i = 0;

            while (i < data.Length)
            {
                if (data[i] == (byte)'=' && i + 1 < data.Length && data[i + 1] == (byte)'?')
                {
                    string decoded;
                    int next;
                    if (TryDecodeEncodedWord(data, i, out decoded, out next))
                    {
                        bool plainIsWhitespace = true;
                        byte[] plainBytes = plain.ToArray();
                        for (int k = 0; k < plainBytes.Length; k++)
                        {
                            byte b = plainBytes[k];
                            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r' && b != (byte)'\n')
                            {
                                plainIsWhitespace = false;
                                break;
                            }
                        }
                        if (plainBytes.Length > 0 && !(plainIsWhitespace && sawEncodedWord))
                            result.Append(FallbackDecode(plainBytes));
                        plain.SetLength(0);

                        result.Append(decoded);
                        sawEncodedWord = true;
                        i = next;

                        // Linear whitespace between two encoded words is ignored (RFC 2047).
                        int j = i;
                        while (j < data.Length && (data[j] == (byte)' ' || data[j] == (byte)'\t' || data[j] == (byte)'\r' || data[j] == (byte)'\n')) j++;
                        if (j > i && j + 1 < data.Length && data[j] == (byte)'=' && data[j + 1] == (byte)'?')
                        {
                            string dummy;
                            int dummyNext;
                            if (TryDecodeEncodedWord(data, j, out dummy, out dummyNext)) i = j;
                        }
                        continue;
                    }
                }

                plain.WriteByte(data[i]);
                i++;
            }

            if (plain.Length > 0) result.Append(FallbackDecode(plain.ToArray()));
            return result.ToString();
        }

        /// <summary>Decodes a header value that was read as a Latin-1 string (byte preserving).</summary>
        public static string DecodeRawText(string latin1Text)
        {
            if (string.IsNullOrEmpty(latin1Text)) return string.Empty;
            return DecodeHeaderValue(Latin1Bytes(latin1Text));
        }

        private static bool TryDecodeEncodedWord(byte[] data, int start, out string decoded, out int next)
        {
            decoded = null;
            next = start;
            // =?charset?B?text?=   or   =?charset?Q?text?=
            int q1 = IndexOfByte(data, (byte)'?', start + 2);
            if (q1 <= start + 2) return false;
            int encPos = q1 + 1;
            if (encPos + 1 >= data.Length) return false;
            char enc = char.ToUpperInvariant((char)data[encPos]);
            if (enc != 'B' && enc != 'Q') return false;
            if (data[encPos + 1] != (byte)'?') return false;

            int textStart = encPos + 2;
            int textEnd = textStart;
            while (textEnd + 1 < data.Length)
            {
                byte b = data[textEnd];
                if (b == (byte)'?' && data[textEnd + 1] == (byte)'=')
                {
                    break;
                }
                // encoded-text must not contain spaces, controls or '?'
                if (b == (byte)'?' || b <= 0x20 || b == 0x7F) return false;
                textEnd++;
            }
            if (textEnd + 1 >= data.Length) return false;

            string charset = Latin1.GetString(data, start + 2, q1 - (start + 2));
            byte[] encoded = new byte[textEnd - textStart];
            Buffer.BlockCopy(data, textStart, encoded, 0, encoded.Length);
            byte[] bytes = enc == 'B' ? DecodeBase64Lenient(encoded) : DecodeQEncoding(encoded);
            decoded = DecodeText(bytes, charset);
            next = textEnd + 2;
            return true;
        }

        private static int IndexOfByte(byte[] data, byte value, int start)
        {
            for (int i = start; i < data.Length; i++)
            {
                if (data[i] == value) return i;
            }
            return -1;
        }

        /// <summary>Decodes the "Q" encoding used by RFC 2047 encoded words ("_" means space).</summary>
        public static byte[] DecodeQEncoding(byte[] data)
        {
            using (var ms = new MemoryStream(data.Length))
            {
                for (int i = 0; i < data.Length; i++)
                {
                    byte b = data[i];
                    if (b == (byte)'_')
                    {
                        ms.WriteByte((byte)' ');
                    }
                    else if (b == (byte)'=' && i + 2 < data.Length)
                    {
                        int hi = HexValue(data[i + 1]);
                        int lo = HexValue(data[i + 2]);
                        if (hi >= 0 && lo >= 0)
                        {
                            ms.WriteByte((byte)((hi << 4) | lo));
                            i += 2;
                        }
                        else
                        {
                            ms.WriteByte(b);
                        }
                    }
                    else
                    {
                        ms.WriteByte(b);
                    }
                }
                return ms.ToArray();
            }
        }

        public static int HexValue(int c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        /// <summary>Lenient Base64 decoder: ignores whitespace/invalid characters, tolerates missing padding.</summary>
        public static byte[] DecodeBase64Lenient(byte[] data)
        {
            if (data == null || data.Length == 0) return new byte[0];
            using (var ms = new MemoryStream(data.Length * 3 / 4 + 3))
            {
                int buffer = 0;
                int bits = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    byte b = data[i];
                    if (b == (byte)'=') break;
                    int value;
                    if (b >= 'A' && b <= 'Z') value = b - 'A';
                    else if (b >= 'a' && b <= 'z') value = b - 'a' + 26;
                    else if (b >= '0' && b <= '9') value = b - '0' + 52;
                    else if (b == '+') value = 62;
                    else if (b == '/') value = 63;
                    else continue;
                    buffer = (buffer << 6) | value;
                    bits += 6;
                    if (bits >= 8)
                    {
                        bits -= 8;
                        ms.WriteByte((byte)((buffer >> bits) & 0xFF));
                    }
                }
                return ms.ToArray();
            }
        }

        /// <summary>Decodes quoted-printable content.</summary>
        public static byte[] DecodeQuotedPrintable(byte[] data)
        {
            if (data == null || data.Length == 0) return new byte[0];
            using (var ms = new MemoryStream(data.Length))
            {
                int i = 0;
                while (i < data.Length)
                {
                    byte b = data[i];
                    if (b != (byte)'=')
                    {
                        ms.WriteByte(b);
                        i++;
                        continue;
                    }
                    if (i + 1 >= data.Length)
                    {
                        ms.WriteByte(b);
                        break;
                    }
                    byte n1 = data[i + 1];
                    if (n1 == (byte)'\r')
                    {
                        // soft line break =CRLF (or =CR)
                        i += (i + 2 < data.Length && data[i + 2] == (byte)'\n') ? 3 : 2;
                        continue;
                    }
                    if (n1 == (byte)'\n')
                    {
                        i += 2;
                        continue;
                    }
                    if (i + 2 < data.Length)
                    {
                        int hi = HexValue(n1);
                        int lo = HexValue(data[i + 2]);
                        if (hi >= 0 && lo >= 0)
                        {
                            ms.WriteByte((byte)((hi << 4) | lo));
                            i += 3;
                            continue;
                        }
                    }
                    ms.WriteByte(b);
                    i++;
                }
                return ms.ToArray();
            }
        }

        /// <summary>Encodes non-ASCII header text as RFC 2047 UTF-8 Base64 encoded words (folded when long).</summary>
        public static string EncodeHeaderText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string clean = StripCrLf(text);
            if (IsPlainAscii(clean) && clean.IndexOf("=?", StringComparison.Ordinal) < 0) return clean;

            List<byte[]> chunks = SplitUtf8(clean, 45);
            if (chunks.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            for (int i = 0; i < chunks.Count; i++)
            {
                if (i > 0) sb.Append("\r\n ");
                sb.Append("=?UTF-8?B?").Append(Convert.ToBase64String(chunks[i])).Append("?=");
            }
            return sb.ToString();
        }

        private static List<byte[]> SplitUtf8(string text, int maxBytes)
        {
            var chunks = new List<byte[]>();
            var current = new MemoryStream();
            int i = 0;
            while (i < text.Length)
            {
                int len = 1;
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) len = 2;
                byte[] bytes = Encoding.UTF8.GetBytes(text.Substring(i, len));
                if (current.Length > 0 && current.Length + bytes.Length > maxBytes)
                {
                    chunks.Add(current.ToArray());
                    current.SetLength(0);
                }
                current.Write(bytes, 0, bytes.Length);
                i += len;
            }
            if (current.Length > 0) chunks.Add(current.ToArray());
            return chunks;
        }

        /// <summary>RFC 2231 / RFC 5987 extended parameter value: utf-8''percent-encoded.</summary>
        public static string EncodeRfc2231(string text)
        {
            if (text == null) text = string.Empty;
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            var sb = new StringBuilder("utf-8''", bytes.Length * 3 + 8);
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if ((b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') ||
                    b == '!' || b == '#' || b == '$' || b == '&' || b == '+' || b == '-' || b == '.' ||
                    b == '^' || b == '_' || b == '`' || b == '|' || b == '~')
                {
                    sb.Append((char)b);
                }
                else
                {
                    sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }

        public static byte[] PercentDecode(string text)
        {
            if (string.IsNullOrEmpty(text)) return new byte[0];
            using (var ms = new MemoryStream(text.Length))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '%' && i + 2 < text.Length)
                    {
                        int hi = HexValue(text[i + 1]);
                        int lo = HexValue(text[i + 2]);
                        if (hi >= 0 && lo >= 0)
                        {
                            ms.WriteByte((byte)((hi << 4) | lo));
                            i += 2;
                            continue;
                        }
                    }
                    if (c <= 0xFF) ms.WriteByte((byte)c);
                    else ms.WriteByte((byte)'?');
                }
                return ms.ToArray();
            }
        }

        // ---------------------------------------------------------------------
        // HTML helpers
        // ---------------------------------------------------------------------

        public static string HtmlEncode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length + 16);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        public static string HtmlDecode(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            string s = NumericEntityRegex.Replace(html, delegate(Match m)
            {
                string body = m.Groups[1].Value;
                int codePoint;
                bool ok;
                if (body.Length > 1 && (body[0] == 'x' || body[0] == 'X'))
                    ok = int.TryParse(body.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out codePoint);
                else
                    ok = int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out codePoint);
                if (!ok || codePoint <= 0 || codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF)) return m.Value;
                return char.ConvertFromUtf32(codePoint);
            });
            s = NamedEntityRegex.Replace(s, delegate(Match m)
            {
                string value;
                if (NamedEntities.TryGetValue(m.Groups[1].Value, out value)) return value;
                return m.Value;
            });
            return s;
        }

        private static IDictionary<string, string> CreateEntities()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            d["nbsp"] = "\u00A0";
            d["amp"] = "&";
            d["lt"] = "<";
            d["gt"] = ">";
            d["quot"] = "\"";
            d["apos"] = "'";
            d["copy"] = "\u00A9";
            d["reg"] = "\u00AE";
            d["trade"] = "\u2122";
            d["hellip"] = "\u2026";
            d["mdash"] = "\u2014";
            d["ndash"] = "\u2013";
            d["lsquo"] = "\u2018";
            d["rsquo"] = "\u2019";
            d["ldquo"] = "\u201C";
            d["rdquo"] = "\u201D";
            d["laquo"] = "\u00AB";
            d["raquo"] = "\u00BB";
            d["middot"] = "\u00B7";
            d["bull"] = "\u2022";
            d["yen"] = "\u00A5";
            d["euro"] = "\u20AC";
            d["pound"] = "\u00A3";
            d["cent"] = "\u00A2";
            d["sect"] = "\u00A7";
            d["deg"] = "\u00B0";
            d["plusmn"] = "\u00B1";
            d["times"] = "\u00D7";
            d["divide"] = "\u00F7";
            d["frac12"] = "\u00BD";
            d["sup2"] = "\u00B2";
            d["sup3"] = "\u00B3";
            d["micro"] = "\u00B5";
            d["para"] = "\u00B6";
            d["ensp"] = "\u2002";
            d["emsp"] = "\u2003";
            d["thinsp"] = "\u2009";
            d["zwnj"] = "\u200C";
            d["zwj"] = "\u200D";
            d["larr"] = "\u2190";
            d["uarr"] = "\u2191";
            d["rarr"] = "\u2192";
            d["darr"] = "\u2193";
            d["hearts"] = "\u2665";
            d["check"] = "\u2713";
            d["cross"] = "\u2717";
            return d;
        }

        /// <summary>Converts an HTML body into readable plain text (used for quoting replies/forwards).</summary>
        public static string HtmlToText(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            string s = Regex.Replace(html, @"<(script|style|head|title)\b[^>]*>.*?</\1\s*>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"</(p|div|tr|li|h[1-6]|blockquote|table|ul|ol)\s*>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]*>", string.Empty);
            s = HtmlDecode(s);
            s = s.Replace("\r\n", "\n").Replace('\r', '\n');
            s = s.Replace("\u00A0", " ");
            s = Regex.Replace(s, @"[ \t]+\n", "\n");
            s = Regex.Replace(s, @"\n{3,}", "\n\n");
            return s.Trim();
        }

        /// <summary>Removes scripts, frames, embedded objects and inline event handlers from an HTML mail body.</summary>
        public static string SanitizeHtml(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            string s = html;
            s = Regex.Replace(s, @"<script\b[^>]*>.*?</script\s*>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<script\b[^>]*/>", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<iframe\b[^>]*>.*?</iframe\s*>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<iframe\b[^>]*/>", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<object\b[^>]*>.*?</object\s*>", string.Empty, RegexOptions.Singleline | RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<embed\b[^>]*>", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<meta\b[^>]*>", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\son[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"javascript\s*:", string.Empty, RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"vbscript\s*:", string.Empty, RegexOptions.IgnoreCase);
            return s;
        }

        /// <summary>Wraps an HTML mail body with viewport settings and a readable default style for WebView.</summary>
        public static string WrapHtmlForDisplay(string html)
        {
            string safe = SanitizeHtml(html ?? string.Empty);
            const string style =
                "<style>" +
                "html,body{margin:0;padding:0;}" +
                "body{padding:12px 14px;font-family:'Segoe UI','Microsoft YaHei',sans-serif;font-size:15px;line-height:1.55;" +
                "word-wrap:break-word;overflow-wrap:break-word;background:#ffffff;color:#1a1a1a;}" +
                "img{max-width:100%;height:auto;}table{max-width:100%;}pre{white-space:pre-wrap;word-wrap:break-word;}" +
                "a{color:#0078d4;}" +
                "</style>";
            return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/>" +
                   "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>" + style +
                   "</head><body>" + safe + "</body></html>";
        }

        /// <summary>Renders plain text as HTML for the WebView.</summary>
        public static string BuildTextHtml(string text)
        {
            string encoded = HtmlEncode((text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n"));
            const string style =
                "<style>" +
                "html,body{margin:0;padding:0;}" +
                "pre{margin:0;padding:12px 14px;white-space:pre-wrap;word-wrap:break-word;overflow-wrap:break-word;" +
                "font-family:'Segoe UI','Microsoft YaHei',sans-serif;font-size:15px;line-height:1.55;color:#1a1a1a;}" +
                "</style>";
            return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/>" +
                   "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>" + style +
                   "</head><body><pre>" + encoded + "</pre></body></html>";
        }

        // ---------------------------------------------------------------------
        // Dates
        // ---------------------------------------------------------------------

        /// <summary>Parses an RFC 2822 Date header.</summary>
        public static bool TryParseMailDate(string text, out DateTimeOffset value)
        {
            value = DateTimeOffset.MinValue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = Regex.Replace(text.Trim(), @"\s+", " ");
            // Ignore the optional leading weekday: many real mails carry a wrong one and .NET rejects mismatches.
            s = Regex.Replace(s, @"^[A-Za-z]{3,9},\s*", string.Empty);
            s = Regex.Replace(s, @"\s*\([^)]*\)\s*$", string.Empty).Trim();
            DateTimeOffset parsed;
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                value = parsed;
                return true;
            }
            return false;
        }

        public static string FormatRfc2822Date(DateTimeOffset value)
        {
            return value.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + FormatOffset(value);
        }

        /// <summary>Parses an IMAP INTERNALDATE value, e.g. "01-Jan-2027 10:00:00 +0800".</summary>
        public static bool TryParseInternalDate(string text, out DateTimeOffset value)
        {
            value = DateTimeOffset.MinValue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            // DateTimeOffset expects +08:00 instead of +0800
            s = Regex.Replace(s, @"([+-]\d{2})(\d{2})$", "$1:$2");
            string[] formats = { "dd-MMM-yyyy HH:mm:ss zzz", "d-MMM-yyyy HH:mm:ss zzz", "dd-MMM-yyyy H:mm:ss zzz", "d-MMM-yyyy H:mm:ss zzz" };
            DateTimeOffset parsed;
            if (DateTimeOffset.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                value = parsed;
                return true;
            }
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out parsed))
            {
                value = parsed;
                return true;
            }
            return false;
        }

        public static string FormatInternalDate(DateTimeOffset value)
        {
            return value.ToString("dd-MMM-yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + FormatOffset(value);
        }

        private static string FormatOffset(DateTimeOffset value)
        {
            return value.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", string.Empty);
        }

        // ---------------------------------------------------------------------
        // Addresses and content types
        // ---------------------------------------------------------------------

        public static bool IsValidEmailAddress(string address)
        {
            if (string.IsNullOrEmpty(address)) return false;
            address = address.Trim();
            if (address.Length == 0 || address.Length > 254) return false;
            int at = address.IndexOf('@');
            if (at <= 0 || at != address.LastIndexOf('@') || at == address.Length - 1) return false;
            string local = address.Substring(0, at);
            string domain = address.Substring(at + 1);
            if (local.Length > 64 || domain.Length > 253) return false;
            if (local[0] == '.' || local[local.Length - 1] == '.' || local.Contains("..")) return false;
            for (int i = 0; i < local.Length; i++)
            {
                char c = local[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c > 0x7F ||
                          ".!#$%&'*+/=?^_`{|}~-".IndexOf(c) >= 0;
                if (!ok) return false;
            }
            string[] labels = domain.Split('.');
            if (labels.Length < 2) return false;
            for (int i = 0; i < labels.Length; i++)
            {
                string label = labels[i];
                if (label.Length == 0 || label.Length > 63) return false;
                if (label[0] == '-' || label[label.Length - 1] == '-') return false;
                for (int k = 0; k < label.Length; k++)
                {
                    char c = label[k];
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c > 0x7F;
                    if (!ok) return false;
                }
            }
            return true;
        }

        public static string GuessContentType(string fileName)
        {
            string ext = string.Empty;
            if (!string.IsNullOrEmpty(fileName))
            {
                int dot = fileName.LastIndexOf('.');
                if (dot >= 0) ext = fileName.Substring(dot).ToLowerInvariant();
            }
            switch (ext)
            {
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".png": return "image/png";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".webp": return "image/webp";
                case ".pdf": return "application/pdf";
                case ".txt": return "text/plain";
                case ".htm":
                case ".html": return "text/html";
                case ".csv": return "text/csv";
                case ".zip": return "application/zip";
                case ".rar": return "application/vnd.rar";
                case ".7z": return "application/x-7z-compressed";
                case ".gz": return "application/gzip";
                case ".doc": return "application/msword";
                case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                case ".xls": return "application/vnd.ms-excel";
                case ".xlsx": return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                case ".ppt": return "application/vnd.ms-powerpoint";
                case ".pptx": return "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".mp4": return "video/mp4";
                case ".ics": return "text/calendar";
                case ".eml": return "message/rfc822";
                default: return "application/octet-stream";
            }
        }
    }
}
