using System;
using System.Collections.Generic;
using PocketMail.Models;
using PocketMail.Protocol;
using Windows.Security.Credentials;
using Windows.Storage;

namespace PocketMail.Services
{
    /// <summary>
    /// Persists the single mail account. Non-secret settings live in ApplicationData.LocalSettings
    /// (as an ApplicationDataCompositeValue); the password / authorization code is stored in PasswordVault.
    /// </summary>
    public static class AccountStore
    {
        private const string SettingsKey = "PocketMail.Account";
        private const string VaultResource = "PocketMail";

        public static bool HasAccount
        {
            get
            {
                try { return ApplicationData.Current.LocalSettings.Values.ContainsKey(SettingsKey); }
                catch { return false; }
            }
        }

        public static MailAccount Load()
        {
            try
            {
                IDictionary<string, object> values = ApplicationData.Current.LocalSettings.Values;
                if (!values.ContainsKey(SettingsKey)) return null;
                ApplicationDataCompositeValue composite = values[SettingsKey] as ApplicationDataCompositeValue;
                if (composite == null) return null;

                var account = new MailAccount();
                account.Email = GetString(composite, "Email");
                account.DisplayName = GetString(composite, "DisplayName");
                account.UserName = GetString(composite, "UserName");
                account.ImapHost = GetString(composite, "ImapHost");
                account.ImapPort = GetInt(composite, "ImapPort", 993);
                account.ImapSecurity = (MailSecurity)GetInt(composite, "ImapSecurity", (int)MailSecurity.SslTls);
                account.SmtpHost = GetString(composite, "SmtpHost");
                account.SmtpPort = GetInt(composite, "SmtpPort", 465);
                account.SmtpSecurity = (MailSecurity)GetInt(composite, "SmtpSecurity", (int)MailSecurity.SslTls);
                account.PresetKey = GetString(composite, "PresetKey");
                if (string.IsNullOrEmpty(account.PresetKey)) account.PresetKey = ServerPresets.CustomKey;
                account.Password = ReadPassword(account.Email);
                return account;
            }
            catch
            {
                return null;
            }
        }

        public static void Save(MailAccount account)
        {
            if (account == null) throw new ArgumentNullException("account");

            var composite = new ApplicationDataCompositeValue();
            composite["Email"] = account.Email ?? string.Empty;
            composite["DisplayName"] = account.DisplayName ?? string.Empty;
            composite["UserName"] = account.UserName ?? string.Empty;
            composite["ImapHost"] = account.ImapHost ?? string.Empty;
            composite["ImapPort"] = account.ImapPort;
            composite["ImapSecurity"] = (int)account.ImapSecurity;
            composite["SmtpHost"] = account.SmtpHost ?? string.Empty;
            composite["SmtpPort"] = account.SmtpPort;
            composite["SmtpSecurity"] = (int)account.SmtpSecurity;
            composite["PresetKey"] = string.IsNullOrEmpty(account.PresetKey) ? ServerPresets.CustomKey : account.PresetKey;
            ApplicationData.Current.LocalSettings.Values[SettingsKey] = composite;

            WritePassword(account.Email, account.Password ?? string.Empty);
        }

        public static void Clear()
        {
            try { ApplicationData.Current.LocalSettings.Values.Remove(SettingsKey); } catch { }
            RemoveAllPasswords();
        }

        private static object GetValue(ApplicationDataCompositeValue composite, string key)
        {
            try
            {
                IDictionary<string, object> map = composite;
                object value;
                if (map.TryGetValue(key, out value)) return value;
            }
            catch
            {
                // ignore malformed values
            }
            return null;
        }

        private static string GetString(ApplicationDataCompositeValue composite, string key)
        {
            object value = GetValue(composite, key);
            return value is string ? (string)value : string.Empty;
        }

        private static int GetInt(ApplicationDataCompositeValue composite, string key, int fallback)
        {
            object value = GetValue(composite, key);
            if (value is int) return (int)value;
            return fallback;
        }

        private static void WritePassword(string email, string password)
        {
            RemoveAllPasswords();
            if (string.IsNullOrEmpty(email)) return;
            try
            {
                new PasswordVault().Add(new PasswordCredential(VaultResource, email, password));
            }
            catch
            {
                // PasswordVault is best effort; the session still works until the app is restarted.
            }
        }

        private static string ReadPassword(string email)
        {
            if (string.IsNullOrEmpty(email)) return string.Empty;
            try
            {
                PasswordVault vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> credentials = vault.FindAllByResource(VaultResource);
                for (int i = 0; i < credentials.Count; i++)
                {
                    PasswordCredential credential = credentials[i];
                    if (string.Equals(credential.UserName, email, StringComparison.OrdinalIgnoreCase))
                    {
                        credential.RetrievePassword();
                        return credential.Password ?? string.Empty;
                    }
                }
            }
            catch
            {
                // no stored credential
            }
            return string.Empty;
        }

        private static void RemoveAllPasswords()
        {
            try
            {
                PasswordVault vault = new PasswordVault();
                IReadOnlyList<PasswordCredential> credentials = vault.FindAllByResource(VaultResource);
                for (int i = credentials.Count - 1; i >= 0; i--)
                {
                    try { vault.Remove(credentials[i]); } catch { }
                }
            }
            catch
            {
                // nothing stored
            }
        }
    }
}
