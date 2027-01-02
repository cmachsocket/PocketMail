using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMail.Tests
{
    /// <summary>
    /// Minimal in-process WebDAV server (HTTP/1.1 over loopback) for integration tests:
    /// PROPFIND Depth 0/1 with 207 Multi-Status, GET, Basic auth, redirects and request recording.
    /// </summary>
    public sealed class FakeWebDavServer : IDisposable
    {
        public sealed class ServerOptions
        {
            public string UserName = "davuser";
            public string Password = "davpass";
            public bool RequireAuth = true;
        }

        public sealed class WebDavFile
        {
            public string Path { get; set; }
            public byte[] Content { get; set; }
            public string ContentType { get; set; }
        }

        public sealed class RecordedRequest
        {
            public string Method { get; set; }
            public string Target { get; set; }
            public string Path { get; set; }
            public string Depth { get; set; }
            public string Authorization { get; set; }
        }

        private readonly ServerOptions _options;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Task _acceptTask;
        private readonly object _sync = new object();
        private readonly Dictionary<string, WebDavFile> _files = new Dictionary<string, WebDavFile>(StringComparer.Ordinal);
        private readonly HashSet<string> _collections = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _redirects = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _redirectStatus = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<RecordedRequest> _requests = new List<RecordedRequest>();
        private bool _disposed;

        public int Port { get; private set; }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port.ToString(); } }

        public FakeWebDavServer(ServerOptions options) : this(options, 0)
        {
        }

        public FakeWebDavServer(ServerOptions options, int port)
        {
            _options = options ?? new ServerOptions();
            _collections.Add("/");
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = AcceptLoopAsync();
        }

        // ---------------------------------------------------------------------
        // Content setup
        // ---------------------------------------------------------------------

        public void AddFile(string path, string text, string contentType)
        {
            AddFileBytes(path, Encoding.UTF8.GetBytes(text ?? string.Empty), contentType);
        }

        public void AddFileBytes(string path, byte[] content, string contentType)
        {
            string normalized = NormalizePath(path);
            string parent = ParentPath(normalized);
            lock (_sync)
            {
                AddCollectionWithParents(parent);
                if (string.IsNullOrEmpty(contentType))
                {
                    if (normalized.EndsWith(".ics", StringComparison.OrdinalIgnoreCase)) contentType = "text/calendar; charset=utf-8";
                    else if (normalized.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase)) contentType = "text/vcard; charset=utf-8";
                    else contentType = "application/octet-stream";
                }
                _files[normalized] = new WebDavFile
                {
                    Path = normalized,
                    Content = content ?? new byte[0],
                    ContentType = contentType
                };
            }
        }

        public void AddCollection(string path)
        {
            string normalized = NormalizePath(path);
            lock (_sync)
            {
                AddCollectionWithParents(normalized);
            }
        }

        public void AddRedirect(string fromPath, string toPath, int statusCode)
        {
            string from = NormalizePath(fromPath);
            string to = NormalizePath(toPath);
            if (!to.EndsWith("/", StringComparison.Ordinal) && _collections.Contains(to)) to += "/";
            lock (_sync)
            {
                _redirects[from] = to;
                _redirectStatus[from] = statusCode;
            }
        }

        private void AddCollectionWithParents(string path)
        {
            string current = NormalizePath(path);
            while (true)
            {
                _collections.Add(current);
                if (current == "/") break;
                current = ParentPath(current);
            }
        }

        public IList<RecordedRequest> GetRequests()
        {
            lock (_sync)
            {
                return new List<RecordedRequest>(_requests);
            }
        }

        public void ClearRequests()
        {
            lock (_sync) { _requests.Clear(); }
        }

        // ---------------------------------------------------------------------
        // Server loop
        // ---------------------------------------------------------------------

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                HandleClientAsync(client);
            }
        }

        private async void HandleClientAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    NetworkStream stream = client.GetStream();
                    string requestLine = await NetUtil.ReadLineStringAsync(stream).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(requestLine)) return;
                    string[] parts = requestLine.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) return;
                    string method = parts[0].ToUpperInvariant();
                    string target = parts[1];
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    while (true)
                    {
                        string line = await NetUtil.ReadLineStringAsync(stream).ConfigureAwait(false);
                        if (line == null || line.Length == 0) break;
                        int colon = line.IndexOf(':');
                        if (colon <= 0) continue;
                        headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
                    }
                    string contentLengthText;
                    int contentLength = 0;
                    if (headers.TryGetValue("Content-Length", out contentLengthText))
                        int.TryParse(contentLengthText, out contentLength);
                    if (contentLength > 0) await NetUtil.ReadExactAsync(stream, contentLength).ConfigureAwait(false);

                    string pathAndQuery = target;
                    if (pathAndQuery.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        pathAndQuery.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        Uri absolute;
                        if (Uri.TryCreate(pathAndQuery, UriKind.Absolute, out absolute)) pathAndQuery = absolute.PathAndQuery;
                    }
                    int query = pathAndQuery.IndexOf('?');
                    if (query >= 0) pathAndQuery = pathAndQuery.Substring(0, query);
                    string path = NormalizePath(pathAndQuery);
                    string depth;
                    headers.TryGetValue("Depth", out depth);
                    string authorization;
                    headers.TryGetValue("Authorization", out authorization);

                    lock (_sync)
                    {
                        _requests.Add(new RecordedRequest
                        {
                            Method = method,
                            Target = target,
                            Path = path,
                            Depth = depth,
                            Authorization = authorization
                        });
                    }

                    if (!IsAuthorized(authorization))
                    {
                        await WriteResponseAsync(stream, 401, "Unauthorized", "text/plain; charset=utf-8",
                            Encoding.UTF8.GetBytes("Unauthorized"), "WWW-Authenticate: Basic realm=\"PocketMailTests\"\r\n").ConfigureAwait(false);
                        return;
                    }

                    string redirectTarget;
                    int redirectStatus = 302;
                    lock (_sync)
                    {
                        if (_redirects.TryGetValue(path, out redirectTarget))
                        {
                            _redirectStatus.TryGetValue(path, out redirectStatus);
                        }
                    }
                    if (!string.IsNullOrEmpty(redirectTarget))
                    {
                        string location = EncodePath(redirectTarget) + (redirectTarget == "/" || !redirectTarget.EndsWith("/", StringComparison.Ordinal) && IsCollection(redirectTarget) ? "/" : string.Empty);
                        await WriteResponseAsync(stream, redirectStatus, "Found", "text/plain; charset=utf-8", new byte[0],
                            "Location: " + location + "\r\n").ConfigureAwait(false);
                        return;
                    }

                    if (method == "PROPFIND")
                    {
                        await HandlePropfindAsync(stream, path, depth).ConfigureAwait(false);
                    }
                    else if (method == "GET")
                    {
                        await HandleGetAsync(stream, path).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteResponseAsync(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8",
                            Encoding.UTF8.GetBytes("Method Not Allowed"), "Allow: PROPFIND, GET\r\n").ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                // Test server: ignore client disconnects / aborted requests.
            }
        }

        private bool IsAuthorized(string authorization)
        {
            if (!_options.RequireAuth) return true;
            string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((_options.UserName ?? string.Empty) + ":" + (_options.Password ?? string.Empty)));
            return string.Equals(authorization, expected, StringComparison.Ordinal);
        }

        private bool IsCollection(string path)
        {
            lock (_sync) { return _collections.Contains(path); }
        }

        private async Task HandlePropfindAsync(NetworkStream stream, string path, string depth)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            sb.Append("<D:multistatus xmlns:D=\"DAV:\">\r\n");

            bool found = false;
            lock (_sync)
            {
                WebDavFile file;
                if (_files.TryGetValue(path, out file))
                {
                    found = true;
                    AppendFileResponse(sb, file);
                }
                else if (_collections.Contains(path))
                {
                    found = true;
                    AppendCollectionResponse(sb, path);
                    if (!string.Equals(depth, "0", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (KeyValuePair<string, WebDavFile> pair in _files)
                        {
                            if (string.Equals(ParentPath(pair.Key), path, StringComparison.Ordinal)) AppendFileResponse(sb, pair.Value);
                        }
                        foreach (string collection in _collections)
                        {
                            if (collection == "/" || collection == path) continue;
                            if (string.Equals(ParentPath(collection), path, StringComparison.Ordinal)) AppendCollectionResponse(sb, collection);
                        }
                    }
                }
            }
            if (!found)
            {
                await WriteResponseAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("Not Found"), null).ConfigureAwait(false);
                return;
            }
            sb.Append("</D:multistatus>\r\n");
            await WriteResponseAsync(stream, 207, "Multi-Status", "application/xml; charset=utf-8",
                Encoding.UTF8.GetBytes(sb.ToString()), null).ConfigureAwait(false);
        }

        private void AppendFileResponse(StringBuilder sb, WebDavFile file)
        {
            sb.Append("<D:response><D:href>").Append(XmlEscape(EncodePath(file.Path))).Append("</D:href>");
            sb.Append("<D:propstat><D:prop><D:resourcetype/>");
            sb.Append("<D:getcontenttype>").Append(XmlEscape(file.ContentType)).Append("</D:getcontenttype>");
            sb.Append("<D:getcontentlength>").Append(file.Content.Length.ToString()).Append("</D:getcontentlength>");
            sb.Append("<D:displayname>").Append(XmlEscape(LastSegment(file.Path))).Append("</D:displayname>");
            sb.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>\r\n");
        }

        private void AppendCollectionResponse(StringBuilder sb, string path)
        {
            string href = EncodePath(path);
            if (!href.EndsWith("/", StringComparison.Ordinal)) href += "/";
            sb.Append("<D:response><D:href>").Append(XmlEscape(href)).Append("</D:href>");
            sb.Append("<D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype>");
            sb.Append("<D:displayname>").Append(XmlEscape(path == "/" ? "/" : LastSegment(path))).Append("</D:displayname>");
            sb.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>\r\n");
        }

        private async Task HandleGetAsync(NetworkStream stream, string path)
        {
            byte[] content = null;
            string contentType = null;
            lock (_sync)
            {
                WebDavFile file;
                if (_files.TryGetValue(path, out file))
                {
                    content = file.Content;
                    contentType = file.ContentType;
                }
            }
            if (content == null)
            {
                await WriteResponseAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("Not Found"), null).ConfigureAwait(false);
                return;
            }
            await WriteResponseAsync(stream, 200, "OK", contentType, content, null).ConfigureAwait(false);
        }

        private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string reason, string contentType,
            byte[] body, string extraHeaders)
        {
            if (body == null) body = new byte[0];
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(statusCode.ToString()).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType ?? "application/octet-stream").Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length.ToString()).Append("\r\n");
            sb.Append("Connection: close\r\n");
            if (!string.IsNullOrEmpty(extraHeaders)) sb.Append(extraHeaders);
            sb.Append("\r\n");
            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length).ConfigureAwait(false);
            if (body.Length > 0) await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        // ---------------------------------------------------------------------
        // Path helpers
        // ---------------------------------------------------------------------

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "/";
            string decoded;
            try { decoded = Uri.UnescapeDataString(path); }
            catch { decoded = path; }
            if (!decoded.StartsWith("/", StringComparison.Ordinal)) decoded = "/" + decoded;
            while (decoded.Length > 1 && decoded.EndsWith("/", StringComparison.Ordinal)) decoded = decoded.Substring(0, decoded.Length - 1);
            return decoded;
        }

        private static string ParentPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/") return "/";
            int slash = path.LastIndexOf('/');
            if (slash <= 0) return "/";
            return path.Substring(0, slash);
        }

        private static string LastSegment(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/") return "/";
            int slash = path.LastIndexOf('/');
            return slash >= 0 ? path.Substring(slash + 1) : path;
        }

        private static string EncodePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/") return "/";
            string[] segments = path.Split('/');
            var sb = new StringBuilder();
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i].Length == 0) continue;
                sb.Append('/').Append(Uri.EscapeDataString(segments[i]));
            }
            return sb.Length == 0 ? "/" : sb.ToString();
        }

        private static string XmlEscape(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _cts.Dispose(); } catch { }
        }
    }
}
