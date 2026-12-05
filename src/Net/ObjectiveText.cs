using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RDR2Coop.Net
{
    // Protocol 14 optional notice: sequence + mission name (or "-" at mission end), then one plain-text line.
    // Positions keep their original packet so guests that only understand objective markers still receive them.
    public static class ObjectiveText
    {
        public const int MaxBytes = 240;
        static readonly Regex Tags = new Regex(@"<[^<>\r\n]{1,128}>");
        static readonly Regex Markup = new Regex(@"~([a-zA-Z0-9_:+-]{1,64})~");
        static readonly Regex PromptControl = new Regex(@"\bINPUT_([A-Z0-9_]{1,64})\|PromptId=[A-Za-z0-9_]{1,64}\b(?:,Gutter\b)?");
        static readonly Regex Placeholder = new Regex(@"~(?:[aA](?:_\d+)?|\d+)~|%(?:\d+\$)?[sdf]");
        static bool Mission(string value) => value == "-" || (value.Length > 0 && value.Length <= 48 &&
            value.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'));

        public static string Resolve(string cached, Func<string, string> localize)
        {
            if (string.IsNullOrWhiteSpace(cached) || cached.Length > 4096) return "";
            string value = cached.Trim();
            if (value.Length <= 96 && value.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '_')))
            {
                string localized = localize(value);
                if (!string.IsNullOrEmpty(localized) && localized != "NULL") value = localized;
                else if (value.Contains("_") || value == "NULL") return ""; // unresolved GXT key
            }
            // A label awaiting the game's format arguments has no usable count, name or location yet.
            return Placeholder.IsMatch(value) ? "" : Clean(value);
        }

        static string ControlLabel(string name) => "[" + name.Replace('_', ' ').ToLowerInvariant() + "]";
        static string FormatPromptControls(string value) => PromptControl.Replace(value, m => ControlLabel(m.Groups[1].Value));

        public static string Clean(string value) => string.IsNullOrEmpty(value) || value.Length > 4096
            ? "" : PlainText(FormatPromptControls(value));

        static string PlainText(string value)
        {
            value = Tags.Replace(value, "");
            value = Markup.Replace(value, m =>
            {
                string code = m.Groups[1].Value;
                if (code.Equals("n", StringComparison.OrdinalIgnoreCase)) return " ";
                if (code.StartsWith("INPUT_", StringComparison.OrdinalIgnoreCase))
                    return ControlLabel(code.Substring(6));
                return "";
            });
            var result = new StringBuilder();
            int bytes = 0;
            bool space = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (char.IsWhiteSpace(c)) { space = result.Length != 0; continue; }
                if (char.IsControl(c) || c == '~' || c == '<' || c == '>' || c == '\uFFFD' || (c >= '\u202A' && c <= '\u202E')
                    || (c >= '\u2066' && c <= '\u2069') || char.IsLowSurrogate(c)) continue;
                bool pair = char.IsHighSurrogate(c);
                if (pair && (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))) continue;
                int size = pair ? 4 : c < 128 ? 1 : c < 2048 ? 2 : 3;
                if (bytes + size + (space ? 1 : 0) > MaxBytes) break;
                if (space) { result.Append(' '); bytes++; space = false; }
                result.Append(c);
                if (pair) result.Append(value[++i]);
                bytes += size;
            }
            return result.ToString();
        }

        internal static string Encode(long sequence, string mission, string text) =>
            sequence.ToString(CultureInfo.InvariantCulture) + " " + (mission ?? "-") + "\n" + text;

        internal static bool Read(string wire, out long sequence, out string text)
        {
            sequence = 0; text = null;
            if (wire == null || wire.Length > MaxBytes + 70) return false;
            int split = wire.IndexOf('\n');
            if (split < 0) return false;
            var header = wire.Substring(0, split).Split(' ');
            if (header.Length != 2 || !Mission(header[1]) || !long.TryParse(header[0], NumberStyles.None, CultureInfo.InvariantCulture, out sequence) || sequence <= 0)
                return false;
            text = wire.Substring(split + 1);
            if ((header[1] == "-" && text.Length != 0) || text != PlainText(text)) return false;
            // Older hosts sent the native control options as otherwise valid plain text.
            text = FormatPromptControls(text);
            return true;
        }
    }

    public sealed class HostObjectiveText
    {
        string _mission, _displayMission, _lastTextMission, _lastText, _blockedText;
        public string Active { get; private set; } = "";
        long _sequence, _lastSent;
        bool _sharing, _emptyBetweenMissions;

        public string Update(string mission, string cachedText, bool rosterChanged, long now, bool sharing = true,
            string failedMission = null, string failureText = null)
        {
            bool changedMission = mission != _mission;
            if (changedMission) _blockedText = _lastText;
            if (mission == null)
            {
                // Only an actual empty native read establishes that the previous goal left the cache.
                _emptyBetweenMissions = sharing && cachedText == "";
            }
            else
            {
                if (sharing && ((_emptyBetweenMissions && mission == _lastTextMission) ||
                    (cachedText != null && cachedText != _blockedText))) _blockedText = null;
                _emptyBetweenMissions = false;
            }
            string text = mission == null || cachedText == _blockedText ? "" : cachedText ?? "";
            if (text.Length != 0) { _lastTextMission = mission; _lastText = text; }
            // Keep reading the real objective cache through a fail menu so retry still rejects stale goals.
            string displayMission = mission;
            if (failedMission != null && (mission == null || mission == failedMission))
            {
                displayMission = failedMission;
                text = string.IsNullOrEmpty(failureText) ? "Mission failed" : failureText;
            }
            bool changed = displayMission != _displayMission || text != Active;
            _displayMission = displayMission;
            _mission = mission; Active = text;
            bool wasSharing = _sharing;
            _sharing = sharing;
            if (!sharing) return wasSharing ? ObjectiveText.Encode(++_sequence, null, "") : null;
            if (!changed && (displayMission == null || (wasSharing && !rosterChanged && now - _lastSent < Objectives.ResendMs))) return null;
            _lastSent = now;
            return ObjectiveText.Encode(++_sequence, displayMission, text);
        }

        public void Clear() { _mission = _displayMission = _lastTextMission = _lastText = _blockedText = null; Active = ""; _lastSent = 0; _sharing = _emptyBetweenMissions = false; }
    }

    public sealed class GuestObjectiveText
    {
        byte _host;
        long _sequence, _received;
        string _text = "";
        public void SelectHost(byte host)
        {
            if (_host == host) return;
            _host = host; _sequence = _received = 0; _text = "";
        }

        public bool Receive(byte from, byte host, string wire, long now)
        {
            SelectHost(host);
            if (host == 0 || from != host || !ObjectiveText.Read(wire, out long sequence, out string text) || sequence <= _sequence) return false;
            _sequence = sequence; _received = now; _text = text;
            return true;
        }

        public string Display(bool member, long now) =>
            member && _sequence > 0 && now - _received < Objectives.StaleMs ? _text : "";
    }
}
