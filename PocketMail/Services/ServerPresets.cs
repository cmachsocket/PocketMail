using System;
using System.Collections.Generic;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    public sealed class MailServerPreset
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public string[] Domains { get; set; }
        public string ImapHost { get; set; }
        public int ImapPort { get; set; }
        public MailSecurity ImapSecurity { get; set; }
        public string SmtpHost { get; set; }
        public int SmtpPort { get; set; }
        public MailSecurity SmtpSecurity { get; set; }
        public string Hint { get; set; }
    }

    /// <summary>
    /// Built-in IMAP/SMTP server settings for popular (mostly Chinese) mail providers.
    /// Ports/security follow the providers' published client settings; everything can be overridden
    /// with the "手动配置服务器" option on the account page.
    /// </summary>
    public static class ServerPresets
    {
        public const string AutoKey = "auto";
        public const string CustomKey = "custom";

        private static readonly IList<MailServerPreset> Presets = CreatePresets();

        public static IList<MailServerPreset> All { get { return Presets; } }

        /// <summary>Presets whose servers accept Microsoft OAuth (XOAUTH2) with an Outlook/Microsoft 365 account.</summary>
        public static bool IsMicrosoftOAuthPreset(string key)
        {
            return string.Equals(key, "outlook", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(key, "office365", StringComparison.OrdinalIgnoreCase);
        }

        public static MailServerPreset FindByKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < Presets.Count; i++)
            {
                if (string.Equals(Presets[i].Key, key, StringComparison.OrdinalIgnoreCase)) return Presets[i];
            }
            return null;
        }

        public static MailServerPreset MatchDomain(string email)
        {
            string domain = ExtractDomain(email);
            if (domain.Length == 0) return null;
            for (int i = 0; i < Presets.Count; i++)
            {
                string[] domains = Presets[i].Domains;
                if (domains == null) continue;
                for (int k = 0; k < domains.Length; k++)
                {
                    if (string.Equals(domains[k], domain, StringComparison.OrdinalIgnoreCase)) return Presets[i];
                }
            }
            return null;
        }

        /// <summary>Resolves a preset key (auto / provider key / custom) for the given e-mail address.</summary>
        public static MailServerPreset Resolve(string key, string email)
        {
            if (!string.IsNullOrEmpty(key) && !string.Equals(key, AutoKey, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(key, CustomKey, StringComparison.OrdinalIgnoreCase))
            {
                MailServerPreset preset = FindByKey(key);
                if (preset != null) return preset;
            }
            return Guess(email);
        }

        /// <summary>Finds a built-in preset by domain, or guesses imap.&lt;domain&gt; / smtp.&lt;domain&gt;.</summary>
        public static MailServerPreset Guess(string email)
        {
            MailServerPreset matched = MatchDomain(email);
            if (matched != null) return matched;

            string domain = ExtractDomain(email);
            string prefix = domain.Length > 0 ? domain : "example.com";
            return new MailServerPreset
            {
                Key = CustomKey,
                Title = "自定义",
                Domains = new string[0],
                ImapHost = "imap." + prefix,
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp." + prefix,
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "未内置该邮箱服务商，已按 imap.<域名> / smtp.<域名> 猜测服务器地址。如果无法登录，请选择「自定义 / 其他邮箱」或勾选「手动配置服务器」，填写服务商提供的 IMAP/SMTP 参数。"
            };
        }

        public static string ExtractDomain(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return string.Empty;
            string value = email.Trim();
            int at = value.LastIndexOf('@');
            if (at < 0 || at == value.Length - 1) return string.Empty;
            return value.Substring(at + 1).Trim().TrimEnd('.').ToLowerInvariant();
        }

        private static IList<MailServerPreset> CreatePresets()
        {
            var list = new List<MailServerPreset>();

            list.Add(new MailServerPreset
            {
                Key = "qq",
                Title = "QQ 邮箱",
                Domains = new[] { "qq.com", "foxmail.com", "vip.qq.com" },
                ImapHost = "imap.qq.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.qq.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "QQ 邮箱需先在网页版「设置 → 账户 → POP3/IMAP/SMTP 服务」中开启 IMAP/SMTP 服务并生成授权码；密码处请填写授权码，而不是 QQ 密码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "163",
                Title = "网易 163 邮箱",
                Domains = new[] { "163.com" },
                ImapHost = "imap.163.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.163.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "网易邮箱需先在网页版「设置 → POP3/SMTP/IMAP」中开启 IMAP/SMTP 服务并新增授权码；密码处请填写授权码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "126",
                Title = "网易 126 邮箱",
                Domains = new[] { "126.com" },
                ImapHost = "imap.126.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.126.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "网易邮箱需先在网页版「设置 → POP3/SMTP/IMAP」中开启 IMAP/SMTP 服务并新增授权码；密码处请填写授权码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "yeah",
                Title = "网易 yeah.net 邮箱",
                Domains = new[] { "yeah.net" },
                ImapHost = "imap.yeah.net",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.yeah.net",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "网易邮箱需先在网页版「设置 → POP3/SMTP/IMAP」中开启 IMAP/SMTP 服务并新增授权码；密码处请填写授权码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "139",
                Title = "中国移动 139 邮箱",
                Domains = new[] { "139.com" },
                ImapHost = "imap.139.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.139.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "139 邮箱需在网页版设置中开启 IMAP/SMTP 服务；如果开启了两步验证，请使用授权码或应用专用密码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "sina",
                Title = "新浪邮箱",
                Domains = new[] { "sina.com", "sina.cn", "vip.sina.com" },
                ImapHost = "imap.sina.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.sina.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "新浪邮箱需在网页版「设置 → 客户端 POP/IMAP/SMTP」中开启 IMAP/SMTP 服务；密码处填写登录密码或授权码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "aliyun",
                Title = "阿里邮箱",
                Domains = new[] { "aliyun.com", "aliyun.cn" },
                ImapHost = "imap.aliyun.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.aliyun.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "阿里邮箱需在网页版设置中开启 IMAP/SMTP 服务；密码处填写登录密码或客户端专用密码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "outlook",
                Title = "Outlook / Hotmail",
                Domains = new[] { "outlook.com", "hotmail.com", "live.com", "msn.com" },
                ImapHost = "imap-mail.outlook.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp-mail.outlook.com",
                SmtpPort = 587,
                SmtpSecurity = MailSecurity.StartTls,
                Hint = "Outlook / Hotmail 推荐勾选上方「使用 Microsoft 账户授权登录（OAuth）」；也可以关闭 OAuth 改用应用密码（账户安全设置中开启两步验证后生成）。"
            });

            list.Add(new MailServerPreset
            {
                Key = "office365",
                Title = "Office 365 / Microsoft 365",
                Domains = new string[0],
                ImapHost = "outlook.office365.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.office365.com",
                SmtpPort = 587,
                SmtpSecurity = MailSecurity.StartTls,
                Hint = "公司或学校 Microsoft 365 邮箱：推荐勾选「使用 Microsoft 账户授权登录（OAuth）」；管理员未禁用基本认证时也可使用应用密码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "gmail",
                Title = "Gmail",
                Domains = new[] { "gmail.com", "googlemail.com" },
                ImapHost = "imap.gmail.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.gmail.com",
                SmtpPort = 587,
                SmtpSecurity = MailSecurity.StartTls,
                Hint = "Gmail 通常要求 OAuth 登录或应用专用密码。本应用尚未接入 Google OAuth；如果无法登录，请在 Google 账户中开启两步验证后生成应用专用密码填入密码框。"
            });

            list.Add(new MailServerPreset
            {
                Key = "icloud",
                Title = "iCloud 邮件",
                Domains = new[] { "icloud.com", "me.com", "mac.com" },
                ImapHost = "imap.mail.me.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.mail.me.com",
                SmtpPort = 587,
                SmtpSecurity = MailSecurity.StartTls,
                Hint = "iCloud 邮箱需在 Apple ID 账户安全设置中生成「App 专用密码」；密码处请填写该专用密码。"
            });

            list.Add(new MailServerPreset
            {
                Key = "yahoo",
                Title = "Yahoo 邮箱",
                Domains = new[] { "yahoo.com", "yahoo.com.cn", "ymail.com", "rocketmail.com" },
                ImapHost = "imap.mail.yahoo.com",
                ImapPort = 993,
                ImapSecurity = MailSecurity.SslTls,
                SmtpHost = "smtp.mail.yahoo.com",
                SmtpPort = 465,
                SmtpSecurity = MailSecurity.SslTls,
                Hint = "Yahoo 邮箱需要在账户安全设置中生成应用密码；密码处请填写应用密码。"
            });

            return list;
        }
    }
}
