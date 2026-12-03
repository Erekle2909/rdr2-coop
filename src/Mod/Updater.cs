// Self-updater and manual channel switcher. A background check reads the newest release's
// latest.txt from GitHub at start and every 30 minutes after. A new release is offered at once
// (F10 twice > Update) and installs itself only a day after this game first saw it; every update
// keeps the version it replaced (RDR2Coop.dll.prev) for the More tab's "Go back".
// With [Coop] AutoUpdate=Yes (default), a newer release's RDR2Coop.net9.dll and RSA signature
// are downloaded in the background, verified against UpdateCheck.ReleaseKey, written in place
// of RDR2Coop\RDR2Coop.dll (loaded from bytes, never file-locked), and hot-reloaded automatically
// via scripts\RDR2Coop.reload whenever the player isn't in an active session, guest story or cutscene
// (otherwise staged on disk and loaded as soon as the session ends or on next launch).
// [Coop] AutoUpdate=No keeps the notice + one-press F10 twice > Update flow; [Coop] UpdateCheck=No
// turns update checks off altogether. Settings in RDR2Coop.ini are never touched.
using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class Updater
    {
        const string Releases = "https://github.com/Erekle2909/rdr2-coop/releases";   // this fork's releases, signed with its own key (UpdateCheck.ReleaseKey)
#if NET48
        const string Asset = "RDR2Coop.dll";        // the SHDN build: the name every installed mod already downloads
#else
        const string Asset = "RDR2Coop.net9.dll";   // the build for our own .NET 9 loader; installed as RDR2Coop\RDR2Coop.dll
#endif
        const int MaxBytes = 20 << 20;   // the mod is well under 1 MB; anything this big isn't it
        const int MaxZipBytes = 120 << 20;   // the loader zip with its .NET runtime is about 40 MB
        public const int CheckEveryMs = 30 * 60_000;
        bool _quiet;   // "x is the newest" is logged on the first check only
        readonly System.Collections.Generic.HashSet<string> _missing = new System.Collections.Generic.HashSet<string>();   // channels with no release (404): said once

        // A failed check, logged; a channel that has no release at all (this fork publishes every beta as
        // "latest", so it has no beta-channel release) is said once, not at every check.
        void Failed(string what, string path, Exception e)
        {
            bool missing = (e as WebException)?.Response is HttpWebResponse r && r.StatusCode == HttpStatusCode.NotFound;
            if (!missing) { CoopScript.Log($"{what} ({path}): " + e.Message); return; }
            lock (_missing) if (!_missing.Add(path)) return;
            CoopScript.Log($"{what}: no release at {path} (fine: not every channel has one); not checked again this session");
        }
        readonly ManualResetEvent _stop = new ManualResetEvent(false);   // the mod stops: the check loop ends (a sleeping thread kept the old copy in memory after Insert)
        readonly object _gate = new object();
        // Process-wide, so it outlives the script reload: the version an auto-update last hot-loaded. If the reloaded mod
        // still says it's older (a release whose dll doesn't match its latest.txt), it isn't fetched and reloaded again.
        const string AutoLoadedKey = "rdr2coop.autoLoadedTo";
        string _zipSaid, _refused;   // a zip-only or bad-signature release: acted on once
        readonly string _dll;
        readonly bool _autoUpdate;
        volatile string _available, _note;
        volatile string _other;   // the other channel's version (stable on a beta, the beta on stable), for the menu's switch
        volatile bool _busy, _done;
        volatile string _installed, _installedKind;   // what the last download put in place (an update or a switch)
#if !NET48
        volatile bool _reloadPending, _forceReload, _reloadTriggered;
        bool _deferSaid;
#endif
        // Three tracks: stable, the beta (0.9.0-beta.x, the big new things) and the fixes beta (x.y.z-rc.n, the next
        // stable's small fixes early; the author, 30 Oct: "a 2nd beta that is just a beta for the small fixes"). An rc
        // follows the rc channel and goes on to the stable it leads to; it's never moved onto the beta.
        static bool IsRc => BuildInfo.Version.Contains("-rc");
        static bool IsBeta => BuildInfo.Version.Contains("-") && !IsRc;
        const string RcChannel = "/download/rc-channel/latest.txt";
        volatile string _rc;   // on stable: the fixes beta to try; on an rc: the stable to go back to

        public const long AutoDelaySeconds = 24 * 3600;
        // RDR2Coop.dll.state beside the mod: when this game first saw a release, and the version the player went back from.
        string StatePath => _dll + ".state";
        // The mod as it was before the last update (kept for going back) and its version.
        string PrevPath => _dll + ".prev";
        readonly string _prev;   // the kept version, read once at the start; null when there's none to go back to

        // RDR2Coop.dll.version: the version the updater (or a rollback) last put in place. Players' logs (3 Dec): 5 of 23
        // self-updates were undone before the next start, always back to the version the player first installed, by an
        // older RDR2CoopSetup.exe run again (it copies its own files), an old zip or a mod manager. Said, and the updater
        // installs the newer one again; the setup from this version on keeps a newer mod.
        string VersionPath => _dll + ".version";

        void CheckNotPutBack()
        {
            try
            {
                string want = File.Exists(VersionPath) ? File.ReadAllText(VersionPath).Trim() : "";
                if (want.Length > 0 && UpdateCheck.Newer(want, BuildInfo.Version))
                {
                    CoopScript.Log($"update: {want} was installed, but RDR2Coop.dll is {BuildInfo.Version} again: something put the old file back (an older RDR2CoopSetup.exe run again, an old zip unpacked over it, or a mod manager)");
                    _note = $"Co-op went back to {BuildInfo.Version} after updating to {want}: an older setup or zip put it back. F10 twice > Update, and use the newest setup.";
                }
                else if (want != BuildInfo.Version) File.WriteAllText(VersionPath, BuildInfo.Version);
            }
            catch (Exception e) { CoopScript.Log("update: couldn't read or write " + VersionPath + ": " + e.Message); }
        }

        void MarkInstalled(string v)
        {
            try { File.WriteAllText(VersionPath, v); }
            catch (Exception e) { CoopScript.Log("update: couldn't write " + VersionPath + ": " + e.Message); }
        }

        UpdateCheck.UpdateState ReadState()
        {
            try { return File.Exists(StatePath) ? UpdateCheck.ParseUpdateState(File.ReadAllText(StatePath)) : new UpdateCheck.UpdateState(); }
            catch (Exception) { return new UpdateCheck.UpdateState(); }
        }

        void WriteState(UpdateCheck.UpdateState st)
        {
            try { File.WriteAllText(StatePath, UpdateCheck.FormatUpdateState(st)); }
            catch (Exception e) { CoopScript.Log("update: couldn't save " + StatePath + ": " + e.Message); }
        }

        public Updater(string dllPath, bool check, bool autoUpdate = true)
        {
            _dll = dllPath;
            _autoUpdate = autoUpdate;
            try { File.Delete(_dll + ".new"); } catch (Exception) { }   // left by an update that stopped half way
            CheckNotPutBack();
            try
            {
                string pv = File.Exists(PrevPath) && File.Exists(PrevPath + ".version") ? File.ReadAllText(PrevPath + ".version").Trim() : null;
                _prev = string.IsNullOrEmpty(pv) || pv == BuildInfo.Version ? null : pv;
            }
            catch (Exception) { _prev = null; }
            if (check) new Thread(CheckLoop) { IsBackground = true, Name = "RDR2Coop.UpdateCheck" }.Start();
        }

        /// <summary>The mod stops: no more checks.</summary>
        public void Stop() => _stop.Set();

        // The newer version on offer, or null (none, or already installed).
        public string Available => _done ? null : _available;

        public bool IsInstalled => _done;

        public string StatusNote =>
#if !NET48
            _reloadPending && !_reloadTriggered && _installed != null ? $"{_installed} ready (loads after session, or F10 twice)" :
#endif
            Available != null ? $"{Available} is out: F10 twice > Update" : null;

        // The co-op menu's row, or null when there's nothing to offer.
        public string MenuLabel => _available == null ? null
            : _done ? (_installed == _available
#if NET48
                ? $"Updated to {_available}: press Insert to load it"
#else
                ? (_reloadTriggered ? $"Loading Co-op {_available}..." : $"Load updated Co-op {_available} now (Enter)")
#endif
                : null)
            : _busy ? $"Updating to {_available}..." : $"Update to {_available} (Enter)";

        // The More tab's switch between stable and the beta (the author, 29 Oct: "easier to switch between stable and beta
        // from the in game F10 menu instead of having to swap out files manually"). The mod file only, like an update;
        // settings stay. null when there's nothing to switch to.
        public string SwitchLabel => _other == null ? null
            : _done ? (_installed == _other
#if NET48
                ? $"Switched to {_other}: press Insert to load it"
#else
                ? (_reloadTriggered ? $"Loading {_other}..." : $"Load {_other} now (Enter)")
#endif
                : null)
            : _busy ? $"Switching to {_other}..." : IsBeta ? $"Switch to stable {_other} (Enter)" : $"Try the beta {_other} (Enter)";

        public string SwitchHelp => IsBeta
            ? "Goes back to the stable version: downloads it, checks it's signed by the mod, and loads it in place of this beta. Your settings stay. Everyone in a session needs the same version."
            : "Tries the newest beta: downloads it, checks it's signed by the mod, and loads it in place. Your settings stay; the menu offers stable again from the beta. Some beta features also need the beta's own download (the zip).";

        // A line for the screen, once.
        public string TakeNote() { var n = _note; _note = null; return n; }

        volatile bool _moved;
        /// <summary>True once, after the move to the new loader: the game has to restart.</summary>
        public bool TakeMoved() { bool m = _moved; _moved = false; return m; }

        void CheckLoop()
        {
#if NET48
            if (MoveToLoader()) return;   // the next start is the loader's, with its own update check
#endif
            for (;;)
            {
                Check();
                _quiet = true;
                if (_done || _stop.WaitOne(CheckEveryMs)) return;   // updated (the next start checks again), or the mod stopped
            }
        }

        void Check()
        {
            string v = Offered("/latest/download/latest.txt");
            if (v == null && IsBeta) v = Offered("/download/beta-channel/latest.txt");
            if (v == null && IsRc) v = Offered(RcChannel);
            _rc = IsRc ? Back() : TryRc();   // every track offers the other two (the author, 30 Oct: switch to rc versions the same way)
            _other = Other(IsBeta ? "/latest/download/latest.txt" : "/download/beta-channel/latest.txt");
            if (v == null || _busy || _done) return;
            bool first = v != _available;
            _available = v;
            if (first) CoopScript.Log($"update check: {v} is out; this is {BuildInfo.Version}");
            string looped = AppDomain.CurrentDomain.GetData(AutoLoadedKey) as string;
            // A new release isn't installed on its own for a day after this game first saw it (the user, 3 Dec: an update can
            // break things too, so a broken release can be pulled before it reaches everyone); F10 twice > Update installs it now.
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool due;
            string skip;
            lock (_gate)
            {
                var st = ReadState();
                if (st.Seen != v) { st.Seen = v; st.SeenAt = now; WriteState(st); }
                due = UpdateCheck.AutoInstallDue(v, st.Seen, st.SeenAt, now, AutoDelaySeconds);
                skip = st.Skip;
            }
            if (_autoUpdate && v != skip && due && UpdateCheck.ShouldAutoInstall(v, _refused, looped))
            {
                Install(v, "auto-update");
                return;
            }
            if (_autoUpdate && first && v == looped)
                CoopScript.Log($"update: {v} was auto-loaded already but this is still {BuildInfo.Version}; not auto-updating again until the game restarts");
            if (first && _autoUpdate && v == skip) CoopScript.Log($"update: {v} isn't installed on its own (you went back from it); F10 twice > Update still offers it");
            else if (first && _autoUpdate && !due) CoopScript.Log($"update: {v} installs itself a day after it was first seen; F10 twice > Update installs it now");
            if (first) _note = $"Co-op {v} is out (you have {BuildInfo.Version}): F10 twice > Update";
        }

        // The version that latest.txt names when it's newer than this one, else null.
        string Offered(string path)
        {
            lock (_missing) if (_missing.Contains(path)) return null;   // no release there (Failed)
            try
            {
                string text = Encoding.UTF8.GetString(Get(Releases + path));
                if (!UpdateCheck.Parse(text, out string v, out _, out _)) { CoopScript.Log($"update check: {path} not understood"); return null; }
                if (!UpdateCheck.Newer(v, BuildInfo.Version)) { if (!_quiet) CoopScript.Log($"update check: {v} is the newest ({path}); this is {BuildInfo.Version}"); return null; }
                if (!NeedsZip(text)) return v;
                if (_zipSaid == v) return null;
                _zipSaid = v;
                _note = $"Co-op {v} is out: it needs the new download (zip) from {Releases}";
                CoopScript.Log($"update check: {v} needs a newer RDR2Coop.Api than the installed one: download the zip");
            }
            catch (Exception e) { Failed("update check", path, e); }
            return null;
        }

        // The other channel's version when it can be switched to with the mod file alone, else null.
        string Other(string path)
        {
            lock (_missing) if (_missing.Contains(path)) return null;   // no release there (Failed)
            try
            {
                string text = Encoding.UTF8.GetString(Get(Releases + path));
                if (!UpdateCheck.Parse(text, out string v, out _, out _) || v == BuildInfo.Version || NeedsZip(text)) return null;
                if (IsBeta == v.Contains("-")) return null;   // the same channel: that's an update, not a switch
                return v;
            }
            catch (Exception e) { Failed("switch check", path, e); return null; }
        }

        // On stable: the fixes beta when it leads to a newer stable than this one (an rc of a released stable isn't offered).
        // On the beta: the fixes beta whenever there is one (its numbers are below the beta's).
        string TryRc()
        {
            try
            {
                string text = Encoding.UTF8.GetString(Get(Releases + RcChannel));
                if (!UpdateCheck.Parse(text, out string v, out _, out _) || !v.Contains("-rc") || NeedsZip(text)) return null;
                return IsBeta || UpdateCheck.Newer(v.Split('-')[0], BuildInfo.Version) ? v : null;
            }
            catch (Exception) { return null; }   // no rc channel yet: nothing to offer
        }

        // On an rc: the stable to switch back to.
        string Back()
        {
            try
            {
                string text = Encoding.UTF8.GetString(Get(Releases + "/latest/download/latest.txt"));
                return UpdateCheck.Parse(text, out string v, out _, out _) && !v.Contains("-") && !NeedsZip(text) ? v : null;
            }
            catch (Exception e) { CoopScript.Log("switch check (stable): " + e.Message); return null; }
        }

        public string RcLabel => _rc == null ? null
            : _done ? (_installed == _rc
#if NET48
                ? $"Switched to {_rc}: press Insert to load it"
#else
                ? (_reloadTriggered ? $"Loading {_rc}..." : $"Load {_rc} now (Enter)")
#endif
                : null)
            : _busy ? $"Switching to {_rc}..." : IsRc ? $"Switch to stable {_rc} (Enter)" : IsBeta ? $"Switch to the fixes beta {_rc} (Enter)" : $"Try the fixes beta {_rc} (Enter)";

        public string RcHelp => IsRc
            ? "Goes back to the stable version, the same way as an update: signed by the mod, loads right away, your settings stay."
            : "The fixes beta: the stable version plus the next version's small fixes, early, without the beta's big new things. It updates itself to the next stable. Signed by the mod, loads right away, your settings stay.";

        /// <summary>The menu's switch between stable and the fixes beta.</summary>
        public void SwitchRc()
        {
#if !NET48
            if (_done && _reloadPending && !_reloadTriggered) { _forceReload = true; return; }
#endif
            Install(_rc, "switch");
        }

        // Whether the release wants a newer RDR2Coop.Api than the one installed (the mod alone can't be swapped in then).
        static bool NeedsZip(string latest)
        {
#if NET48
            return false;   // ScriptHookRDR2DotNet's API isn't ours to update
#else
            return Version.TryParse(UpdateCheck.Api(latest) ?? "", out Version need) && need > typeof(RDR2.Script).Assembly.GetName().Version;
#endif
        }

        // The menu's Update: download, check the signature, swap the file (all off the game's thread), or hot-reload an already staged update.
        public void Begin()
        {
#if !NET48
            if (_done && _reloadPending && !_reloadTriggered) { _forceReload = true; return; }
#endif
            Install(_available, "update");
        }

        /// <summary>The menu's switch to the other channel.</summary>
        public void Switch()
        {
#if !NET48
            if (_done && _reloadPending && !_reloadTriggered) { _forceReload = true; return; }
#endif
            Install(_other, "switch");
        }

        void Install(string v, string what)
        {
            lock (_gate)
            {
                if (v == null || _busy || _done) return;
                _busy = true;
            }
            new Thread(() =>
            {
                try
                {
                    byte[] dll = Get($"{Releases}/download/v{v}/{Asset}"), sig = Get($"{Releases}/download/v{v}/{Asset}.sig");
                    if (!UpdateCheck.Verify(dll, sig, UpdateCheck.ReleaseKey))
                    {
                        _refused = v;
                        _note = "Co-op update refused: the download isn't signed with the mod's release key";
                        CoopScript.Log($"update: {v} refused, signature doesn't match the release key");
                        return;
                    }
#if !NET48
                    if (!ReferencesApi(dll))   // both builds are signed with the same key; Core would silently skip the SHDN one
                    {
                        _refused = v;
                        _note = "Co-op update refused: the download isn't the build for this loader";
                        CoopScript.Log($"update: {v} refused, {Asset} doesn't reference RDR2Coop.Api (the ScriptHookRDR2DotNet build uploaded under the wrong name?)");
                        return;
                    }
#endif
                    File.WriteAllBytes(_dll + ".new", dll);
                    try   // keep the running version, so the menu can go back to it
                    {
                        if (File.Exists(_dll))
                        {
                            File.Copy(_dll, PrevPath, true);
                            File.WriteAllText(PrevPath + ".version", BuildInfo.Version);
                        }
                    }
                    catch (Exception e) { CoopScript.Log("update: couldn't keep the current version to go back to: " + e.Message); }
                    File.Copy(_dll + ".new", _dll, true);
                    File.Delete(_dll + ".new");
                    MarkInstalled(v);
                    _installed = v;
                    _installedKind = what;
                    _done = true;
#if NET48
                    _note = $"Co-op {(what == "switch" ? "switched" : "updated")} to {v}: press Insert to load it (or restart the game)";
#else
                    _reloadPending = true;
                    if (what != "auto-update") _forceReload = true;
#endif
                    CoopScript.Log($"{what}: installed {v} ({dll.Length} bytes, signature good)");
                }
                catch (Exception e)
                {
                    if (what != "auto-update") _note = $"Co-op {what} failed: " + e.Message;
                    CoopScript.Log($"{what} failed: " + e);
                }
                finally { lock (_gate) _busy = false; }
            }) { IsBackground = true, Name = "RDR2Coop.Update" }.Start();
        }

#if !NET48
        // The More tab's way back: the version kept by the last update, put back and loaded. That version isn't then
        // installed on its own again (a newer one still is); F10 twice > Update still offers it.
        public string RollbackLabel => _prev == null || _done ? null : _busy ? null : $"Go back to {_prev} (Enter)";

        public string RollbackHelp => $"Puts back {_prev}, the version you had before the last update, and loads it. Your settings stay. "
            + $"{BuildInfo.Version} won't install itself again; a newer version still will. Everyone in a session needs the same version.";

        public void Rollback()
        {
            lock (_gate)
            {
                if (_prev == null || _busy || _done) return;
                _busy = true;
            }
            try
            {
                File.Copy(PrevPath, _dll + ".new", true);
                File.Copy(_dll + ".new", _dll, true);
                File.Delete(_dll + ".new");
                MarkInstalled(_prev);   // going back on purpose isn't a file put back
                lock (_gate) { var st = ReadState(); st.Skip = BuildInfo.Version; WriteState(st); }
                _installed = _prev;
                _installedKind = "rollback";
                _done = true;
                _reloadPending = true;
                _forceReload = true;
                CoopScript.Log($"rollback: {_prev} put back in place of {BuildInfo.Version}; {BuildInfo.Version} won't be auto-installed again");
            }
            catch (Exception e)
            {
                _note = "Co-op: going back failed: " + e.Message;
                CoopScript.Log("rollback failed: " + e);
            }
            finally { lock (_gate) _busy = false; }
        }

        /// <summary>Called on the script thread once the player character exists: writes scripts\RDR2Coop.reload when safe.</summary>
        public void TickReload(bool canAutoReload, bool inHostStory)
        {
            if (!_reloadPending || _reloadTriggered) return;
            if (_forceReload && inHostStory)
            {
                _forceReload = false;
                _note = $"Co-op {_installed} installed: leave the host's game (or restart RDR2) so your story restores cleanly";
                return;
            }
            if (_forceReload || (_autoUpdate && canAutoReload))
            {
                TriggerReload();
                return;
            }
            if (!_deferSaid)
            {
                _deferSaid = true;
                _note = $"Co-op {_installed} downloaded: loads when your session ends (or F10 twice > Load {_installed} now)";
                CoopScript.Log($"update: {_installed} staged on disk; deferring hot-reload while session or scene is active");
            }
        }

        void TriggerReload()
        {
            string flag = UpdateCheck.ReloadFlagPath(_dll);
            if (flag == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(flag));
                AppDomain.CurrentDomain.SetData("rdr2coop.updatedTo", UpdateCheck.BuildReloadMarker(_installedKind, _installed));
                if (_installedKind == "auto-update") AppDomain.CurrentDomain.SetData(AutoLoadedKey, _installed);
                File.WriteAllText(flag, _installed ?? "");
                _reloadPending = false;
                _forceReload = false;
                _reloadTriggered = true;
                CoopScript.Log($"update: wrote {flag} to hot-reload {_installed}");
            }
            catch (Exception e)
            {
                AppDomain.CurrentDomain.SetData("rdr2coop.updatedTo", null);
                _reloadPending = false;
                _forceReload = false;
                _note = $"Co-op {(_installedKind == "switch" ? "switched" : "updated")} to {_installed}: press Insert or Ctrl+Shift+R to load it";
                CoopScript.Log("update: couldn't write reload trigger (" + e.Message + "); manual reload needed");
            }
        }
#endif

#if NET48
        // The new loader for every version (the author, 31 Oct: "it should be default now that the new loader is used for all
        // versions"): this version's loader comes from the release's own zip, signed like the dll, unpacked as the zip lays
        // it out (RDR2Coop.asi + the RDR2Coop folder; the player's scripts\RDR2Coop.ini stays). This dll goes to
        // RDR2Coop\backup: the loader won't start while scripts\RDR2Coop.dll and ScriptHookRDRDotNet.asi are both there.
        // ScriptHookRDRDotNet.asi is switched off too (renamed .off; the author, 31 Oct: "I don't care about other mod support
        // yet. Make it so it moves it out the way"): the loader runs what's in scripts\ itself then, enRage with its co-op
        // link. The asi only loads when the game starts: true = restart the game.

        bool MoveToLoader()
        {
            try
            {
                if (!File.Exists(_dll)) return false;
                string scripts = Path.GetDirectoryName(Path.GetFullPath(_dll)), game = Path.GetDirectoryName(scripts);
                string asi = Path.Combine(game, "RDR2Coop.asi"), folder = Path.Combine(game, "RDR2Coop");
                if (!File.Exists(asi) || !File.Exists(Path.Combine(folder, "RDR2Coop.dll")))   // else a loader is there already, refusing to start beside us
                {
                    string v = BuildInfo.Version, url = $"{Releases}/download/v{v}/RDR2-Coop-{v}.zip";
                    byte[] sig = Get(url + ".sig"), zip = Get(url, MaxZipBytes);   // the signature first: older releases have none
                    if (!UpdateCheck.Verify(zip, sig, UpdateCheck.ReleaseKey)) { CoopScript.Log($"new loader: {v}'s zip refused, signature doesn't match the release key"); return false; }
                    Unpack(zip, game);
                }
                string backup = Path.Combine(folder, "backup"), old = Path.Combine(backup, "RDR2Coop.dll.scripthookdotnet-" + BuildInfo.Version);
                Directory.CreateDirectory(backup);
                File.Delete(old);
                File.Move(_dll, old);
                string shdn = Path.Combine(game, "ScriptHookRDRDotNet.asi"), shdnSaid = "no ScriptHookRDRDotNet.asi";
                if (File.Exists(shdn))
                    try { File.Delete(shdn + ".off"); File.Move(shdn, shdn + ".off"); shdnSaid = "ScriptHookRDRDotNet.asi switched off (.off)"; }
                    catch (Exception e) { shdnSaid = "ScriptHookRDRDotNet.asi couldn't be switched off (" + e.Message + ")"; }
                CoopScript.Log($"new loader: {BuildInfo.Version} in place (RDR2Coop.asi + RDR2Coop folder), this ScriptHookRDR2DotNet copy moved to {old}; {shdnSaid}; restart the game");
                _moved = true;
                return true;
            }
            catch (Exception e) { CoopScript.Log("new loader: not moved yet (" + e.Message + "); the next start tries again"); return false; }
        }

        // The zip's RDR2-Coop/RDR2Coop/... and RDR2-Coop/RDR2Coop.asi into the game folder; the asi last, so the loader never
        // starts beside a half-written folder.
        static void Unpack(byte[] zip, string game)
        {
            const string Top = "RDR2-Coop/";
            string root = Path.GetFullPath(game).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            using (var z = new System.IO.Compression.ZipArchive(new MemoryStream(zip)))
            {
                var asi = z.GetEntry(Top + "RDR2Coop.asi") ?? throw new IOException("no RDR2Coop.asi in the zip");
                foreach (var e in z.Entries)
                    if (e.FullName.StartsWith(Top + "RDR2Coop/", StringComparison.Ordinal) && !e.FullName.EndsWith("/")) Extract(e, root, e.FullName.Substring(Top.Length));
                // The game loaded an older RDR2Coop.asi at start (it refused to run beside this copy): a loaded file can't be
                // overwritten but can be renamed (a tester's game, 31 Oct). Nothing loads a .asi.old-*.
                string loaded = Path.Combine(root, "RDR2Coop.asi");
                if (File.Exists(loaded)) File.Move(loaded, loaded + ".old-" + DateTime.UtcNow.Ticks);
                Extract(asi, root, "RDR2Coop.asi");
            }
        }

        static void Extract(System.IO.Compression.ZipArchiveEntry e, string root, string rel)
        {
            string to = Path.GetFullPath(Path.Combine(root, rel));
            if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("a path outside the game folder in the zip: " + e.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            using (var s = e.Open())
            using (var f = File.Create(to + ".new")) s.CopyTo(f);
            File.Copy(to + ".new", to, true);
            File.Delete(to + ".new");
        }
#endif

#if !NET48
        // Whether the assembly references RDR2Coop.Api (read from its metadata, nothing is loaded): the same test Core applies before loading a mod.
        static bool ReferencesApi(byte[] dll)
        {
            using (var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(dll)))
            {
                var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                foreach (var h in md.AssemblyReferences)
                    if (md.GetString(md.GetAssemblyReference(h).Name) == "RDR2Coop.Api") return true;
            }
            return false;
        }
#endif

        static byte[] Get(string url, int max = MaxBytes)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = req.ReadWriteTimeout = 30000;
            req.UserAgent = "RDR2Coop/" + BuildInfo.Version;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[65536];
                for (int n; (n = s.Read(buf, 0, buf.Length)) > 0;)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > max) throw new IOException("download too large");
                }
                return ms.ToArray();
            }
        }
    }
}
