# RDR2 Co-op (Erekle fork): sharing templates

Reusable copy for the independently maintained Erekle fork of RDR2 Co-op. Check the current release, confirm that each feature described matches the release, and read the destination’s current rules before publishing. Credit the original author, BigCheeseThe3st, and retain the early-beta limitations.

If this project has already been shared in a community or listed on a mod site, update the existing post or listing where appropriate. Avoid duplicate submissions.

## Template #1 — complete Steam Guide
Use the title and summary in their respective fields. Each numbered heading below is a separate Steam guide section; the fenced text is its full BBCode body. A real YouTube video can be added after upload.

### Guide title

```text
RDR2 Story Co-op Setup Guide — Host, Join & CGNAT (Erekle Fork)
```

### Guide summary

```text
Install this free, unofficial Story Mode co-op beta for up to 4 players. Windows setup, host/friend steps, Playit and Tailscale connections, troubleshooting and original-author credits.
```

### 1. What this mod does — read before installing

```bbcode
[b]Download and visual setup page:[/b] [url=https://erekle2909.github.io/rdr2-coop/]RDR2 Co-op (Erekle fork)[/url]

This is a free, open-source, unofficial [b]early-beta Story Mode mod[/b] for PC. One player hosts and up to three friends join their world and missions.

[b]Credit:[/b] The original RDR2 Co-op mod was created by [url=https://github.com/BigCheeseThe3st/rdr2-coop]BigCheeseThe3st[/url]. This independently maintained fork is by Erekle Macharadze. Please send problems with this fork to [url=https://github.com/Erekle2909/rdr2-coop/issues]this fork's issue tracker[/url].

[b]How story progress works[/b]
[list]
[*]The person whose story you want to play should host.
[*]Everyone loads their own Story Mode save. Guests follow the host's story; joining does not advance the guest's own story missions.
[*][b]Guests need a save from Chapter 2 or later.[/b] Chapter 1 saves keep guests in the snowy starting area. The host can be in Chapter 1 or a later chapter.
[/list]

This fork adds mission dialogue and subtitles for guests, mission objective markers, internet-connection setup options and other co-op improvements. It is still a beta: some missions and objective markers are not fully covered. Do not expect every mission or combination of other mods to work perfectly.

[b]Use Story Mode only.[/b] Do not launch Red Dead Online with co-op or ScriptHook files installed. Back up your saves before trying the beta.

This guide covers the Windows installer. [url=https://github.com/Erekle2909/rdr2-coop/blob/main/INSTALL-GUIDE.md]Linux/Steam Deck and manual-install instructions[/url] are available separately.
```

### 2. Download and install — every player

```bbcode
[olist]
[*]Close RDR2.
[*]Open the [url=https://erekle2909.github.io/rdr2-coop/]setup page[/url] and choose [b]Download for Windows[/b]. Alternatively, open [url=https://github.com/Erekle2909/rdr2-coop/releases/latest]the latest GitHub release[/url] and download [b]RDR2-Coop-<version>.zip[/b] from Assets. Use the same release as your friends.
[*]Right-click the downloaded ZIP and choose [b]Extract All[/b]. Extract into a normal folder, such as a folder inside Downloads, [b]outside your RDR2 game folder[/b].
[*]Open that extracted folder and run [b]RDR2CoopSetup.exe[/b]. Do not run the installer from inside the ZIP preview.
[*]Check that the installer has selected the correct game folder. If necessary, use [b]Browse[/b] and select the folder containing [b]RDR2.exe[/b].
[*]Choose your role and settings using section 3, then click [b]Install / Update[/b].
[/olist]

[b]Which files are unnecessary for a normal group?[/b]
[list]
[*][b]Source code (zip)[/b] is for developers; it is not the ready-to-play download.
[*]The separate [b]Server[/b] ZIP is optional. Normally, the host's game runs the server.
[*]You do not need to install .NET or ScriptHookRDR2DotNet separately. The mod includes its own runtime and script host.
[/list]

The installer sets up the mod and ScriptHookRDR2. ScriptHookRDR2 by Alexander Blade is a different component from ScriptHookRDR2DotNet.

[b]If Windows or your security software warns about the download:[/b] pause and check that you downloaded from this fork's linked release. Read the [url=https://github.com/Erekle2909/rdr2-coop#is-it-safe]project's current security notes and scan links[/url]. The Windows installer does not have a paid code-signing certificate; neither that fact nor open-source availability is a guarantee that a file is safe. Do not disable your security software to install it.
```

### 3. Choose one host and enter your settings

```bbcode
Choose [b]one host[/b] for your group: the player whose story you want to share. The host keeps RDR2 running during the session.

[b]Host settings[/b]
[olist]
[*]Select [b]I am HOSTING[/b].
[*]Enter your in-game nickname.
[*]Choose a non-empty [b]room password[/b] and share it privately with your friends.
[*]Keep the game port at [b]27460[/b].
[*]If you already created a Playit tunnel, paste its full address into the Playit address field. Otherwise, leave that field blank for now.
[*]Click [b]Install / Update[/b].
[/olist]

[b]Friend / guest settings[/b]
[olist]
[*]Select [b]I am JOINING a friend[/b].
[*]Enter your nickname and the host's exact room password.
[*]Enter the host's address:
[list]
[*][b]Playit:[/b] the complete address, including the port at the end, for example name.ply.gg:12345. The installer extracts that port.
[*][b]Tailscale:[/b] the host's Tailscale address, with game port 27460.
[*][b]Same home network:[/b] the host computer's local network address, with game port 27460.
[/list]
[*]Click [b]Install / Update[/b].
[/olist]

No address yet? Leave it blank and join from the in-game menu after the host completes the next section.

For internet play without router port forwarding, choose [b]either Playit (section 4) or Tailscale (section 5)[/b]. You do not need to configure both.
```

### 4. Internet option A: Playit — only the host installs it

```bbcode
Use this option when the host is behind CGNAT, cannot change router settings, or wants a shareable internet address without manual router port forwarding. [b]Friends still install the co-op mod, but do not need the Playit app or a Playit account.[/b]

[b]Host steps[/b]
[olist]
[*]Install Playit from [url=https://playit.gg/download]playit.gg/download[/url], open it, and complete its sign-in/agent setup.
[*]In the Playit dashboard, choose [b]Tunnels -> Add Tunnel[/b].
[*]Create a [b]Custom UDP[/b] tunnel with these settings:
[list]
[*][b]Protocol / tunnel type:[/b] UDP, not TCP or TCP+UDP.
[*][b]Local address:[/b] 127.0.0.1
[*][b]Local port:[/b] 27460
[/list]
[*]Copy the full shareable address Playit provides, [b]including its port[/b].
[*]Run RDR2CoopSetup.exe again if needed, keep your Hosting role, paste that address in the Playit field, and click [b]Install / Update[/b].
[*]Give your friends the full Playit address and your room password.
[*][b]Keep Playit running[/b] while you host, then load RDR2 Story Mode.
[/olist]

[b]Friend steps[/b]
Enter the host's full Playit address and room password in the co-op installer, or join through the in-game menu in section 6.

[b]The two ports can be different — that is normal.[/b] Playit sends traffic from its public port to the local game port. If your address ends with [b]:12345[/b], friends must use that exact ending. Do not replace it with [b]:27460[/b].

[b]Use the actual address from your dashboard.[/b] All addresses shown in this guide are examples.
```

### 5. Internet option B: Tailscale — or play on the same LAN

```bbcode
[b]Tailscale: the host and every friend install it[/b]

[olist]
[*]Everyone installs Tailscale from [url=https://tailscale.com/download]tailscale.com/download[/url] and signs in using their own account.
[*]The host opens the [url=https://login.tailscale.com/admin/machines]Tailscale device list[/url], finds their gaming PC, opens its [b]...[/b] menu and selects [b]Share[/b].
[*]The host creates a separate device-sharing invitation for each friend and sends each link privately. Each friend opens their invitation and accepts it while signed in to their own Tailscale account.
[*]Make sure Tailscale shows [b]Connected[/b] on every PC.
[*]The host loads RDR2 Story Mode and presses [b]F10[/b] to see the Tailscale address shown by the mod, in the form [b]100.x.x.x:27460[/b].
[*]Friends use that host address, port [b]27460[/b], and the room password to join. They can save them in the installer or enter them in the in-game menu.
[/olist]

The host can leave the installer's Playit address field blank for this method. Share your gaming PC through Tailscale's device-sharing feature; do not share account passwords.

Tailscale attempts a direct connection when possible and can use a relay when it cannot establish one. Actual latency depends on your connections; this guide does not promise a particular ping.

[b]Same Wi-Fi / home network (LAN)[/b]

If all players are on the same local network, you do not need Playit or Tailscale for this setup. The host loads Story Mode first. Friends load a Chapter 2-or-later save, press [b]F10 twice[/b], select the host's game and enter the room password.

If the host does not appear in the list, use [b]F[/b] inside the co-op menu and enter the host PC's local network address and port [b]27460[/b].
```

### 6. Launch the game and join the host

```bbcode
[olist]
[*][b]Host first:[/b] start RDR2 and load your Story Mode save. Wait for the co-op status message. Press [b]F10[/b] to check that the server is running and confirm the address.
[*][b]Friends next:[/b] start RDR2 and load your own [b]Chapter 2-or-later[/b] Story Mode save.
[*]If the host address and password are already saved, the mod can connect automatically. Otherwise press [b]F10 twice -> F[/b], enter the host's address, press [b]Enter[/b], then enter the room password.
[*]Look for the connection subtitle. Use the co-op menu to check the party and join the host's session.
[/olist]

[b]Useful controls[/b]
[list]
[*][b]F10:[/b] co-op status and the host's share address.
[*][b]F10 twice:[/b] co-op menu / server browser.
[*][b]F inside that menu:[/b] search or join by address.
[*][b]T:[/b] in-game text chat.
[*][b]F7:[/b] revive a nearby downed partner.
[/list]

The host can control the mission party from the co-op menu. Story missions follow the host. Some mission objectives are not covered by guest markers yet; follow the host if an objective is missing.

If the host closes their game, the normal host-run session stops. Keep the host's game and the selected networking app running for the whole session.

[b]Laptop keyboards:[/b] if F10 controls sound or brightness, try [b]Fn + F10[/b].
```

### 7. Troubleshooting the common setup problems

```bbcode
[b]F10 does nothing[/b]
[list]
[*]Make sure you are loaded into Story Mode.
[*]Try Fn + F10 if your keyboard uses function keys for media controls.
[*]Close the game and run the installer again against the correct folder containing RDR2.exe.
[*]If you previously installed an older version manually, check for an old [b]scripts\RDR2Coop.dll[/b] or active [b]ScriptHookRDRDotNet.asi[/b]. The current installer handles these conflicts. Keep your settings file when updating.
[/list]

[b]ScriptHookRDR2 could not be downloaded[/b]
Download it from [url=https://www.dev-c.com/rdr2/scripthookrdr2/]Alexander Blade's official page[/url]. Copy [b]dinput8.dll[/b] and [b]ScriptHookRDR2.dll[/b] from its bin folder into the game folder next to RDR2.exe, then retry the co-op installation.

[b]Playit is connected, but friends time out[/b]
[list]
[*]Check the tunnel is [b]UDP[/b], with local address [b]127.0.0.1[/b] and local port [b]27460[/b].
[*]Friends must use the full public address, including [b]Playit's assigned port[/b].
[*]Keep Playit open on the host PC and make sure the host is already in Story Mode.
[*]Check that Windows Firewall permits the host's RDR2 connection on the network profile being used. The host installer sets up a game firewall rule; do not switch off the firewall.
[/list]

[b]Tailscale cannot connect[/b]
Check that every PC shows Connected, each friend accepted the host's device-sharing invitation, and friends are using the host's [b]Tailscale[/b] address with port [b]27460[/b].

[b]Wrong or empty password[/b]
Run the installer again and compare the password with the host. Hosting requires a non-empty password.

[b]A guest is stuck in the snowy starting area[/b]
Have that guest load their own save from [b]Chapter 2 or later[/b], then rejoin.

[b]Still stuck?[/b]
Press [b]F10 twice -> More -> Save logs to the Desktop[/b]. Open [url=https://github.com/Erekle2909/rdr2-coop/issues]an issue for this fork[/url] and attach the resulting log ZIP. Include your release version, whether you are hosting or joining, which connection method you used, and what happened. Do not post your room password or private invitation links.
```

### 8. Updates, removal and credits

```bbcode
[b]Updating[/b]
Use [url=https://github.com/Erekle2909/rdr2-coop/releases/latest]this fork's latest release[/url]. For an installer update, close the game, extract the new mod ZIP outside the game folder and run [b]RDR2CoopSetup.exe -> Install / Update[/b].

The mod also offers in-game updates. Follow the update prompt and reload the mod with [b]Insert[/b] or [b]Ctrl + Shift + R[/b], or restart the game. Keep your group on the same release.

[b]Removing the co-op mod[/b]
Close RDR2, run [b]RDR2CoopSetup.exe[/b] again and click [b]Uninstall[/b]. Before using Red Dead Online, make sure your game installation is free of co-op, ScriptHook and other Story Mode mod files.

[b]Credits and project links[/b]
[list]
[*][url=https://github.com/BigCheeseThe3st/rdr2-coop]Original RDR2 Co-op: BigCheeseThe3st[/url].
[*][url=https://github.com/Erekle2909/rdr2-coop]This fork: Erekle Macharadze[/url], maintained independently. It is not made or supported by the original author.
[*][url=https://www.dev-c.com/rdr2/scripthookrdr2/]ScriptHookRDR2: Alexander Blade[/url].
[*]Script API based on ScriptHookRDR2DotNet V2 by crosire and Halen84; see the repository's notices for component licences.
[*][url=https://erekle2909.github.io/rdr2-coop/]Download and visual setup page[/url].
[*][url=https://github.com/Erekle2909/rdr2-coop/blob/main/INSTALL-GUIDE.md]Maintained installation documentation[/url].
[*][url=https://github.com/Erekle2909/rdr2-coop/issues]Support and bug reports for this fork[/url].
[/list]

The fork's source is available under GPL-3.0. This is an unofficial community project, not an official Rockstar release.
```

## Template #2 — YouTube upload
**Suggested video format:** a short setup overview using the installer and the current host/friend instructions. The title and description below should match the video you actually upload. Add any final video URL only after publication.

### Title

```text
RDR2 Story Co-op on PC | Quick Setup Overview (Erekle Fork)
```

### Description

```text
https://erekle2909.github.io/rdr2-coop/

A quick setup overview for RDR2 Story Co-op on PC, maintained by Erekle Macharadze. The mod is free and open source. It is an unofficial early beta.

Original mod by BigCheeseThe3st: https://github.com/BigCheeseThe3st/rdr2-coop
This is an independently maintained fork; please send this fork's support requests to the links below.

Play in the host's story world with up to three friends. This fork includes mission dialogue and subtitles for guests, guest map objectives, and a Windows installer. You play the host's story; joining does not advance your own campaign. Guests should load a save from Chapter 2 or later.

The setup page has the current download and separate host/friend instructions:
1. Download the mod ZIP and extract it to a normal folder.
2. Run RDR2CoopSetup.exe and choose Hosting or Joining.
3. For internet play without router port forwarding, follow one connection method: Playit (host installs it) or Tailscale (everyone installs it).
4. Load Story Mode and use F10 twice, then F, to enter the host's address when needed.

For Playit, use a Custom UDP tunnel to 127.0.0.1:27460. Friends need the full Playit address, including its assigned :port. Keep Playit open while hosting.

For Tailscale, use separate accounts and share the host PC with each friend. Direct connections depend on the networks; latency is not guaranteed.

Full guide: https://github.com/Erekle2909/rdr2-coop/blob/main/INSTALL-GUIDE.md
Latest release: https://github.com/Erekle2909/rdr2-coop/releases/latest
Source: https://github.com/Erekle2909/rdr2-coop
Report a problem: https://github.com/Erekle2909/rdr2-coop/issues

For a bug report, include your mod version, mission or activity, whether you hosted or joined, and whether you used Playit or Tailscale. F10 twice > More > Save logs to the Desktop collects the logs.

#RDR2 #RedDeadRedemption2 #Coop
```

### Pinned comment

```text
https://erekle2909.github.io/rdr2-coop/

Download and follow the host/friend setup steps above.

This is the independently maintained Erekle fork of BigCheeseThe3st's RDR2 Co-op. Early beta: please report this fork's bugs at https://github.com/Erekle2909/rdr2-coop/issues and include your version and logs. F10 twice > More > Save logs to the Desktop collects them.
```

### Tags

```text
RDR2 co op, Red Dead Redemption 2 co op, RDR2 story mode co op, RDR2 multiplayer mod, RDR2 install guide, Playit, Tailscale, CGNAT, Erekle fork
```

**Publication check:** use a normal video upload. Clickable external links in long-form descriptions/comments require access to YouTube advanced features; Shorts descriptions/comments do not provide clickable URLs. After publishing, use the actual resulting video URL in the Steam Guide.

## Template #3 — Reddit community post

Check the community’s current rules and your participation history before using this copy. If you already posted about this fork, review and edit the existing post where appropriate; do not repost a held or removed submission to bypass moderation. Follow the existing post’s moderator instructions.

This template is intended for a community whose rules permit it. Do not paste it into r/PCRedDead, whose rules prohibit entirely AI-generated content.

### Suggested title for an initial post

```text
RDR2 story co-op: beginner setup guide for the Erekle fork (Playit / Tailscale)
```

### Post body, or replacement body for an existing post

```markdown
I maintain the Erekle fork of RDR2 Co-op. The original mod is by **BigCheeseThe3st** — full credit to them: https://github.com/BigCheeseThe3st/rdr2-coop

I've put the download and host/friend installation steps on one page, including options for people who cannot use router port forwarding:

**Download + visual setup guide:** https://erekle2909.github.io/rdr2-coop/

The mod lets up to four players share the host's story world. This fork includes mission dialogue/subtitles for guests, mission objectives on guests' maps, and a Windows installer. It's free, open source, and an **unofficial early beta**.

A few things to know before installing:

- Every player installs the mod. Download the mod ZIP, extract it, and run `RDR2CoopSetup.exe`.
- Choose whose story you want to play: that person hosts. Joining does not advance your own campaign.
- Guests should load a save from Chapter 2 or later.
- With **Playit**, only the host installs the networking app. Use a Custom UDP tunnel to `127.0.0.1:27460`; friends join with the full Playit address, including its assigned `:port`.
- With **Tailscale**, everyone installs the app and uses their own account; the host shares their PC with each friend. A direct connection is not guaranteed on every network.

This is still a beta, so I would appreciate specific reports of installation or mission-sync problems. Include the version, what you were doing, and whether you used Playit or Tailscale. `F10 twice → More → Save logs to the Desktop` collects the logs.

**Source and releases:** https://github.com/Erekle2909/rdr2-coop
**Bug reports for this fork:** https://github.com/Erekle2909/rdr2-coop/issues

This fork is maintained independently and isn't supported by the original author. Please send its bug reports to the fork's issue tracker.
```

## Template #4 — existing Nexus Mods listing

**Existing listing:** https://www.nexusmods.com/reddeadredemption2/mods/12039

Update the existing listing instead of creating a duplicate. Check that its downloadable file matches the features described. A description edit does not update the downloadable mod: only change the file/version fields after successfully uploading the matching release ZIP.

### Title

```text
RDR2 Story Co-op (Erekle fork) - guest dialogue and mission objectives
```

### Short description

```text
Play RDR2's story with up to three friends. An independent fork of BigCheeseThe3st's co-op mod, with guest dialogue, map objectives, a Windows installer and Playit/Tailscale setup guides. Free, open source and early beta.
```

### Full description — BBCode

```bbcode
[url=https://erekle2909.github.io/rdr2-coop/]Download and full setup guide[/url]

[b]Original mod by BigCheeseThe3st:[/b] [url=https://github.com/BigCheeseThe3st/rdr2-coop]rdr2-coop[/url]. This independent fork is maintained by Erekle Macharadze and is not made or supported by the original author.

[b]Play the host's story together[/b]
RDR2 Story Co-op lets up to four players total share the host's story world. Joining does not advance your own campaign. Guests should load a save from Chapter 2 or later.

This is a free, open-source, unofficial early beta. Mission and mod compatibility can vary; report specific problems through this fork's issue tracker.

[b]Story Mode only.[/b] Remove Story Mode mods before launching Red Dead Online.

[b]Features in this fork[/b]
[list]
[*]Mission dialogue and subtitles for guests.
[*]The host's mission objectives on guests' maps, with GPS routes.
[*]Optional friendly fire when both players opt in, tackling and shared campfires.
[*]A Windows installer with Hosting/Joining options and ScriptHookRDR2 setup.
[*]Documented Playit and Tailscale routes for internet play without manual router port forwarding.
[/list]

[b]Windows installation[/b]
[list=1]
[*]Keep a separate backup of your saves. Every player downloads the mod ZIP from this listing or the [url=https://github.com/Erekle2909/rdr2-coop/releases/latest]latest GitHub release[/url], not a Source code archive.
[*]Extract the ZIP outside the game folder, then run RDR2CoopSetup.exe from the extracted files.
[*]Check the selected RDR2 folder. Choose Hosting or Joining, enter your name and the room password, and follow one connection method below. Click Install / Update.
[*]The host loads Story Mode first. Friends load a Chapter 2 or later save. Use the saved address, or press F10 twice, then F, to enter the host's address.
[/list]

[b]Connection options[/b]
Playit: only the host installs the networking app. Create a Custom UDP tunnel to 127.0.0.1:27460 and keep Playit running. Friends use the complete public address, including its assigned :port.

Tailscale: everyone installs it and signs in to their own account. The host shares their PC with each friend; each friend accepts an invitation and joins the host's Tailscale address on port 27460. Direct connections are not guaranteed.

[url=https://erekle2909.github.io/rdr2-coop/]Detailed host/friend instructions, Linux/Proton steps and troubleshooting[/url]

[b]Support and source[/b]
[url=https://github.com/Erekle2909/rdr2-coop/issues]Report this fork's bugs here[/url]. Include your version, mission/activity, host or guest role, connection method and logs. F10 twice > More > Save logs to the Desktop collects them.

[url=https://github.com/Erekle2909/rdr2-coop]Source code and release details[/url] - GPL-3.0.
Requires ScriptHookRDR2 by Alexander Blade; the installer sets it up if missing.
```

### AI assistance disclosure

```text
An AI assistant helped write and review portions of the code, prepare this listing and setup documentation, and create the silent instructional slide video. The video contains instructional text and a real installer screenshot; it is not recorded gameplay. In-game voices and dialogue use existing game content; the mod adds no AI-generated voices.
```

## Channel rules and copy notes

- [r/PCRedDead](https://www.reddit.com/r/PCRedDead/): Rule 7 requires discussing promotion of your own social media, including YouTube, via modmail first. Rule 6 prohibits entirely AI-generated text, images and videos. No automatic posting of this copy there.
- [r/reddeadredemption](https://www.reddit.com/r/reddeadredemption/): Rule 7 permits occasional self-promotion by active community participants and prohibits using the community solely for advertising. Avoid repetitive link drops.
- [r/RedDeadMods](https://www.reddit.com/r/RedDeadMods/): use the verified community name. Keep posts substantial, avoid spoilers, and follow its rules against piracy and Red Dead Online cheat discussion.
- [Steam Guides](https://steamcommunity.com/guides/) support full written sections and embedded YouTube videos. Keep this guide useful on Steam itself.
- [YouTube links guidance](https://support.google.com/youtube/answer/13748639?hl=en) explains advanced-feature eligibility and the difference between normal videos and Shorts.
- Use the canonical setup URL alone on the first line of the YouTube description and pinned comment. Credit [BigCheeseThe3st](https://github.com/BigCheeseThe3st/rdr2-coop), distinguish the independent fork, and direct its support requests to [the fork’s issue tracker](https://github.com/Erekle2909/rdr2-coop/issues).
- Keep the precise log-collection instruction: **F10 twice → More → Save logs to the Desktop**. Do not promise a flawless campaign, guaranteed latency or instant support.
