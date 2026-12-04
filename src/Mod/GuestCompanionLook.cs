using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // Only render components change. The game always retains its original player ped, vitals, weapon GUIDs and inventory.
    sealed class GuestCompanionLook
    {
        public string Status { get; private set; } = "idle";
        public uint Model { get; private set; }
        public uint Head { get; private set; }
        public uint SourceHead { get; private set; }
        public uint OriginalHead { get; private set; }
        public uint OriginalLook { get; private set; }
        public uint Look { get; private set; }

        int _player, _source, _backup, _probe;
        uint _playerModel, _outfit;
        Appearance _original, _probeBefore;
        bool _changed, _restoring, _triedClone;
        long _began, _applied, _strippedAt, _lastRestore = -10000;
        static readonly uint Heads = LawRules.Joaat("HEADS");
        const ulong DoesMetaPedOutfitExistForPedModel = 0xC0E880B7A441164D;

        public uint MeasureHead(Appearance look)
        {
            bool source = CompanionLook.Contains(look, SourceHead), original = CompanionLook.Contains(look, OriginalHead);
            if (source == original) return 0;
            return source ? SourceHead : OriginalHead;
        }

        // Probe a disposable clone. Comparing its rendered tags before/after removing HEADS avoids assuming
        // that the native lists of drawable slots and category slots have corresponding indices.
        uint FindHead(int subject, Appearance subjectLook, long now)
        {
            if (_probe == 0)
            {
                _probe = PED.CLONE_PED(subject, false, false, true);
                if (!Peds.Exists(_probe) || _probe == subject) { _probe = 0; return 0; }
                HideReference(_probe);
                return 0;
            }
            if (!Peds.Exists(_probe) || !PED.IS_PED_READY_TO_RENDER(_probe)) return 0;
            if (_probeBefore.Tags == null)
            {
                var before = Looks.Capture(_probe);
                if (before.Tags.Count == 0) return 0;
                _probeBefore = before;
                PED.REMOVE_TAG_FROM_META_PED(_probe, Heads, 0);
                PED._UPDATE_PED_VARIATION(_probe, false, true, true, true, false);
                _strippedAt = now;
                return 0;
            }
            if (now - _strippedAt < 150) return 0;
            uint found = CompanionLook.RemovedDrawable(_probeBefore, Looks.Capture(_probe));
            if (!CompanionLook.Contains(subjectLook, found)) return 0;
            DropReference(ref _probe); _probeBefore = default;
            return found;
        }

        static void HideReference(int ped)
        {
            OwnedWorld.CompanionSkip.Add(ped);
            Peds.Ours.Add(ped);
            ENTITY.SET_ENTITY_AS_MISSION_ENTITY(ped, true, true);
            ENTITY.SET_ENTITY_VISIBLE(ped, false);
            ENTITY.SET_ENTITY_COLLISION(ped, false, false);
            ENTITY.FREEZE_ENTITY_POSITION(ped, true);
            ENTITY.SET_ENTITY_INVINCIBLE(ped, true);
            PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, true);
        }

        static void DropReference(ref int ped)
        {
            if (ped == 0) return;
            OwnedWorld.CompanionSkip.Remove(ped);
            Peds.Delete(ped); ped = 0;
        }

        public void Tick(uint model, uint outfit, long now)
        {
            if (model != 0 && Model == model && _outfit == outfit && Status == "unsupported") return;
            if (_restoring || (Model != 0 && (Model != model || outfit != _outfit)))
            {
                if (!Restore(now)) return;
                if (Model != 0 && Model != model) Forget("restored");
            }
            if (model == 0 || Status == "unsupported" && Model == model) return;
            int player = PLAYER.PLAYER_PED_ID();
            if (!Peds.Exists(player) || ENTITY.IS_ENTITY_DEAD(player)) return;
            if (Model == 0)
            {
                Model = model; _outfit = outfit; _began = now; Status = "loading"; SourceHead = OriginalHead = OriginalLook = 0;
            }
            if (_player != 0 && !CompanionLook.SamePlayer(_player, _playerModel, player, ENTITY.GET_ENTITY_MODEL(player))) { Forget("player changed"); return; }
            if (Status == "active") return;
            if (_changed)
            {
                if (now - _applied < 150) return;
                if (!PED.IS_PED_READY_TO_RENDER(player)) { if (now - _applied > 2500) Unsupported(now); return; }
                var current = Looks.Capture(player); Head = MeasureHead(current); Look = current.Signature();
                if (CompanionLook.FaceApplied(OriginalHead, SourceHead, Head))
                {
                    Status = "active";
                    CoopScript.Log($"companion appearance: {CompanionLook.Name(Model)} rendered; head {OriginalHead:X8} -> {Head:X8}, player {player}");
                    DropReference(ref _source);
                }
                else if (now - _applied >= 550)
                {
                    if (!_triedClone && Peds.Exists(_source))
                    {
                        _triedClone = true; _applied = now;
                        PED.CLONE_PED_TO_TARGET(_source, player);
                        PED._UPDATE_PED_VARIATION(player, false, true, true, true, false);
                    }
                    else
                    {
                        CoopScript.Log($"companion appearance: {CompanionLook.Name(Model)} face {SourceHead:X8} did not render (player {Head:X8}); restoring");
                        Unsupported(now);
                    }
                }
                return;
            }
            if (now - _began > 7500)
            {
                int before = _probeBefore.Tags?.Count ?? 0;
                int after = Peds.Exists(_probe) && PED.IS_PED_READY_TO_RENDER(_probe) ? Looks.Capture(_probe).Tags.Count : 0;
                CoopScript.Log($"companion appearance: {CompanionLook.Name(Model)} did not load a distinct face; donor {_source} head {SourceHead:X8}, player head {OriginalHead:X8}, clone {_probe} tags {before}/{after}, backup {_backup}");
                Unsupported(now); return;
            }
            if (_source == 0)
            {
                var at = Peds.Position(player); at.Z -= 6f;
                _source = Peds.TrySpawn(model, at, 0);
                if (_source == 0) return;
                HideReference(_source);
                if (outfit != 0 && Function.Call<bool>(DoesMetaPedOutfitExistForPedModel, outfit, model)) Looks.EquipOutfit(_source, outfit);
                return;
            }
            if (!Peds.Exists(_source) || !PED.IS_PED_READY_TO_RENDER(_source) || !PED.IS_PED_READY_TO_RENDER(player)) return;
            var source = Looks.Capture(_source);
            _original = Looks.Capture(player);
            if (_original.Tags.Count == 0 || PED._GET_NUM_COMPONENTS_IN_PED(player) > Appearance.MaxTags) return;
            if (SourceHead == 0) { SourceHead = FindHead(_source, source, now); return; }
            if (OriginalHead == 0) { OriginalHead = FindHead(player, _original, now); return; }
            if (SourceHead == OriginalHead || source.Tags.Count == 0 || !CompanionLook.Contains(_original, OriginalHead)) return;
            if (_backup == 0)
            {
                _backup = PED.CLONE_PED(player, false, false, true);
                if (!Peds.Exists(_backup) || _backup == player) { _backup = 0; return; }
                HideReference(_backup);
            }
            if (!PED.IS_PED_READY_TO_RENDER(_backup)) return;
            OriginalLook = _original.Signature();
            _player = player; _playerModel = ENTITY.GET_ENTITY_MODEL(player);
            _changed = true; _applied = now; Status = "applying";
            Looks.Apply(player, source);
        }

        uint _failedModel, _failedOutfit;
        void Unsupported(long now)
        {
            uint failed = _failedModel = Model, outfit = _failedOutfit = _outfit;
            if (Restore(now)) { Model = failed; _outfit = outfit; Status = "unsupported"; }
        }

        public bool Restore(long now)
        {
            if (!_changed) { Forget(Model == 0 ? Status : "restored"); return true; }
            int player = PLAYER.PLAYER_PED_ID();
            if (!Peds.Exists(player) || !CompanionLook.SamePlayer(_player, _playerModel, player, ENTITY.GET_ENTITY_MODEL(player)))
            { Forget("player changed"); return true; }
            if (_restoring && PED.IS_PED_READY_TO_RENDER(player))
            {
                var current = Looks.Capture(player); Head = MeasureHead(current); Look = current.Signature();
                if (Head == OriginalHead && Look == OriginalLook)
                {
                    uint failed = _failedModel, outfit = _failedOutfit;
                    Forget("restored");
                    if (failed != 0) { Model = failed; _outfit = outfit; Status = "unsupported"; }
                    CoopScript.Log($"companion appearance: original head {Head:X8} and outfit {Look:X8} restored on player {player}");
                    return true;
                }
            }
            if (!_restoring || now - _lastRestore >= 750)
            {
                _restoring = true; _lastRestore = now; Status = "restoring";
                if (Peds.Exists(_backup)) PED.CLONE_PED_TO_TARGET(_backup, player);
                Looks.Apply(player, _original);
            }
            return false;
        }

        // Script teardown has no next tick. Issue the restoration while the native references still exist.
        public void End(long now) { Restore(now); Forget("restored"); }

        void Forget(string status)
        {
            DropReference(ref _source); DropReference(ref _backup); DropReference(ref _probe); _probeBefore = default;
            _player = 0; _playerModel = 0; Model = 0; _outfit = 0; _failedModel = _failedOutfit = 0; _changed = _restoring = _triedClone = false;
            Status = status;
        }
    }
}
