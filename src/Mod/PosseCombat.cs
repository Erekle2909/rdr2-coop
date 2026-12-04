// Fighting as a posse, on the game that runs the area (0.9.0-beta.20; the rules are src/Net/Posse.cs).
// Shared fire ([Gameplay] SplitAggro): once a second, the enemies near us who fight us or a guest's stand-in are
// counted, and AggroSplit says which should go for someone else: that enemy fights the guest's stand-in (its shots
// reach the guest as hits on the stand-in already do) or comes back to us. Enemies not yet fighting are never
// touched (a quiet mission stays quiet), nor a wagon's driver (a chase needs him on the reins), nor a mission ally.
// DifficultyScale adjusts eligible enemies on the host, with PosseDifficulty retaining its older opt-in weapon damage.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class PosseCombat
    {
        const int PlanMs = 1000;
        const float Range = PosseDifficultyRules.Range;
        readonly AggroSplit _split = new AggroSplit();
        readonly Dictionary<int, EnemyDifficulty> _tuned = new Dictionary<int, EnemyDifficulty>();
        int _scaledFor = -1;   // partners the AI damage scale is set for (-1: the game's own)
        long _lastPlanMs, _lastLogMs, _lastBrawlLogMs = -60000;
        static uint _unarmed;

        /// <summary>Every tick while our game runs the area. followers: the partners in it (their stand-ins).</summary>
        public void Tick(IDictionary<byte, Puppet> followers, byte myId, bool sessionHost, bool meDown, Func<byte, PlayerState?> stateOf, Func<byte, string> nameOf, long now)
        {
            if (now - _lastPlanMs < PlanMs) return;
            _lastPlanMs = now;
            var level = sessionHost ? Sync.DifficultyLevel : DifficultyLevel.Off;
            if (followers.Count == 0 || (!Sync.SplitAggro && !Sync.PosseDifficulty && level == DifficultyLevel.Off)
                || MissionProbe.InMissionScene || Cutscenes.Playing)
            {
                Clear();
                return;
            }

            var me = Game.Player.Character;
            int meH = me.Handle;
            var byHandle = new Dictionary<int, byte> { [meH] = myId };
            var players = new List<AggroPlayer> { new AggroPlayer { Id = myId, Position = CoopScript.ToNet(me.Position), CanFight = !meDown && !me.IsDead } };
            int living = players[0].CanFight ? 1 : 0;
            foreach (var kv in followers.OrderBy(p => p.Key))
            {
                if (kv.Value == null || !kv.Value.Exists) continue;
                byHandle[kv.Value.Handle] = kv.Key;
                var s = stateOf(kv.Key);
                bool participating = PosseDifficultyRules.Participating(s, players[0].Position);
                if (participating) living++;
                bool can = participating && !MissionCompanion.Playing.Contains(kv.Key);
                players.Add(new AggroPlayer { Id = kv.Key, Position = s.HasValue ? s.Value.Position : CoopScript.ToNet(kv.Value.Position), CanFight = can });
            }

            var enemies = new List<AggroEnemy>();
            var seen = new HashSet<int>();
            Scale(Sync.PosseDifficulty ? Math.Max(0, living - 1) : 0);
            int scanned = 0, fighting = 0, sharedCount = 0, brawlers = 0;
            foreach (int h in EntityScan.Peds(new[] { me.Position }, Range))
            {
                scanned++;
                if (!Peds.Exists(h) || h == meH || byHandle.ContainsKey(h) || ENTITY.IS_ENTITY_DEAD(h) || !PED.IS_PED_HUMAN(h)) continue;
                if (Captured(h) || OwnedWorld.CompanionSkip.Contains(h)
                    || OwnedWorld.Skip.Contains(h) || Cutscenes.HostParts.Contains(h) || Peds.Position(h).DistanceTo(me.Position) > Range) continue;
                if (MissionRoles.Side(h) == MissionRole.Ally || PED.IS_PED_GROUP_MEMBER(h, PLAYER.GET_PLAYER_GROUP(PLAYER.PLAYER_ID()), false)) continue;
                // Whom it fights: its current target when the game names one of us, else whichever of us it is in
                // combat with (the game often names no target for a man who is shooting from cover).
                int target = PED.GET_CURRENT_TARGET_FOR_PED(h);
                byte who;
                if (target == 0 || !byHandle.TryGetValue(target, out who)
                    || !(PED.IS_PED_IN_COMBAT(h, target) || _split.RecentAssignment(h, who, now)))
                {
                    target = 0; who = 0;
                    foreach (var kv in byHandle)
                        if (PED.IS_PED_IN_COMBAT(h, kv.Key)) { target = kv.Key; who = kv.Value; if (kv.Key == meH) break; }
                    if (target == 0) continue;   // fights nobody of ours
                }
                fighting++;
                bool scriptOwned = ENTITY.IS_ENTITY_A_MISSION_ENTITY(h);
                if (!MissionRoles.AllowsCombatOverride(h, scriptOwned) || !ENTITY._GET_ENTITY_CAN_BE_DAMAGED(h)
                    || ENTITY._GET_ENTITY_PROOFS(h) != 0) continue;
                int veh = Peds.VehicleOf(h);
                if (veh != 0 && VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, -1) == h) continue;   // a driver keeps driving
                // An armed lawman already fighting the group can target a partner without giving that player's game a bounty.
                bool shared = PosseDifficultyRules.SharedOpponent(LawSync.IsLawman(h), MissionRoles.Side(h), PED.GET_RELATIONSHIP_BETWEEN_PEDS(h, meH));
                // A fist fight stays with whoever it's with: a scripted brawl (the Valentine saloon) given a combat task
                // on a guest's stand-in could pull a gun, and a fist fight has no fire to share anyway.
                bool brawling = shared && Brawling(h);
                if (brawling) brawlers++;
                if (shared && !brawling) sharedCount++;
                enemies.Add(new AggroEnemy { Key = h, Position = CoopScript.ToNet(Peds.Position(h)), Target = who, Shared = shared && !brawling });
                // A gunman may strike a nearby target with his weapon. Keep his existing pool through the strike;
                // a fresh fist fight remains entirely with the game's script.
                if (shared && (!scriptOwned || MissionRoles.InEnemyWave(h)) && (!brawling || _tuned.ContainsKey(h))
                    && living > 1 && (level != DifficultyLevel.Off || Sync.PosseDifficulty))
                {
                    seen.Add(h);
                    Tune(h, level, living, Sync.PosseDifficulty);
                }
            }
            if (brawlers > 0 && now - _lastBrawlLogMs > 30000) { _lastBrawlLogMs = now; CoopScript.Log($"shared fire: {brawlers} fist fighter(s) stay on their target"); }
            foreach (int h in _tuned.Keys.Where(h => !seen.Contains(h)).ToList()) Restore(h);

            if (!Sync.SplitAggro || enemies.Count == 0) return;
            var moves = _split.Plan(enemies, players, myId, now);
            if (moves.Count == 0 && now - _lastLogMs > 30000)
            {
                _lastLogMs = now;   // a fight where nobody changes target: say why once in a while (players' logs)
                CoopScript.Log($"shared fire: {fighting} of {scanned} people near fight us, {sharedCount} the posse's; " +
                               $"{players.Count(p => p.Id != myId && p.CanFight)} partner(s) can take fire; nobody changes target");
            }
            var handleOf = byHandle.ToDictionary(kv => kv.Value, kv => kv.Key);
            foreach (var mv in moves)
            {
                if (!handleOf.TryGetValue(mv.Value, out int to) || !Peds.Exists(mv.Key)) continue;
                TASK.TASK_COMBAT_PED(mv.Key, to, 0, 16);
            }
            if (moves.Count > 0 && now - _lastLogMs > 5000)
            {
                _lastLogMs = now;
                var counts = enemies.GroupBy(e => moves.Any(m => m.Key == e.Key) ? moves.First(m => m.Key == e.Key).Value : e.Target)
                                    .Select(g => $"{nameOf(g.Key)} {g.Count()}");
                CoopScript.Log($"shared fire: {moves.Count} of {enemies.Count} enemies change target; now {string.Join(", ", counts)}" +
                               (MissionProbe.StoryMission ? " (story mission)" : ""));
            }
        }

        // The AI damage scale for this many partners (0: the game's own), set only when it changes.
        void Scale(int partners)
        {
            int want = partners > 0 ? Math.Min(partners, PosseScale.MaxPartners) : -1;
            if (want == _scaledFor) return;
            _scaledFor = want;
            if (want < 0)
            {
                PED.RESET_AI_WEAPON_DAMAGE_MODIFIER();
                CoopScript.Log("posse difficulty: enemy weapon damage restored");
                return;
            }
            PED.SET_AI_WEAPON_DAMAGE_MODIFIER(PosseScale.Damage(want));
            CoopScript.Log($"posse difficulty: {want} partner(s) here: enemy damage x{PosseScale.Damage(want):0.00}");
        }

        void Tune(int ped, DifficultyLevel level, int living, bool legacy)
        {
            uint model = ENTITY.GET_ENTITY_MODEL(ped);
            int max = ENTITY.GET_ENTITY_MAX_HEALTH(ped, false), accuracy = PED.GET_PED_ACCURACY(ped);
            if (!_tuned.TryGetValue(ped, out var tuning) || tuning.Model != model)
            {
                if (_tuned.Count >= 128 || max <= 0 || accuracy < 0 || accuracy > 100) return;
                _tuned[ped] = tuning = new EnemyDifficulty(model, max, accuracy);
            }
            Apply(ped, tuning, max, accuracy, level, living, legacy);
        }

        static void Apply(int ped, EnemyDifficulty tuning, int max, int accuracy, DifficultyLevel level, int living, bool legacy)
        {
            int health = ENTITY.GET_ENTITY_HEALTH(ped);
            if (health <= 0) return;
            tuning.Plan(max, health, accuracy, level, living, legacy, out int newMax, out int newHealth, out int newAccuracy);
            if (newMax != max)
            {
                ENTITY.SET_ENTITY_MAX_HEALTH(ped, newMax);
                if (ENTITY.GET_ENTITY_HEALTH(ped) != newHealth) ENTITY.SET_ENTITY_HEALTH(ped, newHealth, 0);
            }
            if (accuracy != newAccuracy) PED.SET_PED_ACCURACY(ped, newAccuracy);
        }

        void Restore(int ped)
        {
            var tuning = _tuned[ped];
            _tuned.Remove(ped);
            if (!Peds.Exists(ped) || ENTITY.IS_ENTITY_DEAD(ped) || ENTITY.GET_ENTITY_MODEL(ped) != tuning.Model) return;
            if (Captured(ped)) tuning.PreserveCaptureHealth();
            Apply(ped, tuning, ENTITY.GET_ENTITY_MAX_HEALTH(ped, false), PED.GET_PED_ACCURACY(ped), DifficultyLevel.Off, 1, false);
        }

        static bool Captured(int ped) => PED.IS_PED_HOGTIED(ped) || PED.IS_PED_LASSOED(ped)
            || PED.IS_PED_INCAPACITATED(ped) || PED.IS_PED_BEING_HOGTIED(ped);

        /// <summary>Not the owner any more, or the session ended: everything back to the game's own.</summary>
        public void Clear()
        {
            _split.Clear();
            if (_scaledFor >= 0) { PED.RESET_AI_WEAPON_DAMAGE_MODIFIER(); _scaledFor = -1; }
            if (_tuned.Count > 0) foreach (int h in _tuned.Keys.ToList()) Restore(h);
        }

        // In a fist fight (or one with a melee weapon), or holding no gun at all.
        static bool Brawling(int h)
        {
            if (_unarmed == 0) _unarmed = MISC.GET_HASH_KEY("WEAPON_UNARMED");
            if (PED.IS_PED_IN_MELEE_COMBAT(h)) return true;
            uint w = Peds.CurrentWeapon(h);
            return w == 0 || w == _unarmed || WEAPON.IS_WEAPON_MELEE_WEAPON(w) || WEAPON._IS_WEAPON_KNIFE(w);
        }
    }
}
