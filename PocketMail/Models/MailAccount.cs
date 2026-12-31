using System;
using PocketMail.Protocol;

namespace PocketMail.Models
{
    /// <summary>All settings needed to access one mailbox (single account per app).</summary>
    public sealed class MailAccount
    {
        public string Email { get; set; }
        public string DisplayName { get; set; }
        public string UserName { get; set; }
        public string Password { get; set; }
        public string ImapHost { get; set; }
        public int ImapPort { get; set; }
        public MailSecurity ImapSecurity { get; set; }
        public string SmtpHost { get; set; }
        public int SmtpPort { get; set; }
        public MailSecurity SmtpSecurity { get; set; }
        /// <summary>Key of the provider preset, or "custom".</summary>
        public string PresetKey { get; set; }

        public MailAccount()
        {
            Email = string.Empty;
            DisplayName = string.Empty;
            UserName = string.Empty;
            Password = string.Empty;
            ImapHost = string.Empty;
            SmtpHost = string.Empty;
            ImapPort = 993;
            SmtpPort = 465;
            ImapSecurity = MailSecurity.SslTls;
            SmtpSecurity = MailSecurity.SslTls;
            PresetKey = "custom";
        }

        /// <summary>Login name sent to the server; defaults to the e-mail address.</summary>
        public string EffectiveUserName
        {
            get { return string.IsNullOrWhiteSpace(UserName) ? Email.Trim() : UserName.Trim(); }
        }

        public ImapConnectionOptions ToImapOptions()
        {
            return new ImapConnectionOptions
            {
                Host = (ImapHost ?? string.Empty).Trim(),
                Port = ImapPort,
                Security = ImapSecurity,
                UserName = EffectiveUserName,
                Password = Password ?? string.Empty
            };
        }

        public SmtpConnectionOptions ToSmtpOptions()
        {
            return new SmtpConnectionOptions
            {
                Host = (SmtpHost ?? string.Empty).Trim(),
                Port = SmtpPort,
                Security = SmtpSecurity,
                UserName = EffectiveUserName,
                Password = Password ?? string.Empty,
                ClientName = "PocketMail"
            };
        }

        public bool IsSameConfiguration(MailAccount other)
        {
            if (other == null) return false;
            return string.Equals(Email ?? string.Empty, other.Email ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(DisplayName ?? string.Empty, other.DisplayName ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(EffectiveUserName, other.EffectiveUserName, StringComparison.Ordinal)
                && string.Equals(Password ?? string.Empty, other.Password ?? string.Empty, StringComparison.Ordinal)
                && string.Equals((ImapHost ?? string.Empty).Trim(), (other.ImapHost ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                && ImapPort == other.ImapPort && ImapSecurity == other.ImapSecurity
                && string.Equals((SmtpHost ?? string.Empty).Trim(), (other.SmtpHost ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                && SmtpPort == other.SmtpPort && SmtpSecurity == other.SmtpSecurity;
        }

        public MailAccount Clone()
        {
            return new MailAccount
            {
                Email = Email,
                DisplayName = DisplayName,
                UserName = UserName,
                Password = Password,
                ImapHost = ImapHost,
                ImapPort = ImapPort,
                ImapSecurity = ImapSecurity,
                SmtpHost = SmtpHost,
                SmtpPort = SmtpPort,
                SmtpSecurity = SmtpSecurity,
                PresetKey = PresetKey
            };
        }
    }
}
