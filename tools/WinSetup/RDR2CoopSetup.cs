// RDR2 Co-op installer for Windows (the Linux one is setup.py; same steps).
// Double-click RDR2CoopSetup.exe in the extracted download folder. It finds the game
// (Steam, Rockstar Games Launcher or Epic), downloads ScriptHookRDR2 if missing
// (checksum-checked), installs the co-op mod with its own .NET (RDR2Coop.asi + RDR2Coop\),
// configures scripts\RDR2Coop.ini, and adds the Windows Firewall rule for hosts.
//   RDR2CoopSetup.exe --uninstall [--quiet] [--game <dir>]
//   RDR2CoopSetup.exe --game <dir>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

static class Setup
{
    const string ShrUrl = "https://www.dev-c.com/files/ScriptHookRDR2_1.0.1491.17.zip";
    const string ShrPage = "https://www.dev-c.com/rdr2/scripthookrdr2/";
    // Runs inside the game, so only the exact file we tested is installed.
    const string ShrSha256 = "a3be69dcd33e6cffe316d7c17ee5c4f7fcedf0c7b7fa8cf68177398e6594c39f";
    const string GuideUrl = "https://erekle2909.github.io/rdr2-coop/";
    const string ConnectGuideUrl = "https://erekle2909.github.io/rdr2-coop/#connect";
    const string FirewallRule = "RDR2 Co-op server";

    static readonly Version ShrVersion = new Version(1, 0, 1491, 17);
    static readonly string Here = AppDomain.CurrentDomain.BaseDirectory;
    static string PatchDir => Path.Combine(Here, "enrage-coop-patch");

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            string argGame = ArgValue(args, "--game");
            if (args.Contains("--uninstall") && args.Contains("--quiet"))
            {
                string game = ResolveGameQuiet(argGame);
                if (game == null) return 1;
                UninstallCore(game, line => { });
                return 0;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new SetupForm(argGame, args.Contains("--uninstall")))
                Application.Run(form);
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "RDR2 Co-op Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static string ArgValue(string[] args, string flag)
    {
        int at = Array.IndexOf(args, flag);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    static string ResolveGameQuiet(string argGame)
    {
        if (!string.IsNullOrEmpty(argGame))
            return File.Exists(Path.Combine(argGame, "RDR2.exe")) ? argGame : null;
        return FindGames().Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    internal static string ReadVersion()
    {
        string v = Path.Combine(Here, "VERSION.txt");
        return File.Exists(v) ? File.ReadAllText(v).Trim() : "";
    }

    internal static bool HasModPayload()
    {
        return File.Exists(Path.Combine(Here, "RDR2Coop.asi"))
               && Directory.Exists(Path.Combine(Here, "RDR2Coop"));
    }

    internal static bool IsInstalledIn(string game)
    {
        if (string.IsNullOrWhiteSpace(game)) return false;
        return File.Exists(Path.Combine(game, "RDR2Coop.asi"))
               || File.Exists(Path.Combine(game, "scripts", "RDR2Coop.dll"));
    }

    // ------------------------------------------------------------ install / uninstall core
    internal sealed class InstallOptions
    {
        public string GameDir;
        public string Name;
        public bool Host;
        public string Server;
        public string Port;
        public string ShareAddress;
        public string Password;
        public bool UseEnragePatch;
        public bool DisableGuestEnrage;
        public Func<string, string> AskEnragePath;
    }

    internal static void InstallCore(InstallOptions opt, Action<string> log)
    {
        string game = opt.GameDir;
        string scripts = Path.Combine(game, "scripts");
        string nem = Path.Combine(scripts, "NemesisMod.dll");

        log("Installing to: " + game);
        InstallScriptHook(game, log);
        Directory.CreateDirectory(scripts);

        string asi = Path.Combine(game, "RDR2Coop.asi");
        string folder = Path.Combine(game, "RDR2Coop");
        string old = Path.Combine(scripts, "RDR2Coop.dll");

        // Unpacked straight into the game folder: the files are already in place (deleting first would destroy them).
        bool inPlace = string.Equals(Path.GetFullPath(Path.Combine(Here, "RDR2Coop")), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
        // The version the mod updated itself to (RDR2Coop.dll.version, written by its updater since 0.9.0-beta.19). This
        // setup re-run to change a setting used to put its own, older copy back over it (players' logs, 3 Dec).
        string installedMarker = Path.Combine(folder, "RDR2Coop.dll.version");
        string installed = File.Exists(installedMarker) && File.Exists(Path.Combine(folder, "RDR2Coop.dll")) && File.Exists(asi) ? File.ReadAllText(installedMarker).Trim() : "";
        string bundled = ReadVersion();
        bool keepNewer = !inPlace && installed.Length > 0 && bundled.Length > 0 && RDR2Coop.Net.UpdateCheck.Newer(installed, bundled);
        if (inPlace)
            log("RDR2Coop.asi and RDR2Coop\\ are already in the game folder.");
        else if (keepNewer)
            log("Co-op " + installed + " is already installed, newer than this setup's " + bundled + ": kept it (only your settings change).");
        else
        {
            ClearKeepingBackup(folder);   // keep backup\ (player saves/checkpoint) and any existing enrage-coop-patch\
            CopyDir(Path.Combine(Here, "RDR2Coop"), folder);
            File.Copy(Path.Combine(Here, "RDR2Coop.asi"), asi, true);
            log("Copied RDR2Coop.asi and RDR2Coop\\.");
        }

        if (File.Exists(old))   // old ScriptHookRDR2DotNet copy: two copies would fight
        {
            File.Delete(old);
            log("Removed old scripts\\RDR2Coop.dll (your settings are kept).");
        }

        string shdn = Path.Combine(game, "ScriptHookRDRDotNet.asi");
        if (File.Exists(shdn))   // mod loader runs enRage itself; ScriptHookRDR2DotNet would steal it
        {
            if (File.Exists(shdn + ".off")) File.Delete(shdn + ".off");
            File.Move(shdn, shdn + ".off");
            log("Switched ScriptHookRDR2DotNet off (ScriptHookRDRDotNet.asi.off) so the mod loader works properly.");
        }

        string ini = Path.Combine(scripts, "RDR2Coop.ini");
        string defaultIni = Path.Combine(Here, "scripts", "RDR2Coop.ini");
        if ((!File.Exists(ini) || !File.ReadAllText(ini).Contains("Server=")) && File.Exists(defaultIni))
            File.Copy(defaultIni, ini, true);

        var values = new Dictionary<string, string>
        {
            { "Name", opt.Name },
            { "Server", opt.Server },
            { "Port", opt.Port },
            { "Password", opt.Password },
            { "PreferHost", opt.Host ? "Yes" : "No" },
            { "RunServer", opt.Host ? "Yes" : "No" }
        };
        if (opt.Host && opt.ShareAddress != null)
            values["ShareAddress"] = opt.ShareAddress;

        SetIni(ini, values);
        log("Saved settings to " + ini);

        if (opt.Host)
            AllowThroughFirewall(game, opt.Port, log);

        if (opt.Host && opt.UseEnragePatch && Directory.Exists(PatchDir))
            InstallEnragePatch(scripts, opt.AskEnragePath, log);
        else if (opt.Host && File.Exists(nem) && !Directory.Exists(PatchDir))
            log("Note: you have enRage; it runs in your game as host (guests don't share its world).");
        else if (!opt.Host && File.Exists(nem) && opt.DisableGuestEnrage)
        {
            MoveOver(nem, nem + ".off-for-coop");
            log("Switched enRage off for guest play (uninstalling switches it back on).");
        }

        log("Done.");
    }

    internal static void UninstallCore(string game, Action<string> log)
    {
        string scripts = Path.Combine(game, "scripts");
        if (File.Exists(Path.Combine(game, "RDR2Coop.asi"))) File.Delete(Path.Combine(game, "RDR2Coop.asi"));
        if (Directory.Exists(Path.Combine(game, "RDR2Coop"))) Directory.Delete(Path.Combine(game, "RDR2Coop"), true);
        foreach (var f in new[] { "RDR2Coop.dll", "RDR2Coop.ini", "RDR2Coop.log", "RDR2Coop.Host.log", "RDR2Coop.Core.log", "RDR2Coop.lastrun" })
            if (File.Exists(Path.Combine(scripts, f))) File.Delete(Path.Combine(scripts, f));

        Netsh("advfirewall firewall delete rule name=\"" + FirewallRule + "\"");

        string dll = Path.Combine(scripts, "NemesisMod.dll");
        if (File.Exists(dll + ".off-for-coop")) { MoveOver(dll + ".off-for-coop", dll); log("Switched enRage back on."); }
        if (File.Exists(dll + ".official")) { MoveOver(dll + ".official", dll); log("Restored official enRage."); }
        if (File.Exists(dll + ".before-coop")) { MoveOver(dll + ".before-coop", dll); log("Restored previous enRage version."); }

        string shdnOff = Path.Combine(game, "ScriptHookRDRDotNet.asi.off");
        if (File.Exists(shdnOff) && !File.Exists(Path.Combine(game, "ScriptHookRDRDotNet.asi")))
        {
            File.Move(shdnOff, Path.Combine(game, "ScriptHookRDRDotNet.asi"));
            log("Switched ScriptHookRDR2DotNet back on.");
        }
        log("Co-op mod removed (ScriptHookRDR2 left intact for other mods).");
    }

    // Missing or older than the tested one: (re)installed. A failed download only logs the manual step,
    // so the mod itself still gets installed.
    static void InstallScriptHook(string game, Action<string> log)
    {
        string shr = Path.Combine(game, "ScriptHookRDR2.dll");
        Version have = null;
        if (File.Exists(shr))
            Version.TryParse((FileVersionInfo.GetVersionInfo(shr).FileVersion ?? "").Replace(',', '.').Replace(" ", ""), out have);

        bool missing = !File.Exists(shr) || !File.Exists(Path.Combine(game, "dinput8.dll"));
        if (!missing && have != null && have >= ShrVersion)
        {
            log("ScriptHookRDR2 " + have + " already installed.");
            return;
        }
        if (!missing)
            log("ScriptHookRDR2 " + (have == null ? "unknown version" : have.ToString()) + " is older than " + ShrVersion + ": updating...");

        try
        {
            DownloadScriptHook(game, log);
        }
        catch (Exception e)
        {
            log("Warning: ScriptHookRDR2 was not installed automatically (" + e.Message + ").");
            log("Download it manually from " + ShrPage + " and copy dinput8.dll + ScriptHookRDR2.dll from its bin folder to: " + game);
        }
    }

    static void DownloadScriptHook(string game, Action<string> log)
    {
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rdr2-coop");
        Directory.CreateDirectory(cache);
        string zip = Path.Combine(cache, "ScriptHookRDR2_1.0.1491.17.zip");
        if (!File.Exists(zip) || Sha256(zip) != ShrSha256)
        {
            log("Downloading ScriptHookRDR2 1.0.1491.17...");
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;   // TLS 1.2
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                wc.Headers.Add("Referer", ShrPage);
                wc.DownloadFile(ShrUrl, zip);
            }
            if (Sha256(zip) != ShrSha256)
            {
                File.Delete(zip);
                throw new Exception("downloaded file checksum did not match");
            }
        }
        using (var z = ZipFile.OpenRead(zip))
        {
            foreach (var name in new[] { "bin/ScriptHookRDR2.dll", "bin/dinput8.dll" })
                z.GetEntry(name).ExtractToFile(Path.Combine(game, Path.GetFileName(name)), true);
        }
        log("Installed ScriptHookRDR2 1.0.1491.17.");
    }

    static void ClearKeepingBackup(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var d in Directory.GetDirectories(folder))
        {
            string name = Path.GetFileName(d);
            if (!string.Equals(name, "backup", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "enrage-coop-patch", StringComparison.OrdinalIgnoreCase))
                Directory.Delete(d, true);
        }
        foreach (var f in Directory.GetFiles(folder))
            File.Delete(f);
    }

    // ------------------------------------------------------------ enRage
    static bool InstallEnragePatch(string scripts, Func<string, string> askPath, Action<string> log)
    {
        var info = File.ReadAllLines(Path.Combine(PatchDir, "patch.txt")).Where(l => l.Contains("="))
                       .ToDictionary(l => l.Substring(0, l.IndexOf('=')), l => l.Substring(l.IndexOf('=') + 1).Trim());
        string bas = info["base_sha256"], patched = info["patched_sha256"], version = info["enrage_version"];
        log("Applying enRage co-op patch " + (info.TryGetValue("patch_version", out var pv) ? pv : "?") + "...");
        string dll = Path.Combine(scripts, "NemesisMod.dll"), official = dll + ".official";

        string current = File.Exists(dll) ? Sha256(dll) : null;
        if (current == patched) { log("enRage already has the co-op patch."); return true; }
        if (current != bas && File.Exists(official) && Sha256(official) == bas) { File.Copy(official, dll, true); current = bas; }
        if (current != bas && !CopyOfficialEnrage(scripts, bas, version, askPath, log)) return false;

        File.Copy(dll, official, true);
        byte[] result = ApplyPatch(File.ReadAllBytes(dll), File.ReadAllBytes(Path.Combine(PatchDir, "NemesisMod.coop.patch")));
        if (Hex(SHA256.Create().ComputeHash(result)) != patched)
        {
            log("Warning: patched enRage checksum mismatch; enRage left untouched.");
            return false;
        }
        File.WriteAllBytes(dll, result);
        string nemIni = Path.Combine(scripts, "NemesisMod.ini");
        if (File.Exists(nemIni)) SetIni(nemIni, new Dictionary<string, string> { { "PauseWorld", "False" } });
        else File.WriteAllText(nemIni, "[Menu]\r\nPauseWorld=False\r\n");
        log("Installed enRage " + version + " + unofficial co-op patch.");
        return true;
    }

    static bool CopyOfficialEnrage(string scripts, string bas, string version, Func<string, string> askPath, Action<string> log)
    {
        string work = Path.Combine(Path.GetTempPath(), "rdr2coop-" + Guid.NewGuid().ToString("N"));
        try
        {
            string src = null;
            int i = 0;
            foreach (var z in Directory.GetFiles(Here, "*.zip"))
                src = src ?? EnrageIn(z, bas, Path.Combine(work, (i++).ToString()), log);
            src = src ?? EnrageIn(Here, bas, work, log);
            if (src != null)
                log("Using enRage found in the installer folder.");
            else if (askPath != null)
            {
                string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                string guess = Directory.Exists(downloads)
                    ? Directory.GetFiles(downloads, "*.zip").Where(f => Regex.IsMatch(Path.GetFileName(f), "enrage|nemesis", RegexOptions.IgnoreCase))
                               .OrderBy(File.GetLastWriteTime).LastOrDefault() ?? "" : "";
                if (guess.Length > 0) src = EnrageIn(guess, bas, Path.Combine(work, "guess"), log);
                if (src == null)
                {
                    string picked = askPath(version);
                    if (!string.IsNullOrWhiteSpace(picked))
                        src = EnrageIn(picked.Trim('"'), bas, Path.Combine(work, "asked"), log);
                }
            }
            if (src == null) { log("No matching enRage " + version + " found; enRage skipped."); return false; }

            string dll = Path.Combine(scripts, "NemesisMod.dll");
            if (File.Exists(dll)) File.Copy(dll, dll + ".before-coop", true);
            foreach (var f in Directory.GetFiles(src))
            {
                string n = Path.GetFileName(f), target = Path.Combine(scripts, n);
                if (n == "NemesisMod.dll" || n == "Newtonsoft.Json.dll" || (n.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && !File.Exists(target)))
                    File.Copy(f, target, true);
            }
            return true;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    static string EnrageIn(string path, string bas, string work, Action<string> log)
    {
        if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            try { ZipFile.ExtractToDirectory(path, work); } catch (InvalidDataException) { return null; }
            path = work;
        }
        if (!Directory.Exists(path)) return null;
        foreach (var dll in Directory.GetFiles(path, "NemesisMod.dll", SearchOption.AllDirectories))
        {
            if (Sha256(dll) == bas) return Path.GetDirectoryName(dll);
            log(dll + " is a different enRage version.");
        }
        return null;
    }

    // RDCOPAT1: bsdiff's control/diff/extra blocks, each raw-deflate compressed.
    internal static byte[] ApplyPatch(byte[] old, byte[] patch)
    {
        if (Encoding.ASCII.GetString(patch, 0, 8) != "RDCOPAT1") throw new InvalidDataException("not an RDCOPAT1 patch");
        long newSize = BitConverter.ToInt64(patch, 8);
        int lc = (int)BitConverter.ToInt64(patch, 16), ld = (int)BitConverter.ToInt64(patch, 24), le = (int)BitConverter.ToInt64(patch, 32);
        byte[] ctrl = Inflate(patch, 40, lc), diff = Inflate(patch, 40 + lc, ld), extra = Inflate(patch, 40 + lc + ld, le);
        var result = new byte[newSize];
        long oldPos = 0, newPos = 0; int ci = 0, di = 0, ei = 0;
        while (newPos < newSize)
        {
            long x = Offtin(ctrl, ci), y = Offtin(ctrl, ci + 8), z = Offtin(ctrl, ci + 16);
            ci += 24;
            if (x < 0 || y < 0 || newPos + x + y > newSize) throw new InvalidDataException("corrupt patch");
            for (long i = 0; i < x; i++)
            {
                long o = oldPos + i;
                result[newPos + i] = (byte)(diff[di + i] + (o >= 0 && o < old.Length ? old[o] : 0));
            }
            di += (int)x; newPos += x; oldPos += x;
            Array.Copy(extra, ei, result, newPos, y);
            ei += (int)y; newPos += y; oldPos += z;
        }
        return result;
    }

    static long Offtin(byte[] b, int at)
    {
        ulong v = BitConverter.ToUInt64(b, at);
        return (v & 0x8000000000000000UL) != 0 ? -(long)(v & 0x7FFFFFFFFFFFFFFFUL) : (long)v;
    }

    static byte[] Inflate(byte[] data, int at, int length)
    {
        using (var input = new MemoryStream(data, at, length))
        using (var d = new DeflateStream(input, CompressionMode.Decompress))
        using (var output = new MemoryStream())
        {
            d.CopyTo(output);
            return output.ToArray();
        }
    }

    // ------------------------------------------------------------ finding the game & INI
    internal static List<string> FindGames()
    {
        var dirs = new List<string>();
        foreach (var steam in new[] { Reg(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
                                      Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") })
        {
            if (steam == null) continue;
            dirs.Add(steam);
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    dirs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        var found = dirs.Select(d => Path.Combine(d, "steamapps", "common", "Red Dead Redemption 2")).ToList();
        found.Add(Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Rockstar Games\Red Dead Redemption 2", "InstallFolder"));
        string epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (Directory.Exists(epic))
            foreach (var item in Directory.GetFiles(epic, "*.item"))
            {
                string text = File.ReadAllText(item);
                var m = Regex.Match(text, "\"InstallLocation\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success && text.Contains("Red Dead Redemption 2")) found.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
        return found.Where(d => d != null && File.Exists(Path.Combine(d, "RDR2.exe")))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
    }

    static string Reg(string key, string value)
    {
        try { return Registry.GetValue(key, value, null) as string; } catch (Exception) { return null; }
    }

    internal static Dictionary<string, string> ReadIni(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
            int eq = line.IndexOf('=');
            if (eq > 0) map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        return map;
    }

    static void SetIni(string path, Dictionary<string, string> values)
    {
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        foreach (var kv in values)
        {
            var re = new Regex("^" + Regex.Escape(kv.Key) + "=[^\\r\\n]*", RegexOptions.Multiline);
            var coop = new Regex(@"^\[Coop\][ \t]*\r?$", RegexOptions.Multiline);
            if (re.IsMatch(text)) text = re.Replace(text, m => kv.Key + "=" + kv.Value, 1);
            else if (coop.IsMatch(text)) text = coop.Replace(text, m => m.Value.TrimEnd('\r') + "\r\n" + kv.Key + "=" + kv.Value, 1);
            else text += "\r\n" + kv.Key + "=" + kv.Value + "\r\n";
        }
        File.WriteAllText(path, text);
    }

    static void AllowThroughFirewall(string game, string port, Action<string> log)
    {
        Netsh("advfirewall firewall delete rule name=\"" + FirewallRule + "\"");
        bool ok = Netsh("advfirewall firewall add rule name=\"" + FirewallRule + "\" dir=in action=allow protocol=UDP localport=" + port +
                        " program=\"" + Path.Combine(game, "RDR2.exe") + "\" profile=any");
        log(ok ? "Windows Firewall: allowed RDR2.exe on UDP " + port + "."
               : "Could not add Windows Firewall rule automatically: allow RDR2 when Windows asks.");
    }

    static bool Netsh(string args)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("netsh", args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    static void MoveOver(string from, string to)
    {
        if (File.Exists(to)) File.Delete(to);
        File.Move(from, to);
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    static string Sha256(string path)
    {
        using (var s = File.OpenRead(path)) return Hex(SHA256.Create().ComputeHash(s));
    }

    static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("x2")));

    internal static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Could not open browser: " + ex.Message + "\n\nURL: " + url, "RDR2 Co-op Setup"); }
    }

    // ------------------------------------------------------------ Windows Forms GUI
    sealed class SetupForm : Form
    {
        static readonly Color HeaderBg = Color.FromArgb(16, 8, 6);
        static readonly Color HeaderRed = Color.FromArgb(178, 28, 22);
        static readonly Color HeaderBone = Color.FromArgb(238, 228, 208);
        static readonly Color HeaderSub = Color.FromArgb(214, 190, 160);
        static readonly Color BodyBg = Color.FromArgb(247, 245, 242);
        static readonly Color CardBg = Color.White;
        static readonly Color OkGreen = Color.FromArgb(28, 125, 52);
        static readonly Color ErrRed = Color.FromArgb(178, 28, 22);

        readonly ComboBox _gameBox;
        readonly Button _browseBtn;
        readonly Label _gameStatus;
        readonly Panel _zipWarnPanel;

        readonly RadioButton _hostRadio;
        readonly RadioButton _guestRadio;

        readonly TextBox _nameBox;
        readonly TextBox _passwordBox;
        readonly CheckBox _showPwCheck;
        readonly Label _pwHint;

        readonly Label _addrLabel;
        readonly TextBox _addrBox;
        readonly TextBox _portBox;
        readonly Label _addrHint;
        readonly LinkLabel _connectGuideLink;
        readonly CheckBox _enrageCheck;

        readonly TextBox _logBox;
        readonly Button _installBtn;
        readonly Button _uninstallBtn;

        readonly bool _hasPayload;
        bool _busy;
        string _loadedHostShare = "";
        string _loadedGuestServer = "";
        string _loadedPort = "27460";

        public SetupForm(string initialGame, bool startUninstall)
        {
            string ver = ReadVersion();
            Text = "RDR2 Co-op Setup" + (ver.Length > 0 ? "  (" + ver + ")" : "");
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = BodyBg;
            var bodyFont = new Font("Segoe UI", 9.5f);
            Font = bodyFont;
            ClientSize = new Size(600, 710);

            _hasPayload = HasModPayload();

            // Header
            var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = HeaderBg, Padding = new Padding(18, 12, 18, 10) };
            var accent = new Panel { Dock = DockStyle.Bottom, Height = 4, BackColor = HeaderRed };
            var titleLbl = new Label
            {
                Text = "RDR2 CO-OP SETUP" + (ver.Length > 0 ? "  \u2022  " + ver : ""),
                ForeColor = HeaderBone,
                Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(18, 11)
            };
            var subLbl = new Label
            {
                Text = "Erekle fork  \u2022  Story Mode Co-op Installer (Host && Friends)",
                ForeColor = HeaderSub,
                Font = new Font("Segoe UI", 9f),
                AutoSize = true,
                Location = new Point(20, 41)
            };
            header.Controls.Add(titleLbl);
            header.Controls.Add(subLbl);
            header.Controls.Add(accent);

            // Root scrollable-safe container
            var main = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                Padding = new Padding(16, 12, 16, 14),
                BackColor = BodyBg
            };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // Zip warning banner (hidden unless payload is missing)
            _zipWarnPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                BackColor = Color.FromArgb(253, 236, 234),
                Padding = new Padding(10, 6, 10, 6),
                Margin = new Padding(0, 0, 0, 8),
                Visible = !_hasPayload
            };
            var warnLbl = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = ErrRed,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Text = "Extract the .zip first! Right-click RDR2-Coop-<version>.zip -> Extract All..., then run RDR2CoopSetup.exe from the extracted folder."
            };
            _zipWarnPanel.Controls.Add(warnLbl);

            // 1. Game folder
            var gameGroup = MakeCard("1. Red Dead Redemption 2 Folder");
            var gameRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 32, ColumnCount = 2, Font = bodyFont };
            gameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            gameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            _gameBox = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown, Margin = new Padding(0, 2, 8, 0), Font = bodyFont };
            _browseBtn = new Button { Text = "Browse...", Dock = DockStyle.Fill, Margin = new Padding(0, 1, 0, 1), Font = bodyFont };
            gameRow.Controls.Add(_gameBox, 0, 0);
            gameRow.Controls.Add(_browseBtn, 1, 0);
            _gameStatus = new Label { Dock = DockStyle.Top, Height = 20, Font = new Font("Segoe UI", 8.5f), Padding = new Padding(0, 3, 0, 0) };
            gameGroup.Controls.Add(_gameStatus);
            gameGroup.Controls.Add(gameRow);
            gameGroup.Height = 88;

            // 2. Role
            var roleGroup = MakeCard("2. What Is Your Role?");
            _hostRadio = new RadioButton
            {
                Text = "I am HOSTING  (only 1 person — friends connect to my game)",
                Dock = DockStyle.Top,
                Height = 25,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _guestRadio = new RadioButton
            {
                Text = "I am JOINING a friend  (guest — load a save past Chapter 1)",
                Dock = DockStyle.Top,
                Height = 25,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Checked = true
            };
            roleGroup.Controls.Add(_guestRadio);
            roleGroup.Controls.Add(_hostRadio);
            roleGroup.Height = 86;

            // 3. Player & password
            var playerGroup = MakeCard("3. Name && Room Password");
            var playerGrid = new TableLayoutPanel { Dock = DockStyle.Top, Height = 82, ColumnCount = 3, Font = bodyFont };
            playerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126f));
            playerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            playerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70f));
            playerGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            playerGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            playerGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));

            var nameLbl = new Label { Text = "In-game name:", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Font = bodyFont };
            _nameBox = new TextBox { Dock = DockStyle.Fill, Text = Environment.UserName, Font = bodyFont };
            var pwLbl = new Label { Text = "Room password:", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Font = bodyFont };
            _passwordBox = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, Font = bodyFont };
            _showPwCheck = new CheckBox { Text = "Show", Dock = DockStyle.Fill, Margin = new Padding(8, 2, 0, 0), Font = bodyFont };
            _pwHint = new Label { Text = "Ask the host for their room password.", ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.5f), Dock = DockStyle.Fill };

            playerGrid.Controls.Add(nameLbl, 0, 0);
            playerGrid.Controls.Add(_nameBox, 1, 0);
            playerGrid.SetColumnSpan(_nameBox, 2);
            playerGrid.Controls.Add(pwLbl, 0, 1);
            playerGrid.Controls.Add(_passwordBox, 1, 1);
            playerGrid.Controls.Add(_showPwCheck, 2, 1);
            playerGrid.Controls.Add(_pwHint, 1, 2);
            playerGrid.SetColumnSpan(_pwHint, 2);
            playerGroup.Controls.Add(playerGrid);
            playerGroup.Height = 114;

            // 4. Connection (Host Playit/Port OR Guest Server/Port)
            var connGroup = MakeCard("4. Internet / CGNAT Connection");
            var connGrid = new TableLayoutPanel { Dock = DockStyle.Top, Height = 50, ColumnCount = 2, Font = bodyFont };
            connGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            connGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
            connGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 20f));
            connGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));

            _addrLabel = new Label { Text = "Host's address:", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f) };
            var portLbl = new Label { Text = "Port:", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f), Margin = new Padding(8, 0, 0, 0) };
            _addrBox = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 0), Font = bodyFont };
            _portBox = new TextBox { Dock = DockStyle.Fill, Text = "27460", Margin = new Padding(8, 2, 0, 0), Font = bodyFont };

            connGrid.Controls.Add(_addrLabel, 0, 0);
            connGrid.Controls.Add(portLbl, 1, 0);
            connGrid.Controls.Add(_addrBox, 0, 1);
            connGrid.Controls.Add(_portBox, 1, 1);

            _addrHint = new Label { Dock = DockStyle.Top, Height = 34, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.5f), Padding = new Padding(0, 4, 0, 0) };
            _connectGuideLink = new LinkLabel { Text = "Stuck on CGNAT / port forwarding? Open Playit.gg & Tailscale visual guide", Dock = DockStyle.Top, Height = 20, Font = new Font("Segoe UI", 8.5f), UseMnemonic = false };
            _enrageCheck = new CheckBox
            {
                Text = "Install enRage (Nexus mod 10967) with the unofficial co-op patch",
                Dock = DockStyle.Top,
                Height = 22,
                Font = bodyFont,
                Visible = false
            };

            connGroup.Controls.Add(_enrageCheck);
            connGroup.Controls.Add(_connectGuideLink);
            connGroup.Controls.Add(_addrHint);
            connGroup.Controls.Add(connGrid);
            connGroup.Height = 152;

            // 5. Log + Buttons
            _logBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White,
                Font = new Font("Consolas", 8.5f),
                Margin = new Padding(0, 4, 0, 8)
            };

            var btnRow = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 40, ColumnCount = 3 };
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118f));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));

            var onlineGuideLink = new LinkLabel { Text = "Open Online Setup Guide", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f) };
            _uninstallBtn = new Button { Text = "Uninstall", Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 2), BackColor = CardBg };
            _installBtn = new Button
            {
                Text = "Install / Update",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 2),
                BackColor = HeaderRed,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _installBtn.FlatAppearance.BorderSize = 0;

            btnRow.Controls.Add(onlineGuideLink, 0, 0);
            btnRow.Controls.Add(_uninstallBtn, 1, 0);
            btnRow.Controls.Add(_installBtn, 2, 0);

            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            main.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            main.Controls.Add(_zipWarnPanel, 0, 0);
            main.Controls.Add(gameGroup, 0, 1);
            main.Controls.Add(roleGroup, 0, 2);
            main.Controls.Add(playerGroup, 0, 3);
            main.Controls.Add(connGroup, 0, 4);
            main.Controls.Add(_logBox, 0, 5);
            main.Controls.Add(btnRow, 0, 6);

            Controls.Add(main);
            Controls.Add(header);

            // Populate detected game folders
            var games = FindGames();
            if (!string.IsNullOrWhiteSpace(initialGame) && File.Exists(Path.Combine(initialGame, "RDR2.exe")))
            {
                if (!games.Contains(initialGame, StringComparer.OrdinalIgnoreCase))
                    games.Insert(0, initialGame);
            }
            foreach (var g in games) _gameBox.Items.Add(g);
            if (_gameBox.Items.Count > 0) _gameBox.SelectedIndex = 0;

            // Wire events
            _browseBtn.Click += (s, e) => BrowseGame();
            _gameBox.TextChanged += (s, e) => OnGamePathChanged();
            _gameBox.SelectedIndexChanged += (s, e) => OnGamePathChanged();
            _hostRadio.CheckedChanged += (s, e) => OnRoleChanged();
            _guestRadio.CheckedChanged += (s, e) => OnRoleChanged();
            _showPwCheck.CheckedChanged += (s, e) => _passwordBox.UseSystemPasswordChar = !_showPwCheck.Checked;
            _addrBox.TextChanged += (s, e) => SyncPortFromAddress();
            _connectGuideLink.LinkClicked += (s, e) => OpenUrl(ConnectGuideUrl);
            onlineGuideLink.LinkClicked += (s, e) => OpenUrl(GuideUrl);
            _installBtn.Click += (s, e) => RunInstall();
            _uninstallBtn.Click += (s, e) => RunUninstall();

            OnGamePathChanged();
            OnRoleChanged();

            Shown += (s, e) =>
            {
                if (!_hasPayload)
                {
                    MessageBox.Show(
                        "Please extract (unzip) the downloaded zip file first!\n\n" +
                        "Right-click RDR2-Coop-<version>.zip -> Extract All..., open the extracted folder, and double-click RDR2CoopSetup.exe.\n\n" +
                        "Running it from inside the unopened zip preview cannot copy the mod files.",
                        "Extract Zip First",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                else if (startUninstall && IsInstalledIn(_gameBox.Text.Trim()))
                {
                    RunUninstall();
                }
            };
        }

        static GroupBox MakeCard(string title)
        {
            return new GroupBox
            {
                Text = title,
                Dock = DockStyle.Top,
                Padding = new Padding(12, 8, 12, 8),
                Margin = new Padding(0, 0, 0, 8),
                BackColor = CardBg,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
        }

        void BrowseGame()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Select your Red Dead Redemption 2 folder (the folder containing RDR2.exe)";
                if (Directory.Exists(_gameBox.Text.Trim())) dlg.SelectedPath = _gameBox.Text.Trim();
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _gameBox.Text = dlg.SelectedPath;
                    OnGamePathChanged();
                }
            }
        }

        void OnGamePathChanged()
        {
            string game = _gameBox.Text.Trim();
            bool valid = game.Length > 0 && File.Exists(Path.Combine(game, "RDR2.exe"));
            if (valid)
            {
                _gameStatus.Text = "RDR2.exe found.";
                _gameStatus.ForeColor = OkGreen;
                LoadExistingSettings(game);
            }
            else
            {
                _gameStatus.Text = game.Length == 0
                    ? "Game not auto-detected. Click Browse... and pick the folder containing RDR2.exe."
                    : "RDR2.exe was not found in that folder.";
                _gameStatus.ForeColor = ErrRed;
            }
            UpdateActionButtons();
        }

        void LoadExistingSettings(string game)
        {
            string iniPath = Path.Combine(game, "scripts", "RDR2Coop.ini");
            var ini = ReadIni(iniPath);
            if (ini.Count == 0) return;

            if (ini.TryGetValue("Name", out var n) && n.Length > 0 && !string.Equals(n, "Player", StringComparison.OrdinalIgnoreCase))
                _nameBox.Text = n;
            if (ini.TryGetValue("Password", out var pw))
                _passwordBox.Text = pw;
            if (ini.TryGetValue("Port", out var p) && p.Length > 0)
                _loadedPort = p;
            if (ini.TryGetValue("ShareAddress", out var sa))
                _loadedHostShare = sa;
            if (ini.TryGetValue("Server", out var srv))
                _loadedGuestServer = srv == "127.0.0.1" ? "" : srv;

            bool isHost = (ini.TryGetValue("RunServer", out var rs) && rs.StartsWith("y", StringComparison.OrdinalIgnoreCase))
                          || (ini.TryGetValue("PreferHost", out var ph) && ph.StartsWith("y", StringComparison.OrdinalIgnoreCase));
            _hostRadio.Checked = isHost;
            _guestRadio.Checked = !isHost;

            string nem = Path.Combine(game, "scripts", "NemesisMod.dll");
            _enrageCheck.Checked = File.Exists(nem);
            RefreshConnectionFields();
        }

        void OnRoleChanged()
        {
            bool host = _hostRadio.Checked;
            _pwHint.Text = host
                ? "Pick any password and tell your friends (required to start the server)."
                : "Ask the host for their exact room password.";
            _addrLabel.Text = host
                ? "Playit.gg tunnel address (optional, for CGNAT):"
                : "Host's address (Playit name.ply.gg:12345, Tailscale 100.x.y.z, or IP):";
            _addrHint.Text = host
                ? "In Playit: Add Tunnel -> Custom UDP -> 127.0.0.1 : 27460 -> paste the full name.ply.gg:12345 here.\r\nUsing Tailscale or same Wi-Fi? Leave Playit blank — press F10 in game for your Tailscale address."
                : "Playit needs the :port at the end. Tailscale / local IP uses port 27460.\r\nDon't have it yet? Leave blank and join inside the game with F10 twice -> F.";
            _enrageCheck.Visible = host && Directory.Exists(PatchDir);
            RefreshConnectionFields();
        }

        static bool IsPlayit(string name)
        {
            string h = (name ?? "").Trim().TrimEnd('.');
            return h.EndsWith(".ply.gg", StringComparison.OrdinalIgnoreCase) || h.EndsWith(".playit.gg", StringComparison.OrdinalIgnoreCase)
                   || h.EndsWith(".joinmc.link", StringComparison.OrdinalIgnoreCase);
        }

        void RefreshConnectionFields()
        {
            if (_hostRadio.Checked)
            {
                _addrBox.Text = _loadedHostShare;
                _portBox.Text = _loadedPort;
                _portBox.Enabled = true;
            }
            else
            {
                if (_loadedGuestServer.Length > 0 && _loadedPort != "27460" && !_loadedGuestServer.Contains(":"))
                    _addrBox.Text = _loadedGuestServer + ":" + _loadedPort;
                else
                    _addrBox.Text = _loadedGuestServer;
                _portBox.Text = _loadedPort;
                SyncPortFromAddress();
            }
        }

        void SyncPortFromAddress()
        {
            if (_hostRadio.Checked)
            {
                _loadedHostShare = _addrBox.Text.Trim();
                _portBox.Enabled = true;
                return;
            }
            string raw = _addrBox.Text.Trim();
            _loadedGuestServer = raw;
            var m = Regex.Match(raw, @"^([^:\s\[\]]+):(\d{1,5})$");
            if (m.Success)
            {
                _portBox.Text = m.Groups[2].Value;
                _portBox.Enabled = false;
            }
            else
            {
                _portBox.Enabled = true;
            }
        }

        void UpdateActionButtons()
        {
            string game = _gameBox.Text.Trim();
            bool validGame = game.Length > 0 && File.Exists(Path.Combine(game, "RDR2.exe"));
            _installBtn.Enabled = !_busy && _hasPayload && validGame;
            _uninstallBtn.Enabled = !_busy && validGame && IsInstalledIn(game);
            _gameBox.Enabled = !_busy;
            _browseBtn.Enabled = !_busy;
            _hostRadio.Enabled = !_busy;
            _guestRadio.Enabled = !_busy;
        }

        void AppendLog(string line)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(AppendLog), line); return; }
            _logBox.AppendText(line + Environment.NewLine);
        }

        void RunInstall()
        {
            string game = _gameBox.Text.Trim();
            if (!File.Exists(Path.Combine(game, "RDR2.exe")))
            {
                MessageBox.Show("Select the Red Dead Redemption 2 folder containing RDR2.exe first.", "RDR2 Co-op Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string name = _nameBox.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show("Enter your in-game name.", "RDR2 Co-op Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _nameBox.Focus();
                return;
            }

            bool host = _hostRadio.Checked;
            string rawAddr = _addrBox.Text.Trim();
            string server = host ? "127.0.0.1" : rawAddr;
            string port = _portBox.Text.Trim();
            string share = host ? rawAddr : null;

            if (!host && server.Length > 0)
            {
                var m = Regex.Match(server, @"^([^:\s\[\]]+):(\d{1,5})$");
                if (m.Success)
                {
                    server = m.Groups[1].Value;
                    port = m.Groups[2].Value;
                }
                else if (server.Any(char.IsWhiteSpace))
                {
                    MessageBox.Show("The host address cannot contain spaces.", "RDR2 Co-op Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _addrBox.Focus();
                    return;
                }
            }

            if (!int.TryParse(port, out int portNum) || portNum < 1 || portNum > 65535)
            {
                MessageBox.Show("Port must be a number between 1 and 65535 (default is 27460).", "RDR2 Co-op Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _portBox.Focus();
                return;
            }

            // Playit gives each tunnel its own public port (name.ply.gg:12345). A Playit name with 27460 or no port
            // is the PC's local port copied by mistake: friends would call it forever.
            string playitAddr = host ? share : server;
            int playitPort = portNum;
            var pm = Regex.Match(playitAddr ?? "", @"^([^:\s\[\]]+)(?::(\d{1,5}))?$");
            if (pm.Success && host) playitPort = pm.Groups[2].Success ? int.Parse(pm.Groups[2].Value) : portNum;
            if (pm.Success && IsPlayit(pm.Groups[1].Value) && (playitPort == 27460 || (host && playitPort == portNum)))
            {
                var ans = MessageBox.Show(
                    "This Playit address has no Playit port (or uses " + playitPort + ", the game's own port on the host's PC).\n\n" +
                    "Playit gives every tunnel its own port: copy the WHOLE address the Playit app shows, like name.ply.gg:12345.\n\n" +
                    "Use this address anyway?",
                    "Check the Playit port",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (ans != DialogResult.Yes) { _addrBox.Focus(); return; }
            }

            string password = _passwordBox.Text.Trim();
            if (password.Length == 0 && (host || server.Length > 0))
            {
                MessageBox.Show(
                    host ? "Enter a room password (your friends will type the same password to join)."
                         : "Enter the host's room password (or clear the host address to configure it in game later).",
                    "RDR2 Co-op Setup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                _passwordBox.Focus();
                return;
            }

            bool disableGuestEnrage = false;
            string nem = Path.Combine(game, "scripts", "NemesisMod.dll");
            if (!host && File.Exists(nem))
            {
                var ans = MessageBox.Show(
                    "enRage runs on the host only for now (a second copy on a guest grows its own separate world).\n\n" +
                    "Switch your enRage off while playing co-op as a guest?\n(Uninstalling switches it back on.)",
                    "enRage Detected",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                disableGuestEnrage = ans == DialogResult.Yes;
            }

            var opt = new InstallOptions
            {
                GameDir = game,
                Name = name,
                Host = host,
                Server = server,
                Port = portNum.ToString(),
                ShareAddress = share,
                Password = password,
                UseEnragePatch = host && _enrageCheck.Visible && _enrageCheck.Checked,
                DisableGuestEnrage = disableGuestEnrage,
                AskEnragePath = PromptEnragePath
            };

            _logBox.Clear();
            _busy = true;
            UpdateActionButtons();

            Task.Run(() =>
            {
                try
                {
                    InstallCore(opt, AppendLog);
                    BeginInvoke(new Action(() =>
                    {
                        _busy = false;
                        UpdateActionButtons();
                        string nextSteps = host
                            ? "Installation complete!\n\n" +
                              "Next steps (Host):\n" +
                              "1. Launch RDR2 and load Story Mode first.\n" +
                              "2. Press F10 in game to check your share address.\n" +
                              "3. If using Playit.gg, keep the Playit app open while hosting.\n" +
                              "   (In game: Insert or Ctrl+Shift+R reloads the mod.)"
                            : "Installation complete!\n\n" +
                              "Next steps (Friend):\n" +
                              "1. Wait for the host to load into Story Mode.\n" +
                              "2. Launch RDR2 and load a Story Mode save PAST Chapter 1 (Chapter 2+).\n" +
                              "3. You will connect automatically if you entered their address, or press F10 twice -> F in game to type it.";
                        MessageBox.Show(this, nextSteps, "RDR2 Co-op Installed", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _busy = false;
                        UpdateActionButtons();
                        AppendLog("ERROR: " + ex.Message);
                        MessageBox.Show(this, ex.Message, "Install Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            });
        }

        string PromptEnragePath(string version)
        {
            if (InvokeRequired)
                return (string)Invoke(new Func<string, string>(PromptEnragePath), version);

            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Select your official enRage " + version + " zip (or NemesisMod.dll)";
                dlg.Filter = "enRage archive or DLL (*.zip;NemesisMod.dll)|*.zip;NemesisMod.dll|All files (*.*)|*.*";
                return dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null;
            }
        }

        void RunUninstall()
        {
            string game = _gameBox.Text.Trim();
            if (!IsInstalledIn(game)) return;
            var confirm = MessageBox.Show(
                this,
                "Remove RDR2 Co-op from:\n" + game + "\n\n(ScriptHookRDR2 will be kept for your other mods.)",
                "Confirm Uninstall",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            _logBox.Clear();
            _busy = true;
            UpdateActionButtons();

            Task.Run(() =>
            {
                try
                {
                    UninstallCore(game, AppendLog);
                    BeginInvoke(new Action(() =>
                    {
                        _busy = false;
                        UpdateActionButtons();
                        MessageBox.Show(this, "RDR2 Co-op has been uninstalled.", "Uninstall Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
                catch (Exception ex)
                {
                    BeginInvoke(new Action(() =>
                    {
                        _busy = false;
                        UpdateActionButtons();
                        AppendLog("ERROR: " + ex.Message);
                        MessageBox.Show(this, ex.Message, "Uninstall Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }));
                }
            });
        }
    }
}
