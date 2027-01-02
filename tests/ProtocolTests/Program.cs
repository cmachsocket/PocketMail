using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;

namespace PocketMail.Tests
{
    public static class Program
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private static readonly CancellationToken Ct = CancellationToken.None;

        // Resolved lazily so that TextUtil's static constructor registers the code page provider first.
        private static Encoding Gbk { get { return TextUtil.GetEncoding("gb18030"); } }

        // C# 6 (the language version of VS2015) has no async Main, so block once here.
        public static int Main(string[] args)
        {
            return MainAsync(args).GetAwaiter().GetResult();
        }

        private static string _filter;

        private static async Task<int> MainAsync(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length > 0 && args[0] == "--serve")
            {
                return await ServeAsync(args).ConfigureAwait(false);
            }
            _filter = args.Length > 0 ? args[0] : null;
            Console.WriteLine("PocketMail protocol test harness (.NET " + Environment.Version + ")");

            await Run("ImapUtf7", TestImapUtf7).ConfigureAwait(false);
            await Run("TextUtil", TestTextUtil).ConfigureAwait(false);
            await Run("MimeParser", TestMimeParser).ConfigureAwait(false);
            await Run("MimeBuilder", TestMimeBuilder).ConfigureAwait(false);
            await Run("ComposeFactory", TestComposeFactory).ConfigureAwait(false);
            await Run("SmtpClient", TestSmtpClient).ConfigureAwait(false);
            await Run("ImapClient (plain)", TestImapClient).ConfigureAwait(false);
            await Run("ImapClient (COPY+EXPUNGE fallback)", TestImapFallback).ConfigureAwait(false);
            await Run("ImapClient (STARTTLS / implicit TLS / ID)", TestImapSecurity).ConfigureAwait(false);
            await Run("MailSession end-to-end", TestMailSession).ConfigureAwait(false);
            await Run("MailSession over STARTTLS", TestMailSessionStartTls).ConfigureAwait(false);
            await Run("OAuth2 helpers & token client", TestOAuth).ConfigureAwait(false);
            await Run("ImapClient XOAUTH2", TestImapXoauth2).ConfigureAwait(false);
            await Run("SmtpClient XOAUTH2", TestSmtpXoauth2).ConfigureAwait(false);
            await Run("MailSession OAuth refresh & logout", TestMailSessionOAuth).ConfigureAwait(false);
            await Run("MailHub multi-account", TestMailHub).ConfigureAwait(false);
            await Run("Aggregate inbox", TestAggregateInbox).ConfigureAwait(false);
            await Run("iCalendar parser", WebDavTests.TestIcsParser).ConfigureAwait(false);
            await Run("vCard parser", WebDavTests.TestVCardParser).ConfigureAwait(false);
            await Run("WebDAV Multi-Status parsing", WebDavTests.TestWebDavParsing).ConfigureAwait(false);
            await Run("WebDAV client (fake server)", WebDavTests.TestWebDavClientIntegration).ConfigureAwait(false);
            await Run("WebDAV import service (fake server)", WebDavTests.TestWebDavImportServiceIntegration).ConfigureAwait(false);
            await Run("WebDAV import identity", WebDavTests.TestImportIdentity).ConfigureAwait(false);

            Console.WriteLine();
            Console.WriteLine("TOTAL: " + Check.Passed + " passed, " + Check.Failed + " failed");
            if (Check.Failed > 0)
            {
                Console.WriteLine("Failures:");
                foreach (string f in Check.Failures) Console.WriteLine("  - " + f);
            }
            return Check.Failed == 0 ? 0 : 1;
        }

        /// <summary>
        /// Manual UI testing helper: --serve [imapPort] [smtpPort] starts the fake IMAP and SMTP servers on
        /// loopback with a few sample messages so the real UWP app can connect to them (manual server
        /// configuration, no encryption, user@example.com / password123).
        /// </summary>
        private static async Task<int> ServeAsync(string[] args)
        {
            int imapPort = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 14300;
            int smtpPort = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 25250;
            string user = args.Length > 3 ? args[3] : "user@example.com";
            string password = args.Length > 4 ? args[4] : "password123";
            int davPort = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 14380;
            var imap = new FakeImapServer(new FakeImapServer.ServerOptions { User = user, Password = password }).Start(imapPort);
            var smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { User = user, Password = password }).Start(smtpPort);
            var dav = new FakeWebDavServer(new FakeWebDavServer.ServerOptions { UserName = "davuser", Password = "davpass" }, davPort);
            imap.AddDefaultBoxes();
            DateTimeOffset now = DateTimeOffset.Now;
            imap.AddMessage("INBOX", TestMessages.Simple("张伟", "zhangwei@example.com", "欢迎使用轻邮", "你好！\r\n\r\n这是一封用于界面测试的示例邮件。\r\n第二行内容。\r\n\r\n—— 张伟", now.AddMinutes(-5)), null, now.AddMinutes(-5));
            imap.AddMessage("INBOX", TestMessages.Simple("李娜", "lina@example.com", "项目进度同步", "大家好，本周项目进度如下：\r\n1. 完成登录页面\r\n2. 完成邮件列表\r\n3. 下周计划：发送邮件", now.AddHours(-2)), new[] { "\\Flagged" }, now.AddHours(-2));
            imap.AddMessage("INBOX", TestMessages.Simple("王五", "wangwu@example.com", "会议邀请：周五下午三点", "请于周五下午三点参加项目评审会议。", now.AddDays(-1)), new[] { "\\Seen" }, now.AddDays(-1));
            imap.AddMessage("INBOX", TestMessages.Simple("通知中心", "noreply@example.com", "这是一封用于测试长主题显示的邮件：关于二〇二七年度预算整理与下一步计划安排的通知", "正文内容较短。", now.AddDays(-2)), null, now.AddDays(-2));
            imap.AddMessage("INBOX", TestMessages.Simple("旧邮件", "old@example.com", "上个月的邮件", "这是一封上个月的邮件。", now.AddDays(-40)), new[] { "\\Seen" }, now.AddDays(-40));
            imap.AddMessage("Sent", TestMessages.Simple("我", "user@example.com", "已发送的测试邮件", "发送副本内容。", now.AddHours(-1)), new[] { "\\Seen" }, now.AddHours(-1));
            imap.AddMessage("Drafts", TestMessages.Simple("我", "user@example.com", "草稿：尚未完成", "草稿正文。", now.AddHours(-3)), new[] { "\\Draft" }, now.AddHours(-3));
            imap.AddMessage("Junk", TestMessages.Simple("优惠活动", "promo@example.com", "限时优惠（垃圾邮件示例）", "这是一封位于垃圾邮件文件夹中的示例邮件，用于测试「聚合时包含垃圾邮件」开关。", now.AddMinutes(-30)), null, now.AddMinutes(-30));

            const string sampleCalendar = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//PocketMail Demo//EN\r\nBEGIN:VEVENT\r\nUID:pocketmail-demo-event-1\r\nDTSTAMP:20270101T000000Z\r\nDTSTART:20270901T020000Z\r\nDTEND:20270901T030000Z\r\nSUMMARY:轻邮项目评审\r\nDESCRIPTION:用于 WebDAV 界面联调的示例日程。\r\nLOCATION:会议室 A\r\nBEGIN:VALARM\r\nACTION:DISPLAY\r\nTRIGGER:-PT15M\r\nDESCRIPTION:提醒\r\nEND:VALARM\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:pocketmail-demo-event-2\r\nDTSTART;VALUE=DATE:20270910\r\nDTEND;VALUE=DATE:20270911\r\nSUMMARY:示例全天日程\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
            dav.AddFile("/dav/cal/event1.ics", sampleCalendar, null);
            dav.AddFile("/dav/cal/sub/event2.ics", "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:pocketmail-demo-event-3\r\nDTSTART:20270915T060000Z\r\nDURATION:PT45M\r\nSUMMARY:子目录中的日程\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", null);
            dav.AddFile("/dav/card/alice.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:pocketmail-demo-contact-1\r\nFN:爱丽丝\r\nN:爱;丽;丝;;\r\nORG:轻邮测试公司;测试部\r\nTITLE:测试联系人\r\nTEL;TYPE=CELL:13800138000\r\nEMAIL;TYPE=WORK:alice@example.com\r\nEND:VCARD\r\n", null);
            dav.AddFile("/dav/card/sub/bob.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:pocketmail-demo-contact-2\r\nFN:鲍勃\r\nN:鲍;勃;;;\r\nEMAIL;TYPE=INTERNET:bob@example.com\r\nEND:VCARD\r\n", null);

            Console.WriteLine("SERVING imap=" + imap.Port + " smtp=" + smtp.Port + " dav=" + dav.Port +
                              " user=" + user + " password=" + password + " davuser=davuser davpass=davpass");
            Console.Out.Flush();
            await Task.Delay(-1).ConfigureAwait(false);
            return 0;
        }

        private static async Task Run(string name, Func<Task> test)
        {
            if (_filter != null && name.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0) return;
            Console.WriteLine("- " + name);
            Console.Out.Flush();
            int before = Check.Failed;
            try
            {
                await test().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Check.True(false, name + " threw " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
            }
            Console.WriteLine(Check.Failed == before ? "    ok" : "    FAILED");
            Console.Out.Flush();
        }

        private static Task Done()
        {
            return Task.FromResult(0);
        }

        private static string B64(string text, Encoding encoding)
        {
            return Convert.ToBase64String(encoding.GetBytes(text));
        }

        private static string QpEncode(byte[] data)
        {
            var sb = new StringBuilder();
            foreach (byte b in data)
            {
                if (b >= 33 && b <= 126 && b != (byte)'=') sb.Append((char)b);
                else if (b == (byte)' ' || b == (byte)'\t') sb.Append((char)b);
                else sb.Append('=').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static byte[] Concat(params object[] parts)
        {
            using (var ms = new MemoryStream())
            {
                foreach (object part in parts)
                {
                    byte[] bytes = part as byte[];
                    if (bytes != null)
                    {
                        ms.Write(bytes, 0, bytes.Length);
                        continue;
                    }
                    string text = part as string;
                    if (text != null)
                    {
                        byte[] tb = Latin1.GetBytes(text);
                        ms.Write(tb, 0, tb.Length);
                    }
                }
                return ms.ToArray();
            }
        }

        private static string AsciiString(byte[] data)
        {
            return Latin1.GetString(data);
        }

        // =====================================================================
        // ImapUtf7
        // =====================================================================

        private static Task TestImapUtf7()
        {
            const string rfc = "~peter/mail/&U,BTFw-/&ZeVnLIqe-";
            Check.Equal("~peter/mail/台北/日本語", ImapUtf7.Decode(rfc), "RFC 3501 modified UTF-7 decode example");
            Check.Equal(rfc, ImapUtf7.Encode("~peter/mail/台北/日本語"), "RFC 3501 modified UTF-7 encode example");
            Check.Equal("A&-B", ImapUtf7.Encode("A&B"), "literal ampersand becomes &-");
            Check.Equal("&-", ImapUtf7.Encode("&"), "single ampersand");
            Check.Equal("INBOX", ImapUtf7.Encode("INBOX"), "ASCII untouched");
            Check.Equal(string.Empty, ImapUtf7.Encode(null), "null encodes to empty");
            Check.Equal(string.Empty, ImapUtf7.Decode(null), "null decodes to empty");

            string[] samples = { "INBOX", "已发送", "工作", "项目/资料 2027", "A&B", "Mixed 中文 & more", "收件箱（含 & 符号）" };
            foreach (string sample in samples)
                Check.Equal(sample, ImapUtf7.Decode(ImapUtf7.Encode(sample)), "roundtrip: " + sample);

            // malformed input must not throw
            Check.Equal("abc&", ImapUtf7.Decode("abc&"), "dangling & kept");
            Check.NotNull(ImapUtf7.Decode("&!!!-"), "malformed base64 does not throw");
            return Done();
        }

        // =====================================================================
        // TextUtil
        // =====================================================================

        private static Task TestTextUtil()
        {
            // RFC 2047
            Check.Equal("中文", TextUtil.DecodeRawText("=?UTF-8?B?" + B64("中文", Utf8) + "?="), "single B encoded word");
            Check.Equal("中文", TextUtil.DecodeRawText("=?UTF-8?B?" + B64("中", Utf8) + "?=   =?UTF-8?B?" + B64("文", Utf8) + "?="), "whitespace between adjacent encoded words is dropped");
            Check.Equal("Re: Hello 世界!", TextUtil.DecodeRawText("Re: =?UTF-8?Q?Hello_=E4=B8=96=E7=95=8C?=!"), "Q encoded word with underscores and hex");
            Check.Equal("测试", TextUtil.DecodeRawText("=?GB2312?B?" + B64("测试", Gbk) + "?="), "GB2312 B encoded word");
            Check.Equal("中文标题", TextUtil.DecodeHeaderValue(Gbk.GetBytes("中文标题")), "raw GBK bytes in header");
            Check.Equal("中文标题", TextUtil.DecodeHeaderValue(Utf8.GetBytes("中文标题")), "raw UTF-8 bytes in header");
            Check.Equal("Re: 中文 (end)", TextUtil.DecodeRawText("Re: =?UTF-8?B?" + B64("中文", Utf8) + "?= (end)"), "mixed plain and encoded text");
            Check.Equal("=?UTF-8?B?broken", TextUtil.DecodeRawText("=?UTF-8?B?broken"), "malformed encoded word left as-is");

            // Encoding
            Check.Equal("UTF-8", TextUtil.GetEncoding("utf8").WebName.ToUpperInvariant(), "utf8 alias");
            Check.Equal("GB18030", TextUtil.GetEncoding("gb2312").WebName.ToUpperInvariant().Replace("GB18030", "GB18030"), "gb2312 maps to a Chinese encoding");
            Check.True(TextUtil.GetEncoding("gb2312") != null && TextUtil.GetEncoding("gb2312").GetString(Gbk.GetBytes("中文")) == "中文", "gb2312 decodes Chinese");
            Check.True(TextUtil.GetEncoding("definitely-not-a-charset") == null, "unknown charset returns null");
            Check.Equal("中文", TextUtil.DecodeText(Gbk.GetBytes("中文"), "gbk"), "DecodeText with gbk");
            Check.Equal("中文", TextUtil.DecodeText(Gbk.GetBytes("中文"), "no-such-charset"), "DecodeText fallback detects GBK");

            // RFC 2047 encoder
            string longSubject = "这是一封主题非常长的测试邮件，用来验证编码后的单词是否会在七十五个字符以内正确折行，并保证解码后内容完全一致。";
            string encoded = TextUtil.EncodeHeaderText(longSubject);
            Check.True(TextUtil.IsAscii(encoded), "encoded subject is ASCII");
            Check.Contains("\r\n ", encoded, "long encoded subject is folded");
            string[] words = encoded.Split(new[] { "\r\n " }, StringSplitOptions.None);
            Check.True(words.Length >= 2, "subject split into multiple encoded words");
            foreach (string w in words)
            {
                Check.True(w.Length <= 75, "encoded word length <= 75 (" + w.Length + ")");
                Check.True(w.StartsWith("=?UTF-8?B?") && w.EndsWith("?="), "encoded word framing");
            }
            Check.Equal(longSubject, TextUtil.DecodeHeaderValue(Encoding.ASCII.GetBytes(encoded)), "encoded subject roundtrip");
            Check.Equal("Hello World", TextUtil.EncodeHeaderText("Hello World"), "plain ASCII subject unchanged");
            Check.Equal(string.Empty, TextUtil.EncodeHeaderText(""), "empty subject");
            Check.Equal("line1 line2", TextUtil.EncodeHeaderText("line1\r\nline2"), "CRLF removed from plain subject");

            // Base64 / QP
            Check.Equal("Hello!", Latin1.GetString(TextUtil.DecodeBase64Lenient(Encoding.ASCII.GetBytes("SGVsbG8h"))), "base64 simple");
            Check.Equal("Hello!", Latin1.GetString(TextUtil.DecodeBase64Lenient(Encoding.ASCII.GetBytes("SGVs\r\n bG8h"))), "base64 with whitespace (missing padding)");
            Check.Equal("Hello!", Latin1.GetString(TextUtil.DecodeBase64Lenient(Encoding.ASCII.GetBytes("SGVsbG8h!!!@@@"))), "base64 lenient with junk");
            Check.Equal(0, TextUtil.DecodeBase64Lenient(new byte[0]).Length, "base64 empty");
            Check.Equal("你=好", Utf8.GetString(TextUtil.DecodeQuotedPrintable(Encoding.ASCII.GetBytes("=E4=BD=A0=3D=E5=A5=BD"))), "quoted-printable hex");
            Check.Equal("abc", Latin1.GetString(TextUtil.DecodeQuotedPrintable(Encoding.ASCII.GetBytes("ab=\r\nc"))), "quoted-printable soft line break CRLF");
            Check.Equal("abc", Latin1.GetString(TextUtil.DecodeQuotedPrintable(Encoding.ASCII.GetBytes("ab=\nc"))), "quoted-printable soft line break LF");
            Check.Equal("under_score", Latin1.GetString(TextUtil.DecodeQuotedPrintable(Encoding.ASCII.GetBytes("under_score"))), "quoted-printable keeps underscore");

            // HTML
            Check.Equal("<b>中文 & 中文 \u00A0\u2026 &unknown;", TextUtil.HtmlDecode("&lt;b&gt;中文 &amp; &#x4E2D;&#25991; &nbsp;&hellip; &unknown;"), "HtmlDecode mixed entities");
            Check.Equal("\U0001F600", TextUtil.HtmlDecode("&#x1F600;"), "HtmlDecode astral code point");
            Check.Equal("&lt;x&gt;", TextUtil.HtmlEncode("<x>"), "HtmlEncode");
            string htmlToText = TextUtil.HtmlToText("<html><head><style>p{color:red}</style><title>T</title></head><body><p>Hello&nbsp;<b>World</b></p><script>alert(1)</script><div>第二行<br>third</div></body></html>");
            Check.Contains("Hello", htmlToText, "HtmlToText keeps text");
            Check.Contains("第二行", htmlToText, "HtmlToText keeps Chinese");
            Check.Contains("third", htmlToText, "HtmlToText converts br");
            Check.True(htmlToText.IndexOf("alert", StringComparison.Ordinal) < 0, "HtmlToText removes scripts");
            Check.True(htmlToText.IndexOf("color:red", StringComparison.Ordinal) < 0, "HtmlToText removes styles");

            string dirty = "<p onclick=\"evil()\">ok</p><script>alert(1)</script><iframe src=\"http://x\"></iframe><a href=\"javascript:alert(1)\">x</a><img src=\"http://example.com/a.png\">";
            string clean = TextUtil.SanitizeHtml(dirty);
            Check.Contains("<p>ok</p>", clean, "SanitizeHtml keeps harmless markup");
            Check.True(clean.IndexOf("script", StringComparison.OrdinalIgnoreCase) < 0, "SanitizeHtml removes script");
            Check.True(clean.IndexOf("onclick", StringComparison.OrdinalIgnoreCase) < 0, "SanitizeHtml removes event handlers");
            Check.True(clean.IndexOf("iframe", StringComparison.OrdinalIgnoreCase) < 0, "SanitizeHtml removes iframes");
            Check.True(clean.IndexOf("javascript:", StringComparison.OrdinalIgnoreCase) < 0, "SanitizeHtml removes javascript URLs");
            Check.Contains("<img src=\"http://example.com/a.png\">", clean, "SanitizeHtml keeps images");
            string wrapped = TextUtil.WrapHtmlForDisplay(dirty);
            Check.Contains("name=\"viewport\"", wrapped, "WrapHtmlForDisplay adds viewport meta");
            Check.True(wrapped.IndexOf("<script>", StringComparison.OrdinalIgnoreCase) < 0, "WrapHtmlForDisplay sanitizes");
            string textHtml = TextUtil.BuildTextHtml("<b>hi</b>\nline2");
            Check.Contains("&lt;b&gt;hi&lt;/b&gt;", textHtml, "BuildTextHtml escapes markup");
            Check.Contains("<pre>", textHtml, "BuildTextHtml uses pre");

            // Dates
            DateTimeOffset expected = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.FromHours(8));
            DateTimeOffset parsed;
            Check.True(TextUtil.TryParseMailDate("Tue, 01 Jan 2027 10:00:00 +0800", out parsed), "parse RFC 2822 date");
            Check.Equal(expected, parsed, "RFC 2822 date value");
            Check.True(TextUtil.TryParseMailDate("1 Jan 2027 10:00:00 +0800 (CST)", out parsed), "parse date with trailing comment");
            Check.Equal(expected, parsed, "date with comment value");
            Check.True(TextUtil.TryParseMailDate("Tue, 1 Jan 2027 10:00:00 +0800", out parsed), "parse date with single digit day");
            Check.Equal(expected, parsed, "single digit day value");
            Check.True(!TextUtil.TryParseMailDate("not a date", out parsed), "invalid date returns false");
            Check.True(!TextUtil.TryParseMailDate(null, out parsed), "null date returns false");
            DateTimeOffset roundTrip;
            Check.True(TextUtil.TryParseMailDate(TextUtil.FormatRfc2822Date(expected), out roundTrip), "FormatRfc2822Date roundtrip parses");
            Check.Equal(expected, roundTrip, "FormatRfc2822Date roundtrip value");
            Check.Equal("01-Jan-2027 10:00:00 +0800", TextUtil.FormatInternalDate(expected), "FormatInternalDate");
            Check.True(TextUtil.TryParseInternalDate("01-Jan-2027 10:00:00 +0800", out parsed), "parse INTERNALDATE");
            Check.Equal(expected, parsed, "INTERNALDATE value");
            Check.True(TextUtil.TryParseInternalDate(" 1-Jan-2027 10:00:00 +0800", out parsed), "parse INTERNALDATE with padded day");
            Check.Equal(expected, parsed, "INTERNALDATE padded value");
            Check.True(!TextUtil.TryParseInternalDate("garbage", out parsed), "invalid INTERNALDATE returns false");

            // Addresses
            Check.True(TextUtil.IsValidEmailAddress("a.b+tag@example.co.uk"), "valid address with plus tag");
            Check.True(TextUtil.IsValidEmailAddress("user@sub.example.com"), "valid subdomain address");
            Check.True(!TextUtil.IsValidEmailAddress("a@b"), "domain without dot rejected");
            Check.True(!TextUtil.IsValidEmailAddress("a b@example.com"), "space in local part rejected");
            Check.True(!TextUtil.IsValidEmailAddress("@example.com"), "empty local part rejected");
            Check.True(!TextUtil.IsValidEmailAddress("a@@example.com"), "double @ rejected");
            Check.True(!TextUtil.IsValidEmailAddress("a..b@example.com"), "double dot rejected");
            Check.True(!TextUtil.IsValidEmailAddress("a@-example.com"), "leading hyphen in label rejected");
            Check.True(!TextUtil.IsValidEmailAddress(null), "null address rejected");
            Check.Equal("image/jpeg", TextUtil.GuessContentType("photo.JPG"), "guess jpeg");
            Check.Equal("application/pdf", TextUtil.GuessContentType("报告.pdf"), "guess pdf");
            Check.Equal("application/octet-stream", TextUtil.GuessContentType("file.unknown"), "guess unknown");

            // user typed address lists
            List<string> invalid;
            List<MailAddressInfo> list = MimeParser.ParseUserAddressList("\"张三\" <zhang@qq.com>, li@example.com；bad@@x, 王五 <wang@163.com>", out invalid);
            Check.Equal(3, list.Count, "user address list valid count");
            Check.Equal(1, invalid.Count, "user address list invalid count");
            Check.Equal("张三", list[0].DisplayName, "quoted display name");
            Check.Equal("zhang@qq.com", list[0].Address, "angle bracket address");
            Check.Equal("li@example.com", list[1].Address, "plain address");
            Check.Equal("王五", list[2].DisplayName, "unquoted Chinese display name");
            List<MailAddressInfo> quoted = MimeParser.ParseUserAddressList("\"Doe, John\" <john@example.com>, \"李 四\" <li@example.com>", out invalid);
            Check.Equal(2, quoted.Count, "comma inside quotes does not split");
            Check.Equal("Doe, John", quoted[0].DisplayName, "comma display name preserved");
            Check.Equal("李 四", quoted[1].DisplayName, "space in quoted Chinese name preserved");
            List<MailAddressInfo> emptyList = MimeParser.ParseUserAddressList("   ", out invalid);
            Check.Equal(0, emptyList.Count, "blank user list gives no addresses");
            return Done();
        }

        // =====================================================================
        // MimeParser
        // =====================================================================

        private static Task TestMimeParser()
        {
            // ---- 1. single part, GBK, quoted-printable, encoded headers ----------------
            string gbkBody = "你好，这是一封测试邮件。";
            string raw1 =
                "From: =?GB2312?B?" + B64("张伟", Gbk) + "?= <zhangwei@example.com>\r\n" +
                "To: =?UTF-8?B?" + B64("李娜", Utf8) + "?= <lina@example.com>, \"Doe, John\" <john@example.com>\r\n" +
                "Cc: team@example.com\r\n" +
                "Subject: =?gb2312?B?" + B64("测试邮件：你好", Gbk) + "?=\r\n" +
                "Date: Tue, 01 Jan 2027 10:00:00 +0800\r\n" +
                "Message-ID: <abc@example.com>\r\n" +
                "Reply-To: reply@example.com\r\n" +
                "Content-Type: text/plain; charset=\"gb2312\"\r\n" +
                "Content-Transfer-Encoding: quoted-printable\r\n" +
                "\r\n" +
                QpEncode(Gbk.GetBytes(gbkBody)) + "\r\n";

            MimeMessage m1 = MimeParser.Parse(Encoding.ASCII.GetBytes(raw1));
            Check.Equal("测试邮件：你好", m1.Subject, "GBK subject decoded");
            Check.Equal(1, m1.From.Count, "From parsed");
            Check.Equal("张伟", m1.From[0].DisplayName, "GBK From display name");
            Check.Equal("zhangwei@example.com", m1.From[0].Address, "From address");
            Check.Equal(2, m1.To.Count, "To count");
            Check.Equal("李娜", m1.To[0].DisplayName, "UTF-8 To display name");
            Check.Equal("Doe, John", m1.To[1].DisplayName, "quoted comma name preserved");
            Check.Equal("john@example.com", m1.To[1].Address, "second To address");
            Check.Equal(1, m1.Cc.Count, "Cc parsed");
            Check.Equal("team@example.com", m1.Cc[0].Address, "Cc address");
            Check.Equal("reply@example.com", m1.ReplyTo[0].Address, "Reply-To parsed");
            Check.Equal("<abc@example.com>", m1.MessageId, "Message-ID parsed");
            Check.Equal(new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.FromHours(8)), m1.Date, "Date parsed");
            Check.Equal(gbkBody, (m1.TextBody ?? string.Empty).TrimEnd('\r', '\n'), "GBK QP body decoded");
            Check.True(m1.HtmlBody == null, "no html body");
            Check.Equal(0, m1.Attachments.Count, "no attachments");

            // ---- 2. multipart/alternative + related + inline cid image ----------------
            byte[] imageData = TestRng.Bytes(96, 42);
            string html2 = "<html><body><p>Hello <b>World</b></p><img src=\"cid:logo@test\" alt=\"logo\"></body></html>";
            string raw2 =
                "From: sender@example.com\r\n" +
                "To: user@example.com\r\n" +
                "Subject: =?UTF-8?B?" + B64("图文邮件", Utf8) + "?=\r\n" +
                "Date: Wed, 02 Jan 2027 09:30:00 +0800\r\n" +
                "MIME-Version: 1.0\r\n" +
                "Content-Type: multipart/alternative; boundary=\"b1\"\r\n" +
                "\r\n" +
                "This is a multi-part message in MIME format.\r\n" +
                "--b1\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                B64("纯文本备用", Utf8) + "\r\n" +
                "--b1\r\n" +
                "Content-Type: multipart/related; boundary=\"b2\"\r\n" +
                "\r\n" +
                "--b2\r\n" +
                "Content-Type: text/html; charset=utf-8\r\n" +
                "Content-Transfer-Encoding: quoted-printable\r\n" +
                "\r\n" +
                QpEncode(Utf8.GetBytes(html2)) + "\r\n" +
                "--b2\r\n" +
                "Content-Type: image/png; name=\"logo.png\"\r\n" +
                "Content-ID: <logo@test>\r\n" +
                "Content-Disposition: inline; filename=\"logo.png\"\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                Convert.ToBase64String(imageData) + "\r\n" +
                "--b2--\r\n" +
                "--b1--\r\n";
            MimeMessage m2 = MimeParser.Parse(Encoding.ASCII.GetBytes(raw2));
            Check.Equal("图文邮件", m2.Subject, "2: subject");
            Check.Equal("纯文本备用", m2.TextBody, "2: alternative text/plain body");
            Check.NotNull(m2.HtmlBody, "2: html body present");
            Check.Contains("Hello <b>World</b>", m2.HtmlBody, "2: html markup preserved");
            Check.Contains("data:image/png;base64," + Convert.ToBase64String(imageData), m2.HtmlBody, "2: cid image inlined as data URI");
            Check.True(m2.HtmlBody.IndexOf("cid:logo@test", StringComparison.OrdinalIgnoreCase) < 0, "2: cid reference replaced");
            Check.Equal(0, m2.Attachments.Count, "2: inline image removed from attachment list");

            // ---- 3. multipart/mixed with several attachments and RFC 2231 variants -----
            byte[] pdfData = TestRng.Bytes(257, 7);
            byte[] txtData = Utf8.GetBytes("attachment text\n第二行");
            byte[] rawData = TestRng.Bytes(33, 9);
            string raw3a =
                "From: sender@example.com\r\n" +
                "To: user@example.com\r\n" +
                "Subject: =?UTF-8?B?" + B64("附件测试", Utf8) + "?=\r\n" +
                "Date: Thu, 03 Jan 2027 11:00:00 +0800\r\n" +
                "MIME-Version: 1.0\r\n" +
                "Content-Type: multipart/mixed; boundary=\"mix\"\r\n" +
                "\r\n" +
                "preamble ignored\r\n" +
                "--mix\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                B64("正文内容", Utf8) + "\r\n" +
                "--mix\r\n" +
                "Content-Type: application/pdf; name=\"report.pdf\"\r\n" +
                "Content-Disposition: attachment; filename=\"report.pdf\"; filename*=utf-8''%E6%8A%A5%E5%91%8A%202027.pdf\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                Convert.ToBase64String(pdfData) + "\r\n" +
                "--mix\r\n" +
                "Content-Type: text/plain; charset=utf-8; name=\"note.txt\"\r\n" +
                "Content-Disposition: attachment; filename=\"=?GB2312?B?" + B64("说明", Gbk) + "?=.txt\"; filename*0*=utf-8''%E9%99%84%E4%BB%B6; filename*1*=%E4%BA%8C.txt\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                Convert.ToBase64String(txtData) + "\r\n" +
                "--mix\r\n" +
                "Content-Type: application/octet-stream\r\n" +
                "Content-Disposition: attachment; filename=\"";
            string raw3b = "\"\r\nContent-Transfer-Encoding: base64\r\n\r\n";
            string raw3c = "\r\n--mix--\r\n";
            byte[] raw3 = Concat(raw3a, Gbk.GetBytes("中文.dat"), raw3b, Convert.ToBase64String(rawData), raw3c);
            MimeMessage m3 = MimeParser.Parse(raw3);
            Check.Equal("附件测试", m3.Subject, "3: subject");
            Check.Equal("正文内容", m3.TextBody, "3: text body before attachments");
            Check.Equal(3, m3.Attachments.Count, "3: attachment count");
            Check.Equal("报告 2027.pdf", m3.Attachments[0].FileName, "3: RFC 2231 filename* decoded");
            Check.Equal("application/pdf", m3.Attachments[0].ContentType, "3: attachment content type");
            Check.True(pdfData.SequenceEqual(m3.Attachments[0].Data), "3: pdf bytes intact");
            Check.Equal("附件二.txt", m3.Attachments[1].FileName, "3: RFC 2231 continuations take precedence");
            Check.Equal("text/plain", m3.Attachments[1].ContentType, "3: text attachment content type (no charset param)");
            Check.True(txtData.SequenceEqual(m3.Attachments[1].Data), "3: text attachment bytes intact");
            Check.Equal("中文.dat", m3.Attachments[2].FileName, "3: raw GBK filename decoded");
            Check.True(rawData.SequenceEqual(m3.Attachments[2].Data), "3: binary attachment bytes intact");

            // ---- 4. multipart/signed: only first part is content -----------------------
            string raw4 =
                "From: sender@example.com\r\n" +
                "To: user@example.com\r\n" +
                "Subject: signed\r\n" +
                "Content-Type: multipart/signed; protocol=\"application/pgp-signature\"; boundary=\"sig\"\r\n" +
                "\r\n" +
                "--sig\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "\r\n" +
                "Signed text\r\n" +
                "--sig\r\n" +
                "Content-Type: application/pgp-signature; name=\"signature.asc\"\r\n" +
                "\r\n" +
                "-----BEGIN PGP SIGNATURE-----\r\nabc\r\n-----END PGP SIGNATURE-----\r\n" +
                "--sig--\r\n";
            MimeMessage m4 = MimeParser.Parse(Encoding.ASCII.GetBytes(raw4));
            Check.Equal("Signed text", m4.TextBody, "4: signed content parsed");
            Check.Equal(0, m4.Attachments.Count, "4: signature part ignored");

            // ---- 5. forwarded message as attachment ------------------------------------
            string raw5 =
                "From: sender@example.com\r\n" +
                "Subject: fwd\r\n" +
                "Content-Type: multipart/mixed; boundary=\"fwd\"\r\n" +
                "\r\n" +
                "--fwd\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "\r\n" +
                "See attached.\r\n" +
                "--fwd\r\n" +
                "Content-Type: message/rfc822\r\n" +
                "\r\n" +
                "From: inner@example.com\r\n" +
                "Subject: Inner\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "\r\n" +
                "Inner body\r\n" +
                "--fwd--\r\n";
            MimeMessage m5 = MimeParser.Parse(Encoding.ASCII.GetBytes(raw5));
            Check.Equal("See attached.", m5.TextBody, "5: wrapper text");
            Check.Equal(1, m5.Attachments.Count, "5: embedded message counted as one attachment");
            Check.Equal("邮件.eml", m5.Attachments[0].FileName, "5: embedded message default filename");
            Check.Equal("message/rfc822", m5.Attachments[0].ContentType, "5: embedded message content type");
            Check.Contains("Inner body", AsciiString(m5.Attachments[0].Data), "5: embedded message data intact");

            // ---- 6. HTML charset sniffing from <meta> ----------------------------------
            string gbkHtml = "<html><head><meta charset=\"gbk\"></head><body>中文页面</body></html>";
            string raw6 =
                "Subject: meta\r\n" +
                "Content-Type: text/html\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                Convert.ToBase64String(Gbk.GetBytes(gbkHtml)) + "\r\n";
            MimeMessage m6 = MimeParser.Parse(Encoding.ASCII.GetBytes(raw6));
            Check.Contains("中文页面", m6.HtmlBody, "6: HTML charset sniffed from meta tag");

            // ---- 7. robustness ----------------------------------------------------------
            MimeMessage empty = MimeParser.Parse(new byte[0]);
            Check.Equal("", empty.Subject, "7: empty message has empty subject");
            Check.Equal(0, empty.From.Count, "7: empty message has no addresses");

            MimeMessage bodyOnly = MimeParser.Parse(Encoding.ASCII.GetBytes("\r\nHello without headers"));
            Check.Equal("Hello without headers", bodyOnly.TextBody, "7: body without headers");

            MimeMessage junk = MimeParser.Parse(Encoding.ASCII.GetBytes("just some text\nmore text"));
            Check.NotNull(junk, "7: headerless garbage does not throw");

            string lfRaw =
                "From: a@example.com\n" +
                "Subject: LF only\n" +
                "MIME-Version: 1.0\n" +
                "Content-Type: multipart/alternative; boundary=\"b\"\n" +
                "\n" +
                "--b\n" +
                "Content-Type: text/plain\n" +
                "\n" +
                "first\n" +
                "--b\n" +
                "Content-Type: text/plain\n" +
                "\n" +
                "second\n" +
                "--b--\n";
            MimeMessage lf = MimeParser.Parse(Encoding.ASCII.GetBytes(lfRaw));
            Check.Equal("LF only", lf.Subject, "7: LF-only headers parsed");
            Check.Equal("second", lf.TextBody, "7: LF-only multipart parsed");

            string unclosed =
                "Subject: unclosed\r\n" +
                "Content-Type: multipart/mixed; boundary=\"u\"\r\n" +
                "\r\n" +
                "--u\r\n" +
                "Content-Type: text/plain\r\n" +
                "\r\n" +
                "one\r\n" +
                "--u\r\n" +
                "Content-Type: text/plain\r\n" +
                "\r\n" +
                "two\r\n";
            MimeMessage un = MimeParser.Parse(Encoding.ASCII.GetBytes(unclosed));
            Check.Equal("two", (un.TextBody ?? string.Empty).TrimEnd('\r', '\n'), "7: unclosed multipart keeps last part");

            string foldedSubject = "Subject: =?UTF-8?B?" + B64("折叠", Utf8) + "?=\r\n =?UTF-8?B?" + B64("主题", Utf8) + "?=\r\n\r\nbody\r\n";
            MimeMessage folded = MimeParser.Parse(Encoding.ASCII.GetBytes(foldedSubject));
            Check.Equal("折叠主题", folded.Subject, "7: folded encoded words unfolded and decoded");

            string badB64 =
                "Subject: badbase64\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                "Content-Transfer-Encoding: base64\r\n" +
                "\r\n" +
                "SGVs!!bG8h@@@\r\n";
            MimeMessage bad = MimeParser.Parse(Encoding.ASCII.GetBytes(badB64));
            Check.Equal("Hello!", bad.TextBody, "7: lenient base64 ignores junk");

            // raw 8-bit UTF-8 Subject header (no encoded words)
            byte[] rawUtf8Subject = Concat("Subject: ", Utf8.GetBytes("直接 UTF-8 主题"), "\r\n\r\nbody\r\n");
            MimeMessage utf8m = MimeParser.Parse(rawUtf8Subject);
            Check.Equal("直接 UTF-8 主题", utf8m.Subject, "7: raw UTF-8 subject");

            // groups and malformed addresses do not crash
            List<MailAddressInfo> group = MimeParser.ParseAddressList("Team: a@example.com, b@example.com;");
            Check.Equal(2, group.Count, "7: address group expanded");
            List<MailAddressInfo> malformed = MimeParser.ParseAddressList("undisclosed-recipients:;");
            Check.Equal(0, malformed.Count, "7: empty group yields no address");
            List<MailAddressInfo> commentAddr = MimeParser.ParseAddressList("user@example.com (User Name)");
            Check.Equal("user@example.com", commentAddr[0].Address, "7: comment after address ignored");
            Check.Equal("User Name", commentAddr[0].DisplayName, "7: comment used as display name");
            List<MailAddressInfo> noAngle = MimeParser.ParseAddressList("John Zhang zhangsan@example.com");
            Check.Equal("John Zhang", noAngle[0].DisplayName, "7: name without angle brackets");
            Check.Equal("zhangsan@example.com", noAngle[0].Address, "7: address without angle brackets");

            return Done();
        }

        // =====================================================================
        // MimeBuilder
        // =====================================================================

        private static Task TestMimeBuilder()
        {
            string longSubject = "关于二〇二七年度项目预算与会话记录整理工作的阶段性总结和下一步计划安排（含附件）";
            var request = new ComposeRequest
            {
                Subject = longSubject,
                TextBody = "你好，世界！\r\n第二行 with emoji \U0001F600\r\n.\r\n.leading dot line\r\n结束。"
            };
            request.To.Add(new MailAddressInfo("接收者，一", "to1@example.com"));
            request.To.Add(new MailAddressInfo("Plain Name", "to2@example.com"));
            request.Cc.Add(new MailAddressInfo("抄送人", "cc@example.com"));
            request.Bcc.Add(new MailAddressInfo("", "bcc@example.com"));
            byte[] pdfData = TestRng.Bytes(300, 7);
            request.Attachments.Add(new MimeAttachment { FileName = "年度报告 2027.pdf", ContentType = null, Data = pdfData });
            request.Attachments.Add(new MimeAttachment { FileName = "notes.txt", ContentType = "text/plain; charset=utf-8", Data = Utf8.GetBytes("hello attachment") });

            byte[] raw = MimeBuilder.Build(request, "me@example.com", "发件人小王");
            string rawText = Latin1.GetString(raw);
            Check.True(rawText.All(c => c <= 0x7F), "built message is 7-bit clean");
            Check.True(rawText.EndsWith("\r\n", StringComparison.Ordinal), "built message ends with CRLF");
            Check.True(rawText.IndexOf("\r\nBcc:", StringComparison.OrdinalIgnoreCase) < 0, "Bcc header omitted by default");
            Check.Contains("multipart/mixed", rawText, "attachments use multipart/mixed");
            Check.Contains("Message-ID: <", rawText, "Message-ID generated");
            Check.Contains("MIME-Version: 1.0", rawText, "MIME-Version present");

            MimeMessage parsed = MimeParser.Parse(raw);
            Check.Equal(longSubject, parsed.Subject, "long Chinese subject roundtrip");
            Check.Equal(1, parsed.From.Count, "From parsed");
            Check.Equal("发件人小王", parsed.From[0].DisplayName, "From display name roundtrip");
            Check.Equal("me@example.com", parsed.From[0].Address, "From address roundtrip");
            Check.Equal(2, parsed.To.Count, "To count roundtrip");
            Check.Equal("接收者，一", parsed.To[0].DisplayName, "To display name roundtrip");
            Check.Equal("to1@example.com", parsed.To[0].Address, "To address roundtrip");
            Check.Equal("Plain Name", parsed.To[1].DisplayName, "ASCII display name roundtrip");
            Check.Equal(1, parsed.Cc.Count, "Cc count roundtrip");
            Check.Equal("抄送人", parsed.Cc[0].DisplayName, "Cc display name roundtrip");
            Check.Equal(0, parsed.Bcc.Count, "Bcc not in message headers");
            string expectedBody = TextUtil.NormalizeNewlines(request.TextBody, "\r\n");
            Check.Equal(expectedBody, parsed.TextBody, "body roundtrip (incl. dot lines and emoji)");
            Check.Equal(2, parsed.Attachments.Count, "attachment count roundtrip");
            Check.Equal("年度报告 2027.pdf", parsed.Attachments[0].FileName, "RFC 2231 attachment filename roundtrip");
            Check.Equal("application/pdf", parsed.Attachments[0].ContentType, "content type guessed from extension");
            Check.True(pdfData.SequenceEqual(parsed.Attachments[0].Data), "binary attachment roundtrip");
            Check.Equal("notes.txt", parsed.Attachments[1].FileName, "ASCII attachment filename");
            Check.Equal("text/plain", parsed.Attachments[1].ContentType, "attachment content type parameters stripped");
            Check.Equal("hello attachment", Utf8.GetString(parsed.Attachments[1].Data), "text attachment roundtrip");

            byte[] draft = MimeBuilder.Build(request, "me@example.com", "发件人小王", true);
            MimeMessage parsedDraft = MimeParser.Parse(draft);
            Check.Equal(1, parsedDraft.Bcc.Count, "draft includes Bcc header");
            Check.Equal("bcc@example.com", parsedDraft.Bcc[0].Address, "draft Bcc address roundtrip");

            var simple = new ComposeRequest { Subject = "简单邮件", TextBody = "第一行\r\n第二行" };
            byte[] rawSimple = MimeBuilder.Build(simple, "me@example.com", null);
            string simpleText = Latin1.GetString(rawSimple);
            Check.True(simpleText.IndexOf("multipart", StringComparison.OrdinalIgnoreCase) < 0, "no multipart without attachments");
            Check.Contains("Content-Type: text/plain; charset=utf-8", simpleText, "plain text content type");
            MimeMessage parsedSimple = MimeParser.Parse(rawSimple);
            Check.Equal("简单邮件", parsedSimple.Subject, "simple subject roundtrip");
            Check.Equal("第一行\r\n第二行", parsedSimple.TextBody, "simple body roundtrip");
            Check.Equal(0, parsedSimple.Attachments.Count, "simple message has no attachment");
            Check.Equal("me@example.com", parsedSimple.From[0].Address, "empty display name handled");

            var emptyBody = new ComposeRequest { Subject = "" };
            MimeMessage parsedEmpty = MimeParser.Parse(MimeBuilder.Build(emptyBody, "me@example.com", ""));
            Check.Equal("", parsedEmpty.Subject ?? "", "empty subject header");
            Check.Equal("", parsedEmpty.TextBody ?? "", "empty body decodes to empty string");

            bool threw = false;
            try { MimeBuilder.Build(simple, "not-an-address", ""); }
            catch (MailException) { threw = true; }
            Check.True(threw, "invalid from address throws MailException");
            return Done();
        }

        // =====================================================================
        // ComposeFactory
        // =====================================================================

        private static Task TestComposeFactory()
        {
            var original = new MimeMessage();
            original.From.Add(new MailAddressInfo("张伟", "zhangwei@example.com"));
            original.To.Add(new MailAddressInfo("我", "me@example.com"));
            original.To.Add(new MailAddressInfo("李娜", "lina@example.com"));
            original.To.Add(new MailAddressInfo("我", "ME@example.com"));
            original.Cc.Add(new MailAddressInfo("王五", "wangwu@example.com"));
            original.Cc.Add(new MailAddressInfo("张伟", "zhangwei@example.com"));
            original.Subject = "项目进度";
            original.Date = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.FromHours(8));
            original.MessageId = "<msg1@example.com>";
            original.References = "<root@example.com>";
            original.HtmlBody = "<p>你好，<b>项目</b>进展顺利。</p><p>第二段</p>";
            original.Attachments.Add(new MimeAttachment { FileName = "a.txt", ContentType = "text/plain", Data = Utf8.GetBytes("A") });

            ComposeRequest reply = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Reply, Original = original }, "me@example.com", "我");
            Check.Equal(1, reply.To.Count, "Reply: one recipient");
            Check.Equal("zhangwei@example.com", reply.To[0].Address, "Reply: goes to From");
            Check.Equal("Re: 项目进度", reply.Subject, "Reply: subject prefix");
            Check.Equal("<msg1@example.com>", reply.InReplyTo, "Reply: In-Reply-To set");
            Check.Equal("<root@example.com> <msg1@example.com>", reply.References, "Reply: References chained");
            Check.Contains("写道：", reply.TextBody, "Reply: attribution line");
            Check.Contains("> 你好，项目进展顺利。", reply.TextBody, "Reply: HTML converted and quoted");
            Check.Contains("> 第二段", reply.TextBody, "Reply: all paragraphs quoted");
            Check.Equal(0, reply.Attachments.Count, "Reply: no attachments");
            Check.Equal(0, reply.Cc.Count, "Reply: no Cc");

            original.Subject = "RE: 项目进度";
            ComposeRequest replyAgain = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Reply, Original = original }, "me@example.com", "我");
            Check.Equal("RE: 项目进度", replyAgain.Subject, "Reply: existing prefix not doubled");
            original.Subject = "回复：项目进度";
            Check.Equal("回复：项目进度", ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Reply, Original = original }, "me@example.com", "我").Subject, "Reply: Chinese prefix not doubled");
            original.Subject = "项目进度";

            ComposeRequest replyAll = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.ReplyAll, Original = original }, "me@example.com", "我");
            Check.Equal(1, replyAll.To.Count, "ReplyAll: single To");
            Check.Equal("zhangwei@example.com", replyAll.To[0].Address, "ReplyAll: To is From");
            Check.Equal(2, replyAll.Cc.Count, "ReplyAll: Cc deduplicated");
            Check.Equal("lina@example.com", replyAll.Cc[0].Address, "ReplyAll: original To in Cc");
            Check.Equal("wangwu@example.com", replyAll.Cc[1].Address, "ReplyAll: original Cc kept");
            bool selfInAny = replyAll.To.Concat(replyAll.Cc).Any(a => a.Address.Equals("me@example.com", StringComparison.OrdinalIgnoreCase));
            Check.True(!selfInAny, "ReplyAll: own address excluded");

            var ownSent = new MimeMessage();
            ownSent.From.Add(new MailAddressInfo("我", "me@example.com"));
            ownSent.To.Add(new MailAddressInfo("李娜", "lina@example.com"));
            ownSent.Subject = "Hi";
            ComposeRequest replyAllSent = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.ReplyAll, Original = ownSent }, "me@example.com", "我");
            Check.Equal(1, replyAllSent.To.Count, "ReplyAll on own sent mail: recipient falls back to original To");
            Check.Equal("lina@example.com", replyAllSent.To[0].Address, "ReplyAll on own sent mail: address");
            Check.Equal(0, replyAllSent.Cc.Count, "ReplyAll on own sent mail: no duplicate Cc");

            ComposeRequest forward = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Forward, Original = original }, "me@example.com", "我");
            Check.Equal(0, forward.To.Count, "Forward: recipient empty");
            Check.Equal("Fwd: 项目进度", forward.Subject, "Forward: subject prefix");
            Check.Contains("---------- 转发的邮件 ----------", forward.TextBody, "Forward: marker");
            Check.Contains("发件人: 张伟 <zhangwei@example.com>", forward.TextBody, "Forward: original From");
            Check.Contains("你好，项目进展顺利。", forward.TextBody, "Forward: original body");
            Check.Equal(1, forward.Attachments.Count, "Forward: attachments preserved");
            Check.Equal("a.txt", forward.Attachments[0].FileName, "Forward: attachment name preserved");
            original.Subject = "Fwd: 项目进度";
            Check.Equal("Fwd: 项目进度", ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Forward, Original = original }, "me@example.com", "我").Subject, "Forward: existing prefix not doubled");
            original.Subject = "FW: 项目进度";
            Check.Equal("FW: 项目进度", ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Forward, Original = original }, "me@example.com", "我").Subject, "Forward: FW prefix recognized");
            original.Subject = "项目进度";

            ComposeRequest fresh = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.New, Original = original }, "me@example.com", "我");
            Check.Equal(0, fresh.To.Count, "New: empty To");
            Check.Equal("", fresh.Subject, "New: empty subject");
            ComposeRequest nullArgs = ComposeFactory.Create(null, "me@example.com", "我");
            Check.Equal("", nullArgs.Subject, "null args safe");

            // reply-to header has priority
            original.ReplyTo.Add(new MailAddressInfo("客服", "support@example.com"));
            ComposeRequest replyTo = ComposeFactory.Create(new ComposeArgs { Mode = ComposeMode.Reply, Original = original }, "me@example.com", "我");
            Check.Equal("support@example.com", replyTo.To[0].Address, "Reply prefers Reply-To");
            return Done();
        }

        // =====================================================================
        // SmtpClient
        // =====================================================================

        private static SmtpConnectionOptions SmtpOptions(FakeSmtpServer server, MailSecurity security, string user, string password)
        {
            return new SmtpConnectionOptions
            {
                Host = "127.0.0.1",
                Port = server.Port,
                Security = security,
                UserName = user,
                Password = password
            };
        }

        private static async Task TestSmtpClient()
        {
            string raw = "From: me@example.com\r\nSubject: dot test\r\n\r\nline1\r\n.\r\n.leading dot\r\n..two\r\nend\r\n";
            byte[] rawBytes = Encoding.ASCII.GetBytes(raw);
            List<string> rcpts = new List<string> { "a@example.com", "b@example.com", "A@example.com" };

            // --- AUTH LOGIN, plain connection, dot stuffing, dedupe ------------------
            using (var server = new FakeSmtpServer(null).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", rcpts, rawBytes, Ct);
                }
                Check.Equal(1, server.Received.Count, "smtp: message received");
                if (server.Received.Count == 1)
                {
                    FakeSmtpServer.ReceivedMail mail = server.Received[0];
                    Check.Equal("me@example.com", mail.MailFrom, "smtp: MAIL FROM");
                    Check.Equal(2, mail.Recipients.Count, "smtp: duplicate recipients removed");
                    Check.Equal("a@example.com", mail.Recipients[0], "smtp: first recipient");
                    Check.Equal("b@example.com", mail.Recipients[1], "smtp: second recipient");
                    Check.Equal(raw, mail.Raw, "smtp: DATA transparent after dot-stuffing");
                    Check.Equal("user@example.com", mail.AuthUser, "smtp: authenticated user");
                    Check.True(mail.AuthLoginMechanism, "smtp: AUTH LOGIN used when advertised");
                }
                Check.Equal(1, server.AuthCount, "smtp: auth count");
            }

            // --- AUTH PLAIN only ------------------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { AuthMechanisms = "PLAIN" }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct);
                }
                Check.Equal(1, server.Received.Count, "smtp plain: message received");
                if (server.Received.Count == 1) Check.True(!server.Received[0].AuthLoginMechanism, "smtp plain: AUTH PLAIN used");
            }

            // --- bad password ----------------------------------------------------------
            using (var server = new FakeSmtpServer(null).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailAuthenticationException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "wrong"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct),
                        "smtp: wrong password throws MailAuthenticationException");
                }
                Check.Equal(0, server.Received.Count, "smtp: nothing sent after auth failure");
            }

            // --- no AUTH advertised ----------------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { AuthMechanisms = "", RequireAuth = false }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailAuthenticationException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct),
                        "smtp: missing AUTH capability throws MailAuthenticationException");
                }
            }

            // --- rejected recipient ----------------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { RejectRecipient = "blocked@example.com" }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailProtocolException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new[] { "ok@example.com", "blocked@example.com" }, rawBytes, Ct),
                        "smtp: rejected recipient throws MailProtocolException");
                }
                Check.Equal(0, server.Received.Count, "smtp: nothing sent when a recipient is rejected");
            }

            // --- invalid addresses -----------------------------------------------------
            using (var server = new FakeSmtpServer(null).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "not-valid", new[] { "a@example.com" }, rawBytes, Ct),
                        "smtp: invalid from address throws");
                    await Check.ThrowsAsync<MailException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new[] { "bad\r\nRCPT TO:<x@example.com>" }, rawBytes, Ct),
                        "smtp: header injection in recipient rejected");
                    await Check.ThrowsAsync<MailException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new string[0], rawBytes, Ct),
                        "smtp: empty recipient list throws");
                }
            }

            // --- server rejects DATA content -------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { DataResponseCode = 554 }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailProtocolException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.None, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct),
                        "smtp: 554 after DATA throws MailProtocolException");
                }
                Check.Equal(0, server.Received.Count, "smtp: rejected DATA not recorded as received");
            }

            // --- STARTTLS ---------------------------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { EnableStartTls = true }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await client.SendAsync(SmtpOptions(server, MailSecurity.StartTls, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct);
                }
                Check.Equal(1, server.Received.Count, "smtp starttls: message received");
                if (server.Received.Count == 1) Check.True(server.Received[0].UsedStartTls, "smtp starttls: TLS was negotiated before sending");
            }

            // --- STARTTLS requested but not offered -------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { EnableStartTls = false }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await Check.ThrowsAsync<MailProtocolException>(
                        () => client.SendAsync(SmtpOptions(server, MailSecurity.StartTls, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct),
                        "smtp starttls: missing capability throws MailProtocolException");
                }
                Check.Equal(0, server.Received.Count, "smtp starttls: nothing sent in plaintext");
            }

            // --- implicit TLS -----------------------------------------------------------
            using (var server = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { EnableSsl = true }).Start())
            {
                using (var client = new SmtpClient(() => new TcpTransport()))
                {
                    await client.SendAsync(SmtpOptions(server, MailSecurity.SslTls, "user@example.com", "password123"), "me@example.com", new[] { "a@example.com" }, rawBytes, Ct);
                }
                Check.Equal(1, server.Received.Count, "smtp ssl: message received over implicit TLS");
            }

            // --- connection failure -----------------------------------------------------
            using (var client2 = new SmtpClient(() => new TcpTransport()))
            {
                var badPortOptions = new SmtpConnectionOptions { Host = "127.0.0.1", Port = 1, Security = MailSecurity.None, UserName = "u", Password = "p" };
                await Check.ThrowsAsync<MailConnectionException>(
                    () => client2.SendAsync(badPortOptions, "me@example.com", new[] { "a@example.com" }, rawBytes, Ct),
                    "smtp: connection failure throws MailConnectionException");
            }
        }

        // =====================================================================
        // ImapClient
        // =====================================================================

        private sealed class ImapFixture : IDisposable
        {
            public FakeImapServer Server;
            public List<byte[]> RawMessages = new List<byte[]>();
            public DateTimeOffset BaseDate = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(8));

            public static ImapFixture Create(FakeImapServer.ServerOptions options, int messageCount)
            {
                var fixture = new ImapFixture();
                fixture.Server = new FakeImapServer(options).Start();
                fixture.Server.AddDefaultBoxes();
                for (int i = 1; i <= messageCount; i++)
                {
                    byte[] raw = TestMessages.Simple("发件人" + i, "sender" + i + "@example.com", "测试邮件 " + i, "正文内容 " + i + " 号邮件", fixture.BaseDate.AddMinutes(i));
                    fixture.RawMessages.Add(raw);
                    var flags = new List<string>();
                    if (i % 3 == 0) flags.Add("\\Seen");
                    if (i % 5 == 0) flags.Add("\\Flagged");
                    if (i == 33)
                    {
                        flags.Add("\\Flagged");
                        flags.Add("\\Answered");
                    }
                    fixture.Server.AddMessage("INBOX", raw, flags, fixture.BaseDate.AddMinutes(i));
                }
                return fixture;
            }

            public ImapClient NewClient()
            {
                return new ImapClient(() => new TcpTransport());
            }

            public ImapConnectionOptions Options(MailSecurity security)
            {
                return new ImapConnectionOptions
                {
                    Host = "127.0.0.1",
                    Port = Server.Port,
                    Security = security,
                    UserName = "user@example.com",
                    Password = "password123"
                };
            }

            public void Dispose()
            {
                if (Server != null) Server.Dispose();
            }
        }

        private static async Task TestImapClient()
        {
            using (ImapFixture fixture = ImapFixture.Create(new FakeImapServer.ServerOptions(), 60))
            {
                FakeImapServer server = fixture.Server;
                using (ImapClient client = fixture.NewClient())
                {
                    await client.ConnectAsync(fixture.Options(MailSecurity.None), Ct);
                    Check.True(client.IsConnected, "imap: connected");
                    Check.Equal(1, server.LoginCount, "imap: logged in once");
                    Check.True(client.Capabilities.Has("MOVE"), "imap: MOVE capability parsed");
                    Check.True(client.Capabilities.Has("UIDPLUS"), "imap: UIDPLUS capability parsed");
                    Check.True(client.Capabilities.Has("ID"), "imap: ID capability parsed");

                    // ***** folders
                    IList<ImapMailboxInfo> boxes = await client.ListMailboxesAsync(Ct);
                    Check.Equal(9, boxes.Count, "imap: 9 mailboxes listed (including noselect)");
                    ImapMailboxInfo inbox = boxes.First(b => b.EncodedName == "INBOX");
                    Check.Equal("INBOX", inbox.Name, "imap: INBOX name");
                    Check.Equal(MailFolderKind.Inbox, inbox.Kind, "imap: INBOX kind");
                    ImapMailboxInfo sent = boxes.First(b => b.EncodedName == "Sent");
                    Check.Equal(MailFolderKind.Sent, sent.Kind, "imap: \\Sent attribute mapped");
                    ImapMailboxInfo trash = boxes.First(b => b.EncodedName == "Trash");
                    Check.Equal(MailFolderKind.Trash, trash.Kind, "imap: \\Trash attribute mapped");
                    ImapMailboxInfo junk = boxes.First(b => b.EncodedName == "Junk");
                    Check.Equal(MailFolderKind.Junk, junk.Kind, "imap: \\Junk attribute mapped");
                    ImapMailboxInfo drafts = boxes.First(b => b.EncodedName == "Drafts");
                    Check.Equal(MailFolderKind.Drafts, drafts.Kind, "imap: \\Drafts attribute mapped");
                    ImapMailboxInfo archive = boxes.First(b => b.EncodedName == "Archive");
                    Check.Equal(MailFolderKind.Archive, archive.Kind, "imap: \\Archive attribute mapped");
                    ImapMailboxInfo work = boxes.First(b => b.Name == "工作");
                    Check.Equal(ImapUtf7.Encode("工作"), work.EncodedName, "imap: non-ASCII folder wire name is modified UTF-7");
                    Check.Equal(MailFolderKind.Other, work.Kind, "imap: custom folder kind");
                    ImapMailboxInfo nested = boxes.First(b => b.Name == "项目/资料");
                    Check.Equal("/", nested.Delimiter, "imap: hierarchy delimiter");
                    ImapMailboxInfo noselect = boxes.First(b => b.EncodedName == "NoSelect");
                    Check.True(!noselect.IsSelectable, "imap: \\Noselect folder is not selectable");

                    // ***** select
                    SelectResult selected = await client.SelectAsync("INBOX", true, Ct);
                    Check.Equal(60, selected.Exists, "imap: EXISTS count");
                    Check.Equal(1u, selected.UidValidity, "imap: UIDVALIDITY");
                    Check.Equal(61u, selected.UidNext, "imap: UIDNEXT");
                    Check.True(selected.ReadOnly, "imap: EXAMINE is read-only");
                    await Check.ThrowsAsync<MailProtocolException>(() => client.SelectAsync("NoSuchFolder", true, Ct), "imap: selecting missing folder throws");

                    // ***** summaries
                    IList<MailSummary> summaries = await client.FetchSummariesAsync(31, 60, Ct);
                    Check.Equal(30, summaries.Count, "imap: 30 summaries fetched");
                    MailSummary s31 = summaries.First(s => s.SequenceNumber == 31);
                    Check.Equal(31u, s31.Uid, "imap: summary UID");
                    Check.Equal("测试邮件 31", s31.Subject, "imap: summary subject decoded");
                    Check.Equal("发件人31", s31.FromName, "imap: summary From name decoded");
                    Check.Equal("sender31@example.com", s31.FromAddress, "imap: summary From address");
                    Check.Equal(fixture.BaseDate.AddMinutes(31), s31.Date, "imap: summary Date from header");
                    Check.True(!s31.IsRead && !s31.IsFlagged, "imap: summary flags for message 31");
                    MailSummary s33 = summaries.First(s => s.SequenceNumber == 33);
                    Check.True(s33.IsRead && s33.IsFlagged && s33.IsAnswered, "imap: multiple flags parsed (33)");
                    MailSummary s45 = summaries.First(s => s.SequenceNumber == 45);
                    Check.True(s45.IsRead && s45.IsFlagged, "imap: seen + flagged parsed (45)");
                    MailSummary s36 = summaries.First(s => s.SequenceNumber == 36);
                    Check.True(s36.IsRead && !s36.IsFlagged, "imap: \\Seen parsed (36)");
                    Check.True(s36.Size > 0, "imap: RFC822.SIZE parsed");
                    // single message range
                    IList<MailSummary> single = await client.FetchSummariesAsync(1, 1, Ct);
                    Check.Equal(1, single.Count, "imap: single summary fetched");
                    Check.Equal("测试邮件 1", single[0].Subject, "imap: first summary subject");

                    // ***** raw message + MIME parse
                    byte[] raw60 = await client.FetchMessageRawAsync(60, Ct);
                    Check.True(raw60.SequenceEqual(fixture.RawMessages[59]), "imap: raw message bytes match");
                    MimeMessage parsed60 = MimeParser.Parse(raw60);
                    Check.Equal("测试邮件 60", parsed60.Subject, "imap: downloaded message parses");
                    Check.Equal("正文内容 60 号邮件", parsed60.TextBody, "imap: downloaded message body");
                    await Check.ThrowsAsync<MailProtocolException>(() => client.FetchMessageRawAsync(9999, Ct), "imap: unknown UID throws");

                    // ***** flags
                    await client.StoreFlagsAsync(5, "\\Seen", true, Ct);
                    Check.True(server.Box("INBOX").Messages[4].Flags.Contains("\\Seen"), "imap: +FLAGS \\Seen reaches server");
                    await client.StoreFlagsAsync(5, "\\Flagged", true, Ct);
                    Check.True(server.Box("INBOX").Messages[4].Flags.Contains("\\Flagged"), "imap: +FLAGS \\Flagged reaches server");
                    await client.StoreFlagsAsync(5, "\\Seen", false, Ct);
                    Check.True(!server.Box("INBOX").Messages[4].Flags.Contains("\\Seen"), "imap: -FLAGS \\Seen removed on server");
                    IList<MailSummary> afterFlags = await client.FetchSummariesAsync(5, 5, Ct);
                    Check.True(!afterFlags[0].IsRead && afterFlags[0].IsFlagged, "imap: flags reflected in next fetch");

                    // ***** move to Trash (MOVE capability)
                    int inboxBefore = server.Box("INBOX").Messages.Count;
                    await client.SelectAsync("INBOX", false, Ct);
                    await client.DeleteMessageAsync(7, "Trash", false, Ct);
                    Check.Equal(inboxBefore - 1, server.Box("INBOX").Messages.Count, "imap: MOVE removes from source");
                    Check.Equal(1, server.Box("Trash").Messages.Count, "imap: MOVE stores copy in Trash");
                    Check.True(server.Box("Trash").Messages[0].Raw.SequenceEqual(fixture.RawMessages[6]), "imap: moved message content intact");

                    // ***** permanent delete in Trash
                    uint trashUid = server.Box("Trash").Messages[0].Uid;
                    await client.SelectAsync("Trash", false, Ct);
                    await client.DeleteMessageAsync(trashUid, null, true, Ct);
                    Check.Equal(0, server.Box("Trash").Messages.Count, "imap: permanent delete removes from Trash");

                    // ***** append (Sent copy)
                    byte[] appendRaw = TestMessages.Simple("我", "me@example.com", "已发送的邮件", "发送正文", fixture.BaseDate.AddHours(3));
                    var appendDate = new DateTimeOffset(2027, 2, 3, 4, 5, 6, TimeSpan.FromHours(8));
                    await client.AppendMessageAsync("Sent", new[] { "\\Seen" }, appendDate, appendRaw, Ct);
                    Check.Equal(1, server.Appended.Count, "imap: APPEND recorded by server");
                    if (server.Appended.Count == 1)
                    {
                        Check.Equal("Sent", server.Appended[0].Folder, "imap: APPEND target folder");
                        Check.True(server.Appended[0].Raw.SequenceEqual(appendRaw), "imap: APPEND literal bytes intact");
                        Check.True(server.Appended[0].Flags.Contains("\\Seen"), "imap: APPEND flags");
                        Check.Equal(appendDate, server.Appended[0].Date, "imap: APPEND INTERNALDATE");
                    }
                    SelectResult sentResult = await client.SelectAsync("Sent", true, Ct);
                    Check.Equal(1, sentResult.Exists, "imap: Sent has the appended message");
                    Check.Equal("已发送的邮件", (await client.FetchSummariesAsync(1, 1, Ct))[0].Subject, "imap: appended message readable");

                    // append to non existing mailbox must fail cleanly and keep connection usable
                    await Check.ThrowsAsync<MailProtocolException>(() => client.AppendMessageAsync("NoSuchBox", null, appendDate, appendRaw, Ct), "imap: APPEND to missing folder throws");
                    Check.True(client.IsConnected, "imap: connection still usable after APPEND rejection");
                    await client.NoopAsync(Ct);
                    await client.RefreshCapabilitiesAsync(Ct);
                    Check.True(client.Capabilities.Has("MOVE"), "imap: RefreshCapabilitiesAsync");

                    // ***** logout
                    await client.LogoutAsync(Ct);
                    Check.True(!client.IsConnected, "imap: disconnected after LOGOUT");
                    await Check.ThrowsAsync<MailConnectionException>(() => client.ListMailboxesAsync(Ct), "imap: commands after logout fail with MailConnectionException");
                }

                // ***** bad password
                using (ImapClient bad = fixture.NewClient())
                {
                    ImapConnectionOptions wrong = fixture.Options(MailSecurity.None);
                    wrong.Password = "wrong-password";
                    await Check.ThrowsAsync<MailAuthenticationException>(() => bad.ConnectAsync(wrong, Ct), "imap: wrong password throws MailAuthenticationException");
                    Check.True(!bad.IsConnected, "imap: not connected after auth failure");
                }

                // ***** STARTTLS requested but not supported
                using (ImapClient noTls = fixture.NewClient())
                {
                    await Check.ThrowsAsync<MailProtocolException>(() => noTls.ConnectAsync(fixture.Options(MailSecurity.StartTls), Ct), "imap: STARTTLS on plain-only server throws MailProtocolException");
                }
            }
        }

        private static async Task TestImapFallback()
        {
            var options = new FakeImapServer.ServerOptions { AdvertiseMove = false, AdvertiseUidPlus = false };
            using (ImapFixture fixture = ImapFixture.Create(options, 5))
            {
                FakeImapServer server = fixture.Server;
                using (ImapClient client = fixture.NewClient())
                {
                    await client.ConnectAsync(fixture.Options(MailSecurity.None), Ct);
                    Check.True(!client.Capabilities.Has("MOVE"), "fallback: MOVE not advertised");
                    Check.True(!client.Capabilities.Has("UIDPLUS"), "fallback: UIDPLUS not advertised");

                    await client.SelectAsync("INBOX", false, Ct);
                    await client.StoreFlagsAsync(2, "\\Flagged", true, Ct);
                    await client.DeleteMessageAsync(2, "Trash", false, Ct);
                    Check.Equal(4, server.Box("INBOX").Messages.Count, "fallback: COPY + STORE + EXPUNGE removes from source");
                    Check.Equal(1, server.Box("Trash").Messages.Count, "fallback: message copied to Trash");
                    Check.True(server.Box("Trash").Messages[0].Raw.SequenceEqual(fixture.RawMessages[1]), "fallback: copied content intact");
                    Check.True(server.Box("Trash").Messages[0].Flags.Contains("\\Flagged"), "fallback: flags copied with message");
                    Check.True(!server.Box("Trash").Messages[0].Flags.Contains("\\Deleted"), "fallback: \\Deleted flag not copied to Trash");

                    uint trashUid = server.Box("Trash").Messages[0].Uid;
                    await client.SelectAsync("Trash", false, Ct);
                    await client.DeleteMessageAsync(trashUid, null, true, Ct);
                    Check.Equal(0, server.Box("Trash").Messages.Count, "fallback: EXPUNGE path deletes permanently");
                    await client.LogoutAsync(Ct);
                }
            }
        }

        private static async Task TestImapSecurity()
        {
            // STARTTLS
            using (ImapFixture fixture = ImapFixture.Create(new FakeImapServer.ServerOptions { EnableStartTls = true }, 3))
            {
                using (ImapClient client = fixture.NewClient())
                {
                    await client.ConnectAsync(fixture.Options(MailSecurity.StartTls), Ct);
                    Check.True(client.IsConnected, "starttls: connected");
                    Check.True(!client.Capabilities.Has("STARTTLS"), "starttls: capability gone after upgrade");
                    await client.SelectAsync("INBOX", true, Ct);
                    IList<MailSummary> list = await client.FetchSummariesAsync(1, 3, Ct);
                    Check.Equal(3, list.Count, "starttls: fetch works after TLS upgrade");
                    await client.LogoutAsync(Ct);
                }
            }

            // implicit TLS
            using (ImapFixture fixture = ImapFixture.Create(new FakeImapServer.ServerOptions { EnableSsl = true }, 3))
            {
                using (ImapClient client = fixture.NewClient())
                {
                    await client.ConnectAsync(fixture.Options(MailSecurity.SslTls), Ct);
                    Check.True(client.IsConnected, "ssl: connected");
                    await client.SelectAsync("INBOX", true, Ct);
                    IList<MailSummary> list = await client.FetchSummariesAsync(1, 1, Ct);
                    Check.Equal("测试邮件 1", list[0].Subject, "ssl: fetch works over implicit TLS");
                    await client.LogoutAsync(Ct);
                }
            }

            // NetEase style ID requirement: client must send ID (RFC 2971) before SELECT
            using (ImapFixture fixture = ImapFixture.Create(new FakeImapServer.ServerOptions { RequireId = true }, 2))
            {
                using (ImapClient client = fixture.NewClient())
                {
                    await client.ConnectAsync(fixture.Options(MailSecurity.None), Ct);
                    await client.SelectAsync("INBOX", true, Ct);
                    IList<MailSummary> list = await client.FetchSummariesAsync(1, 2, Ct);
                    Check.Equal(2, list.Count, "id: server requiring ID accepts client");
                    await client.LogoutAsync(Ct);
                }
            }
        }

        // =====================================================================
        // OAuth2 / XOAUTH2, multi-account hub and aggregate inbox
        // =====================================================================

        private sealed class FakeHttpHandler : HttpMessageHandler
        {
            public Func<HttpRequestMessage, HttpResponseMessage> Responder;
            public readonly List<string> Bodies = new List<string>();
            public int Calls;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content != null ? await request.Content.ReadAsStringAsync().ConfigureAwait(false) : string.Empty;
                lock (Bodies) { Bodies.Add(body); Calls++; }
                if (Responder == null) throw new HttpRequestException("no responder");
                return Responder(request);
            }
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json)
        {
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        private static MailAccount OAuthAccount(FakeImapServer imap, FakeSmtpServer smtp, string email, string accessToken, string refreshToken, DateTimeOffset expiresUtc)
        {
            return new MailAccount
            {
                Email = email,
                DisplayName = "OAuth 用户",
                AuthMode = MailAccount.AuthModeOAuth,
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                TokenExpiresAtUtc = expiresUtc,
                OAuthClientId = "client-id",
                OAuthTenant = "common",
                ImapHost = "127.0.0.1",
                ImapPort = imap.Port,
                ImapSecurity = MailSecurity.None,
                SmtpHost = "127.0.0.1",
                SmtpPort = smtp.Port,
                SmtpSecurity = MailSecurity.None,
                PresetKey = "outlook"
            };
        }

        private static async Task TestOAuth()
        {
            // ***** MailAccount OAuth model
            var acc = new MailAccount
            {
                Email = "u@outlook.com",
                AuthMode = MailAccount.AuthModeOAuth,
                AccessToken = "tok-1",
                RefreshToken = "ref-1",
                TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
                OAuthClientId = "cid",
                OAuthTenant = "consumers"
            };
            Check.True(acc.UsesOAuth, "oauth: UsesOAuth true");
            Check.True(acc.HasUsableAccessToken, "oauth: usable access token");
            ImapConnectionOptions io = acc.ToImapOptions();
            Check.Equal("tok-1", io.AccessToken, "oauth: IMAP access token set");
            Check.True(string.IsNullOrEmpty(io.Password), "oauth: IMAP password empty in oauth mode");
            SmtpConnectionOptions so = acc.ToSmtpOptions();
            Check.Equal("tok-1", so.AccessToken, "oauth: SMTP access token set");
            Check.Equal("u@outlook.com", so.UserName, "oauth: SMTP user name");
            MailAccount clone = acc.Clone();
            Check.Equal("ref-1", clone.RefreshToken, "oauth: clone keeps refresh token");
            Check.Equal("consumers", clone.OAuthTenant, "oauth: clone keeps tenant");
            Check.True(acc.IsSameConfiguration(clone), "oauth: clone same configuration");
            clone.AuthMode = MailAccount.AuthModePassword;
            clone.Password = "pw";
            clone.AccessToken = null;
            clone.RefreshToken = string.Empty;
            Check.True(!clone.IsSameConfiguration(acc), "oauth: auth mode differs");
            ImapConnectionOptions pio = clone.ToImapOptions();
            Check.True(string.IsNullOrEmpty(pio.AccessToken), "oauth: password mode has no access token");
            Check.Equal("pw", pio.Password, "oauth: password mode uses password");
            acc.TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
            Check.True(!acc.HasUsableAccessToken, "oauth: expired token not usable");

            // ***** PKCE / authorize URL / XOAUTH2 string / redirect parsing
            string verifier = OAuth2.CreateCodeVerifier();
            Check.True(verifier.Length >= 43 && verifier.Length <= 128, "oauth: verifier length");
            Check.True(verifier.IndexOf('=') < 0 && verifier.IndexOf('+') < 0 && verifier.IndexOf('/') < 0, "oauth: verifier base64url chars");
            string challenge = OAuth2.ComputeCodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
            Check.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", challenge, "oauth: PKCE S256 test vector");
            string xoauth = OAuth2.BuildXoauth2InitialResponse("u@outlook.com", "tok-1");
            Check.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("user=u@outlook.com\u0001auth=Bearer tok-1\u0001\u0001")), xoauth, "oauth: XOAUTH2 initial response format");

            var cfg = new OAuthConfig("cli ent", "consumers");
            string authUrl = OAuth2.BuildAuthorizeUrl(cfg, "st&1", "ch+1", "u@outlook.com");
            Check.Contains("login.microsoftonline.com/consumers/oauth2/v2.0/authorize?", authUrl, "oauth: authorize endpoint uses tenant");
            Check.Contains("client_id=cli%20ent", authUrl, "oauth: client_id encoded");
            Check.Contains("response_type=code", authUrl, "oauth: response_type");
            Check.Contains("code_challenge_method=S256", authUrl, "oauth: PKCE method");
            Check.Contains("code_challenge=ch%2B1", authUrl, "oauth: challenge encoded");
            Check.Contains("state=st%261", authUrl, "oauth: state encoded");
            Check.Contains("login_hint=u%40outlook.com", authUrl, "oauth: login_hint encoded");
            Check.Contains("prompt=select_account", authUrl, "oauth: prompt");
            Check.Contains("IMAP.AccessAsUser.All", authUrl, "oauth: IMAP scope");
            Check.Contains("SMTP.Send", authUrl, "oauth: SMTP scope");
            Check.Contains("offline_access", authUrl, "oauth: offline_access scope");

            string code, error;
            Check.True(OAuth2.TryParseAuthorizationCode("https://login.microsoftonline.com/common/oauth2/nativeclient?code=abc%2Bdef&state=st1", "st1", out code, out error), "oauth: redirect parse ok");
            Check.Equal("abc+def", code, "oauth: parsed code decoded");
            Check.True(!OAuth2.TryParseAuthorizationCode("https://login.microsoftonline.com/common/oauth2/nativeclient?code=abc&state=other", "st1", out code, out error), "oauth: state mismatch rejected");
            Check.True(!OAuth2.TryParseAuthorizationCode("https://login.microsoftonline.com/common/oauth2/nativeclient?error=access_denied&error_description=denied%20by%20user&state=st1", "st1", out code, out error), "oauth: error redirect rejected");
            Check.True(error != null && error.IndexOf("denied by user", StringComparison.Ordinal) >= 0, "oauth: error description surfaced");

            // ***** token exchange
            var handler = new FakeHttpHandler();
            handler.Responder = delegate(HttpRequestMessage req)
            {
                return JsonResponse(HttpStatusCode.OK, "{\"token_type\":\"Bearer\",\"scope\":\"IMAP.AccessAsUser.All\",\"expires_in\":3600,\"access_token\":\"access-1\",\"refresh_token\":\"refresh-1\"}");
            };
            using (var client = new OAuthClient(handler))
            {
                OAuthTokenResult token = await client.ExchangeCodeAsync(cfg, "code-1", "verifier-1", Ct);
                Check.Equal("access-1", token.AccessToken, "oauth: exchange access token");
                Check.Equal("refresh-1", token.RefreshToken, "oauth: exchange refresh token");
                Check.True(token.IsAccessTokenUsable, "oauth: exchange token usable");
                Check.True(token.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(30), "oauth: expires at in future");
                Check.Equal(1, handler.Calls, "oauth: one token call");
                string body = handler.Bodies[0];
                Check.Contains("grant_type=authorization_code", body, "oauth: exchange grant_type");
                Check.Contains("code=code-1", body, "oauth: exchange code");
                Check.Contains("code_verifier=verifier-1", body, "oauth: exchange code_verifier");
                Check.Contains("client_id=cli%20ent", body, "oauth: exchange client_id encoded");
                Check.Contains("redirect_uri=", body, "oauth: exchange redirect_uri present");
                Check.True(!body.Contains("client_secret"), "oauth: public client sends no secret");
            }

            // ***** refresh keeps the old refresh token when the response omits it
            var refreshHandler = new FakeHttpHandler();
            refreshHandler.Responder = delegate(HttpRequestMessage req)
            {
                return JsonResponse(HttpStatusCode.OK, "{\"access_token\":\"access-2\",\"expires_in\":1800}");
            };
            using (var client = new OAuthClient(refreshHandler))
            {
                OAuthTokenResult token = await client.RefreshAsync(cfg, "refresh-old", Ct);
                Check.Equal("access-2", token.AccessToken, "oauth: refresh returns new access token");
                Check.Equal("refresh-old", token.RefreshToken, "oauth: refresh keeps old refresh token");
                Check.Contains("grant_type=refresh_token", refreshHandler.Bodies[0], "oauth: refresh grant_type");
                Check.Contains("refresh_token=refresh-old", refreshHandler.Bodies[0], "oauth: refresh token sent");
            }

            // ***** errors
            var errorHandler = new FakeHttpHandler();
            errorHandler.Responder = delegate(HttpRequestMessage req)
            {
                return JsonResponse(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"AADSTS70000: bad code\"}");
            };
            using (var client = new OAuthClient(errorHandler))
            {
                await Check.ThrowsAsync<MailAuthenticationException>(() => client.RefreshAsync(cfg, "r", Ct), "oauth: HTTP 400 throws authentication exception");
                try
                {
                    await client.RefreshAsync(cfg, "r", Ct);
                }
                catch (MailAuthenticationException ex)
                {
                    Check.Contains("HTTP 400", ex.Message, "oauth: error includes HTTP status");
                    Check.Contains("invalid_grant", ex.Message, "oauth: error includes error code");
                }
            }

            var netHandler = new FakeHttpHandler();
            netHandler.Responder = delegate(HttpRequestMessage req) { throw new HttpRequestException("offline"); };
            using (var client = new OAuthClient(netHandler))
            {
                await Check.ThrowsAsync<MailConnectionException>(() => client.RefreshAsync(cfg, "r", Ct), "oauth: network error throws connection exception");
            }

            var escHandler = new FakeHttpHandler();
            escHandler.Responder = delegate(HttpRequestMessage req)
            {
                return JsonResponse(HttpStatusCode.OK, "{\"access_token\":\"a\\\"b\\u0041\",\"refresh_token\":\"r\\\\n\",\"expires_in\":60}");
            };
            using (var client = new OAuthClient(escHandler))
            {
                OAuthTokenResult token = await client.RefreshAsync(cfg, "r", Ct);
                Check.Equal("a\"bA", token.AccessToken, "oauth: JSON escape in access_token");
                Check.Equal("r\\n", token.RefreshToken, "oauth: JSON escape in refresh_token");
            }
        }

        private static async Task TestImapXoauth2()
        {
            // SASL-IR path (capability advertised)
            using (var imap = new FakeImapServer(new FakeImapServer.ServerOptions { AccessToken = "tok-1", User = "oauth@example.com" }).Start())
            {
                imap.AddDefaultBoxes();
                var client = new ImapClient(() => new TcpTransport());
                await client.ConnectAsync(new ImapConnectionOptions { Host = "127.0.0.1", Port = imap.Port, Security = MailSecurity.None, UserName = "oauth@example.com", AccessToken = "tok-1" }, Ct);
                Check.True(client.IsConnected, "imap xoauth2: connected");
                Check.Equal(1, imap.Xoauth2Count, "imap xoauth2: SASL-IR mechanism used");
                Check.Equal(0, imap.LoginCount - 1, "imap xoauth2: no LOGIN command used");
                IList<ImapMailboxInfo> boxes = await client.ListMailboxesAsync(Ct);
                Check.True(boxes.Count >= 3, "imap xoauth2: mailbox list works after auth");
                client.Dispose();
            }

            // two-step path (SASL-IR not advertised)
            using (var imap = new FakeImapServer(new FakeImapServer.ServerOptions { AccessToken = "tok-2", AdvertiseSaslIr = false, User = "oauth@example.com" }).Start())
            {
                imap.AddDefaultBoxes();
                var client = new ImapClient(() => new TcpTransport());
                await client.ConnectAsync(new ImapConnectionOptions { Host = "127.0.0.1", Port = imap.Port, Security = MailSecurity.None, UserName = "oauth@example.com", AccessToken = "tok-2" }, Ct);
                Check.True(client.IsConnected, "imap xoauth2: two-step connected");
                Check.Equal(1, imap.Xoauth2Count, "imap xoauth2: two-step mechanism used");
                client.Dispose();
            }

            // wrong token
            using (var imap = new FakeImapServer(new FakeImapServer.ServerOptions { AccessToken = "tok-3", User = "oauth@example.com" }).Start())
            {
                var client = new ImapClient(() => new TcpTransport());
                await Check.ThrowsAsync<MailAuthenticationException>(() => client.ConnectAsync(new ImapConnectionOptions { Host = "127.0.0.1", Port = imap.Port, Security = MailSecurity.None, UserName = "oauth@example.com", AccessToken = "wrong" }, Ct), "imap xoauth2: wrong token rejected");
                Check.Equal(0, imap.Xoauth2Count, "imap xoauth2: rejected token not counted as login");
                client.Dispose();
            }

            // OAuth account via MailSession is verified in TestMailSessionOAuth; plain LOGIN still works
            using (var imap = new FakeImapServer(new FakeImapServer.ServerOptions()).Start())
            {
                imap.AddDefaultBoxes();
                var client = new ImapClient(() => new TcpTransport());
                await client.ConnectAsync(new ImapConnectionOptions { Host = "127.0.0.1", Port = imap.Port, Security = MailSecurity.None, UserName = "user@example.com", Password = "password123" }, Ct);
                Check.Equal(1, imap.LoginCount, "imap: password LOGIN still works when no token");
                client.Dispose();
            }
        }

        private static async Task TestSmtpXoauth2()
        {
            // success
            using (var smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { AuthMechanisms = "XOAUTH2", AccessToken = "tok-s", User = "oauth@example.com" }).Start())
            {
                var client = new SmtpClient(() => new TcpTransport());
                await client.SendAsync(new SmtpConnectionOptions
                {
                    Host = "127.0.0.1", Port = smtp.Port, Security = MailSecurity.None,
                    UserName = "oauth@example.com", AccessToken = "tok-s"
                }, "oauth@example.com", new[] { "to@example.com" }, TestMessages.Simple("我", "oauth@example.com", "OAuth 发信", "正文", DateTimeOffset.Now), Ct);
                Check.Equal(1, smtp.Received.Count, "smtp xoauth2: message received");
                if (smtp.Received.Count == 1)
                {
                    Check.True(smtp.Received[0].AuthXoauth2Mechanism, "smtp xoauth2: XOAUTH2 mechanism recorded");
                    Check.Equal("oauth@example.com", smtp.Received[0].AuthUser, "smtp xoauth2: auth user recorded");
                }
            }

            // wrong token
            using (var smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { AuthMechanisms = "XOAUTH2", AccessToken = "tok-s", User = "oauth@example.com" }).Start())
            {
                var client = new SmtpClient(() => new TcpTransport());
                await Check.ThrowsAsync<MailAuthenticationException>(() => client.SendAsync(new SmtpConnectionOptions
                {
                    Host = "127.0.0.1", Port = smtp.Port, Security = MailSecurity.None,
                    UserName = "oauth@example.com", AccessToken = "wrong"
                }, "oauth@example.com", new[] { "to@example.com" }, TestMessages.Simple("我", "oauth@example.com", "x", "y", DateTimeOffset.Now), Ct), "smtp xoauth2: wrong token rejected");
                Check.Equal(0, smtp.Received.Count, "smtp xoauth2: no mail accepted after auth failure");
            }

            // server without XOAUTH2
            using (var smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { AuthMechanisms = "LOGIN PLAIN", User = "oauth@example.com" }).Start())
            {
                var client = new SmtpClient(() => new TcpTransport());
                await Check.ThrowsAsync<MailAuthenticationException>(() => client.SendAsync(new SmtpConnectionOptions
                {
                    Host = "127.0.0.1", Port = smtp.Port, Security = MailSecurity.None,
                    UserName = "oauth@example.com", AccessToken = "tok-s"
                }, "oauth@example.com", new[] { "to@example.com" }, TestMessages.Simple("我", "oauth@example.com", "x", "y", DateTimeOffset.Now), Ct), "smtp xoauth2: mechanism not offered rejected");
            }
        }

        private static async Task TestMailSessionOAuth()
        {
            var imap = new FakeImapServer(new FakeImapServer.ServerOptions { AccessToken = "new-access", User = "oauth@example.com" }).Start();
            var smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions()).Start();
            var handler = new FakeHttpHandler();
            handler.Responder = delegate(HttpRequestMessage req)
            {
                return JsonResponse(HttpStatusCode.OK, "{\"access_token\":\"new-access\",\"refresh_token\":\"refresh-2\",\"expires_in\":3600}");
            };
            var oauthClient = new OAuthClient(handler);
            var session = new MailSession(() => new TcpTransport(), oauthClient);
            try
            {
                imap.AddDefaultBoxes();
                imap.AddMessage("INBOX", TestMessages.Simple("a", "a@example.com", "OAuth 收件", "正文", DateTimeOffset.Now), null, DateTimeOffset.Now);
                MailAccount account = OAuthAccount(imap, smtp, "oauth@example.com", "expired-access", "refresh-1", DateTimeOffset.UtcNow.AddMinutes(-10));
                MailAccount updated = null;
                session.AccountUpdated += delegate(MailAccount a) { updated = a; };

                await session.LoginAsync(account, Ct);
                Check.True(session.IsConnected, "session oauth: connected after token refresh");
                Check.Equal(1, imap.Xoauth2Count, "session oauth: IMAP logged in with XOAUTH2");
                Check.Equal(1, handler.Calls, "session oauth: token endpoint called once for refresh");
                Check.Contains("grant_type=refresh_token", handler.Bodies[0], "session oauth: refresh grant sent");
                Check.NotNull(updated, "session oauth: AccountUpdated raised");
                if (updated != null)
                {
                    Check.Equal("new-access", updated.AccessToken, "session oauth: updated access token");
                    Check.Equal("refresh-2", updated.RefreshToken, "session oauth: updated refresh token");
                    Check.True(updated.TokenExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(30), "session oauth: new expiry in future");
                }
                Check.Equal("new-access", session.Account.AccessToken, "session oauth: session stores refreshed token");
                MailPage page = await session.LoadMessagesAsync(session.Inbox, 0, 5, Ct);
                Check.Equal(1, page.Messages.Count, "session oauth: inbox readable after oauth login");
                Check.Equal(1, handler.Calls, "session oauth: usable token not refreshed again");

                await session.LogoutAsync(Ct);
                Check.True(session.Account == null, "session oauth: logout clears account");
                Check.Equal(0, session.Folders.Count, "session oauth: logout clears folders");
                await Check.ThrowsAsync<MailConnectionException>(() => session.LoadMessagesAsync(new MailFolder { FullName = "INBOX" }, 0, 5, Ct), "session oauth: operations after logout fail");

                // expired token without refresh token
                MailAccount noRefresh = OAuthAccount(imap, smtp, "oauth@example.com", "expired-access", string.Empty, DateTimeOffset.UtcNow.AddMinutes(-10));
                await Check.ThrowsAsync<MailAuthenticationException>(() => session.LoginAsync(noRefresh, Ct), "session oauth: expired token without refresh token rejected");
            }
            finally
            {
                session.Dispose();
                imap.Dispose();
                smtp.Dispose();
            }
        }

        private static async Task TestMailHub()
        {
            var imapA = new FakeImapServer(new FakeImapServer.ServerOptions { User = "a@example.com", Password = "pw" }).Start();
            var imapB = new FakeImapServer(new FakeImapServer.ServerOptions { User = "b@example.com", Password = "pw" }).Start();
            var hub = new MailHub(() => new TcpTransport());
            try
            {
                imapA.AddDefaultBoxes();
                imapB.AddDefaultBoxes();
                var accountA = new MailAccount { Email = "a@example.com", Password = "pw", ImapHost = "127.0.0.1", ImapPort = imapA.Port, ImapSecurity = MailSecurity.None, SmtpHost = "127.0.0.1", SmtpPort = 1, SmtpSecurity = MailSecurity.None };
                var accountB = new MailAccount { Email = "b@example.com", Password = "pw", ImapHost = "127.0.0.1", ImapPort = imapB.Port, ImapSecurity = MailSecurity.None, SmtpHost = "127.0.0.1", SmtpPort = 1, SmtpSecurity = MailSecurity.None };

                MailSession sa = await hub.LoginAsync(accountA, Ct);
                MailSession sb = await hub.LoginAsync(accountB, Ct);
                Check.True(hub.HasSessions, "hub: has sessions");
                Check.Equal(2, hub.SessionEmails.Count, "hub: two sessions");
                Check.True(ReferenceEquals(sa, hub.FindSession("A@EXAMPLE.COM")), "hub: lookup is case-insensitive");
                Check.True(ReferenceEquals(sa, hub.GetSession("a@example.com")), "hub: GetSession returns existing session");
                Check.True(sa.IsConnected && sb.IsConnected, "hub: both sessions connected");

                await hub.LogoutAsync("a@example.com", Ct);
                Check.True(sa.Account == null, "hub: logout clears session account");
                Check.True(hub.FindSession("a@example.com") != null, "hub: logout keeps session object");
                await hub.RemoveAsync("a@example.com", Ct);
                Check.True(hub.FindSession("a@example.com") == null, "hub: remove drops session");
                Check.Equal(1, hub.SessionEmails.Count, "hub: one session remaining");
                hub.RemoveAsync("b@example.com", Ct).GetAwaiter().GetResult();
                Check.Equal(0, hub.SessionEmails.Count, "hub: all sessions removed");
            }
            finally
            {
                hub.Dispose();
                imapA.Dispose();
                imapB.Dispose();
            }
        }

        private static async Task TestAggregateInbox()
        {
            var imapA = new FakeImapServer(new FakeImapServer.ServerOptions { User = "a@example.com", Password = "pw" }).Start();
            var imapB = new FakeImapServer(new FakeImapServer.ServerOptions { User = "b@example.com", Password = "pw" }).Start();
            var sessionA = new MailSession(() => new TcpTransport());
            var sessionB = new MailSession(() => new TcpTransport());
            try
            {
                imapA.AddDefaultBoxes();
                imapB.AddDefaultBoxes();
                DateTimeOffset d = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(8));
                imapA.AddMessage("INBOX", TestMessages.Simple("甲", "a1@example.com", "A1", "正文", d.AddMinutes(1)), null, d.AddMinutes(1));
                imapA.AddMessage("INBOX", TestMessages.Simple("甲", "a1@example.com", "A3", "正文", d.AddMinutes(3)), null, d.AddMinutes(3));
                imapA.AddMessage("INBOX", TestMessages.Simple("甲", "a1@example.com", "A5", "正文", d.AddMinutes(5)), null, d.AddMinutes(5));
                imapA.AddMessage("Junk", TestMessages.Simple("广告", "ad@example.com", "AJ", "垃圾", d.AddMinutes(10)), null, d.AddMinutes(10));
                imapB.AddMessage("INBOX", TestMessages.Simple("乙", "b2@example.com", "B2", "正文", d.AddMinutes(2)), null, d.AddMinutes(2));
                imapB.AddMessage("INBOX", TestMessages.Simple("乙", "b2@example.com", "B4", "正文", d.AddMinutes(4)), null, d.AddMinutes(4));
                imapB.AddMessage("Junk", TestMessages.Simple("广告", "ad@example.com", "BJ", "垃圾", d.AddMinutes(6)), null, d.AddMinutes(6));

                var accountA = new MailAccount { Email = "a@example.com", DisplayName = "甲账户", Password = "pw", ImapHost = "127.0.0.1", ImapPort = imapA.Port, ImapSecurity = MailSecurity.None, SmtpHost = "127.0.0.1", SmtpPort = 1, SmtpSecurity = MailSecurity.None };
                var accountB = new MailAccount { Email = "b@example.com", DisplayName = "乙账户", Password = "pw", ImapHost = "127.0.0.1", ImapPort = imapB.Port, ImapSecurity = MailSecurity.None, SmtpHost = "127.0.0.1", SmtpPort = 1, SmtpSecurity = MailSecurity.None };
                await sessionA.LoginAsync(accountA, Ct);
                await sessionB.LoginAsync(accountB, Ct);
                Check.True(sessionA.Junk != null && sessionB.Junk != null, "aggregate: Junk folders mapped");

                var sessions = new List<MailSession> { sessionA, sessionB };
                AggregatePage p1 = await AggregateInboxService.LoadAsync(sessions, false, 0, 3, Ct);
                Check.Equal(0, p1.Errors.Count, "aggregate: no errors");
                Check.Equal(3, p1.Messages.Count, "aggregate: page size respected");
                Check.True(p1.HasMore, "aggregate: more pages available");
                Check.Equal("A5", p1.Messages[0].Summary.Subject, "aggregate: newest first (A5)");
                Check.Equal("A5", p1.Messages[0].Summary.Subject, "aggregate: A5 subject");
                Check.Equal("a@example.com", p1.Messages[0].Account.Email, "aggregate: message carries account");
                Check.Equal("收件箱", p1.Messages[0].Folder.DisplayName, "aggregate: message carries folder");
                Check.Equal("B4", p1.Messages[1].Summary.Subject, "aggregate: second is B4");
                Check.Equal("A3", p1.Messages[2].Summary.Subject, "aggregate: third is A3");

                AggregatePage p2 = await AggregateInboxService.LoadAsync(sessions, false, 3, 3, Ct);
                Check.Equal(2, p2.Messages.Count, "aggregate: second page has remaining two");
                Check.Equal("B2", p2.Messages[0].Summary.Subject, "aggregate: second page first B2");
                Check.Equal("A1", p2.Messages[1].Summary.Subject, "aggregate: second page last A1");
                Check.True(!p2.HasMore, "aggregate: no more after second page");
                bool anyJunk = false;
                for (int i = 0; i < p1.Messages.Count; i++) if (p1.Messages[i].Folder.Kind == MailFolderKind.Junk) anyJunk = true;
                for (int i = 0; i < p2.Messages.Count; i++) if (p2.Messages[i].Folder.Kind == MailFolderKind.Junk) anyJunk = true;
                Check.True(!anyJunk, "aggregate: junk excluded when option off");

                AggregatePage withJunk = await AggregateInboxService.LoadAsync(sessions, true, 0, 10, Ct);
                Check.Equal(0, withJunk.Errors.Count, "aggregate: junk page no errors");
                Check.Equal(7, withJunk.Messages.Count, "aggregate: junk included adds spam messages");
                Check.Equal("AJ", withJunk.Messages[0].Summary.Subject, "aggregate: newest junk included first");
                Check.Equal("BJ", withJunk.Messages[1].Summary.Subject, "aggregate: second junk included");
                Check.Equal(MailFolderKind.Junk, withJunk.Messages[0].Folder.Kind, "aggregate: junk folder kind kept");
                Check.Equal("A5", withJunk.Messages[2].Summary.Subject, "aggregate: inbox mails after junk sorted by date");
                Check.True(!withJunk.HasMore, "aggregate: junk page complete");

                // partial failure: B goes offline; A's messages are still returned and the error is reported
                imapB.Dispose();
                AggregatePage partial = await AggregateInboxService.LoadAsync(sessions, false, 0, 10, Ct);
                Check.Equal(1, partial.Errors.Count, "aggregate: one account error reported");
                Check.Equal("b@example.com", partial.Errors[0].Account.Email, "aggregate: error names failing account");
                Check.Equal(3, partial.Messages.Count, "aggregate: healthy account still returned");
                Check.Equal("A5", partial.Messages[0].Summary.Subject, "aggregate: healthy account order preserved");
            }
            finally
            {
                sessionA.Dispose();
                sessionB.Dispose();
                imapA.Dispose();
                imapB.Dispose();
            }
        }

        // =====================================================================
        // MailSession end to end (IMAP + SMTP)
        // =====================================================================

        private sealed class SessionFixture : IDisposable
        {
            public FakeImapServer Imap;
            public FakeSmtpServer Smtp;
            public MailAccount Account;
            public MailSession Session;

            public static SessionFixture Create(bool startTls, int inboxCount)
            {
                var fixture = new SessionFixture();
                fixture.Imap = new FakeImapServer(new FakeImapServer.ServerOptions { EnableStartTls = startTls }).Start();
                fixture.Imap.AddDefaultBoxes();
                DateTimeOffset baseDate = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(8));
                for (int i = 1; i <= inboxCount; i++)
                {
                    byte[] raw = TestMessages.Simple("发件人" + i, "sender" + i + "@example.com", "收件箱邮件 " + i, "收件箱正文 " + i, baseDate.AddMinutes(i));
                    var flags = new List<string>();
                    if (i % 2 == 0) flags.Add("\\Seen");
                    fixture.Imap.AddMessage("INBOX", raw, flags, baseDate.AddMinutes(i));
                }
                fixture.Smtp = new FakeSmtpServer(new FakeSmtpServer.ServerOptions { EnableStartTls = startTls }).Start();
                MailSecurity security = startTls ? MailSecurity.StartTls : MailSecurity.None;
                fixture.Account = new MailAccount
                {
                    Email = "user@example.com",
                    DisplayName = "测试用户",
                    Password = "password123",
                    ImapHost = "127.0.0.1",
                    ImapPort = fixture.Imap.Port,
                    ImapSecurity = security,
                    SmtpHost = "127.0.0.1",
                    SmtpPort = fixture.Smtp.Port,
                    SmtpSecurity = security,
                    PresetKey = "custom"
                };
                fixture.Session = new MailSession(() => new TcpTransport());
                return fixture;
            }

            public void Dispose()
            {
                if (Session != null) Session.Dispose();
                if (Imap != null) Imap.Dispose();
                if (Smtp != null) Smtp.Dispose();
            }
        }

        private static async Task TestMailSession()
        {
            using (SessionFixture fx = SessionFixture.Create(false, 60))
            {
                MailSession session = fx.Session;
                await session.LoginAsync(fx.Account, Ct);
                Check.True(session.IsConnected, "session: connected after login");
                Check.True(session.Account != null && session.Account.Email == "user@example.com", "session: account stored");
                Check.Equal(1, fx.Imap.LoginCount, "session: one IMAP login");
                Check.Equal("INBOX", session.Inbox.FullName, "session: Inbox mapped");
                Check.Equal("收件箱", session.Inbox.DisplayName, "session: Inbox localized name");
                Check.Equal("Sent", session.Sent.FullName, "session: Sent mapped");
                Check.Equal("Drafts", session.Drafts.FullName, "session: Drafts mapped");
                Check.Equal("Trash", session.Trash.FullName, "session: Trash mapped");
                Check.Equal("Junk", session.Junk.FullName, "session: Junk mapped");
                Check.True(session.Folders.Any(f => f.DisplayName == "工作"), "session: custom folder listed");
                Check.True(!session.Folders.Any(f => f.FullName == "NoSelect"), "session: noselect folder hidden");
                Check.Equal("收件箱", session.Folders[0].DisplayName, "session: Inbox sorted first");

                // ***** paging
                MailPage page1 = await session.LoadMessagesAsync(session.Inbox, 0, 25, Ct);
                Check.Equal(60, page1.TotalCount, "session: page1 total");
                Check.Equal(25, page1.Messages.Count, "session: page1 count");
                Check.True(page1.HasMore, "session: page1 has more");
                Check.Equal(60u, page1.Messages[0].Uid, "session: newest message first");
                Check.Equal(36u, page1.Messages[24].Uid, "session: page1 last is uid 36");
                Check.Equal("收件箱邮件 60", page1.Messages[0].Subject, "session: newest subject");

                MailPage page2 = await session.LoadMessagesAsync(session.Inbox, 25, 25, Ct);
                Check.Equal(25, page2.Messages.Count, "session: page2 count");
                Check.True(page2.HasMore, "session: page2 has more");
                Check.Equal(35u, page2.Messages[0].Uid, "session: page2 first is uid 35");
                Check.Equal(11u, page2.Messages[24].Uid, "session: page2 last is uid 11");

                MailPage page3 = await session.LoadMessagesAsync(session.Inbox, 50, 25, Ct);
                Check.Equal(10, page3.Messages.Count, "session: page3 count");
                Check.True(!page3.HasMore, "session: page3 is last");
                Check.Equal(10u, page3.Messages[0].Uid, "session: page3 first is uid 10");
                Check.Equal(1u, page3.Messages[9].Uid, "session: page3 last is uid 1");

                MailPage page4 = await session.LoadMessagesAsync(session.Inbox, 60, 25, Ct);
                Check.Equal(0, page4.Messages.Count, "session: page beyond end is empty");
                Check.True(!page4.HasMore, "session: page beyond end has no more");

                // ***** full message
                MimeMessage full = await session.GetMessageAsync(session.Inbox, 60, Ct);
                Check.Equal("收件箱邮件 60", full.Subject, "session: GetMessageAsync subject");
                Check.Equal("收件箱正文 60", full.TextBody, "session: GetMessageAsync body");

                // ***** flags
                await session.SetSeenAsync(session.Inbox, 50, true, Ct);
                Check.True(fx.Imap.Box("INBOX").Messages[49].Flags.Contains("\\Seen"), "session: SetSeenAsync");
                await session.SetFlaggedAsync(session.Inbox, 50, true, Ct);
                Check.True(fx.Imap.Box("INBOX").Messages[49].Flags.Contains("\\Flagged"), "session: SetFlaggedAsync");
                await session.SetFlaggedAsync(session.Inbox, 50, false, Ct);
                Check.True(!fx.Imap.Box("INBOX").Messages[49].Flags.Contains("\\Flagged"), "session: SetFlaggedAsync(false)");

                // ***** delete to Trash
                await session.DeleteMessageAsync(session.Inbox, 42, Ct);
                Check.Equal(59, fx.Imap.Box("INBOX").Messages.Count, "session: delete removes from Inbox");
                Check.Equal(1, fx.Imap.Box("Trash").Messages.Count, "session: delete moves to Trash");
                Check.Equal("收件箱邮件 42", MimeParser.Parse(fx.Imap.Box("Trash").Messages[0].Raw).Subject, "session: moved message is the right one");
                uint trashUid = fx.Imap.Box("Trash").Messages[0].Uid;
                await session.DeleteMessageAsync(session.Trash, trashUid, Ct);
                Check.Equal(0, fx.Imap.Box("Trash").Messages.Count, "session: delete from Trash is permanent");

                // ***** send with attachments, cc/bcc, dot lines
                byte[] binary = TestRng.Bytes(400, 123);
                binary[100] = (byte)'\r';
                binary[101] = (byte)'\n';
                binary[102] = (byte)'.';
                binary[103] = (byte)'\r';
                binary[104] = (byte)'\n';
                var request = new ComposeRequest
                {
                    Subject = "发送测试：附件与中文",
                    TextBody = "你好！\r\n.\r\n.leading dot\r\n结束"
                };
                request.To.Add(new MailAddressInfo("朋友", "friend@example.com"));
                request.To.Add(new MailAddressInfo("同事", "colleague@example.com"));
                request.Cc.Add(new MailAddressInfo("", "cc@example.com"));
                request.Bcc.Add(new MailAddressInfo("", "bcc@example.com"));
                request.Attachments.Add(new MimeAttachment { FileName = "数据 文件.bin", ContentType = "application/octet-stream", Data = binary });
                request.Attachments.Add(new MimeAttachment { FileName = "说明.txt", ContentType = "text/plain", Data = Utf8.GetBytes("hello 附件") });

                SendOutcome outcome = await session.SendAsync(request, Ct);
                Check.True(outcome.SentCopySaved, "session: sent copy saved");
                Check.Equal(1, fx.Smtp.Received.Count, "session: SMTP received one mail");
                FakeSmtpServer.ReceivedMail mail = fx.Smtp.Received[0];
                Check.Equal("user@example.com", mail.MailFrom, "session: envelope from");
                int expectedRcpts = 4;
                Check.Equal(expectedRcpts, mail.Recipients.Count, "session: envelope recipients include To+Cc+Bcc");
                Check.True(mail.Recipients.Contains("friend@example.com") && mail.Recipients.Contains("cc@example.com") && mail.Recipients.Contains("bcc@example.com"), "session: all recipient kinds present");
                Check.True(outcome.RawMessage.SequenceEqual(Latin1.GetBytes(mail.Raw)), "session: SMTP DATA equals generated raw message");
                Check.True(fx.Smtp.Received[0].UsedStartTls == false, "session: plain SMTP connection not marked as TLS");
                MimeMessage delivered = MimeParser.Parse(Latin1.GetBytes(mail.Raw));
                Check.Equal("发送测试：附件与中文", delivered.Subject, "session: delivered subject");
                Check.Equal("你好！\r\n.\r\n.leading dot\r\n结束", delivered.TextBody, "session: delivered body (dot lines survive DATA)");
                Check.Equal(2, delivered.Attachments.Count, "session: delivered attachment count");
                Check.Equal("数据 文件.bin", delivered.Attachments[0].FileName, "session: delivered attachment name");
                Check.True(binary.SequenceEqual(delivered.Attachments[0].Data), "session: delivered binary attachment intact");
                Check.Equal("说明.txt", delivered.Attachments[1].FileName, "session: delivered text attachment name");
                Check.Equal(0, delivered.Bcc.Count, "session: Bcc header not delivered");
                // Sent copy
                Check.Equal(1, fx.Imap.Box("Sent").Messages.Count, "session: sent copy appended to Sent");
                Check.True(fx.Imap.Appended.Count == 1 && fx.Imap.Appended[0].Folder == "Sent", "session: APPEND target is Sent");
                Check.True(fx.Imap.Appended[0].Flags.Contains("\\Seen"), "session: sent copy flagged \\Seen");
                Check.True(fx.Imap.Appended[0].Raw.SequenceEqual(outcome.RawMessage), "session: sent copy identical to sent mail");

                // ***** send failure must not append to Sent
                fx.Smtp.Options.RejectRecipient = "blocked@example.com";
                var blocked = new ComposeRequest { Subject = "blocked", TextBody = "x" };
                blocked.To.Add(new MailAddressInfo("", "blocked@example.com"));
                await Check.ThrowsAsync<MailProtocolException>(() => session.SendAsync(blocked, Ct), "session: rejected recipient surfaces as MailProtocolException");
                Check.Equal(1, fx.Imap.Box("Sent").Messages.Count, "session: failed send does not append to Sent");
                fx.Smtp.Options.RejectRecipient = null;

                // ***** draft
                var draft = new ComposeRequest { Subject = "草稿：未完成", TextBody = "草稿正文" };
                draft.To.Add(new MailAddressInfo("朋友", "friend@example.com"));
                draft.Bcc.Add(new MailAddressInfo("", "secret@example.com"));
                await session.SaveDraftAsync(draft, Ct);
                Check.Equal(1, fx.Imap.Box("Drafts").Messages.Count, "session: draft appended to Drafts");
                Check.True(fx.Imap.Box("Drafts").Messages[0].Flags.Contains("\\Draft"), "session: draft flagged \\Draft");
                MimeMessage parsedDraft = MimeParser.Parse(fx.Imap.Box("Drafts").Messages[0].Raw);
                Check.Equal("草稿：未完成", parsedDraft.Subject, "session: draft subject");
                Check.Equal(1, parsedDraft.Bcc.Count, "session: draft keeps Bcc header");
                Check.Equal("secret@example.com", parsedDraft.Bcc[0].Address, "session: draft Bcc address");

                // ***** transparent reconnect after a dropped connection
                int connectionsBefore = fx.Imap.Connections;
                fx.Imap.DropNextCommand = true;
                MailPage afterReconnect = await session.LoadMessagesAsync(session.Inbox, 0, 5, Ct);
                Check.Equal(5, afterReconnect.Messages.Count, "session: read operation succeeds after reconnect");
                Check.Equal(connectionsBefore + 1, fx.Imap.Connections, "session: one new IMAP connection was opened");
                Check.True(session.IsConnected, "session: reconnected session is connected");
                Check.Equal("收件箱邮件 60", afterReconnect.Messages[0].Subject, "session: data correct after reconnect");

                // ***** logout
                await session.LogoutAsync(Ct);
                Check.True(session.Account == null, "session: logout clears account");
                Check.Equal(0, session.Folders.Count, "session: logout clears folders");
                await Check.ThrowsAsync<MailConnectionException>(() => session.LoadMessagesAsync(new MailFolder { FullName = "INBOX" }, 0, 5, Ct), "session: operations after logout fail");
            }
        }

        private static async Task TestMailSessionStartTls()
        {
            using (SessionFixture fx = SessionFixture.Create(true, 6))
            {
                MailSession session = fx.Session;
                await session.LoginAsync(fx.Account, Ct);
                Check.True(session.IsConnected, "starttls session: connected");
                MailPage page = await session.LoadMessagesAsync(session.Inbox, 0, 5, Ct);
                Check.Equal(5, page.Messages.Count, "starttls session: messages loaded over STARTTLS");
                Check.Equal(6u, page.Messages[0].Uid, "starttls session: newest first");

                var request = new ComposeRequest { Subject = "TLS 发送", TextBody = "通过 STARTTLS 发送" };
                request.To.Add(new MailAddressInfo("", "friend@example.com"));
                SendOutcome outcome = await session.SendAsync(request, Ct);
                Check.Equal(1, fx.Smtp.Received.Count, "starttls session: SMTP delivered");
                Check.True(fx.Smtp.Received[0].UsedStartTls, "starttls session: SMTP used STARTTLS");
                Check.True(outcome.SentCopySaved, "starttls session: sent copy saved over upgraded IMAP connection");
                MimeMessage delivered = MimeParser.Parse(Latin1.GetBytes(fx.Smtp.Received[0].Raw));
                Check.Equal("TLS 发送", delivered.Subject, "starttls session: subject delivered");
                Check.Equal("通过 STARTTLS 发送", delivered.TextBody, "starttls session: body delivered");
            }
        }
    }
}
