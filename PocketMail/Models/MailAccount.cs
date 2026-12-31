using System;
using PocketMail.Protocol;

namespace PocketMail.Models
{
    /// <summary>All settings needed to access one mailbox (the app can hold several accounts).</summary>
    public sealed class MailAccount
    {
        public const string AuthModePassword = "password";
        public const string AuthModeOAuth = "oauth";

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

        // OAuth2 (Outlook.com / Microsoft 365). For password accounts these stay empty/"password".
        public string AuthMode { get; set; }
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public DateTimeOffset TokenExpiresAtUtc { get; set; }
        public string OAuthClientId { get; set; }
        public string OAuthTenant { get; set; }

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
            AuthMode = AuthModePassword;
            AccessToken = string.Empty;
            RefreshToken = string.Empty;
            TokenExpiresAtUtc = DateTimeOffset.MinValue;
            OAuthClientId = string.Empty;
            OAuthTenant = "common";
        }

        /// <summary>Login name sent to the server; defaults to the e-mail address.</summary>
        public string EffectiveUserName
        {
            get { return string.IsNullOrWhiteSpace(UserName) ? Email.Trim() : UserName.Trim(); }
        }

        public bool UsesOAuth
        {
            get
            {
                return string.Equals(AuthMode ?? string.Empty, AuthModeOAuth, StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrEmpty(RefreshToken) || !string.IsNullOrEmpty(AccessToken);
            }
        }

        public bool HasUsableAccessToken
        {
            get
            {
                if (string.IsNullOrEmpty(AccessToken)) return false;
                if (TokenExpiresAtUtc == DateTimeOffset.MinValue) return true;
                return DateTimeOffset.UtcNow.AddMinutes(2) < TokenExpiresAtUtc;
            }
        }

        public OAuthConfig ToOAuthConfig()
        {
            return new OAuthConfig(OAuthClientId, OAuthTenant)
            {
                RedirectUri = OAuthConfig.MicrosoftNativeRedirectUri,
                Scopes = OAuthConfig.MicrosoftScopes
            };
        }

        public ImapConnectionOptions ToImapOptions()
        {
            bool oauth = UsesOAuth;
            return new ImapConnectionOptions
            {
                Host = (ImapHost ?? string.Empty).Trim(),
                Port = ImapPort,
                Security = ImapSecurity,
                UserName = EffectiveUserName,
                Password = oauth ? string.Empty : (Password ?? string.Empty),
                AccessToken = oauth ? (AccessToken ?? string.Empty) : null
            };
        }

        public SmtpConnectionOptions ToSmtpOptions()
        {
            bool oauth = UsesOAuth;
            return new SmtpConnectionOptions
            {
                Host = (SmtpHost ?? string.Empty).Trim(),
                Port = SmtpPort,
                Security = SmtpSecurity,
                UserName = EffectiveUserName,
                Password = oauth ? string.Empty : (Password ?? string.Empty),
                AccessToken = oauth ? (AccessToken ?? string.Empty) : null,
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
                && SmtpPort == other.SmtpPort && SmtpSecurity == other.SmtpSecurity
                && string.Equals(UsesOAuth ? AuthModeOAuth : AuthModePassword, other.UsesOAuth ? AuthModeOAuth : AuthModePassword, StringComparison.Ordinal)
                && string.Equals(OAuthClientId ?? string.Empty, other.OAuthClientId ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(OAuthTenant ?? "common", other.OAuthTenant ?? "common", StringComparison.OrdinalIgnoreCase);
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
                PresetKey = PresetKey,
                AuthMode = AuthMode,
                AccessToken = AccessToken,
                RefreshToken = RefreshToken,
                TokenExpiresAtUtc = TokenExpiresAtUtc,
                OAuthClientId = OAuthClientId,
                OAuthTenant = OAuthTenant
            };
        }
    }
}
