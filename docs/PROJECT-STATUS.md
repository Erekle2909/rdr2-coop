# Project status: limited development, indefinitely

The project is not paused, and it is not fully back either. I have found a better way to work on it, so development continues in a limited form, at my own pace and on my own schedule. v0.9.0-beta.27 is the current release, and the mod keeps working as it does today.

I overestimated my capabilities as a software engineer. Rockstar's RAGE engine is not publicly documented, for valid reasons, and almost every feature in this mod was built on guesswork, trial and error and community research. That process has taken a heavy toll on me. My mental health, which I am currently unable to treat with medication, and my circumstances as a developer in a developing country do not make it easier. Hostile and dismissive messages on Discord and social media also contributed to this decision. For that reason I have left Discord.

## How this works from now on

1. **I do not talk to players directly.** I read logs instead. When the mod asks whether it may share your logs, say yes; that is how your problem reaches me. Logs are sent with addresses, server names and user folders removed.
2. **If you need something fixed, open a [GitHub issue](https://github.com/Erekle2909/rdr2-coop/issues).** Describe what happened, what you expected and which mission or place it was. Issues are the only request channel.
3. **I am not obligated to anyone.** I decide what gets worked on and when. There are no promised dates, and an issue is a report, not an order.
4. **Updates.** New versions appear on [GitHub Releases](https://github.com/Erekle2909/rdr2-coop/releases). If the mod is already installed, update from the in-game menu (F10); you do not need to reinstall.
5. **Be reasonable.** This is a free, unofficial mod maintained by one person in their spare time.

## Technical barriers, for anyone who considers contributing

1. **No documentation.** RAGE and RDR2's native functions are reverse-engineered by the community. Many natives have unknown names, parameters or side effects, and a wrong call crashes the game with no usable error.
2. **The story was written for one player.** Every mission script assumes a single Arthur: objectives, triggers, fail states, dialogue and companion AI all check one player ped. Mission scripts are compiled bytecode; they cannot be edited, only influenced through memory writes to script variables.
3. **Cutscenes are pre-authored.** Actors, cameras and animations are fixed. There is no slot for a second player, so a partner can only be placed beside the scene, never inside it.
4. **Story Mode has no networking.** Every guest sees a mirrored copy of the host's world built from puppets. Two independent simulations must be kept in agreement by hand: NPC behavior, combat, physics, vehicles, doors, weather, time, pause and slow motion.
5. **Online code is off limits.** Reverse-engineering the Online client, its anticheat or Rockstar's servers violates their terms and puts players and the repository at risk. Much of Online's synchronization runs server-side and is not in the client at all.
6. **Testing is slow and manual.** A meaningful test needs two running copies of the game playing through a mission in real time. There are 100+ story missions, each with its own scripts.
7. **Fragile foundations.** Game updates can shift script globals and offsets, and the mod depends on third-party script hooks.

## A note to future developers

If you expect AI tools to make this easy, do not spend your tokens here; they help, but they cannot replace the missing knowledge of the engine. If you plan to achieve full story co-op alone, I respect you, but expect years of work, likely more.

The code remains open under GPL-3.0. You are free to fork it, share it, criticize it and open issues. I will not run from the facts above. Perhaps one day I will work at Rockstar's level; for now, I am not.

Thank you to everyone who tested, reported bugs and played. Have a blessed Christmas.

Erekle
