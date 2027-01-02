using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;

namespace PocketMail.Services
{
    /// <summary>
    /// Discovers .ics/.vcf files on a WebDAV server, parses them and passes the result to platform
    /// writers that store events in the system calendar and contacts in a system contact list.
    /// </summary>
    public sealed class WebDavImportService : IDisposable
    {
        private readonly WebDavClient _client;
        private readonly bool _ownsClient;
        private readonly ISystemCalendarWriter _calendarWriter;
        private readonly ISystemContactWriter _contactWriter;

        public WebDavImportService(string userName, string password, ISystemCalendarWriter calendarWriter, ISystemContactWriter contactWriter)
            : this(new WebDavClient(userName, password), true, calendarWriter, contactWriter)
        {
        }

        public WebDavImportService(WebDavClient client, ISystemCalendarWriter calendarWriter, ISystemContactWriter contactWriter)
            : this(client, false, calendarWriter, contactWriter)
        {
        }

        private WebDavImportService(WebDavClient client, bool ownsClient, ISystemCalendarWriter calendarWriter, ISystemContactWriter contactWriter)
        {
            if (client == null) throw new ArgumentNullException("client");
            _client = client;
            _ownsClient = ownsClient;
            _calendarWriter = calendarWriter;
            _contactWriter = contactWriter;
        }

        public async Task<ImportSummary> ImportAsync(WebDavImportRequest request, IProgress<ImportProgress> progress, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (!request.ImportCalendar && !request.ImportContacts)
                throw new InvalidOperationException("请至少选择导入日历或联系人。");

            string calendarRoot = FirstNonEmpty(request.CalendarUrl, request.ServerUrl);
            string contactsRoot = FirstNonEmpty(request.ContactsUrl, request.ServerUrl);
            if (request.ImportCalendar && calendarRoot.Length == 0)
                throw new InvalidOperationException("请填写 WebDAV 服务器地址（或日历目录地址）。");
            if (request.ImportContacts && contactsRoot.Length == 0)
                throw new InvalidOperationException("请填写 WebDAV 服务器地址（或联系人目录地址）。");
            if (request.ImportCalendar && _calendarWriter == null)
                throw new InvalidOperationException("未配置系统日历写入组件。");
            if (request.ImportContacts && _contactWriter == null)
                throw new InvalidOperationException("未配置系统联系人写入组件。");

            string calendarName = string.IsNullOrWhiteSpace(request.CalendarName) ? "轻邮导入" : request.CalendarName.Trim();
            string contactListName = string.IsNullOrWhiteSpace(request.ContactListName) ? "轻邮导入" : request.ContactListName.Trim();
            int maxResources = request.MaxResources > 0 ? request.MaxResources : WebDavClient.DefaultMaxResources;
            int maxFileBytes = request.MaxFileBytes > 0 ? request.MaxFileBytes : 5 * 1024 * 1024;
            var summary = new ImportSummary();
            var discoveryCache = new Dictionary<string, List<WebDavResource>>(StringComparer.OrdinalIgnoreCase);

            // -----------------------------------------------------------------
            // Discovery
            // -----------------------------------------------------------------
            Report(progress, ImportPhase.Discovering, "正在连接 WebDAV 服务器并查找文件…", 0, 0);
            List<WebDavResource> calendarCandidates = new List<WebDavResource>();
            List<WebDavResource> contactCandidates = new List<WebDavResource>();

            if (request.ImportCalendar)
            {
                List<WebDavResource> resources = await GetResourcesAsync(calendarRoot, maxResources, discoveryCache, summary, ct).ConfigureAwait(false);
                bool direct = IsDirectFile(calendarRoot, ".ics");
                for (int i = 0; i < resources.Count; i++)
                {
                    if (direct || IsCalendarFile(resources[i])) calendarCandidates.Add(resources[i]);
                }
                if (calendarCandidates.Count == 0)
                    summary.Warnings.Add("未在 " + calendarRoot + " 找到 .ics 日历文件。");
            }
            if (request.ImportContacts)
            {
                List<WebDavResource> resources = await GetResourcesAsync(contactsRoot, maxResources, discoveryCache, summary, ct).ConfigureAwait(false);
                bool direct = IsDirectFile(contactsRoot, ".vcf");
                for (int i = 0; i < resources.Count; i++)
                {
                    if (direct || IsContactFile(resources[i])) contactCandidates.Add(resources[i]);
                }
                if (contactCandidates.Count == 0)
                    summary.Warnings.Add("未在 " + contactsRoot + " 找到 .vcf 联系人文件。");
            }

            // De-duplicate by absolute URL and count files.
            var downloadList = new List<DownloadItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddDownloadItems(downloadList, seen, calendarCandidates, true);
            AddDownloadItems(downloadList, seen, contactCandidates, false);
            summary.FilesFound = downloadList.Count;
            if (calendarCandidates.Count > 0 || contactCandidates.Count > 0)
            {
                // FilesFound counts unique files; CalendarFiles/ContactFiles are set after parsing below.
            }

            // -----------------------------------------------------------------
            // Download + parse
            // -----------------------------------------------------------------
            var eventMap = new Dictionary<string, CalendarEvent>(StringComparer.Ordinal);
            var contactMap = new Dictionary<string, ContactCard>(StringComparer.Ordinal);

            for (int i = 0; i < downloadList.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                DownloadItem item = downloadList[i];
                string displayName = string.IsNullOrWhiteSpace(item.Resource.DisplayName)
                    ? WebDavClient.GetLastPathSegment(new Uri(item.Resource.Href))
                    : item.Resource.DisplayName;

                Report(progress, ImportPhase.Downloading,
                    "正在下载 (" + (i + 1).ToString() + "/" + downloadList.Count.ToString() + ")：" + displayName, i, downloadList.Count);

                byte[] data;
                try
                {
                    data = await _client.DownloadBytesAsync(item.Resource.Href, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.FilesFailed++;
                    summary.Errors.Add("下载失败：" + displayName + "：" + ex.Message);
                    continue;
                }

                if (data.Length > maxFileBytes)
                {
                    summary.FilesFailed++;
                    summary.Errors.Add("文件过大，已跳过：" + displayName);
                    continue;
                }

                Report(progress, ImportPhase.Parsing, "正在解析：" + displayName, i, downloadList.Count);
                string text = DecodeText(data, item.Resource.ContentType);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                try
                {
                    if (item.IsCalendar)
                    {
                        List<CalendarEvent> events = IcsParser.Parse(text);
                        summary.CalendarFiles++;
                        if (events.Count == 0)
                        {
                            summary.Warnings.Add("未解析到日程：" + displayName);
                        }
                        else
                        {
                            for (int k = 0; k < events.Count; k++)
                            {
                                CalendarEvent ev = events[k];
                                string key = ImportIdentity.CalendarKey(ev);
                                if (key.Length == 0) continue;
                                if (eventMap.ContainsKey(key)) summary.EventsSkipped++;
                                eventMap[key] = ev;
                            }
                        }
                    }
                    else
                    {
                        List<ContactCard> contacts = VCardParser.Parse(text);
                        summary.ContactFiles++;
                        if (contacts.Count == 0)
                        {
                            summary.Warnings.Add("未解析到联系人：" + displayName);
                        }
                        else
                        {
                            for (int k = 0; k < contacts.Count; k++)
                            {
                                ContactCard card = contacts[k];
                                string key = ImportIdentity.ContactKey(card);
                                if (key.Length == 0) continue;
                                if (contactMap.ContainsKey(key)) summary.ContactsSkipped++;
                                contactMap[key] = card;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.FilesFailed++;
                    summary.Errors.Add("解析失败：" + displayName + "：" + ex.Message);
                    continue;
                }
                summary.FilesProcessed++;
            }

            summary.EventsFound = eventMap.Count;
            summary.ContactsFound = contactMap.Count;

            // -----------------------------------------------------------------
            // Write to system stores
            // -----------------------------------------------------------------
            ct.ThrowIfCancellationRequested();
            if (request.ImportCalendar && eventMap.Count > 0)
            {
                Report(progress, ImportPhase.WritingCalendar,
                    "正在写入系统日历（" + eventMap.Count.ToString() + " 个日程）…", 0, eventMap.Count);
                try
                {
                    SystemWriteResult writeResult = await _calendarWriter.ImportAsync(
                        new List<CalendarEvent>(eventMap.Values), calendarName, ct).ConfigureAwait(false);
                    ApplyWriteResult(writeResult, summary, true, "日历");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.EventsFailed += eventMap.Count;
                    summary.Errors.Add("写入系统日历失败：" + ex.Message);
                }
            }

            ct.ThrowIfCancellationRequested();
            if (request.ImportContacts && contactMap.Count > 0)
            {
                Report(progress, ImportPhase.WritingContacts,
                    "正在写入系统联系人（" + contactMap.Count.ToString() + " 位联系人）…", 0, contactMap.Count);
                try
                {
                    SystemWriteResult writeResult = await _contactWriter.ImportAsync(
                        new List<ContactCard>(contactMap.Values), contactListName, ct).ConfigureAwait(false);
                    ApplyWriteResult(writeResult, summary, false, "联系人");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.ContactsFailed += contactMap.Count;
                    summary.Errors.Add("写入系统联系人失败：" + ex.Message);
                }
            }

            string done = "导入完成：日程 " + (summary.EventsImported + summary.EventsUpdated).ToString() +
                          " 个，联系人 " + (summary.ContactsImported + summary.ContactsUpdated).ToString() + " 位。";
            Report(progress, ImportPhase.Completed, done, 1, 1);
            return summary;
        }

        public void Dispose()
        {
            if (_ownsClient) _client.Dispose();
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private async Task<List<WebDavResource>> GetResourcesAsync(string rootUrl, int maxResources,
            Dictionary<string, List<WebDavResource>> cache, ImportSummary summary, CancellationToken ct)
        {
            string root = (rootUrl ?? string.Empty).Trim();
            if (root.Length == 0) return new List<WebDavResource>();
            string cacheKey = root.TrimEnd('/');
            List<WebDavResource> cached;
            if (cache.TryGetValue(cacheKey, out cached)) return cached;

            List<WebDavResource> result;
            if (IsDirectFile(root, ".ics") || IsDirectFile(root, ".vcf"))
            {
                Uri uri = new Uri(root);
                result = new List<WebDavResource>();
                result.Add(new WebDavResource
                {
                    Href = uri.AbsoluteUri,
                    DisplayName = WebDavClient.GetLastPathSegment(uri),
                    ContentType = IsDirectFile(root, ".ics") ? "text/calendar" : "text/vcard"
                });
            }
            else
            {
                IList<WebDavResource> listed = await _client.ListRecursiveAsync(root, maxResources, ct).ConfigureAwait(false);
                result = new List<WebDavResource>(listed);
                if (result.Count >= maxResources)
                    summary.Warnings.Add("已达到单次导入的最大文件数量限制（" + maxResources.ToString() + "），部分文件未处理。");
            }
            cache[cacheKey] = result;
            return result;
        }

        private static void AddDownloadItems(List<DownloadItem> list, HashSet<string> seen, List<WebDavResource> resources, bool isCalendar)
        {
            for (int i = 0; i < resources.Count; i++)
            {
                WebDavResource resource = resources[i];
                if (resource == null || string.IsNullOrEmpty(resource.Href)) continue;
                if (!seen.Add(resource.Href)) continue;
                list.Add(new DownloadItem { Resource = resource, IsCalendar = isCalendar });
            }
        }

        private static bool IsDirectFile(string url, string extension)
        {
            Uri uri;
            if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out uri)) return false;
            return uri.AbsolutePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCalendarFile(WebDavResource resource)
        {
            if (resource == null || resource.IsCollection) return false;
            if (!string.IsNullOrEmpty(resource.ContentType) &&
                resource.ContentType.IndexOf("text/calendar", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            Uri uri;
            return Uri.TryCreate(resource.Href, UriKind.Absolute, out uri) &&
                   uri.AbsolutePath.EndsWith(".ics", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsContactFile(WebDavResource resource)
        {
            if (resource == null || resource.IsCollection) return false;
            if (!string.IsNullOrEmpty(resource.ContentType) &&
                (resource.ContentType.IndexOf("text/vcard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 resource.ContentType.IndexOf("text/x-vcard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 resource.ContentType.IndexOf("text/directory", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            Uri uri;
            return Uri.TryCreate(resource.Href, UriKind.Absolute, out uri) &&
                   uri.AbsolutePath.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase);
        }

        private static string DecodeText(byte[] data, string contentType)
        {
            if (data == null || data.Length == 0) return string.Empty;
            string charset = ExtractCharset(contentType);
            return TextUtil.DecodeText(data, charset);
        }

        private static string ExtractCharset(string contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return null;
            string[] parts = contentType.Split(';');
            for (int i = 1; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.StartsWith("charset=", StringComparison.OrdinalIgnoreCase))
                {
                    string value = part.Substring(8).Trim().Trim('"', '\'');
                    return value.Length > 0 ? value : null;
                }
            }
            return null;
        }

        private static void ApplyWriteResult(SystemWriteResult source, ImportSummary summary, bool calendar, string label)
        {
            if (source == null)
            {
                if (calendar) summary.EventsFailed += summary.EventsFound;
                else summary.ContactsFailed += summary.ContactsFound;
                summary.Errors.Add("写入系统" + label + "失败：未返回结果。");
                return;
            }
            if (calendar)
            {
                summary.EventsImported += source.Imported;
                summary.EventsUpdated += source.Updated;
                summary.EventsSkipped += source.Skipped;
                summary.EventsFailed += source.Failed;
            }
            else
            {
                summary.ContactsImported += source.Imported;
                summary.ContactsUpdated += source.Updated;
                summary.ContactsSkipped += source.Skipped;
                summary.ContactsFailed += source.Failed;
            }
            if (source.Errors != null)
            {
                for (int i = 0; i < source.Errors.Count; i++)
                {
                    string error = source.Errors[i];
                    if (!string.IsNullOrWhiteSpace(error))
                        summary.Errors.Add("写入系统" + label + "失败：" + error);
                }
            }
        }

        private static void Report(IProgress<ImportProgress> progress, ImportPhase phase, string message, int current, int total)
        {
            if (progress == null) return;
            progress.Report(new ImportProgress { Phase = phase, Message = message, Current = current, Total = total });
        }

        private static string FirstNonEmpty(string first, string second)
        {
            if (!string.IsNullOrWhiteSpace(first)) return first.Trim();
            if (!string.IsNullOrWhiteSpace(second)) return second.Trim();
            return string.Empty;
        }

        private sealed class DownloadItem
        {
            public WebDavResource Resource { get; set; }
            public bool IsCalendar { get; set; }
        }
    }
}
