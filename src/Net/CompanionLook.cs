using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    // An assignment belongs to one host party. Refreshes keep it alive through UDP loss.
    public struct CompanionLook
    {
        public uint Party, Sequence, Model, Outfit;
        static readonly Dictionary<uint, string> Names = new Dictionary<uint, string>
        {
            { 0x73E82274, "Dutch" }, { 0x05B6D06D, "John" }, { 0x53DD98DF, "Charles" }, { 0x155E51DB, "Sadie" },
            { 0x6DE3800C, "Javier" }, { 0x7B67B26A, "Bill" }, { 0x490733E8, "Hosea" }, { 0xDE361D65, "Micah" },
            { 0xF8AE5F8D, "Lenny" }, { 0xE0D7A2B2, "Sean" }, { 0x739BA0D6, "Kieran" }, { 0xC63726DF, "Uncle" },
            { 0x9A3E29FB, "Karen" }, { 0xEED46B48, "Abigail" }, { 0x3DE6A545, "Tilly" }, { 0x3BFD7D5D, "Trelawny" }
        };
        public static string Name(uint model) => Names.TryGetValue(model, out var name) ? name : null;
        public static bool FaceApplied(uint before, uint source, uint observed) => before != 0 && source != 0 && before != source && observed == source;
        public static bool Contains(Appearance look, uint drawable) => drawable != 0 && look.Tags != null && look.Tags.Exists(t => t.Drawable == drawable);
        // The only drawable lost after removing HEADS from a private clone identifies its actual head.
        public static uint RemovedDrawable(Appearance before, Appearance after)
        {
            if (before.Model != after.Model || before.Tags == null || after.Tags == null || after.Tags.Count == 0) return 0;
            uint removed = 0;
            foreach (var tag in before.Tags)
            {
                if (tag.Drawable == 0 || Contains(after, tag.Drawable)) continue;
                if (removed != 0 && removed != tag.Drawable) return 0;
                removed = tag.Drawable;
            }
            return removed;
        }
        public static bool SamePlayer(int capturedPed, uint capturedModel, int currentPed, uint currentModel) =>
            capturedPed != 0 && capturedPed == currentPed && capturedModel == currentModel;
        public string Format() => string.Format(CultureInfo.InvariantCulture, "v1 {0} {1} {2:X8} {3:X8}", Party, Sequence, Model, Outfit);
        public static bool TryRead(string text, out CompanionLook role)
        {
            role = default;
            if (text == null || text.Length > 65) return false;
            var s = text.Split(' ');
            var ci = CultureInfo.InvariantCulture;
            return s.Length == 5 && s[0] == "v1" && uint.TryParse(s[1], NumberStyles.None, ci, out role.Party) && role.Party != 0
                && uint.TryParse(s[2], NumberStyles.None, ci, out role.Sequence) && role.Sequence != 0
                && uint.TryParse(s[3], NumberStyles.AllowHexSpecifier, ci, out role.Model)
                && uint.TryParse(s[4], NumberStyles.AllowHexSpecifier, ci, out role.Outfit)
                && (role.Model != 0 ? Name(role.Model) != null : role.Outfit == 0);
        }
    }

    public sealed class CompanionLookLease
    {
        public const int RefreshMs = 2000, ExpireMs = 7000;
        public CompanionLook Current { get; private set; }
        byte _host;
        long _heard;
        bool _closed;
        public bool Receive(byte from, byte host, uint party, string text, long now)
        {
            if (from == 0 || from != host || party == 0 || !CompanionLook.TryRead(text, out var r) || r.Party != party) return false;
            if (host != _host || party != Current.Party) Clear();
            if (Current.Sequence != 0)
            {
                int diff = unchecked((int)(r.Sequence - Current.Sequence));
                if (diff < 0 || (diff == 0 && (_closed || r.Model != Current.Model || r.Outfit != Current.Outfit))) return false;
            }
            _host = from; Current = r; _heard = now; _closed = r.Model == 0;
            return true;
        }
        // Close the lease on cutscene handoff. An old heartbeat cannot put the role back on the player.
        public void Close() { _closed = true; }
        public uint Active(byte host, uint party, long now) =>
            !_closed && host == _host && party == Current.Party && now - _heard <= ExpireMs ? Current.Model : 0;
        public void Clear() { _host = 0; Current = default; _heard = 0; _closed = false; }
    }
}
