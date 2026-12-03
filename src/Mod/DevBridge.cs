// Dev bridge for automated testing: a tiny HTTP server on 127.0.0.1 only, off unless [Testing] DevBridge=Yes or the
// file scripts\RDR2Coop.devbridge exists (a test tool makes and removes it; it never ships). The listener's threads
// never touch the game: each request waits in a queue and runs on the next script tick (CoopScript.Dev.cs), which
// hands back the JSON answer. The older file bridge (TestBridge.cs, RDR2Coop.cmd) works as before beside it.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class DevBridge : IDisposable
    {
        public sealed class Answer
        {
            public int Code;
            public string Json;
            public Answer(int code, string json) { Code = code; Json = json; }
        }

        sealed class Call
        {
            public DevRequest Req;
            public volatile bool Abandoned;   // the caller stopped waiting: never run it late
            public readonly TaskCompletionSource<Answer> Done = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        const int WaitMs = 10000, ReadTimeoutMs = 3000, MaxPerTick = 4, LogKeep = 400;

        // The mod log's latest lines, kept only while a bridge runs (GET /log).
        static volatile bool _keepLog;
        static readonly ConcurrentQueue<string> LogLines = new ConcurrentQueue<string>();
        static long _logSeq;

        public static void OnLog(string line)
        {
            if (!_keepLog) return;
            long n = Interlocked.Increment(ref _logSeq);
            LogLines.Enqueue(n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + line);
            while (LogLines.Count > LogKeep && LogLines.TryDequeue(out _)) { }
        }

        public static List<string> LogSince(long after, int max)
        {
            var all = new List<string>(LogLines);
            var r = new List<string>();
            foreach (var l in all)
            {
                int sp = l.IndexOf(' ');
                if (sp > 0 && long.TryParse(l.Substring(0, sp), out long n) && n > after) r.Add(l);
            }
            return r.Count > max ? r.GetRange(r.Count - max, max) : r;
        }

        public readonly int Port;
        readonly TcpListener _tcp;
        readonly Thread _accept;
        readonly ConcurrentQueue<Call> _calls = new ConcurrentQueue<Call>();
        volatile bool _stop;
        public long Served { get; private set; }

        DevBridge(int port, TcpListener tcp)
        {
            Port = port;
            _tcp = tcp;
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "RDR2Coop dev bridge" };
            _accept.Start();
            _keepLog = true;
        }

        /// <summary>A running bridge, or null with why not (the port taken: an older copy of the mod still holds it).</summary>
        public static DevBridge TryStart(int port, out string error)
        {
            error = null;
            TcpListener tcp = null;
            try
            {
                tcp = new TcpListener(IPAddress.Loopback, port);   // this machine only, never the network
                tcp.ExclusiveAddressUse = true;
                tcp.Start(8);
                return new DevBridge(port, tcp);
            }
            catch (Exception e)
            {
                try { tcp?.Stop(); } catch (Exception) { }
                error = e.Message;
                return null;
            }
        }

        public void Dispose()
        {
            _stop = true;
            _keepLog = false;
            try { _tcp.Stop(); } catch (Exception) { }   // AcceptTcpClient throws and the thread ends
            while (_calls.TryDequeue(out var c)) c.Done.TrySetResult(new Answer(503, DevHttp.Error("the mod is stopping")));
        }

        /// <summary>Main script tick: runs the waiting requests (a few per frame) and answers them.</summary>
        public void Drain(Func<DevRequest, Answer> handle)
        {
            for (int i = 0; i < MaxPerTick && _calls.TryDequeue(out var c); i++)
            {
                if (c.Abandoned) continue;
                Answer a;
                try { a = handle(c.Req) ?? new Answer(404, DevHttp.Error("no such endpoint: " + c.Req.Method + " " + c.Req.Path)); }
                catch (Exception e) { a = new Answer(500, DevHttp.Error(e.GetType().Name + ": " + e.Message)); }
                Served++;
                c.Done.TrySetResult(a);
            }
        }

        void AcceptLoop()
        {
            while (!_stop)
            {
                TcpClient client;
                try { client = _tcp.AcceptTcpClient(); }
                catch (Exception) { if (_stop) return; Thread.Sleep(50); continue; }
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    stream.ReadTimeout = ReadTimeoutMs;
                    stream.WriteTimeout = ReadTimeoutMs;
                    var answer = Read(stream, out DevRequest req);
                    if (answer == null)
                    {
                        var call = new Call { Req = req };
                        _calls.Enqueue(call);
                        if (call.Done.Task.Wait(WaitMs)) answer = call.Done.Task.Result;
                        else
                        {
                            call.Abandoned = true;
                            answer = new Answer(504, DevHttp.Error("the game didn't run the request within 10 s (paused, loading, or the window minimised?)"));
                        }
                    }
                    byte[] bytes = DevHttp.Response(answer.Code, answer.Json);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception) { }   // the caller went away: nothing to tell
        }

        /// <summary>Reads one request; null when it may run, else the refusal to send back.</summary>
        Answer Read(NetworkStream stream, out DevRequest req)
        {
            req = null;
            var head = new List<byte>(1024);
            var one = new byte[1];
            while (true)
            {
                if (stream.Read(one, 0, 1) != 1) return new Answer(400, DevHttp.Error("connection closed mid-request"));
                head.Add(one[0]);
                int n = head.Count;
                if (n >= 4 && head[n - 4] == '\r' && head[n - 3] == '\n' && head[n - 2] == '\r' && head[n - 1] == '\n') break;
                if (n > DevHttp.MaxHeadBytes) return new Answer(400, DevHttp.Error("request head too large"));
            }
            if (!DevHttp.TryParseHead(Encoding.ASCII.GetString(head.ToArray(), 0, head.Count - 4), out req))
                return new Answer(400, DevHttp.Error("not a request this bridge understands (GET or POST, HTTP/1.x)"));
            string refusal = DevHttp.Refusal(req, Port);
            if (refusal != null) return new Answer(403, DevHttp.Error(refusal));
            int len = DevHttp.BodyLength(req);
            if (len < 0) return new Answer(400, DevHttp.Error("bad or oversized Content-Length"));
            if (len > 0)
            {
                var body = new byte[len];
                int got = 0;
                while (got < len)
                {
                    int r = stream.Read(body, got, len - got);
                    if (r <= 0) return new Answer(400, DevHttp.Error("body cut short"));
                    got += r;
                }
                req.Body = new UTF8Encoding(false).GetString(body);
            }
            return null;
        }
    }
}
