RDR2 Co-op (Erekle fork) - installing on Windows
================================================
1. Right-click the downloaded zip -> "Extract All..." into a normal folder such
   as Downloads\RDR2-Coop (NOT inside the game folder, and do NOT run the
   installer from inside the unopened zip preview).
2. Open the extracted RDR2-Coop folder and double-click RDR2CoopSetup.exe.
   Windows may say "Windows protected your PC", because the installer isn't
   signed: click "More info", then "Run anyway". Its source is on GitHub
   (tools/WinSetup in https://github.com/Erekle2909/rdr2-coop).
   Windows then asks to let it make changes: say Yes (the game folder needs it).
3. In the setup window:
   - it finds the game (Steam, Rockstar Games Launcher or Epic), or lets you
     pick the folder with Browse...;
   - pick "I am HOSTING" or "I am JOINING a friend";
   - enter your name, room password (with a Show toggle), and host/Playit
     address, then click "Install / Update";
   - it installs ScriptHookRDR2 1.0.1491.17 when missing or older
     (downloaded from dev-c.com and checksum-checked), installs the co-op
     mod with its own .NET, opens Windows Firewall for hosts, removes any
     older scripts\RDR2Coop.dll, and disables ScriptHookRDRDotNet.asi (.off).
4. Start the game and load a story save (guests: Chapter 2 or later).
   F10 shows the co-op status and menu.

Run RDR2CoopSetup.exe again to change your settings, update, or click
Uninstall. Something wrong? F10 > "Save logs to the Desktop" and attach that
zip to an issue: https://github.com/Erekle2909/rdr2-coop/issues
Visual setup page (1-click download + Playit.gg / Tailscale):
https://erekle2909.github.io/rdr2-coop/
Full offline guide: INSTALL-GUIDE.txt (in this folder).
Manual install & standalone server details: README-PLAYERS.txt.
