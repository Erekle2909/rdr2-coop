RDR2 Co-op (Erekle fork) - installing on Windows
================================================
1. Unpack this zip anywhere, for example your Downloads folder (not inside
   the game folder).
2. Open the RDR2-Coop folder and double-click RDR2CoopSetup.exe.
   Windows may say "Windows protected your PC", because the installer isn't
   signed: click "More info", then "Run anyway". Its source is on GitHub
   (tools/WinSetup in https://github.com/Erekle2909/rdr2-coop).
   Windows then asks to let it make changes: say Yes (the game folder needs it).
3. The installer:
   - finds the game (Steam, Rockstar Games Launcher or Epic). It asks if it
     can't, or if there are several;
   - installs ScriptHookRDR2 1.0.1491.17 when it's missing or older
     (downloaded from dev-c.com and checksum-checked). If the download fails,
     it says what to do by hand and installs the mod anyway;
   - installs the co-op mod with its own .NET (nothing else to install);
   - asks your name, whether your game runs the server (the host says yes),
     the server's address (everyone else), the port and the room password;
   - removes an older copy of the mod (scripts\RDR2Coop.dll) and switches
     ScriptHookRDR2DotNet off (ScriptHookRDRDotNet.asi.off), so the two
     don't fight. Your settings are kept.
4. Start the game and load a story save. A subtitle says when you've joined.
   F10 shows the co-op status and menu.

Run RDR2CoopSetup.exe again to change your settings, update, or uninstall
(type U). Something wrong? F10 > "Save logs to the Desktop" and attach that
zip to an issue: https://github.com/Erekle2909/rdr2-coop/issues
Installing by hand, and playing over the internet: README-PLAYERS.txt.
