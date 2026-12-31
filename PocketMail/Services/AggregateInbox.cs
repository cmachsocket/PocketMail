using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    public sealed class AggregatedMessage
    {
        public MailAccount Account { get; set; }
        public MailFolder Folder { get; set; }
        public MailSummary Summary { get; set; }
    }

    public sealed class AggregateAccountError
    {
        public MailAccount Account { get; set; }
        public string Error { get; set; }
    }

    public sealed class AggregatePage
    {
        public IList<AggregatedMessage> Messages { get; set; }
        public bool HasMore { get; set; }
        public IList<AggregateAccountError> Errors { get; set; }

        public AggregatePage()
        {
            Messages = new List<AggregatedMessage>();
            Errors = new List<AggregateAccountError>();
        }
    }

    /// <summary>
    /// Builds the unified inbox view from several logged-in MailSession objects: newest first, merged
    /// across all accounts, optionally including each account's Junk folder. A failure in one account
    /// does not prevent the other accounts from being shown (it is reported in AggregatePage.Errors).
    /// </summary>
    public static class AggregateInboxService
    {
        public static async Task<AggregatePage> LoadAsync(IList<MailSession> sessions, bool includeJunk, int offset, int count, CancellationToken ct)
        {
            if (offset < 0) offset = 0;
            if (count <= 0) count = 25;
            int fetchCount = offset + count;

            var merged = new List<AggregatedMessage>();
            var errors = new List<AggregateAccountError>();
            bool anySourceHasMore = false;

            if (sessions != null)
            {
                for (int s = 0; s < sessions.Count; s++)
                {
                    ct.ThrowIfCancellationRequested();
                    MailSession session = sessions[s];
                    if (session == null || session.Account == null) continue;

                    MailAccount account = session.Account;
                    var sources = new List<MailFolder>();
                    if (session.Inbox != null) sources.Add(session.Inbox);
                    if (includeJunk && session.Junk != null)
                    {
                        bool duplicate = false;
                        for (int i = 0; i < sources.Count; i++)
                        {
                            if (string.Equals(sources[i].FullName, session.Junk.FullName, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                        }
                        if (!duplicate) sources.Add(session.Junk);
                    }

                    string accountError = null;
                    for (int f = 0; f < sources.Count; f++)
                    {
                        MailFolder folder = sources[f];
                        try
                        {
                            MailPage page = await session.LoadMessagesAsync(folder, 0, fetchCount, ct).ConfigureAwait(false);
                            if (page == null) continue;
                            if (page.HasMore) anySourceHasMore = true;
                            if (page.Messages != null)
                            {
                                for (int m = 0; m < page.Messages.Count; m++)
                                {
                                    MailSummary summary = page.Messages[m];
                                    if (summary == null) continue;
                                    merged.Add(new AggregatedMessage { Account = account, Folder = folder, Summary = summary });
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            if (ct.IsCancellationRequested) throw;
                            accountError = AppendError(accountError, "读取邮件超时");
                        }
                        catch (Exception ex)
                        {
                            accountError = AppendError(accountError, ex.Message);
                        }
                    }
                    if (accountError != null)
                    {
                        errors.Add(new AggregateAccountError { Account = account, Error = accountError });
                    }
                }
            }

            // Stable deterministic order: newest first, then account, folder and UID.
            var sorted = new List<AggregatedMessage>(merged);
            sorted.Sort(CompareAggregated);

            // Drop duplicates (same account + folder + uid) while keeping deterministic order.
            var unique = new List<AggregatedMessage>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < sorted.Count; i++)
            {
                AggregatedMessage item = sorted[i];
                string key = (item.Account != null ? item.Account.Email : string.Empty) + "\u0001" +
                             (item.Folder != null ? item.Folder.FullName : string.Empty) + "\u0001" +
                             (item.Summary != null ? item.Summary.Uid.ToString() : string.Empty);
                if (seen.Add(key)) unique.Add(item);
            }

            var result = new AggregatePage();
            result.Errors = errors;
            result.HasMore = anySourceHasMore || unique.Count > fetchCount;
            for (int i = offset; i < unique.Count && result.Messages.Count < count; i++)
            {
                result.Messages.Add(unique[i]);
            }
            return result;
        }

        private static string AppendError(string current, string message)
        {
            if (string.IsNullOrEmpty(current)) return message ?? string.Empty;
            return current + "；" + (message ?? string.Empty);
        }

        private static int CompareAggregated(AggregatedMessage a, AggregatedMessage b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return 1;
            if (b == null) return -1;

            DateTimeOffset da = a.Summary != null ? a.Summary.Date : DateTimeOffset.MinValue;
            DateTimeOffset db = b.Summary != null ? b.Summary.Date : DateTimeOffset.MinValue;
            int c = db.CompareTo(da);
            if (c != 0) return c;

            string ea = a.Account != null ? (a.Account.Email ?? string.Empty) : string.Empty;
            string eb = b.Account != null ? (b.Account.Email ?? string.Empty) : string.Empty;
            c = string.Compare(ea, eb, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;

            string fa = a.Folder != null ? (a.Folder.FullName ?? string.Empty) : string.Empty;
            string fb = b.Folder != null ? (b.Folder.FullName ?? string.Empty) : string.Empty;
            c = string.Compare(fa, fb, StringComparison.Ordinal);
            if (c != 0) return c;

            uint ua = a.Summary != null ? a.Summary.Uid : 0;
            uint ub = b.Summary != null ? b.Summary.Uid : 0;
            return ub.CompareTo(ua);
        }
    }
}
