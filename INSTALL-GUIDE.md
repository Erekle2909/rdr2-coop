# RDR2 Co-op (Erekle fork) — Complete Beginner Install & Internet Play Guide

Play Red Dead Redemption 2's Story Mode with up to 3 friends using this unofficial early-beta mod. One person hosts (their story and missions run the world) and up to 3 friends join.

> **Prefer a 1-click download button and interactive Host/Friend tabs?** Use the **[RDR2 Co-op Setup Website](https://erekle2909.github.io/rdr2-coop/)** instead of browsing GitHub.

- **One-click download & guide:** https://erekle2909.github.io/rdr2-coop/
- **GitHub Releases page:** https://github.com/Erekle2909/rdr2-coop/releases/latest
- **Problems / bugs for this fork:** https://github.com/Erekle2909/rdr2-coop/issues
- *(Based on [BigCheeseThe3st/rdr2-coop](https://github.com/BigCheeseThe3st/rdr2-coop). This fork is maintained independently by Erekle Macharadze — please report problems here, not on the original repository.)*

---

## Which File Do I Download?

Click **Download for Windows** at **https://erekle2909.github.io/rdr2-coop/** (or go to https://github.com/Erekle2909/rdr2-coop/releases/latest and scroll down to **Assets**):

- **Windows players (Host AND Friends):** download **`RDR2-Coop-<version>.zip`**
  *(Example: `RDR2-Coop-0.9.0-beta.14.zip` — the version number may be newer.)*
- **Linux / Steam Deck (Steam + Proton):** download **`RDR2-Coop-<version>.zip`** AND **`RDR2-Coop-Linux-Installer-<version>.zip`**.
- **Do NOT download `Source code (zip)`** — that is raw source code and will not run in the game.
- **You do NOT need `RDR2-Coop-Server-<version>.zip`** unless you are setting up a separate 24/7 dedicated server on a VPS or Raspberry Pi. Normally, the host's own game runs the server.

---

## 3 Rules Before You Start

1. **Story Mode ONLY.** Never launch Red Dead Online with co-op or ScriptHook files in your game folder.
2. **Save progress rule (IMPORTANT for friends):**
   - Everyone loads their own save, and the **host's** story is shared. Joining does not advance a guest's own campaign, but changes to their cash, items and horse may still be saved.
   - **Friends (guests) MUST load a save past Chapter 1** (Chapter 2 or later — once you are out of the snow and at Horseshoe Overlook or further). If a friend loads a Chapter 1 save, the game keeps them locked in the snowy mountains.
   - The **host** can be in Chapter 1 or any chapter.
3. **Do NOT install `ScriptHookRDR2DotNet` (`ScriptHookRDRDotNet.asi`) or `.NET` by hand.**
   - The mod already brings its own `.NET` runtime and script host.
   - If `ScriptHookRDRDotNet.asi` is in your game folder, the installer disables it (`ScriptHookRDRDotNet.asi.off`) so it doesn't break the co-op link.

---

## Part 1: Installing on Windows (Easy Way — Automatic Installer)

Every player (both the host and every friend) does this once.

### Step 1: Extract the zip properly
1. Find the **`RDR2-Coop-<version>.zip`** file you downloaded (usually in your `Downloads` folder).
2. **Right-click** the `.zip` file and click **Extract All...** -> **Extract**.
   - Put the extracted folder somewhere normal like `Downloads\RDR2-Coop`.
   - **DO NOT** extract it directly inside your `Red Dead Redemption 2` game folder.
   - **DO NOT** double-click `RDR2CoopSetup.exe` from inside the unopened `.zip` window! If you run it inside the zip preview without extracting first, it cannot see or copy the mod files next to it.

### Step 2: Run `RDR2CoopSetup.exe`
1. Open the extracted `RDR2-Coop` folder and double-click **`RDR2CoopSetup.exe`**.
2. Windows may show a warning. If it does, pause and verify that you used [this fork's linked release](https://github.com/Erekle2909/rdr2-coop/releases/latest), then review the [current security notes and version-specific scan information](https://github.com/Erekle2909/rdr2-coop#is-it-safe) before deciding whether to run that download.
3. If Windows asks for permission to make changes, review the request before approving it. The installer needs permission to copy files into your chosen game folder and add the game's Windows Firewall rule.
4. The setup window automatically finds your RDR2 folder (Steam, Rockstar Games Launcher, or Epic). If it wasn't found or you have more than one copy, pick it from the dropdown or click **Browse...** and choose the folder containing `RDR2.exe`.

### Step 3: Fill in the setup window

Pick **ONE** role below and fill in those exact fields, then click **Install / Update**:

#### If you are the HOST (only 1 person in your group hosts)
1. **Role:** select **`I am HOSTING`**
2. **In-game name:** type your nickname.
3. **Room password:** type any simple password (for example `cowboy123`) and tell your friends. Tick **Show** if you want to check your spelling.
4. **Playit.gg tunnel address (optional — only needed if CGNAT / port forwarding is blocked):**
   - If you already set up Playit (see Part 2, Option A), paste the full address like `example-name.gl.at.ply.gg:12345`.
   - If you haven't set up Playit yet (or are using Tailscale / LAN / port forwarding), leave it blank. Leave **Port** at `27460`.
5. Click **`Install / Update`**.

#### If you are a FRIEND / GUEST (everyone joining the host)
1. **Role:** select **`I am JOINING a friend`**
2. **In-game name:** type your nickname.
3. **Room password:** type the exact same password the host picked (tick **Show** if you want to verify it).
4. **Host's address:** type or paste the exact address the host gave you:
   - **Playit:** paste the full `something.ply.gg:12345` **including the `:12345` port at the end** (the Port box updates automatically).
   - **Tailscale:** type the host's `100.x.y.z` address and leave Port at `27460`.
   - **Same Wi-Fi / home network (LAN):** type the host PC's local IP (`192.168.x.x`) and leave Port at `27460`.
   - **Direct internet IP (port forwarding / UPnP):** type the host's public IP and leave Port at `27460`.
   *(Don't have the host's address yet? Leave Host's address blank for now and join from inside the game later with `F10` twice -> `F`.)*
5. Click **`Install / Update`**.

### Step 4: What the installer does automatically
When you click **Install / Update**, `RDR2CoopSetup.exe`:
- Downloads and installs **ScriptHookRDR2 1.0.1491.17** (if missing or older).
- Copies `RDR2Coop.asi` and the `RDR2Coop\` folder into your game folder.
- Writes your settings to `scripts\RDR2Coop.ini`.
- Removes any old `scripts\RDR2Coop.dll` and turns off `ScriptHookRDRDotNet.asi` (`ScriptHookRDRDotNet.asi.off`) so nothing conflicts.
- Adds a Windows Firewall allow rule for `RDR2.exe` on UDP `27460` (for hosts).

> If the installer ever says downloading ScriptHookRDR2 failed, download it manually from https://www.dev-c.com/rdr2/scripthookrdr2/ and copy `dinput8.dll` and `ScriptHookRDR2.dll` from its `bin` folder into your `Red Dead Redemption 2` folder (next to `RDR2.exe`).

---

## Part 1B: Manual Install (Windows) & Linux (Steam + Proton)

### Manual install (if you don't use the installer)
Your `Red Dead Redemption 2` folder (the one with `RDR2.exe`) MUST look like this:

```text
Red Dead Redemption 2/
  RDR2.exe
  dinput8.dll               <- from ScriptHookRDR2's bin/ folder
  ScriptHookRDR2.dll        <- from ScriptHookRDR2's bin/ folder
  RDR2Coop.asi              <- from inside the RDR2-Coop zip
  RDR2Coop/                 <- folder from inside the RDR2-Coop zip
  scripts/
    RDR2Coop.ini            <- from inside the zip's scripts/ folder
```

**3 classic mistakes when installing by hand:**
1. Dropping the outer `RDR2-Coop` folder into `Red Dead Redemption 2/` instead of putting `RDR2Coop.asi` and `RDR2Coop/` directly next to `RDR2.exe`.
2. Putting `RDR2Coop.ini` in the main game folder instead of inside `scripts/`.
3. Leaving an old `scripts\RDR2Coop.dll` or `ScriptHookRDRDotNet.asi` in the folder. Delete `scripts\RDR2Coop.dll` and rename `ScriptHookRDRDotNet.asi` to `ScriptHookRDRDotNet.asi.off`.

Then open `scripts\RDR2Coop.ini` in Notepad and set:
- **Everyone:** `Name=YourName` and `Password=SamePassword`
- **Host:** `RunServer=Yes` and `PreferHost=Yes`
- **Friends:** `RunServer=No` and `Server=HostsAddressHere` (or leave `Server=` blank and use `F10` twice -> `F` in game).

### Linux (Steam + Proton)
1. Download BOTH **`RDR2-Coop-<version>.zip`** and **`RDR2-Coop-Linux-Installer-<version>.zip`** from [Releases](https://github.com/Erekle2909/rdr2-coop/releases/latest).
2. Unpack both zips into the same folder so `setup.py` sits next to `RDR2Coop.asi` and `RDR2Coop/`.
3. Open a terminal in that folder and run:
   ```bash
   python3 setup.py
   ```
4. In Steam -> **Red Dead Redemption 2** -> **Properties**:
   - **Launch Options:** `WINEDLLOVERRIDES="dinput8=n,b" %command%`
   - **Compatibility:** `Proton Experimental`

---

## Part 2: Connecting Over the Internet (Fixing CGNAT & Blocked Port Forwarding)

### Why doesn't normal port forwarding work for many players?
If your connection uses **CGNAT** (Carrier-Grade NAT) or sits behind a second router (**double NAT**), opening port `27460` on your own router is often not enough.

> **Try Direct Hole Punching First (Zero Extra Apps — `0.9.0-beta.17+`):**
> Thanks to **[@RAZORRZR0](https://github.com/RAZORRZR0)**, the mod now tries **automatic UDP hole punching** first! When the host loads Story Mode and presses **`F10`**, look for **`direct (no Playit needed): x.x.x.x:port`**. Give friends that address and your room password — on most home routers and CGNATs, they will connect in ~2–4 seconds with **nothing extra installed**!
> *(If your ISP uses strict symmetric CGNAT or friends still time out after 20 seconds, use **Playit.gg** or **Tailscale** below.)*

When you start the game as host, the mod checks this and tells you in a subtitle:
- `"Co-op server running, but your provider shares your internet address (..., CGNAT)"`
- `"Co-op server running, but your router is behind another one..."`
- `"No UPnP router answered"`

**If you see any of those (or your friends simply cannot connect over the internet), pick ONE of the two free tools below.**

### Which one should we use?

| Method | Who installs it? | Cost | Best for |
|---|---|---|---|
| **Option A: Playit.gg** | **ONLY the Host** (friends need no Playit app) | Free | Shareable address; only the host installs the networking app |
| **Option B: Tailscale** | **Host + all Friends** | Free | Private network; direct connection when possible, relay otherwise |
| **Option C: Same Wi-Fi / LAN** | Nobody | Free | Playing in the same house |

---

### Option A: Playit.gg (Easiest — ONLY the Host installs Playit)

Your friends do **NOT** need to install Playit or make an account. Only the **host** does steps 1–6.

#### Host steps:
1. Download and install the Playit app from **https://playit.gg/download** (Windows installer).
2. Open the **Playit** app. It opens a browser tab (or gives you a link) to claim/connect your PC — create a free Playit account or sign in, and click through until Playit says your agent is connected.
3. In the Playit dashboard, click **Tunnels** -> **Add Tunnel**.
4. Fill in the tunnel settings **EXACTLY** like this:
   - **Region:** Global Anycast (default)
   - **Tunnel Type:** **`Custom UDP`**
     > **CRITICAL:** It **MUST** be **Custom UDP**. Do **NOT** pick TCP, Minecraft, or anything else! RDR2 Co-op only uses UDP.
   - **Local Address / IP:** **`127.0.0.1`** (default)
   - **Local Port:** **`27460`**
5. Click **Add Tunnel**. Wait a few seconds for Playit to finish creating it.
6. Look at the **Shareable Address** Playit gives you. It will look something like:
   `example-tunnel.gl.at.ply.gg:12345`
   - **Yes, the number after `:` (like `:12345`) is supposed to be different from `27460`!** Playit assigns a random public port and sends traffic from it to `27460` on your PC.
   - Copy the **ENTIRE** address **including `:12345`** at the end.
7. Save it in the mod so `F10` displays it in game:
   - Either paste it when `RDR2CoopSetup.exe` asks for `Using Playit? Paste your tunnel's address`, **OR**
   - Open `Red Dead Redemption 2\scripts\RDR2Coop.ini` in Notepad, find `ShareAddress=`, and make it:
     ```ini
     ShareAddress=example-tunnel.gl.at.ply.gg:12345
     ```
     Save the file (if the game is already open, press **`Insert`** or **`Ctrl+Shift+R`** to reload).
8. **Keep the Playit app open in the background** whenever you host! If Playit is closed, the tunnel stops working.

#### Friend (guest) steps with Playit:
- **During setup:** paste the host's full Playit address (`example-tunnel.gl.at.ply.gg:12345`, **including `:port`**) and the room password when `RDR2CoopSetup.exe` asks.
- **Or in-game anytime:**
  1. Press **`F10` twice** to open the co-op menu.
  2. Press **`F`** (Search / Join by address).
  3. Type the full Playit address (`example-tunnel.gl.at.ply.gg:12345`) and press **Enter**.
  4. Type the room password and press **Enter**.

---

### Option B: Tailscale (Private Network — Everyone installs Tailscale)

Tailscale creates a private virtual network between your PCs. It attempts a direct peer-to-peer connection, including across many CGNAT connections, and uses a relay when a direct connection cannot be established. Latency depends on your connections and the route used; a lower ping is not guaranteed.

#### Setup (Host AND every Friend):
1. Download and install Tailscale from **https://tailscale.com/download** on every player's PC, and have everyone sign in to their own account.
2. **Connect each other (Host does this once per friend):**
   - Go to **https://login.tailscale.com/admin/machines** in your browser.
   - Click the **`...`** button next to your gaming PC -> click **Share...** -> create and copy an invite link.
   - Send it privately to one friend. That friend opens the link and clicks **Accept** while signed in to their own Tailscale account.
   - Create a separate invitation for each additional friend. Keep invitation links private and do not share account passwords.
3. Check the Windows taskbar (bottom-right tray icons near the clock) on **every player's PC** and make sure Tailscale shows **Connected**.

#### Host steps with Tailscale:
- You do **NOT** need to change `ShareAddress=` or `Port=` in `RDR2Coop.ini`. The mod detects Tailscale automatically.
- Load into Story Mode and press **`F10`** once — it shows **`Tailscale: 100.x.y.z:27460`**.
- Give friends that **`100.x.y.z`** IP address and your room password.

#### Friend (guest) steps with Tailscale:
- **During setup:** enter the host's **`100.x.y.z`** address, keep port **`27460`**, and enter the room password.
- **Or in-game anytime:** press **`F10` twice** -> press **`F`** -> type **`100.x.y.z`** -> **Enter** -> type password -> **Enter**.

---

### Option C: Same Wi-Fi / Home Network (LAN)
1. Host loads into Story Mode first.
2. Friends load into Story Mode (past Chapter 1), press **`F10` twice**, select the host's game from the list, press **Enter**, and enter the password.
   - If it doesn't show up automatically, press **`F`** in that menu and enter the host PC's local IP (like `192.168.1.50`) and the password.

---

## Part 3: Launching & Playing Together

1. **Host goes first:** launch RDR2 and load **Story Mode**. Wait a few seconds until the co-op subtitle appears, and press **`F10`** once to check that the server is running and see the share address.
2. **Friends go next:** launch RDR2 and load a **Story Mode save past Chapter 1**.
3. If your connection details are already saved in `RDR2Coop.ini`, you will join automatically and see a subtitle when you connect. Otherwise, press **`F10` twice** -> **`F`** -> enter the host's address and password.

### Essential Keys
| Key | What it does |
|---|---|
| **`F10`** | Show co-op status, party list, and your share address (host) |
| **`F10` twice** | Open the Co-op Menu / Server Browser |
| **`F`** *(inside Co-op Menu)* | Search or type an IP / Playit / Tailscale address to join |
| **`F7`** | Revive a downed friend standing next to you |
| **`F9`** | Teleport to a partner (or spectate while you are down/dead) |
| **`T`** | Open in-game text chat |
| **`Insert`** or **`Ctrl+Shift+R`** | Reload the mod (after editing `RDR2Coop.ini` or updating) |

*(Laptop users: if `F10` adjusts volume/brightness instead, press **`Fn+F10`**, or change `ShowStatus=` in `scripts\RDR2Coop.ini`.)*

---

## Part 4: Troubleshooting ("It Doesn't Work!")

- **`RDR2CoopSetup.exe` errors out or does nothing:**
  You probably ran it from inside the `.zip` preview without extracting first. Extract the whole `.zip` to a folder like `Downloads\RDR2-Coop` first, then run `RDR2CoopSetup.exe`. If Windows denies folder access, right-click `RDR2CoopSetup.exe` -> **Run as administrator**.
- **`F10` does nothing in game:**
  1. On a laptop, try **`Fn+F10`**.
  2. Make sure `dinput8.dll`, `ScriptHookRDR2.dll`, `RDR2Coop.asi`, and the `RDR2Coop\` folder are **directly next to `RDR2.exe`** (not inside an extra `RDR2-Coop` subfolder).
  3. Make sure `scripts\RDR2Coop.ini` is inside `Red Dead Redemption 2\scripts\`.
  4. Make sure `scripts\RDR2Coop.dll` (old version) is **deleted** and `ScriptHookRDRDotNet.asi` is **not active** (it should be renamed to `ScriptHookRDRDotNet.asi.off` or removed).
  5. On Linux/Proton, verify Steam Launch Options has `WINEDLLOVERRIDES="dinput8=n,b" %command%`.
- **Playit says connected, but friends time out / can't join:**
  1. Check the tunnel type in Playit: it **MUST** be **`Custom UDP`**, NOT TCP.
  2. Check the tunnel's local port in Playit: it **MUST** be **`27460`** (or whatever `Port=` is in the host's `RDR2Coop.ini`), and local address **`127.0.0.1`**.
  3. Make sure the friend typed the **Playit port at the end** (e.g. `name.ply.gg:12345`), NOT `:27460`. A friend stuck on `Co-op: calling name.ply.gg:27460` has the address without Playit's port (27460 is the *Local Address* port on the host's PC): send them the whole Shareable Address again.
  4. Make sure the **Playit app is still open** on the host PC, and the **host is loaded into Story Mode** (not sitting on the main title menu).
  5. Check Windows Firewall on the host PC: allow `Red Dead Redemption 2` (`RDR2.exe`) on both **Private** and **Public** networks (running `RDR2CoopSetup.exe` as host sets this up automatically).
- **Tailscale won't connect:**
  1. Make sure Tailscale is **Connected** in the system tray on **every** PC.
  2. Make sure the friend actually opened the Tailscale Share link and clicked **Accept** (both PCs must see each other in Tailscale).
  3. Make sure the friend is typing the host's **`100.x.y.z`** Tailscale IP (and port `27460`), not a `192.168...` IP.
- **Wrong password / empty password:**
  `RunServer=Yes` refuses to start if `Password=` is empty. Run `RDR2CoopSetup.exe` again (or check `scripts\RDR2Coop.ini`) and make sure host and friends have the exact same password.
- **Friend is stuck in the snow / Colter:**
  The friend loaded a Chapter 1 save. Have the friend load a save from **Chapter 2 or later**, then join again.
- **Still stuck?**
  Press **`F10` twice** -> **More** -> **Save logs to the Desktop**. That creates a zip with your logs (`scripts\RDR2Coop.log`, `RDR2Coop.Host.log`, `RDR2Coop.Core.log`). Open an issue at https://github.com/Erekle2909/rdr2-coop/issues and attach that zip.

---

## Part 5: Updating & Uninstalling

- **Updating:** When a new release is published, **`F10` twice** -> **`Update`** installs it right away. If you don't, it installs itself (`AutoUpdate=Yes`) a day after your game first saw it, never during a session with friends or a cutscene, and only after checking it is signed by this fork's key. Don't like a new version? **`F10` twice** -> **More** -> **`Go back to ...`** puts your previous version back, and that version won't install itself again. Set `AutoUpdate=No` in `scripts\RDR2Coop.ini` to only update by hand, or `UpdateCheck=No` to disable checks.
- **Uninstalling:**
  - **Windows:** run `RDR2CoopSetup.exe` again and click **`Uninstall`**.
  - **Linux:** run `python3 setup.py --uninstall`.
  *(Or manually delete `RDR2Coop.asi`, the `RDR2Coop\` folder, and `scripts\RDR2Coop.ini`.)*
