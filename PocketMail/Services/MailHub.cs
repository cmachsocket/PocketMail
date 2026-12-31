using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    /// <summary>
    /// Keeps one MailSession per saved account (keyed by e-mail address, case-insensitive).
    /// Pure C# so the multi-account behaviour can be tested with fake transports.
    /// </summary>
    public sealed class MailHub : IDisposable
    {
        private readonly Func<IMailTransport> _transportFactory;
        private readonly object _sync = new object();
        private readonly Dictionary<string, MailSession> _sessions = new Dictionary<string, MailSession>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Raised when any session refreshed OAuth tokens (persist the account copy).</summary>
        public event Action<MailAccount> AccountUpdated;

        public MailHub(Func<IMailTransport> transportFactory)
        {
            if (transportFactory == null) throw new ArgumentNullException("transportFactory");
            _transportFactory = transportFactory;
        }

        public bool HasSessions
        {
            get { lock (_sync) { return _sessions.Count > 0; } }
        }

        public IList<string> SessionEmails
        {
            get
            {
                lock (_sync)
                {
                    return new List<string>(_sessions.Keys);
                }
            }
        }

        /// <summary>Returns the session for the given account e-mail, creating an idle one if needed.</summary>
        public MailSession GetSession(string email)
        {
            string key = NormalizeEmail(email);
            if (key.Length == 0) throw new ArgumentException("email");
            lock (_sync)
            {
                MailSession session;
                if (!_sessions.TryGetValue(key, out session))
                {
                    session = new MailSession(_transportFactory);
                    session.AccountUpdated += OnSessionAccountUpdated;
                    _sessions[key] = session;
                }
                return session;
            }
        }

        public MailSession FindSession(string email)
        {
            string key = NormalizeEmail(email);
            if (key.Length == 0) return null;
            lock (_sync)
            {
                MailSession session;
                return _sessions.TryGetValue(key, out session) ? session : null;
            }
        }

        public Task<MailSession> LoginAsync(MailAccount account, CancellationToken ct)
        {
            if (account == null) throw new ArgumentNullException("account");
            MailSession session = GetSession(account.Email);
            return LoginCoreAsync(session, account, ct);
        }

        private static async Task<MailSession> LoginCoreAsync(MailSession session, MailAccount account, CancellationToken ct)
        {
            await session.LoginAsync(account, ct).ConfigureAwait(false);
            return session;
        }

        public async Task LogoutAsync(string email, CancellationToken ct)
        {
            MailSession session = FindSession(email);
            if (session == null) return;
            await session.LogoutAsync(ct).ConfigureAwait(false);
        }

        /// <summary>Logs out and removes the session for an account (used when the account is deleted).</summary>
        public async Task RemoveAsync(string email, CancellationToken ct)
        {
            MailSession session = null;
            string key = NormalizeEmail(email);
            lock (_sync)
            {
                if (key.Length > 0 && _sessions.TryGetValue(key, out session))
                {
                    _sessions.Remove(key);
                }
            }
            if (session == null) return;
            try
            {
                await session.LogoutAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Removing an account must succeed even when the server is unreachable.
            }
            session.AccountUpdated -= OnSessionAccountUpdated;
            session.Dispose();
        }

        public void Dispose()
        {
            MailSession[] list;
            lock (_sync)
            {
                list = new MailSession[_sessions.Count];
                _sessions.Values.CopyTo(list, 0);
                _sessions.Clear();
            }
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    list[i].AccountUpdated -= OnSessionAccountUpdated;
                    list[i].Dispose();
                }
                catch { }
            }
        }

        private void OnSessionAccountUpdated(MailAccount account)
        {
            Action<MailAccount> handler = AccountUpdated;
            if (handler != null) handler(account);
        }

        private static string NormalizeEmail(string email)
        {
            return (email ?? string.Empty).Trim();
        }
    }
}
