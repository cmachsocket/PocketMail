using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    public sealed class SendOutcome
    {
        public byte[] RawMessage { get; set; }
        public bool SentCopySaved { get; set; }
        public string SentCopyError { get; set; }
    }

    /// <summary>
    /// High level mailbox service: keeps a persistent IMAP session (reconnecting on demand),
    /// maps folders, loads pages, changes flags, deletes messages and sends mail through SMTP.
    /// This class has no UWP dependencies so it can be exercised by the desktop test harness.
    /// </summary>
    public sealed class MailSession : IDisposable
    {
        private readonly Func<IMailTransport> _transportFactory;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private ImapClient _imap;
        private OAuthClient _oauth;

        /// <summary>Raised after an OAuth access token was refreshed, so the caller can persist the new tokens.</summary>
        public event Action<MailAccount> AccountUpdated;

        public MailAccount Account { get; private set; }
        public IList<MailFolder> Folders { get; private set; }
        public MailFolder Inbox { get; private set; }
        public MailFolder Sent { get; private set; }
        public MailFolder Drafts { get; private set; }
        public MailFolder Trash { get; private set; }
        public MailFolder Junk { get; private set; }
        public MailFolder Archive { get; private set; }

        public bool IsConnected
        {
            get
            {
                ImapClient client = _imap;
                return Account != null && client != null && client.IsConnected;
            }
        }

        public MailSession(Func<IMailTransport> transportFactory)
            : this(transportFactory, null)
        {
        }

        public MailSession(Func<IMailTransport> transportFactory, OAuthClient oauth)
        {
            if (transportFactory == null) throw new ArgumentNullException("transportFactory");
            _transportFactory = transportFactory;
            _oauth = oauth;
            Folders = new List<MailFolder>();
        }

        public bool IsSameAccount(MailAccount account)
        {
            return account != null && Account != null && Account.IsSameConfiguration(account);
        }

        /// <summary>
        /// Connects and authenticates with a new account configuration. On success the new session replaces
        /// the old one; on failure the previous session (if any) is left untouched.
        /// </summary>
        public async Task LoginAsync(MailAccount account, CancellationToken ct)
        {
            if (account == null) throw new ArgumentNullException("account");

            // Refresh an expired OAuth access token before connecting (raises AccountUpdated).
            MailAccount prepared = await PrepareAccountAsync(account, ct).ConfigureAwait(false);
            ImapClient client = new ImapClient(_transportFactory);
            IList<MailFolder> folders;
            try
            {
                await client.ConnectAsync(prepared.ToImapOptions(), ct).ConfigureAwait(false);
                IList<ImapMailboxInfo> boxes = await client.ListMailboxesAsync(ct).ConfigureAwait(false);
                folders = BuildFolders(boxes);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ImapClient old = _imap;
                _imap = client;
                Account = prepared.Clone();
                SetFolders(folders);
                if (old != null)
                {
                    try { old.Dispose(); } catch { }
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Closes the session and forgets the current account. Never blocks the calling thread.</summary>
        public async Task LogoutAsync(CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ResetClient();
                Account = null;
                SetFolders(new List<MailFolder>());
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<IList<MailFolder>> ReloadFoldersAsync(CancellationToken ct)
        {
            return ExecuteImapAsync<IList<MailFolder>>(async delegate(ImapClient client)
            {
                IList<ImapMailboxInfo> boxes = await client.ListMailboxesAsync(ct).ConfigureAwait(false);
                IList<MailFolder> folders = BuildFolders(boxes);
                SetFolders(folders);
                return folders;
            }, true, ct);
        }

        /// <summary>
        /// Loads a page of messages. <paramref name="offset"/> is the number of newest messages to skip;
        /// sequence numbers are resolved against the current mailbox size so the newest mail comes first.
        /// </summary>
        public Task<MailPage> LoadMessagesAsync(MailFolder folder, int offset, int count, CancellationToken ct)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            if (offset < 0) offset = 0;
            if (count <= 0) count = 25;

            return ExecuteImapAsync<MailPage>(async delegate(ImapClient client)
            {
                SelectResult selected = await client.SelectAsync(folder.FullName, true, ct).ConfigureAwait(false);
                var page = new MailPage { Folder = folder, TotalCount = selected.Exists, HasMore = false };
                if (selected.Exists <= 0 || offset >= selected.Exists) return page;

                int end = selected.Exists - offset;
                int start = Math.Max(1, end - count + 1);
                IList<MailSummary> summaries = await client.FetchSummariesAsync(start, end, ct).ConfigureAwait(false);

                var ordered = new List<MailSummary>(summaries);
                ordered.Sort(delegate(MailSummary a, MailSummary b) { return b.SequenceNumber.CompareTo(a.SequenceNumber); });
                page.Messages = ordered;
                page.HasMore = start > 1;
                return page;
            }, true, ct);
        }

        public Task<MimeMessage> GetMessageAsync(MailFolder folder, uint uid, CancellationToken ct)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            return ExecuteImapAsync<MimeMessage>(async delegate(ImapClient client)
            {
                await client.SelectAsync(folder.FullName, true, ct).ConfigureAwait(false);
                byte[] raw = await client.FetchMessageRawAsync(uid, ct).ConfigureAwait(false);
                return MimeParser.Parse(raw);
            }, true, ct);
        }

        public Task SetSeenAsync(MailFolder folder, uint uid, bool seen, CancellationToken ct)
        {
            return SetFlagAsync(folder, uid, "\\Seen", seen, ct);
        }

        public Task SetFlaggedAsync(MailFolder folder, uint uid, bool flagged, CancellationToken ct)
        {
            return SetFlagAsync(folder, uid, "\\Flagged", flagged, ct);
        }

        private Task SetFlagAsync(MailFolder folder, uint uid, string flag, bool value, CancellationToken ct)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            return ExecuteImapAsync<bool>(async delegate(ImapClient client)
            {
                await client.SelectAsync(folder.FullName, false, ct).ConfigureAwait(false);
                await client.StoreFlagsAsync(uid, flag, value, ct).ConfigureAwait(false);
                return true;
            }, true, ct);
        }

        /// <summary>Moves a message to Trash (or deletes it permanently when already in Trash / no Trash folder).</summary>
        public Task DeleteMessageAsync(MailFolder folder, uint uid, CancellationToken ct)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            MailFolder trash = Trash;
            bool permanent = trash == null || string.Equals(trash.FullName, folder.FullName, StringComparison.OrdinalIgnoreCase);
            string destination = permanent ? null : trash.FullName;

            return ExecuteImapAsync<bool>(async delegate(ImapClient client)
            {
                await client.SelectAsync(folder.FullName, false, ct).ConfigureAwait(false);
                await client.DeleteMessageAsync(uid, destination, permanent, ct).ConfigureAwait(false);
                return true;
            }, false, ct);
        }

        /// <summary>Sends a message through SMTP and stores a copy in the Sent folder (best effort).</summary>
        public async Task<SendOutcome> SendAsync(ComposeRequest request, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (Account == null) throw new MailConnectionException("尚未登录邮箱账户。");
            MailAccount account = await PrepareAccountAsync(Account, ct).ConfigureAwait(false);
            Account = account;

            byte[] raw = MimeBuilder.Build(request, account.Email, account.DisplayName);
            var recipients = new List<string>();
            CollectRecipients(recipients, request.To);
            CollectRecipients(recipients, request.Cc);
            CollectRecipients(recipients, request.Bcc);
            if (recipients.Count == 0) throw new MailException("请至少填写一个有效的收件人地址。");

            using (var smtp = new SmtpClient(_transportFactory))
            {
                await smtp.SendAsync(account.ToSmtpOptions(), account.Email, recipients, raw, ct).ConfigureAwait(false);
            }

            var outcome = new SendOutcome { RawMessage = raw, SentCopySaved = false };
            MailFolder sent = Sent;
            if (sent == null)
            {
                outcome.SentCopyError = "未找到已发送文件夹";
                return outcome;
            }
            try
            {
                await ExecuteImapAsync<bool>(async delegate(ImapClient client)
                {
                    await client.AppendMessageAsync(sent.FullName, new[] { "\\Seen" }, DateTimeOffset.Now, raw, ct).ConfigureAwait(false);
                    return true;
                }, false, ct).ConfigureAwait(false);
                outcome.SentCopySaved = true;
            }
            catch (Exception ex)
            {
                // The mail has been sent already; a failed copy must not turn this into a send failure.
                outcome.SentCopyError = ex.Message;
            }
            return outcome;
        }

        /// <summary>Appends a draft (including Bcc header) to the Drafts folder.</summary>
        public Task SaveDraftAsync(ComposeRequest request, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException("request");
            MailAccount account = Account;
            if (account == null) throw new MailConnectionException("尚未登录邮箱账户。");
            MailFolder drafts = Drafts;
            if (drafts == null) throw new MailException("未找到草稿箱文件夹，无法保存草稿。");

            byte[] raw = MimeBuilder.Build(request, account.Email, account.DisplayName, true);
            return ExecuteImapAsync<bool>(async delegate(ImapClient client)
            {
                await client.AppendMessageAsync(drafts.FullName, new[] { "\\Draft" }, DateTimeOffset.Now, raw, ct).ConfigureAwait(false);
                return true;
            }, false, ct);
        }

        public void Dispose()
        {
            ResetClient();
            OAuthClient oauth = _oauth;
            _oauth = null;
            if (oauth != null)
            {
                try { oauth.Dispose(); } catch { }
            }
        }

        // ---------------------------------------------------------------------
        // Internals
        // ---------------------------------------------------------------------

        private OAuthClient GetOAuthClient()
        {
            if (_oauth == null) _oauth = new OAuthClient();
            return _oauth;
        }

        /// <summary>
        /// Returns a copy of the account with a usable access token. For OAuth accounts whose access
        /// token is missing or about to expire, the refresh token is exchanged for a new token and
        /// AccountUpdated is raised so the caller can persist it.
        /// </summary>
        private async Task<MailAccount> PrepareAccountAsync(MailAccount account, CancellationToken ct)
        {
            if (account == null) throw new MailConnectionException("尚未登录邮箱账户。");
            MailAccount copy = account.Clone();
            if (!copy.UsesOAuth) return copy;
            if (copy.HasUsableAccessToken) return copy;
            if (string.IsNullOrEmpty(copy.RefreshToken))
                throw new MailAuthenticationException("Outlook 登录令牌已过期，请重新授权。");

            OAuthTokenResult token = await GetOAuthClient().RefreshAsync(copy.ToOAuthConfig(), copy.RefreshToken, ct).ConfigureAwait(false);
            copy.AccessToken = token.AccessToken ?? string.Empty;
            if (!string.IsNullOrEmpty(token.RefreshToken)) copy.RefreshToken = token.RefreshToken;
            copy.TokenExpiresAtUtc = token.ExpiresAtUtc;

            Action<MailAccount> handler = AccountUpdated;
            if (handler != null) handler(copy.Clone());
            return copy;
        }

        private async Task<T> ExecuteImapAsync<T>(Func<ImapClient, Task<T>> operation, bool retryOnConnectionFailure, CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                int attempts = retryOnConnectionFailure ? 2 : 1;
                for (int attempt = 0; ; attempt++)
                {
                    ImapClient client = await EnsureConnectedAsync(ct).ConfigureAwait(false);
                    try
                    {
                        return await operation(client).ConfigureAwait(false);
                    }
                    catch (MailConnectionException)
                    {
                        ResetClient();
                        if (attempt + 1 >= attempts) throw;
                        // loop: reconnect and retry idempotent operations once
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<ImapClient> EnsureConnectedAsync(CancellationToken ct)
        {
            if (_imap != null && _imap.IsConnected) return _imap;
            if (Account == null) throw new MailConnectionException("尚未登录邮箱账户。");
            MailAccount account = await PrepareAccountAsync(Account, ct).ConfigureAwait(false);
            Account = account;

            ImapClient client = new ImapClient(_transportFactory);
            try
            {
                await client.ConnectAsync(account.ToImapOptions(), ct).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            ImapClient stale = _imap;
            _imap = client;
            if (stale != null)
            {
                try { stale.Dispose(); } catch { }
            }
            return client;
        }

        private void ResetClient()
        {
            ImapClient client = _imap;
            _imap = null;
            if (client != null)
            {
                try { client.Dispose(); } catch { }
            }
        }

        private void SetFolders(IList<MailFolder> folders)
        {
            Folders = folders ?? new List<MailFolder>();
            Inbox = FindKind(Folders, MailFolderKind.Inbox);
            Sent = FindKind(Folders, MailFolderKind.Sent);
            Drafts = FindKind(Folders, MailFolderKind.Drafts);
            Trash = FindKind(Folders, MailFolderKind.Trash);
            Junk = FindKind(Folders, MailFolderKind.Junk);
            Archive = FindKind(Folders, MailFolderKind.Archive);
        }

        private static MailFolder FindKind(IList<MailFolder> folders, MailFolderKind kind)
        {
            for (int i = 0; i < folders.Count; i++)
            {
                if (folders[i].Kind == kind) return folders[i];
            }
            return null;
        }

        private static void CollectRecipients(List<string> target, IList<MailAddressInfo> source)
        {
            if (source == null) return;
            for (int i = 0; i < source.Count; i++)
            {
                MailAddressInfo a = source[i];
                if (a == null) continue;
                string address = (a.Address ?? string.Empty).Trim();
                if (!TextUtil.IsValidEmailAddress(address)) continue;
                bool exists = false;
                for (int k = 0; k < target.Count; k++)
                {
                    if (string.Equals(target[k], address, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (!exists) target.Add(address);
            }
        }

        /// <summary>Maps IMAP LIST results to the sorted, localized folder list used by the UI.</summary>
        public static IList<MailFolder> BuildFolders(IList<ImapMailboxInfo> boxes)
        {
            var folders = new List<MailFolder>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (boxes != null)
            {
                for (int i = 0; i < boxes.Count; i++)
                {
                    ImapMailboxInfo info = boxes[i];
                    if (info == null || !info.IsSelectable || string.IsNullOrEmpty(info.EncodedName)) continue;
                    if (!seenNames.Add(info.EncodedName)) continue;
                    folders.Add(new MailFolder
                    {
                        FullName = info.EncodedName,
                        DisplayName = DisplayNameFor(info),
                        Kind = info.Kind
                    });
                }
            }

            bool hasInbox = false;
            for (int i = 0; i < folders.Count; i++)
            {
                if (folders[i].Kind == MailFolderKind.Inbox) { hasInbox = true; break; }
            }
            if (!hasInbox)
                folders.Insert(0, new MailFolder { FullName = "INBOX", DisplayName = "收件箱", Kind = MailFolderKind.Inbox });

            folders.Sort(CompareFolders);
            return folders;
        }

        private static int CompareFolders(MailFolder a, MailFolder b)
        {
            int ra = Rank(a.Kind);
            int rb = Rank(b.Kind);
            if (ra != rb) return ra.CompareTo(rb);
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        }

        private static int Rank(MailFolderKind kind)
        {
            switch (kind)
            {
                case MailFolderKind.Inbox: return 0;
                case MailFolderKind.Sent: return 1;
                case MailFolderKind.Drafts: return 2;
                case MailFolderKind.Archive: return 3;
                case MailFolderKind.Junk: return 4;
                case MailFolderKind.Trash: return 5;
                default: return 6;
            }
        }

        private static string DisplayNameFor(ImapMailboxInfo info)
        {
            switch (info.Kind)
            {
                case MailFolderKind.Inbox: return "收件箱";
                case MailFolderKind.Sent: return "已发送";
                case MailFolderKind.Drafts: return "草稿箱";
                case MailFolderKind.Trash: return "已删除";
                case MailFolderKind.Junk: return "垃圾邮件";
                case MailFolderKind.Archive: return "归档";
                default: return string.IsNullOrEmpty(info.Name) ? info.EncodedName : info.Name;
            }
        }
    }
}
