using System;
using System.Globalization;

namespace RDR2Coop.Net
{
    static class BountyCarryCue
    {
        public static bool IsCue(string text) => text != null && text.StartsWith("carry2 ", StringComparison.Ordinal);

        internal static bool Read(string text, ulong hostKey, ulong guestKey, ulong job, ushort targetId, out uint seq, out byte kind)
        {
            seq = 0; kind = 0;
            if (!IsCue(text) || text.Length > 96 || job == 0 || targetId == 0 || hostKey == 0 || guestKey == 0) return false;
            var f = text.Split(' ');
            return f.Length == 7 && Match(f[1], hostKey) && Match(f[2], guestKey) && Match(f[3], job)
                && uint.TryParse(f[4], NumberStyles.None, CultureInfo.InvariantCulture, out seq) && seq != 0
                && ushort.TryParse(f[5], NumberStyles.None, CultureInfo.InvariantCulture, out ushort id) && targetId == id
                && byte.TryParse(f[6], NumberStyles.None, CultureInfo.InvariantCulture, out kind) && kind <= Carry.Horse;
        }
        static bool Match(string s, ulong expected) => ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out ulong x) && x == expected;
        public static string Confirmation(ulong hostKey, ulong guestKey, ulong job, ushort id) =>
            string.Format(CultureInfo.InvariantCulture, "held2 {0} {1} {2} {3}", hostKey, guestKey, job, id);
        public static string Target(ulong hostKey, ulong guestKey, ulong job, ushort id) =>
            string.Format(CultureInfo.InvariantCulture, "target2 {0} {1} {2} {3}", hostKey, guestKey, job, id);
        public static bool ReadTarget(string text, ulong hostKey, ulong guestKey, ulong job, out ushort id)
        {
            id = 0;
            if (text == null || text.Length > 90 || hostKey == 0 || guestKey == 0 || job == 0) return false;
            var f = text.Split(' ');
            return f.Length == 5 && f[0] == "target2" && Match(f[1], hostKey) && Match(f[2], guestKey) && Match(f[3], job)
                && ushort.TryParse(f[4], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
        }
        public static string Write(ulong hostKey, ulong guestKey, ulong job, uint sequence, ushort targetId, byte kind) =>
            string.Format(CultureInfo.InvariantCulture, "carry2 {0} {1} {2} {3} {4} {5}", hostKey, guestKey, job, sequence, targetId, kind);
    }
}
