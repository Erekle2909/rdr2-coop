using System;
using System.Linq;

namespace RDR2Coop.Net
{
    public enum PosseCondition { Active, Down, Dead, Waiting }

    public sealed class PosseHudRow
    {
        public string Name, Location, Detail;
        public float? Health;
        public PosseCondition Condition;

        static string Plain(string text, int limit)
        {
            string clean = new string(NameTag.Clean(text).Where(c => !char.IsControl(c) && c != '~' && c != '<' && c != '>').ToArray()).Trim();
            return clean.Length <= limit ? clean : clean.Substring(0, limit - 1) + "…";
        }

        public static PosseHudRow From(string name, PlayerState? state, Vec3 here, bool onScreen, string role, string reviveKey)
        {
            var row = new PosseHudRow { Name = Plain(name, 20), Location = "", Detail = "" };
            if (row.Name.Length == 0) row.Name = "?";
            if (!state.HasValue) { row.Condition = PosseCondition.Waiting; row.Detail = "Awaiting signal"; return row; }
            var s = state.Value;
            float distance = Vec3.Distance(here, s.Position);
            row.Location = PartyLines.Distance(distance);
            if (!onScreen) row.Location += "  " + PartyLines.Direction(here, s.Position);
            if ((s.Flags & StateFlags.Downed) != 0)
            {
                row.Condition = PosseCondition.Down;
                row.Detail = string.IsNullOrEmpty(reviveKey) ? "Down · needs revive" : "Down · revive [" + reviveKey + "]";
                row.Health = 0f;
            }
            else if (s.Dead)
            {
                row.Condition = PosseCondition.Dead;
                row.Detail = "Dead";
                row.Health = 0f;
            }
            else
            {
                row.Health = s.Health == 0 ? (float?)null : s.Health / 255f;
                row.Detail = Plain(role, 22);
                if ((s.Flags & StateFlags.InCutscene) != 0) row.Detail = "In cutscene";
                else if (row.Detail.Length == 0 && !row.Health.HasValue) row.Detail = "Health unknown";
            }
            return row;
        }
    }
}
