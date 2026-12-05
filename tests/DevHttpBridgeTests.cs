using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RDR2Coop.Net;

static class DevHttpBridgeTests
{
    static Task<DevHttpReply> Send(int port, string method, string path, string body = null,
        string type = "application/json", string origin = null)
    {
        return Task.Run(() =>
        {
            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
            req.Proxy = null;
            req.Timeout = 7500;
            req.Method = method;
            req.KeepAlive = false;
            if (origin != null) req.Headers["Origin"] = origin;
            if (body != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                req.ContentType = type;
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            }
            HttpWebResponse response;
            try { response = (HttpWebResponse)req.GetResponse(); }
            catch (WebException e) when (e.Response is HttpWebResponse) { response = (HttpWebResponse)e.Response; }
            using (response)
            using (var reader = new StreamReader(response.GetResponseStream()))
                return new DevHttpReply((int)response.StatusCode, reader.ReadToEnd());
        });
    }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    public static void Run(Action<bool, string> check)
    {
        int port = FreePort();
        using (var bridge = DevHttpBridge.Start(port))
        {
            var call = Send(port, "POST", "/act/move", "{\"x\":1.5,\"mode\":\"walk\",\"run\":false}");
            check(SpinWait.SpinUntil(() => bridge.Queued == 1 || call.IsCompleted, 4500) && bridge.Queued == 1 && !call.IsCompleted,
                "listener enqueues, game tick owns execution");
            int caller = Thread.CurrentThread.ManagedThreadId;
            int n = bridge.Pump(r =>
            {
                check(Thread.CurrentThread.ManagedThreadId == caller && r.Path == "/act/move" && r.Method == "POST"
                    && r.Arguments["x"] == "1.5" && r.Arguments["mode"] == "walk" && r.Arguments["run"] == "false", "arguments and tick thread");
                return new DevHttpReply(200, "{\"ok\":true}");
            });
            check(n == 1 && call.Result.Status == 200 && call.Result.Json == "{\"ok\":true}", "tick response delivered");
            check(Send(port, "GET", "/act/move").Result.Status == 405 && Send(port, "GET", "/unknown").Result.Status == 404, "exact route and verb");
            check(Send(port, "POST", "/world/env", "{}", origin: "http://other.invalid").Result.Status == 403
                && Send(port, "POST", "/world/env", "{}", "text/plain").Result.Status == 415, "browser-origin and simple form requests rejected");
            check(Send(port, "POST", "/world/env", "[]").Result.Status == 400
                && Send(port, "POST", "/world/env", "{\"a\":1,\"a\":2}").Result.Status == 400
                && Send(port, "POST", "/world/env", "{\"a\":{}}").Result.Status == 400
                && Send(port, "POST", "/world/env", new string('x', 4097)).Result.Status == 413, "JSON shape, duplicate keys and bounds");
            var expired = Send(port, "POST", "/act/combat", "{}");
            check(expired.Result.Status == 503 && bridge.Pump(r => { throw new Exception("expired action ran"); }) == 0,
                "a request that times out while queued never executes later");
            var pending = Send(port, "GET", "/state");
            check(SpinWait.SpinUntil(() => bridge.Queued == 1 || pending.IsCompleted, 4500) && bridge.Queued == 1, "request pending before abort");
            bridge.Dispose();
            // HttpListener can tear down the socket or send the closed response during abort (on newer .NET the
            // torn-down socket surfaces as an IOException, HttpIOException, instead of a WebException).
            try { pending.GetAwaiter().GetResult(); } catch (Exception e) when (e is WebException || e is IOException) { }
            check(bridge.Pump(r => { throw new Exception("aborted request ran"); }) == 0, "abort drains requests");
        }
        using (var next = DevHttpBridge.Start(port))
        {
            var call = Send(port, "GET", "/state");
            check(SpinWait.SpinUntil(() => next.Queued == 1 || call.IsCompleted, 4500) && next.Queued == 1, "reload reuses same port");
            check(next.Pump(r => new DevHttpReply(200, "{}")) == 1 && call.Result.Status == 200, "reloaded bridge serves requests");
        }
    }
}
