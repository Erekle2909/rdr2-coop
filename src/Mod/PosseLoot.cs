using System;
using System.Collections.Generic;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class PosseLoot
    {
        readonly Queue<(byte from, string text)> _inbox = new Queue<(byte, string)>();
        LootCashWindow _cash = new LootCashWindow();
        PosseLootLedger _ledger;
        byte _self;
        bool _wasNearby;
        long _updateAt, _robberyAt, _robberyEvidenceUntil = -1;
        static uint _cashPickup;

        public void OnNotice(byte from, string text)
        {
            if (Sync.SharedLoot && _inbox.Count < 64 && text != null && text.Length <= 64) _inbox.Enqueue((from, text));
        }

        public void Drop(byte peer)
        {
            _ledger?.Drop(peer);
            int n = _inbox.Count;
            while (n-- > 0) { var item = _inbox.Dequeue(); if (item.from != peer) _inbox.Enqueue(item); }
            _updateAt = 0;
        }

        public void Clear()
        {
            _inbox.Clear(); _ledger = null; _self = 0; _cash = new LootCashWindow();
            _wasNearby = false;
            _updateAt = _robberyAt = 0; _robberyEvidenceUntil = -1;
        }

        public void Tick(ServerLink link, PlayerState self, Func<byte, PlayerState?> peerState, long now)
        {
            if (!Sync.SharedLoot || link == null || link.MyId == 0)
            { if (_ledger != null || _inbox.Count > 0) Clear(); return; }
            if (_self != link.MyId)
            {
                if (_self != 0) Clear();
                _self = link.MyId;
                _ledger = new PosseLootLedger(_self, () => BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0));
            }
            if (now >= _updateAt)
            {
                _updateAt = now + 200;
                Send(link, _ledger.Update(link.Roster.Select(p => p.Id), now));
            }
            bool allowed = PosseLootRules.Active(self) && !MissionProbe.StoryMission && !MissionProbe.InMissionScene && !Cutscenes.Active && !Activities.Busy;
            bool Near(byte id)
            {
                if (!allowed || id == _self) return false;
                var peer = peerState(id);
                return peer.HasValue && PosseLootRules.Near(self, peer.Value);
            }
            while (_inbox.Count > 0)
            {
                var item = _inbox.Dequeue();
                Send(link, _ledger.Receive(item.from, item.text, Near(item.from), cents =>
                {
                    if (!Money.Give(cents)) return false;
                    string name = new string(NameTag.Clean(link.NameOf(item.from)).Where(c => !char.IsControl(c) && c != '~' && c != '<' && c != '>').ToArray());
                    if (name.Length == 0) name = "a partner";
                    CoopScript.Note("+" + Money.Dollars(cents) + " posse share from " + name);
                    CoopScript.Log($"loot: received {cents} cents from player {item.from}");
                    return true;
                }, now));
            }
            bool nearby = allowed && link.Roster.Any(p => Near(p.Id));
            if (!nearby)
            {
                if (_wasNearby) _cash.Sample(Money.Cents, Money.TotalGranted, false, false, now);
                _wasNearby = false; _robberyEvidenceUntil = -1;
                return;
            }
            _wasNearby = true;
            int gained = _cash.Sample(Money.Cents, Money.TotalGranted, true, LocalLoot(now), now);
            int share = PosseLootRules.ShareCents(gained, Sync.PosseLootPercent);
            if (share == 0) return;
            var grants = _ledger.Share(share, link.Roster.Select(p => p.Id).Where(Near), now);
            Send(link, grants);
            if (grants.Count > 0) CoopScript.Log($"loot: {gained} cents collected, matching {share} cents for {grants.Count} partners");
        }

        static void Send(ServerLink link, List<LootDelivery> messages)
        {
            foreach (var message in messages) link.SendNotice(message.To, NoticeKind.PosseLoot, message.Text);
        }

        unsafe bool LocalLoot(long now)
        {
            // Exact slot counts for SCRIPT_EVENT_QUEUE_AI. All three events describe the local actor;
            // a bystander looting a body does not justify sharing a payment that happened simultaneously.
            int me = PLAYER.PLAYER_PED_ID(), player = PLAYER.PLAYER_ID();
            var events = AiEvents.Now(now);
            ulong* data = stackalloc ulong[36];
            for (int i = 0; i < events.Count; i++)
            {
                switch (events[i])
                {
                    case 0xF5628A90: // EVENT_PLAYER_COLLECTED_AMBIENT_PICKUP
                        if (_cashPickup == 0) _cashPickup = MISC.GET_HASH_KEY("PICKUP_MONEY_VARIABLE");
                        if (SCRIPTS.GET_EVENT_DATA(AiEvents.Queue, i, data, 8) && (uint)data[0] == _cashPickup
                            && ((int)data[2] == player || (int)data[2] == me)) return true;
                        break;
                    case 0x52063E5B: // EVENT_LOOT_COMPLETE
                        if (SCRIPTS.GET_EVENT_DATA(AiEvents.Queue, i, data, 3) && (int)data[0] == me && (int)data[2] != 0) return true;
                        break;
                    case 0xA5E4EAF7: // EVENT_LOOT
                        if (SCRIPTS.GET_EVENT_DATA(AiEvents.Queue, i, data, 36) && (int)data[26] == me && data[0] > 0) return true;
                        break;
                }
            }
            if (now >= _robberyAt)
            {
                _robberyAt = now + 180;
                int target = 0;
                if ((PLAYER.GET_PLAYER_INTERACTION_TARGET_ENTITY(player, &target, false, false) || PLAYER.GET_ENTITY_PLAYER_IS_FREE_AIMING_AT(player, &target))
                    && Peds.Exists(target) && ENTITY.IS_ENTITY_A_PED(target) && PED._GET_IS_PED_BEING_ROBBED(target, player, true))
                    _robberyEvidenceUntil = now + 250;
            }
            return now <= _robberyEvidenceUntil;
        }
    }
}
