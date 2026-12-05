// A text string read out of a game script's memory (Mod/Cutscenes.cs reads scene labels and playback lists this way).
// A read the loader cut short leaves the buffer smaller than the slots expect (0.9.0-beta.8.7 logs: IndexOutOfRange
// every tick), so the read stops at the end of what is there as well as at a zero byte.
namespace RDR2Coop.Net
{
    public static class ScriptText
    {
        public static string Read(ulong[] mem, int at, int slots)
        {
            if (mem == null || at < 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < slots * 8 && at + i / 8 < mem.Length; i++)
            {
                byte b = (byte)(mem[at + i / 8] >> (8 * (i % 8)));
                if (b == 0) break;
                sb.Append((char)b);
            }
            return sb.ToString();
        }
    }
}
