using System;
using System.Collections.Generic;
using System.IO;

namespace PocketMail.Protocol
{
    /// <summary>
    /// An ordered list of raw header fields. Values are kept as bytes so that raw 8-bit
    /// (legacy GBK etc.) headers can be decoded with the right charset later.
    /// </summary>
    public sealed class MimeHeaders
    {
        private readonly List<KeyValuePair<string, byte[]>> _items = new List<KeyValuePair<string, byte[]>>();

        public IList<KeyValuePair<string, byte[]>> Items { get { return _items; } }

        public void Add(string name, byte[] value)
        {
            if (string.IsNullOrEmpty(name)) return;
            _items.Add(new KeyValuePair<string, byte[]>(name, value ?? new byte[0]));
        }

        public bool TryGetFirst(string name, out byte[] value)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (string.Equals(_items[i].Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = _items[i].Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        public byte[] GetBytes(string name)
        {
            byte[] value;
            return TryGetFirst(name, out value) ? value : null;
        }

        /// <summary>Returns the unfolded header value as a byte-preserving Latin-1 string, or null.</summary>
        public string GetRawText(string name)
        {
            byte[] value = GetBytes(name);
            if (value == null) return null;
            return TextUtil.TrimAsciiWhitespace(TextUtil.Latin1String(value, 0, value.Length));
        }

        /// <summary>Decodes an unstructured header (RFC 2047 encoded words and raw 8-bit text supported).</summary>
        public string GetDecoded(string name)
        {
            byte[] value = GetBytes(name);
            if (value == null) return string.Empty;
            return TextUtil.DecodeHeaderValue(value).Trim();
        }

        /// <summary>
        /// Parses a header block (lines up to the first empty line). Folded lines are unfolded
        /// by replacing CRLF + WSP with a single space.
        /// </summary>
        public static MimeHeaders Parse(byte[] data)
        {
            var headers = new MimeHeaders();
            if (data == null || data.Length == 0) return headers;

            string currentName = null;
            MemoryStream currentValue = null;
            int pos = 0;

            while (pos < data.Length)
            {
                int lineEnd = pos;
                while (lineEnd < data.Length && data[lineEnd] != (byte)'\n') lineEnd++;
                int contentEnd = lineEnd;
                if (contentEnd > pos && data[contentEnd - 1] == (byte)'\r') contentEnd--;
                int next = lineEnd < data.Length ? lineEnd + 1 : data.Length;
                if (contentEnd == pos) break; // empty line terminates the header block

                byte first = data[pos];
                if ((first == (byte)' ' || first == (byte)'\t') && currentName != null)
                {
                    int s = pos;
                    int e = contentEnd;
                    while (s < e && (data[s] == (byte)' ' || data[s] == (byte)'\t')) s++;
                    while (e > s && (data[e - 1] == (byte)' ' || data[e - 1] == (byte)'\t')) e--;
                    if (e > s)
                    {
                        currentValue.WriteByte((byte)' ');
                        currentValue.Write(data, s, e - s);
                    }
                }
                else
                {
                    Flush(headers, currentName, currentValue);
                    currentName = null;
                    currentValue = null;

                    int colon = -1;
                    for (int i = pos; i < contentEnd; i++)
                    {
                        if (data[i] == (byte)':') { colon = i; break; }
                    }
                    if (colon <= pos) { pos = next; continue; } // not a valid header line

                    currentName = TextUtil.Latin1String(data, pos, colon - pos).Trim();
                    if (currentName.Length == 0) { currentName = null; pos = next; continue; }
                    currentValue = new MemoryStream();

                    int s = colon + 1;
                    int e = contentEnd;
                    while (s < e && (data[s] == (byte)' ' || data[s] == (byte)'\t')) s++;
                    while (e > s && (data[e - 1] == (byte)' ' || data[e - 1] == (byte)'\t')) e--;
                    if (e > s) currentValue.Write(data, s, e - s);
                }
                pos = next;
            }

            Flush(headers, currentName, currentValue);
            return headers;
        }

        private static void Flush(MimeHeaders headers, string name, MemoryStream value)
        {
            if (name == null) return;
            byte[] bytes = value == null ? new byte[0] : value.ToArray();
            headers.Add(name, bytes);
        }
    }
}
