// The dev bridge's wire format (Mod/DevBridge.cs): a minimal HTTP/1.1 request reader, a JSON writer, and the
// checks that keep the bridge a local test tool. No game calls here, so the network tests cover all of it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RDR2Coop.Net
{
    public sealed class DevRequest
    {
        public string Method = "", Path = "/", Body = "";
        public readonly Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Q(string key, string fallback = null) => Query.TryGetValue(key, out var v) ? v : fallback;

        public float QFloat(string key, float fallback) =>
            Query.TryGetValue(key, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)
            && !float.IsNaN(f) && !float.IsInfinity(f) ? f : fallback;

        public int QInt(string key, int fallback) =>
            Query.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : fallback;
    }

    public static class DevHttp
    {
        public const int DefaultPort = 27469;
        public const int MaxHeadBytes = 8192, MaxBodyBytes = 65536;
        /// <summary>Every request carries this header. A web page can't add it to a request to another site without the
        /// browser asking first (and the bridge never answers that ask), so pages open in a browser can't drive the game.</summary>
        public const string KeyHeader = "X-RDR2Coop-Dev";

        /// <summary>The request line and headers (everything before the blank line). False on anything malformed.</summary>
        public static bool TryParseHead(string head, out DevRequest req)
        {
            req = null;
            if (string.IsNullOrEmpty(head)) return false;
            var lines = head.Replace("\r\n", "\n").Split('\n');
            var first = lines[0].Split(' ');
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return false;
            string method = first[0].ToUpperInvariant();
            if (method != "GET" && method != "POST") return false;
            string target = first[1];
            if (target.Length == 0 || target[0] != '/') return false;
            var r = new DevRequest { Method = method };
            int qm = target.IndexOf('?');
            r.Path = (qm < 0 ? target : target.Substring(0, qm)).TrimEnd('/');
            if (r.Path.Length == 0) r.Path = "/";
            r.Path = r.Path.ToLowerInvariant();
            if (qm >= 0) ParseQuery(target.Substring(qm + 1), r.Query);
            for (int i = 1; i < lines.Length; i++)
            {
                string l = lines[i];
                if (l.Length == 0) continue;
                int c = l.IndexOf(':');
                if (c <= 0) return false;
                r.Headers[l.Substring(0, c).Trim()] = l.Substring(c + 1).Trim();
            }
            req = r;
            return true;
        }

        public static void ParseQuery(string q, IDictionary<string, string> into)
        {
            foreach (var part in q.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string k = Unescape(eq < 0 ? part : part.Substring(0, eq));
                string v = eq < 0 ? "" : Unescape(part.Substring(eq + 1));
                if (k.Length > 0) into[k] = v;
            }
        }

        static string Unescape(string s)
        {
            try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
            catch (Exception) { return s; }
        }

        /// <summary>The body length a request announces: 0 without one, -1 if it's bad or too big.</summary>
        public static int BodyLength(DevRequest r)
        {
            if (!r.Headers.TryGetValue("Content-Length", out var v)) return 0;
            return int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= MaxBodyBytes ? n : -1;
        }

        /// <summary>Null when the request may run; otherwise why not. Only local test tools get through: the key header
        /// set, no browser origin, and a Host naming this machine (a web page's DNS tricks name another host).</summary>
        public static string Refusal(DevRequest r, int port)
        {
            if (!r.Headers.TryGetValue(KeyHeader, out var key) || key != "1") return "missing " + KeyHeader + ": 1 header";
            if (r.Headers.ContainsKey("Origin")) return "browser requests are refused";
            if (!r.Headers.TryGetValue("Host", out var host)) return "missing Host header";
            string p = ":" + port.ToString(CultureInfo.InvariantCulture);
            if (host != "127.0.0.1" + p && host != "localhost" + p && host != "127.0.0.1" && host != "localhost")
                return "Host must be 127.0.0.1 or localhost";
            return null;
        }

        public static byte[] Response(int code, string json)
        {
            byte[] body = new UTF8Encoding(false).GetBytes(json ?? "{}");
            string reason = code == 200 ? "OK" : code == 400 ? "Bad Request" : code == 403 ? "Forbidden" : code == 404 ? "Not Found"
                : code == 503 ? "Service Unavailable" : code == 504 ? "Gateway Timeout" : "Error";
            string head = "HTTP/1.1 " + code.ToString(CultureInfo.InvariantCulture) + " " + reason + "\r\n" +
                          "Content-Type: application/json; charset=utf-8\r\n" +
                          "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                          "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            var all = new byte[h.Length + body.Length];
            Buffer.BlockCopy(h, 0, all, 0, h.Length);
            Buffer.BlockCopy(body, 0, all, h.Length, body.Length);
            return all;
        }

        public static string Error(string message) => new Json().Obj().Key("ok").Bool(false).Key("error").Str(message).End().ToString();
    }

    /// <summary>A small JSON writer: commas and nesting handled, numbers in invariant culture, NaN/infinity as null.</summary>
    public sealed class Json
    {
        readonly StringBuilder _sb = new StringBuilder(512);
        readonly Stack<bool> _first = new Stack<bool>();
        readonly Stack<char> _closers = new Stack<char>();
        bool _afterKey;

        void Sep()
        {
            if (_afterKey) { _afterKey = false; return; }
            if (_first.Count == 0) return;
            if (_first.Peek()) { _first.Pop(); _first.Push(false); }
            else _sb.Append(',');
        }

        public Json Obj() { Sep(); _sb.Append('{'); _first.Push(true); _closers.Push('}'); return this; }
        public Json Arr() { Sep(); _sb.Append('['); _first.Push(true); _closers.Push(']'); return this; }
        public Json End()
        {
            if (_first.Count == 0) return this;
            _first.Pop();
            _sb.Append(_closers.Pop());
            return this;
        }

        public Json Key(string k) { Sep(); Escape(k); _sb.Append(':'); _afterKey = true; return this; }
        public Json Str(string v) { Sep(); if (v == null) _sb.Append("null"); else Escape(v); return this; }
        public Json Bool(bool v) { Sep(); _sb.Append(v ? "true" : "false"); return this; }
        public Json Null() { Sep(); _sb.Append("null"); return this; }
        public Json Num(long v) { Sep(); _sb.Append(v.ToString(CultureInfo.InvariantCulture)); return this; }
        public Json Num(double v, string format = "0.###")
        {
            Sep();
            if (double.IsNaN(v) || double.IsInfinity(v)) _sb.Append("null");
            else _sb.Append(v.ToString(format, CultureInfo.InvariantCulture));
            return this;
        }
        public Json Hex(uint v) => Str("0x" + v.ToString("X8", CultureInfo.InvariantCulture));
        public Json Vec(Vec3 v) => Arr().Num(v.X).Num(v.Y).Num(v.Z).End();
        /// <summary>Pre-built JSON dropped in as a value.</summary>
        public Json Raw(string json) { Sep(); _sb.Append(json); return this; }

        void Escape(string v)
        {
            _sb.Append('"');
            foreach (char c in v)
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
        }

        public override string ToString() => _sb.ToString();
    }
}
