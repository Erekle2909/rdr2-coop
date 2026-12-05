using System;
using System.Linq;
using System.Text;
using RDR2Coop.Net;

static class ObjectiveTextTests
{
    public static void Run(Action<bool, string> check)
    {
        const string french = "Rejoignez l’écurie";
        check(ObjectiveText.Resolve("MUD3_OBJ", s => s == "MUD3_OBJ" ? french : null) == french, "translate cached GXT labels");
        check(ObjectiveText.Resolve("UNKNOWN_LABEL", s => null) == "" && ObjectiveText.Resolve("NULL", s => null) == "", "missing labels stay hidden");
        check(ObjectiveText.Resolve("跟随达奇 🐎", s => null) == "跟随达奇 🐎", "retain localized literal text");
        check(ObjectiveText.Clean("~COLOR_YELLOW~Go~s~\n  to <font>the camp</font>\u202e") == "Go to the camp", "one plain line with no markup");
        check(ObjectiveText.Clean("Hold ~INPUT_AIM~") == "Hold [aim]", "control labels remain readable");
        const string saddle = "INPUT_SADDLE_TRANSFER|PromptId=SaddleTransferPrompt,Gutter";
        check(ObjectiveText.Resolve("HUNTING_LABEL", s => "Hold ~" + saddle + "~ to equip the saddle") ==
            "Hold [saddle transfer] to equip the saddle", "localized saddle prompt hides native control metadata");
        var oldHostGuest = new GuestObjectiveText();
        check(oldHostGuest.Receive(1, 1, "18 hunting1\nHold " + saddle + " to remove the saddle", 100) &&
            oldHostGuest.Display(true, 100) == "Hold [saddle transfer] to remove the saddle",
            "retained hunting1 notice from an older host renders a readable control");
        check(ObjectiveText.Resolve("Bring ~1~ pelts to ~a~", s => null) == "", "no incomplete formatting template");
        string capped = ObjectiveText.Clean(new string('a', ObjectiveText.MaxBytes - 3) + "🐎b");
        check(Encoding.UTF8.GetByteCount(capped) <= ObjectiveText.MaxBytes && !capped.Any(char.IsSurrogate), "byte limit never splits a surrogate pair");

        var host = new HostObjectiveText();
        var guest = new GuestObjectiveText();
        check(host.Update(null, "free-roam prompt", true, 0) == null && host.Active == "", "free-roam prompts stay local");
        string first = host.Update("mudtown3", french, true, 100);
        check(!guest.Receive(3, 1, first, 100) && guest.Display(true, 100) == "", "only the current host can set text");
        check(guest.Receive(1, 1, first, 101) && guest.Display(true, 101) == french && guest.Display(false, 101) == "", "party-only text");
        check(host.Update("mudtown3", french, false, 102) == null, "unchanged prompt waits for heartbeat");
        var freshGuest = new GuestObjectiveText();
        string roster = host.Update("mudtown3", french, true, 110);
        check(freshGuest.Receive(1, 1, roster, 110) && freshGuest.Display(true, 110) == french, "new member receives current prompt");
        string repeat = host.Update("mudtown3", french, false, 110 + Objectives.ResendMs);
        check(guest.Receive(1, 1, repeat, 6000) && guest.Display(true, 6000 + Objectives.StaleMs) == "", "dropped clears expire");
        string ended = host.Update(null, french, false, 7000);
        check(guest.Receive(1, 1, ended, 7000) && !guest.Receive(1, 1, repeat, 7001) && guest.Display(true, 7001) == "", "late packets cannot restore an ended mission");
        check(host.Update("winter1", french, false, 7100) != null && host.Active == "", "old cached string is cleared on mission transition");
        string next = host.Update("winter1", "Следуйте за Датчем", false, 7200);
        check(guest.Receive(1, 1, next, 7200) && guest.Display(true, 7200) == "Следуйте за Датчем", "new mission publishes its own text");
        guest.SelectHost(2);
        check(guest.Display(true, 7201) == "" && !guest.Receive(1, 2, next, 7202) && guest.Receive(2, 2, first, 7203), "host migration resets order and rejects old host");
        foreach (string bad in new[] { "-1 winter1\nGo", "0 winter1\nGo", "4 ../mission\nGo", "4 -\nGo", "4 winter1\n~r~Go",
            "4 winter1\n<font>Go", "4 winter1\nGo\nRun", "4 winter1\n\ud800", "4 winter1\n" + new string('界', 81) })
            check(!guest.Receive(2, 2, bad, 7300), "malformed text rejected");
        check(guest.Display(true, 7301) == french, "invalid packets preserve the current prompt");
        var peers = new HostObjectiveText();
        peers.Update("mudtown3", french, true, 0);
        check(ObjectiveText.Read(peers.Update("mudtown3", french, true, 100, false), out _, out string hide) && hide == "",
            "leaving the party clears the display without ending the host's actual mission");
        check(ObjectiveText.Read(peers.Update("mudtown3", french, true, 101, true), out _, out string back) && back == french,
            "party rejoin during the same mission restores the current text");

        var retry = new HostObjectiveText();
        var rider = new GuestObjectiveText();
        retry.Update("mudtown3", french, true, 100);
        rider.Receive(1, 1, retry.Update(null, "", false, 200), 200);
        string restored = retry.Update("mudtown3", french, false, 300);
        check(rider.Receive(1, 1, restored, 300) && rider.Display(true, 300) == french,
            "a restarted mission can republish its localized goal after the host saw the native cache empty");

        foreach (string unconfirmed in new[] { french, "UNKNOWN_LABEL", null })
        {
            retry.Clear();
            retry.Update("mudtown3", french, true, 100);
            retry.Update(null, unconfirmed, false, 200);
            retry.Update("mudtown3", null, false, 300);
            retry.Update("mudtown3", french, false, 400);
            check(retry.Active == "", "unreadable or uncleared cache cannot restore a carried-over goal");
        }
        retry.Clear();
        retry.Update("mudtown3", french, true, 100);
        retry.Update(null, "", false, 200);
        retry.Update(null, french, false, 250);
        retry.Update("mudtown3", french, false, 300);
        check(retry.Active == "", "text already present in free roam cannot be attributed to the restarted mission");

        retry.Clear();
        retry.Update("mudtown3", french, true, 100);
        retry.Update(null, "", false, 200);
        retry.Update("winter1", french, false, 300);
        check(retry.Active == "", "an idle clear cannot give a different mission the previous mission's goal");

        retry.Clear();
        retry.Update("mudtown3", french, true, 100);
        retry.Update("mudtown3", null, false, 150);
        retry.Update(null, french, false, 200);
        retry.Update("winter1", french, false, 300);
        check(retry.Active == "", "an unresolved final sample cannot erase the preceding mission's stale-text guard");

        var brawl = new HostObjectiveText();
        var brawler = new GuestObjectiveText();
        const string goal = "Help the Gang defeat the Brawlers";
        brawler.Receive(1, 1, brawl.Update("mudtown2", goal, true, 0), 0);
        const string failureReason = "Charles est mort.";
        string failed = brawl.Update(null, "", false, 1000, failedMission: "mudtown2", failureText: failureReason);
        check(brawler.Receive(1, 1, failed, 1000) && brawler.Display(true, 1000) == failureReason,
            "the host's native failure menu survives the brawl thread ending");
        long wait = 75000;
        string stillFailed = brawl.Update(null, "", false, wait, failedMission: "mudtown2");
        check(brawler.Receive(1, 1, stillFailed, wait) && brawler.Display(true, wait) == "Mission failed",
            "a guest waiting for the host's retry keeps the failure status");
        string resumed = brawl.Update("mudtown2", goal, false, wait + 1000);
        check(brawler.Receive(1, 1, resumed, wait + 1000) && brawler.Display(true, wait + 1000) == goal
            && !brawler.Receive(1, 1, stillFailed, wait + 1001), "a retry restores the objective and rejects a late failure packet");
        brawl.Update(null, goal, false, wait + 2000, failedMission: "mudtown2");
        string canceled = brawl.Update(null, goal, false, wait + 3000);
        check(brawler.Receive(1, 1, canceled, wait + 3000) && brawler.Display(true, wait + 3000) == "",
            "cancel clears the failure message even after the mission thread has already exited");
        brawl.Update("winter2", goal, false, wait + 4000, failedMission: "mudtown2");
        check(brawl.Active == "", "a previous mission's failure and uncleared objective cannot appear in another mission");
    }
}
