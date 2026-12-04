using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace RDR2Coop.Net
{
    public sealed class DevHttpRequest
    {
        public string Method { get; }
        public string Path { get; }
        public string Body { get; }
        public IReadOnlyDictionary<string, string> Arguments { get; }

        internal DevHttpRequest(string method, string path, string body, Dictionary<string, string> args)
        {
            Method = method; Path = path; Body = body; Arguments = args;
        }
    }

    public sealed class DevHttpReply
    {
        public int Status { get; }
        public string Json { get; }
        public DevHttpReply(int status, string json) { Status = status; Json = json; }

        public static DevHttpReply Error(int status, string message)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(string)).WriteObject(stream, message);
                return new DevHttpReply(status, "{\"error\":" + Encoding.UTF8.GetString(stream.ToArray()) + "}");
            }
        }
    }

    // HTTP work never calls into the game. The script tick owns Pump and all action handlers.
    public sealed class DevHttpBridge : IDisposable
    {
        public const int DefaultPort = 27469;
        const int MaxClients = 16, MaxQueue = 16, MaxBodyBytes = 4096, QueueTimeoutMs = 3000;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        readonly HttpListener _listener = new HttpListener();
        readonly ConcurrentQueue<Pending> _queue = new ConcurrentQueue<Pending>();
        readonly CancellationTokenSource _stop = new CancellationTokenSource();
        readonly object _gate = new object();
        readonly string _authority;
        bool _closed;
        int _clients;
        internal int Queued => _queue.Count;

        sealed class Pending
        {
            public readonly DevHttpRequest Request;
            public readonly TaskCompletionSource<DevHttpReply> Done =
                new TaskCompletionSource<DevHttpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            int _state;  // queued, executing, cancelled
            readonly long _queuedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            public Pending(DevHttpRequest request) { Request = request; }
            public bool Begin()
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp() - _queuedAt >= QueueTimeoutMs * (double)System.Diagnostics.Stopwatch.Frequency / 1000)
                    Cancel();
                return Interlocked.CompareExchange(ref _state, 1, 0) == 0;
            }
            public void Cancel()
            {
                if (Interlocked.CompareExchange(ref _state, 2, 0) == 0)
                    Done.TrySetResult(DevHttpReply.Error(503, "Game tick unavailable"));
            }
        }

        DevHttpBridge(int port)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _authority = "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _listener.Prefixes.Add("http://" + _authority + "/");
        }

        public static DevHttpBridge Start(int port = DefaultPort)
        {
            var bridge = new DevHttpBridge(port);
            try { bridge._listener.Start(); }
            catch { bridge._listener.Close(); throw; }
            _ = Task.Run(bridge.AcceptLoop);
            return bridge;
        }

        async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync().ConfigureAwait(false); }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
                if (Interlocked.Increment(ref _clients) <= MaxClients) _ = Serve(context);
                else
                {
                    Interlocked.Decrement(ref _clients);
                    // No body or game work for excess connections.
                    try { context.Response.StatusCode = 503; context.Response.Close(); }
                    catch (Exception) { }
                }
            }
        }

        async Task Serve(HttpListenerContext context)
        {
            try
            {
                // Closing the response also interrupts a client that stops partway through its body.
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                using (deadline.Token.Register(() => { try { context.Response.Abort(); } catch (Exception) { } }))
                {
                    deadline.CancelAfter(10000);
                    var reply = await Dispatch(context.Request, deadline.Token).ConfigureAwait(false);
                    byte[] bytes = Encoding.UTF8.GetBytes(reply.Json);
                    var response = context.Response;
                    response.StatusCode = reply.Status;
                    response.ContentType = "application/json; charset=utf-8";
                    response.Headers["Cache-Control"] = "no-store";
                    response.Headers["X-Content-Type-Options"] = "nosniff";
                    response.ContentLength64 = bytes.Length;
                    await response.OutputStream.WriteAsync(bytes, 0, bytes.Length, deadline.Token).ConfigureAwait(false);
                }
            }
            catch (Exception) { /* The connection or script closed. */ }
            finally
            {
                try { context.Response.Close(); } catch (Exception) { }
                Interlocked.Decrement(ref _clients);
            }
        }

        async Task<DevHttpReply> Dispatch(HttpListenerRequest http, CancellationToken token)
        {
            string origin = http.Headers["Origin"], site = http.Headers["Sec-Fetch-Site"];
            if (http.RemoteEndPoint == null || !IPAddress.IsLoopback(http.RemoteEndPoint.Address) || http.Headers["Host"] != _authority
                || (origin != null && origin != "http://" + _authority) || (site != null && site != "none" && site != "same-origin"))
                return DevHttpReply.Error(403, "Local requests only");
            string path = http.RawUrl, expected;
            switch (path)
            {
                case "/state": case "/nearby": case "/net": case "/watchdog": expected = "GET"; break;
                case "/act/move": case "/act/combat": case "/act/support": case "/world/spawn": case "/world/env": expected = "POST"; break;
                default: return DevHttpReply.Error(404, "Unknown endpoint");
            }
            if (http.HttpMethod != expected) return DevHttpReply.Error(405, "Unsupported method");
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            string body = "";
            if (expected == "GET")
            {
                if (http.HasEntityBody) return DevHttpReply.Error(400, "Unexpected body");
            }
            else
            {
                if (!string.Equals((http.ContentType ?? "").Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                    return DevHttpReply.Error(415, "Use application/json");
                if (http.ContentLength64 < 0) return DevHttpReply.Error(411, "Content-Length required");
                if (http.ContentLength64 > MaxBodyBytes) return DevHttpReply.Error(413, "Body too large");
                byte[] data = new byte[(int)http.ContentLength64];
                int at = 0;
                while (at < data.Length)
                {
                    int n = await http.InputStream.ReadAsync(data, at, data.Length - at, token).ConfigureAwait(false);
                    if (n == 0) return DevHttpReply.Error(400, "Incomplete body");
                    at += n;
                }
                try
                {
                    body = Utf8.GetString(data);
                    if (!ReadArguments(data, args)) return DevHttpReply.Error(400, "Expected a flat JSON object");
                }
                catch (XmlException) { return DevHttpReply.Error(400, "Invalid JSON"); }
                catch (DecoderFallbackException) { return DevHttpReply.Error(400, "Invalid UTF-8"); }
            }
            var job = new Pending(new DevHttpRequest(expected, path, body, args));
            lock (_gate)
            {
                if (_closed || _queue.Count >= MaxQueue) return DevHttpReply.Error(503, "Game queue full or closed");
                _queue.Enqueue(job);
            }
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (timeout.Token.Register(job.Cancel))
            {
                timeout.CancelAfter(QueueTimeoutMs);
                return await job.Done.Task.ConfigureAwait(false);
            }
        }

        static bool ReadArguments(byte[] data, Dictionary<string, string> fields)
        {
            if (data.Length == 0) return false;
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(data, 0, data.Length, Utf8,
                new XmlDictionaryReaderQuotas { MaxDepth = 4, MaxStringContentLength = MaxBodyBytes, MaxBytesPerRead = MaxBodyBytes }, null))
            {
                var doc = new XmlDocument { XmlResolver = null };
                doc.Load(reader);
                var root = doc.DocumentElement;
                if (root == null || root.GetAttribute("type") != "object") return false;
                foreach (XmlNode node in root.ChildNodes)
                {
                    var e = node as XmlElement;
                    if (e == null || e.NamespaceURI.Length != 0 || fields.Count >= 32 || fields.ContainsKey(e.Name)) return false;
                    switch (e.GetAttribute("type"))
                    {
                        case "string": case "number": case "boolean": fields.Add(e.Name, e.InnerText); break;
                        case "null": fields.Add(e.Name, null); break;
                        default: return false;
                    }
                }
                return true;
            }
        }

        public int Pump(Func<DevHttpRequest, DevHttpReply> handle)
        {
            if (handle == null) throw new ArgumentNullException(nameof(handle));
            int handled = 0;
            for (int i = 0; i < 4; i++)
            {
                Pending job;
                lock (_gate)
                {
                    if (_closed || !_queue.TryDequeue(out job)) break;
                    if (!job.Begin()) continue;
                }
                try { job.Done.TrySetResult(handle(job.Request) ?? DevHttpReply.Error(500, "No reply")); }
                catch (ArgumentException ex) { job.Done.TrySetResult(DevHttpReply.Error(400, ex.Message)); }
                catch (Exception) { job.Done.TrySetResult(DevHttpReply.Error(500, "Game action failed")); }
                handled++;
            }
            return handled;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                while (_queue.TryDequeue(out var job)) job.Cancel();
            }
            _stop.Cancel();
            _listener.Close();
            _stop.Dispose();
        }
    }
}
