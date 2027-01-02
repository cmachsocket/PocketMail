using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace PocketMail.Protocol
{
    public enum WebDavErrorKind
    {
        Authentication,
        NotFound,
        Forbidden,
        MethodNotAllowed,
        Http,
        Protocol
    }

    /// <summary>Error returned by a WebDAV server or by parsing its response.</summary>
    public sealed class WebDavException : Exception
    {
        public WebDavErrorKind Kind { get; private set; }
        public int StatusCode { get; private set; }

        public WebDavException(WebDavErrorKind kind, int statusCode, string message) : base(message)
        {
            Kind = kind;
            StatusCode = statusCode;
        }

        public WebDavException(WebDavErrorKind kind, int statusCode, string message, Exception inner) : base(message, inner)
        {
            Kind = kind;
            StatusCode = statusCode;
        }
    }

    public sealed class WebDavResource
    {
        public string Href { get; set; }
        public string DisplayName { get; set; }
        public string ContentType { get; set; }
        public long ContentLength { get; set; }
        public bool IsCollection { get; set; }
        public DateTimeOffset? LastModified { get; set; }
    }

    /// <summary>
    /// Minimal WebDAV client (RFC 4918): PROPFIND Depth: 1 listing, recursive traversal and GET downloads.
    /// Uses HTTP Basic auth and follows redirects while keeping the WebDAV method and Authorization header.
    /// Pure .NET code so it can be linked into the desktop test harness.
    /// </summary>
    public sealed class WebDavClient : IDisposable
    {
        public const int DefaultMaxResources = 2000;
        private const int MaxRedirects = 5;
        private const int MaxCollectionDepth = 8;

        private const string PropfindBody =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<d:propfind xmlns:d=\"DAV:\"><d:prop>" +
            "<d:resourcetype/><d:getcontenttype/><d:getcontentlength/><d:getlastmodified/><d:displayname/>" +
            "</d:prop></d:propfind>";

        private readonly HttpClient _http;
        private readonly string _authorization;
        private bool _disposed;

        public string UserName { get; private set; }

        public WebDavClient(string userName, string password) : this(null, userName, password)
        {
        }

        public WebDavClient(HttpMessageHandler handler, string userName, string password)
        {
            UserName = userName ?? string.Empty;
            _authorization = BuildBasicAuthorization(userName, password);
            if (handler == null)
            {
                var defaultHandler = new HttpClientHandler();
                defaultHandler.AllowAutoRedirect = false;
                _http = new HttpClient(defaultHandler, true);
            }
            else
            {
                _http = new HttpClient(handler, true);
            }
            _http.Timeout = TimeSpan.FromSeconds(45);
        }

        private static string BuildBasicAuthorization(string userName, string password)
        {
            if (string.IsNullOrEmpty(userName)) return null;
            string raw = (userName ?? string.Empty) + ":" + (password ?? string.Empty);
            return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
        }

        // ---------------------------------------------------------------------
        // Public operations
        // ---------------------------------------------------------------------

        /// <summary>Sends a Depth: 1 PROPFIND request and parses the 207 Multi-Status response.</summary>
        public async Task<IList<WebDavResource>> ListAsync(string url, CancellationToken ct)
        {
            Uri uri = ParseHttpUri(url);
            using (HttpResponseMessage response = await SendAsync(new HttpMethod("PROPFIND"), uri, delegate
            {
                return new StringContent(PropfindBody, Encoding.UTF8, "application/xml");
            }, "Depth", "1", ct).ConfigureAwait(false))
            {
                await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
                if ((int)response.StatusCode != 207)
                {
                    throw new WebDavException(WebDavErrorKind.Protocol, (int)response.StatusCode,
                        "WebDAV 服务器未返回 207 Multi-Status（实际状态码 " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + "）。");
                }
                string xml = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                Uri baseUri = uri;
                if (response.RequestMessage != null && response.RequestMessage.RequestUri != null)
                    baseUri = response.RequestMessage.RequestUri;
                return ParseMultiStatus(xml, baseUri);
            }
        }

        /// <summary>
        /// Recursively traverses WebDAV collections (Depth: 1 per request) and returns non-collection resources.
        /// Bounded by maxResources and MaxCollectionDepth to stay safe on huge servers.
        /// </summary>
        public async Task<IList<WebDavResource>> ListRecursiveAsync(string url, int maxResources, CancellationToken ct)
        {
            if (maxResources <= 0) maxResources = DefaultMaxResources;
            var results = new List<WebDavResource>();
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedCollections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<CollectionWalkItem>();
            Uri root = ParseHttpUri(url);
            queue.Enqueue(new CollectionWalkItem { Uri = root, Depth = 0 });

            while (queue.Count > 0 && results.Count < maxResources)
            {
                ct.ThrowIfCancellationRequested();
                CollectionWalkItem current = queue.Dequeue();
                string key = current.Uri.AbsoluteUri.TrimEnd('/');
                if (!visitedCollections.Add(key)) continue;

                IList<WebDavResource> resources;
                try
                {
                    resources = await ListAsync(current.Uri.AbsoluteUri, ct).ConfigureAwait(false);
                }
                catch (WebDavException)
                {
                    // A failed nested collection should not abort the whole import if we already have files.
                    if (current.Depth == 0) throw;
                    continue;
                }

                for (int i = 0; i < resources.Count && results.Count < maxResources; i++)
                {
                    WebDavResource resource = resources[i];
                    if (string.IsNullOrEmpty(resource.Href)) continue;
                    Uri resourceUri;
                    if (!Uri.TryCreate(resource.Href, UriKind.Absolute, out resourceUri)) continue;
                    if (!string.Equals(resourceUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(resourceUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (resource.IsCollection)
                    {
                        if (current.Depth < MaxCollectionDepth)
                        {
                            string childKey = resourceUri.AbsoluteUri.TrimEnd('/');
                            if (!visitedCollections.Contains(childKey))
                            {
                                queue.Enqueue(new CollectionWalkItem { Uri = resourceUri, Depth = current.Depth + 1 });
                            }
                        }
                    }
                    else if (seenFiles.Add(resourceUri.AbsoluteUri))
                    {
                        resource.Href = resourceUri.AbsoluteUri;
                        results.Add(resource);
                    }
                }
            }
            return results;
        }

        /// <summary>Downloads a resource with GET (following redirects).</summary>
        public async Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct)
        {
            Uri uri = ParseHttpUri(url);
            using (HttpResponseMessage response = await SendAsync(HttpMethod.Get, uri, null, null, null, ct).ConfigureAwait(false))
            {
                await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _http.Dispose(); } catch { }
        }

        // ---------------------------------------------------------------------
        // HTTP plumbing
        // ---------------------------------------------------------------------

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, Func<HttpContent> contentFactory,
            string headerName, string headerValue, CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException("WebDavClient");
            Uri current = uri;
            for (int redirect = 0; redirect <= MaxRedirects; redirect++)
            {
                ct.ThrowIfCancellationRequested();
                HttpRequestMessage request = new HttpRequestMessage(method, current);
                try
                {
                    if (!string.IsNullOrEmpty(_authorization))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _authorization.Substring(6));
                    if (!string.IsNullOrEmpty(headerName)) request.Headers.TryAddWithoutValidation(headerName, headerValue);
                    HttpContent content = contentFactory != null ? contentFactory() : null;
                    if (content != null) request.Content = content;

                    HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                    if (IsRedirect(response.StatusCode) && response.Headers.Location != null)
                    {
                        Uri next = response.Headers.Location.IsAbsoluteUri
                            ? response.Headers.Location
                            : new Uri(current, response.Headers.Location);
                        response.Dispose();
                        current = next;
                        continue;
                    }
                    return response;
                }
                finally
                {
                    request.Dispose();
                }
            }
            throw new WebDavException(WebDavErrorKind.Http, 0, "WebDAV 请求重定向次数过多。");
        }

        private static bool IsRedirect(HttpStatusCode status)
        {
            int code = (int)status;
            return code == 301 || code == 302 || code == 303 || code == 307 || code == 308;
        }

        private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (response.IsSuccessStatusCode) return;
            int status = (int)response.StatusCode;
            string body = string.Empty;
            try { body = await response.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
            if (body != null && body.Length > 300) body = body.Substring(0, 300);
            string detail = string.IsNullOrWhiteSpace(body) ? string.Empty : (" " + body.Trim());

            if (status == 401)
                throw new WebDavException(WebDavErrorKind.Authentication, status, "WebDAV 认证失败（401），请检查用户名和密码。" + detail);
            if (status == 403)
                throw new WebDavException(WebDavErrorKind.Forbidden, status, "WebDAV 服务器拒绝访问（403）。" + detail);
            if (status == 404)
                throw new WebDavException(WebDavErrorKind.NotFound, status, "WebDAV 地址不存在（404），请检查服务器地址。" + detail);
            if (status == 405)
                throw new WebDavException(WebDavErrorKind.MethodNotAllowed, status, "WebDAV 服务器不支持 PROPFIND 请求（405），请确认地址是 WebDAV 目录。" + detail);
            throw new WebDavException(WebDavErrorKind.Http, status,
                "WebDAV 服务器返回 HTTP " + status.ToString(CultureInfo.InvariantCulture) + "。" + detail);
        }

        private static Uri ParseHttpUri(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("WebDAV 地址不能为空。", "url");
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                throw new ArgumentException("WebDAV 地址格式不正确。", "url");
            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("WebDAV 地址必须以 http:// 或 https:// 开头。", "url");
            return uri;
        }

        // ---------------------------------------------------------------------
        // Multi-Status parsing
        // ---------------------------------------------------------------------

        /// <summary>Parses a WebDAV 207 Multi-Status XML document, resolving relative hrefs against baseUri.</summary>
        public static IList<WebDavResource> ParseMultiStatus(string xml, Uri baseUri)
        {
            var result = new List<WebDavResource>();
            if (string.IsNullOrWhiteSpace(xml)) return result;
            XDocument document;
            try
            {
                document = XDocument.Parse(xml);
            }
            catch (Exception ex)
            {
                throw new WebDavException(WebDavErrorKind.Protocol, 207, "WebDAV 响应不是有效的 XML：" + ex.Message, ex);
            }

            foreach (XElement responseElement in document.Descendants().Where(delegate(XElement e) { return e.Name.LocalName == "response"; }))
            {
                WebDavResource resource = ParseResponseElement(responseElement, baseUri);
                if (resource != null) result.Add(resource);
            }
            return result;
        }

        private static WebDavResource ParseResponseElement(XElement responseElement, Uri baseUri)
        {
            string href = null;
            foreach (XElement child in responseElement.Elements())
            {
                if (child.Name.LocalName == "href") { href = child.Value.Trim(); break; }
            }
            if (string.IsNullOrEmpty(href)) return null;

            Uri resolved;
            if (!Uri.TryCreate(href, UriKind.Absolute, out resolved))
            {
                if (!Uri.TryCreate(baseUri, href, out resolved)) return null;
            }

            var resource = new WebDavResource();
            resource.Href = resolved.AbsoluteUri;
            resource.DisplayName = string.Empty;
            resource.ContentType = string.Empty;

            XElement prop = null;
            bool hadPropstat = false;
            foreach (XElement propstat in responseElement.Elements())
            {
                if (propstat.Name.LocalName != "propstat") continue;
                hadPropstat = true;
                string status = null;
                XElement candidateProp = null;
                foreach (XElement child in propstat.Elements())
                {
                    if (child.Name.LocalName == "status") status = child.Value;
                    else if (child.Name.LocalName == "prop") candidateProp = child;
                }
                if (candidateProp == null) continue;
                if (!string.IsNullOrEmpty(status) && !Is2xxStatusLine(status)) continue;
                prop = candidateProp;
                break;
            }
            if (prop == null)
            {
                if (hadPropstat) return null; // response only carried failed propstat entries (e.g. 404)
                foreach (XElement child in responseElement.Elements())
                {
                    if (child.Name.LocalName == "prop") { prop = child; break; }
                }
            }

            if (prop != null)
            {
                foreach (XElement p in prop.Elements())
                {
                    string name = p.Name.LocalName;
                    if (name == "resourcetype")
                    {
                        bool collection = p.Elements().Any(delegate(XElement e) { return e.Name.LocalName == "collection"; });
                        resource.IsCollection = collection;
                    }
                    else if (name == "getcontenttype")
                    {
                        resource.ContentType = (p.Value ?? string.Empty).Trim();
                    }
                    else if (name == "getcontentlength")
                    {
                        long length;
                        if (long.TryParse((p.Value ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out length))
                            resource.ContentLength = length;
                    }
                    else if (name == "displayname")
                    {
                        resource.DisplayName = UnescapeXmlText((p.Value ?? string.Empty).Trim());
                    }
                    else if (name == "getlastmodified")
                    {
                        DateTimeOffset modified;
                        if (DateTimeOffset.TryParse((p.Value ?? string.Empty).Trim(), CultureInfo.InvariantCulture,
                            DateTimeStyles.AllowWhiteSpaces, out modified))
                            resource.LastModified = modified;
                    }
                }
            }

            if (string.IsNullOrEmpty(resource.DisplayName))
                resource.DisplayName = GetLastPathSegment(resolved);
            return resource;
        }

        private static string UnescapeXmlText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            // XDocument already decodes XML entities; this is here in case servers double-escape common entities.
            return text.Replace("&amp;", "&");
        }

        private static bool Is2xxStatusLine(string statusLine)
        {
            if (string.IsNullOrEmpty(statusLine)) return false;
            string[] parts = statusLine.Trim().Split(' ');
            if (parts.Length < 2) return false;
            int code;
            return int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out code) && code >= 200 && code < 300;
        }

        public static string GetLastPathSegment(Uri uri)
        {
            if (uri == null) return string.Empty;
            string path = uri.AbsolutePath ?? string.Empty;
            while (path.Length > 1 && path[path.Length - 1] == '/') path = path.Substring(0, path.Length - 1);
            int slash = path.LastIndexOf('/');
            string segment = slash >= 0 ? path.Substring(slash + 1) : path;
            try { return Uri.UnescapeDataString(segment); }
            catch { return segment; }
        }

        private sealed class CollectionWalkItem
        {
            public Uri Uri { get; set; }
            public int Depth { get; set; }
        }
    }
}
