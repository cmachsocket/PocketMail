using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using Windows.Storage;
using PocketMail.Models;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    /// <summary>
    /// Persists any number of mail accounts. Non-secret fields live in LocalSettings as one
    /// ApplicationDataCompositeValue per account plus an index string; passwords and OAuth tokens
    /// live in PasswordVault under the "PocketMail" resource. The old single-account composite
    /// ("PocketMail.Account") is migrated transparently on first load.
    /// </summary>
    public static class AccountStore
    {
        private const string LegacySettingsKey = "PocketMail.Account";
        private const string AccountsIndexKey = "PocketMail.Accounts";
        private const string AccountKeyPrefix = "PocketMail.Account.";
        private const string IncludeJunkKey = "PocketMail.IncludeJunkInAggregate";
        private const string VaultResource = "PocketMail";
        private const string AccessSuffix = "|access";
        private const string RefreshSuffix = "|refresh";

        private static readonly object SyncRoot = new object();

        private static ApplicationDataContainer Settings
        {
            get { return ApplicationData.Current.LocalSettings; }
        }

        /// <summary>True when at least one account is saved. Reads LocalSettings only (no vault, no I/O wait).</summary>
        public static bool HasAccounts
        {
            get
            {
                try
                {
                    object legacy = Settings.Values[LegacySettingsKey];
                    if (legacy is ApplicationDataCompositeValue) return true;
                    string index = Settings.Values[AccountsIndexKey] as string;
                    return !string.IsNullOrEmpty(index);
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool HasAccount
        {
            get { return HasAccounts; }
        }

        /// <summary>Whether the aggregated inbox includes each account's Junk folder. Defaults to false.</summary>
        public static bool IncludeJunkInAggregate
        {
            get
            {
                try
                {
                    object value = Settings.Values[IncludeJunkKey];
                    if (value is bool) return (bool)value;
                }
                catch { }
                return false;
            }
            set
            {
                try
                {
                    if (value) Settings.Values[IncludeJunkKey] = true;
                    else if (Settings.Values.ContainsKey(IncludeJunkKey)) Settings.Values.Remove(IncludeJunkKey);
                }
                catch { }
            }
        }

        public static List<MailAccount> LoadAll()
        {
            lock (SyncRoot)
            {
                return LoadAllInternal();
            }
        }

        public static MailAccount Load()
        {
            lock (SyncRoot)
            {
                List<MailAccount> all = LoadAllInternal();
                return all.Count > 0 ? all[0] : null;
            }
        }

        /// <summary>Adds or updates an account (matched by e-mail address, case-insensitive).</summary>
        public static void Save(MailAccount account)
        {
            if (account == null) return;
            string email = (account.Email ?? string.Empty).Trim();
            if (email.Length == 0) return;
            account.Email = email;
            lock (SyncRoot)
            {
                SaveInternal(account);
            }
        }

        /// <summary>Removes an account and all of its secrets.</summary>
        public static void Remove(string email)
        {
            lock (SyncRoot)
            {
                string key = (email ?? string.Empty).Trim();
                if (key.Length == 0) return;
                try
                {
                    List<string> index = ReadIndex();
                    var remaining = new List<string>();
                    for (int i = 0; i < index.Count; i++)
                    {
                        if (!string.Equals(index[i], key, StringComparison.OrdinalIgnoreCase)) remaining.Add(index[i]);
                    }
                    if (Settings.Values.ContainsKey(AccountKeyPrefix + key.ToLowerInvariant()))
                        Settings.Values.Remove(AccountKeyPrefix + key.ToLowerInvariant());
                    RemoveSecrets(key);
                    WriteIndex(remaining);
                    object legacy = Settings.Values[LegacySettingsKey];
                    if (legacy is ApplicationDataCompositeValue)
                    {
                        string legacyEmail = GetString((ApplicationDataCompositeValue)legacy, "Email");
                        if (string.Equals(legacyEmail, key, StringComparison.OrdinalIgnoreCase))
                        {
                            Settings.Values.Remove(LegacySettingsKey);
                            RemoveSecrets(key);
                        }
                    }
                }
                catch { }
            }
        }

        /// <summary>Removes every saved account and every PocketMail secret.</summary>
        public static void Clear()
        {
            lock (SyncRoot)
            {
                try
                {
                    List<string> index = ReadIndex();
                    for (int i = 0; i < index.Count; i++)
                    {
                        if (Settings.Values.ContainsKey(AccountKeyPrefix + index[i].ToLowerInvariant()))
                            Settings.Values.Remove(AccountKeyPrefix + index[i].ToLowerInvariant());
                        RemoveSecrets(index[i]);
                    }
                    if (Settings.Values.ContainsKey(LegacySettingsKey))
                    {
                        string legacyEmail = GetString(Settings.Values[LegacySettingsKey] as ApplicationDataCompositeValue, "Email");
                        if (!string.IsNullOrEmpty(legacyEmail)) RemoveSecrets(legacyEmail);
                        Settings.Values.Remove(LegacySettingsKey);
                    }
                    if (Settings.Values.ContainsKey(AccountsIndexKey)) Settings.Values.Remove(AccountsIndexKey);
                    RemoveAllVaultSecrets();
                }
                catch { }
            }
        }

        // Async wrappers keep PasswordVault/LocalSettings work off the UI thread so the first frame
        // of the app never waits for credential storage.

        public static async Task<List<MailAccount>> LoadAllAsync()
        {
            return await RunStorageAsync(delegate { return LoadAll(); }).ConfigureAwait(false);
        }

        public static async Task<MailAccount> LoadAsync()
        {
            return await RunStorageAsync(delegate { return Load(); }).ConfigureAwait(false);
        }

        public static async Task SaveAsync(MailAccount account)
        {
            MailAccount copy = account != null ? account.Clone() : null;
            await RunStorageAsync(delegate { Save(copy); return true; }).ConfigureAwait(false);
        }

        public static async Task RemoveAsync(string email)
        {
            string copy = email ?? string.Empty;
            await RunStorageAsync(delegate { Remove(copy); return true; }).ConfigureAwait(false);
        }

        public static async Task ClearAsync()
        {
            await RunStorageAsync(delegate { Clear(); return true; }).ConfigureAwait(false);
        }

        private static async Task<T> RunStorageAsync<T>(Func<T> work)
        {
            try
            {
                return await Task.Run(work).ConfigureAwait(false);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Some Windows builds require Credential Locker calls on the UI apartment.
                return work();
            }
            catch (InvalidCastException)
            {
                return work();
            }
        }

        // ---------------------------------------------------------------------
        // Internals (callers hold SyncRoot)
        // ---------------------------------------------------------------------

        private static List<MailAccount> LoadAllInternal()
        {
            var result = new List<MailAccount>();
            try
            {
                List<string> index = ReadIndex();
                for (int i = 0; i < index.Count; i++)
                {
                    MailAccount account = ReadAccountFromStore(index[i]);
                    if (account != null) result.Add(account);
                }

                // Migrate the old single-account layout once.
                ApplicationDataCompositeValue legacy = Settings.Values[LegacySettingsKey] as ApplicationDataCompositeValue;
                if (result.Count == 0 && legacy != null)
                {
                    MailAccount migrated = ReadAccountFromComposite(legacy);
                    if (migrated != null)
                    {
                        result.Add(migrated);
                        SaveInternal(migrated);
                        try { Settings.Values.Remove(LegacySettingsKey); } catch { }
                    }
                }
            }
            catch { }
            return result;
        }

        private static void SaveInternal(MailAccount account)
        {
            string email = account.Email.Trim();
            string lower = email.ToLowerInvariant();
            string key = AccountKeyPrefix + lower;

            var composite = new ApplicationDataCompositeValue();
            IDictionary<string, object> dict = composite;
            dict["Email"] = email;
            dict["DisplayName"] = account.DisplayName ?? string.Empty;
            dict["UserName"] = account.UserName ?? string.Empty;
            dict["ImapHost"] = account.ImapHost ?? string.Empty;
            dict["ImapPort"] = account.ImapPort;
            dict["ImapSecurity"] = (int)account.ImapSecurity;
            dict["SmtpHost"] = account.SmtpHost ?? string.Empty;
            dict["SmtpPort"] = account.SmtpPort;
            dict["SmtpSecurity"] = (int)account.SmtpSecurity;
            dict["PresetKey"] = string.IsNullOrEmpty(account.PresetKey) ? ServerPresets.CustomKey : account.PresetKey;
            dict["AuthMode"] = account.UsesOAuth ? MailAccount.AuthModeOAuth : MailAccount.AuthModePassword;
            dict["OAuthClientId"] = account.OAuthClientId ?? string.Empty;
            dict["OAuthTenant"] = string.IsNullOrEmpty(account.OAuthTenant) ? "common" : account.OAuthTenant;
            dict["TokenExpiresAtUtcTicks"] = account.TokenExpiresAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture);
            Settings.Values[key] = composite;

            // Secrets live only in PasswordVault.
            if (account.UsesOAuth)
            {
                RemoveSecret(email);
                WriteSecret(email + AccessSuffix, account.AccessToken ?? string.Empty);
                WriteSecret(email + RefreshSuffix, account.RefreshToken ?? string.Empty);
            }
            else
            {
                WriteSecret(email, account.Password ?? string.Empty);
                RemoveSecret(email + AccessSuffix);
                RemoveSecret(email + RefreshSuffix);
            }

            List<string> index = ReadIndex();
            bool found = false;
            for (int i = 0; i < index.Count; i++)
            {
                if (string.Equals(index[i], email, StringComparison.OrdinalIgnoreCase))
                {
                    index[i] = email;
                    found = true;
                    break;
                }
            }
            if (!found) index.Add(email);
            WriteIndex(index);
        }

        private static MailAccount ReadAccountFromStore(string email)
        {
            ApplicationDataCompositeValue composite = Settings.Values[AccountKeyPrefix + email.ToLowerInvariant()] as ApplicationDataCompositeValue;
            if (composite == null)
            {
                // Index entry whose composite vanished: ignore but keep loading the rest.
                return null;
            }
            return ReadAccountFromComposite(composite);
        }

        private static MailAccount ReadAccountFromComposite(ApplicationDataCompositeValue composite)
        {
            if (composite == null) return null;
            string email = GetString(composite, "Email").Trim();
            if (email.Length == 0) return null;

            var account = new MailAccount();
            account.Email = email;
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

            account.AuthMode = GetString(composite, "AuthMode");
            if (string.IsNullOrEmpty(account.AuthMode)) account.AuthMode = MailAccount.AuthModePassword;
            account.OAuthClientId = GetString(composite, "OAuthClientId");
            account.OAuthTenant = GetString(composite, "OAuthTenant");
            if (string.IsNullOrEmpty(account.OAuthTenant)) account.OAuthTenant = "common";

            long ticks = 0;
            string ticksText = GetString(composite, "TokenExpiresAtUtcTicks");
            if (!string.IsNullOrEmpty(ticksText)) long.TryParse(ticksText, NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks);
            account.TokenExpiresAtUtc = ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks ? new DateTimeOffset(ticks, TimeSpan.Zero) : DateTimeOffset.MinValue;
            account.AccessToken = ReadSecret(email + AccessSuffix) ?? string.Empty;
            account.RefreshToken = ReadSecret(email + RefreshSuffix) ?? string.Empty;
            account.Password = ReadSecret(email) ?? string.Empty;

            if (account.UsesOAuth && string.IsNullOrEmpty(account.RefreshToken)) return account;
            return account;
        }

        private static List<string> ReadIndex()
        {
            var list = new List<string>();
            try
            {
                string raw = Settings.Values[AccountsIndexKey] as string;
                if (string.IsNullOrEmpty(raw)) return list;
                string[] parts = raw.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string email = parts[i].Trim();
                    if (email.Length == 0) continue;
                    bool exists = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (string.Equals(list[k], email, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                    }
                    if (!exists) list.Add(email);
                }
            }
            catch { }
            return list;
        }

        private static void WriteIndex(IList<string> emails)
        {
            try
            {
                if (emails == null || emails.Count == 0)
                {
                    if (Settings.Values.ContainsKey(AccountsIndexKey)) Settings.Values.Remove(AccountsIndexKey);
                    return;
                }
                var parts = new string[emails.Count];
                for (int i = 0; i < emails.Count; i++) parts[i] = emails[i];
                Settings.Values[AccountsIndexKey] = string.Join("\n", parts);
            }
            catch { }
        }

        // ---------------------------------------------------------------------
        // ApplicationDataCompositeValue helpers
        // ---------------------------------------------------------------------

        private static object GetValue(ApplicationDataCompositeValue composite, string key)
        {
            if (composite == null) return null;
            IDictionary<string, object> dict = composite as IDictionary<string, object>;
            if (dict == null) return null;
            object value;
            return dict.TryGetValue(key, out value) ? value : null;
        }

        private static string GetString(ApplicationDataCompositeValue composite, string key)
        {
            object value = GetValue(composite, key);
            if (value == null) return string.Empty;
            string s = value as string;
            return s ?? Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static int GetInt(ApplicationDataCompositeValue composite, string key, int fallback)
        {
            object value = GetValue(composite, key);
            if (value is int) return (int)value;
            if (value is long) return (int)(long)value;
            if (value is double) return (int)(double)value;
            int parsed;
            if (value != null && int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return fallback;
        }

        // ---------------------------------------------------------------------
        // PasswordVault helpers (one credential per secret, resource = "PocketMail")
        // ---------------------------------------------------------------------

        private static string ReadSecret(string userName)
        {
            if (string.IsNullOrEmpty(userName)) return null;
            try
            {
                PasswordVault vault = new PasswordVault();
                var list = vault.FindAllByResource(VaultResource);
                for (int i = 0; i < list.Count; i++)
                {
                    try
                    {
                        if (string.Equals(list[i].UserName, userName, StringComparison.OrdinalIgnoreCase))
                        {
                            PasswordCredential credential = list[i];
                            credential.RetrievePassword();
                            return credential.Password;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private static void WriteSecret(string userName, string secret)
        {
            if (string.IsNullOrEmpty(userName)) return;
            RemoveSecret(userName);
            if (string.IsNullOrEmpty(secret)) return;
            try
            {
                new PasswordVault().Add(new PasswordCredential(VaultResource, userName, secret));
            }
            catch { }
        }

        private static void RemoveSecret(string userName)
        {
            if (string.IsNullOrEmpty(userName)) return;
            try
            {
                PasswordVault vault = new PasswordVault();
                var list = vault.FindAllByResource(VaultResource);
                for (int i = 0; i < list.Count; i++)
                {
                    try
                    {
                        if (string.Equals(list[i].UserName, userName, StringComparison.OrdinalIgnoreCase))
                        {
                            vault.Remove(list[i]);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void RemoveSecrets(string email)
        {
            RemoveSecret(email);
            RemoveSecret(email + AccessSuffix);
            RemoveSecret(email + RefreshSuffix);
        }

        private static void RemoveAllVaultSecrets()
        {
            try
            {
                PasswordVault vault = new PasswordVault();
                var list = vault.FindAllByResource(VaultResource);
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    try { vault.Remove(list[i]); } catch { }
                }
            }
            catch { }
        }
    }
}
