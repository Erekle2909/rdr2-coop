// F10 > "Save logs to the Desktop": the co-op logs in one zip a player can attach to an issue, since this build
// uploads nothing. Each log is cut to its last MaxBytes and scrubbed like the uploads were (addresses, server
// names, user folders); the settings file is never included (it holds the room password).
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RDR2Coop.Net
{
    public static class LogBundle
    {
        /// <summary>The logs, relative to the game folder.</summary>
        public static readonly string[] Files =
        {
            Path.Combine("scripts", "RDR2Coop.log"), Path.Combine("scripts", "RDR2Coop.Host.log"),
            Path.Combine("scripts", "RDR2Coop.Core.log"), "ScriptHookRDR2.log",
        };

        public static string FileName(DateTime now) => "RDR2Coop-logs-" + now.ToString("yyyy-MM-dd-HHmmss") + ".zip";

        /// <summary>Writes the zip; returns how many logs went in (0: none found, and no zip is left behind).</summary>
        public static int Write(string gameDir, string zipPath, string header)
        {
            int n = 0;
            using (var file = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (var rel in Files)
                {
                    string path = Path.Combine(gameDir, rel);
                    if (!File.Exists(path)) continue;
                    string text;
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))   // the mod and loader keep writing
                    using (var r = new StreamReader(f, Encoding.UTF8)) text = r.ReadToEnd();
                    using (var w = new StreamWriter(zip.CreateEntry(Path.GetFileName(rel)).Open(), new UTF8Encoding(false)))
                        w.Write(LogShare.Scrub(LogShare.Tail(text)));
                    n++;
                }
                if (n > 0)
                    using (var w = new StreamWriter(zip.CreateEntry("README.txt").Open(), new UTF8Encoding(false)))
                        w.Write(header + "\r\nAddresses, server names and user folders were removed from these logs; your player name is still in them.\r\n");
            }
            if (n == 0) File.Delete(zipPath);
            return n;
        }
    }
}
