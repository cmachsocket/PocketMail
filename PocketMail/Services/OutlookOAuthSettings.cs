using System;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    /// <summary>
    /// Microsoft identity platform (Azure app registration) settings used for Outlook.com / Microsoft 365 OAuth.
    ///
    /// The app ships NO client secret and NO pre-registered ClientId. To enable OAuth sign-in:
    ///   1. Register an app in the Microsoft Entra admin center / Azure portal (supported account types:
    ///      personal Microsoft accounts and/or work or school accounts as needed).
    ///   2. Add the Mobile and desktop applications platform with redirect URI
    ///      https://login.microsoftonline.com/common/oauth2/nativeclient (public client, PKCE, no secret).
    ///   3. API permissions (delegated): IMAP.AccessAsUser.All, SMTP.Send, offline_access, openid, profile.
    ///   4. Put the Application (client) ID below. Tenant "common" works for personal + work/school accounts;
    ///      use "consumers", "organizations" or a tenant id to restrict.
    /// Without a configured ClientId the OAuth checkbox stays usable only to show a setup hint; the user can
    /// still sign in with an app password where the provider allows it.
    /// </summary>
    public static class OutlookOAuthSettings
    {
        public const string ClientId = "";
        public const string Tenant = "common";

        public static bool IsConfigured
        {
            get { return !string.IsNullOrEmpty(ClientId); }
        }

        public static OAuthConfig CreateConfig()
        {
            return new OAuthConfig(ClientId, Tenant);
        }
    }
}
