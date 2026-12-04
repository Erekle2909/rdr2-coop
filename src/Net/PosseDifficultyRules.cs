using System;

namespace RDR2Coop.Net
{
    public enum DifficultyLevel { Off, Balanced, Hard }

    public static class PosseDifficultyRules
    {
        public const float Range = 90f;
        public static DifficultyLevel Parse(string text)
        {
            if (string.Equals(text?.Trim(), "Off", StringComparison.OrdinalIgnoreCase)) return DifficultyLevel.Off;
            if (string.Equals(text?.Trim(), "Hard", StringComparison.OrdinalIgnoreCase)) return DifficultyLevel.Hard;
            return DifficultyLevel.Balanced;
        }

        public static bool Participating(PlayerState? state, Vec3 here) => state.HasValue
            && (state.Value.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene | StateFlags.ScreenFaded)) == 0
            && Vec3.Distance(here, state.Value.Position) <= Range;

        // A known mission ally, a named scene actor, an ambiguous role or a scripted killer check must keep its script tasks.
        public static bool ScriptAllowsCombat(bool scriptOwned, bool mapped, MissionRole roles, bool named) =>
            !named && (mapped ? roles == MissionRole.Enemy : !scriptOwned);

        // A scripted health pool is eligible only when every known role is an unnamed member of an enemy array.
        public static bool IsEnemyWave(MissionSlot slot) => slot.Count > 1 && slot.Role == MissionRole.Enemy && slot.Names.Length == 0;

        public static bool SharedOpponent(bool law, MissionRole side, int relationship) =>
            law || side == MissionRole.Enemy || relationship == 5;

        public static int MaxHealth(int baseline, DifficultyLevel level, int players)
        {
            int step = level == DifficultyLevel.Hard ? 35 : level == DifficultyLevel.Balanced ? 20 : 0;
            int extra = Math.Min(3, Math.Max(0, players - 1));
            return (int)Math.Min(int.MaxValue, baseline + ((long)baseline * step * extra + 50) / 100);
        }

        public static int Accuracy(int baseline, DifficultyLevel level, int players, bool legacy)
        {
            int step = legacy || level == DifficultyLevel.Hard ? 8 : level == DifficultyLevel.Balanced ? 4 : 0;
            return Math.Min(100, baseline + step * Math.Min(3, Math.Max(0, players - 1)));
        }
    }

    // Tracks only stats we changed. A value changed by another game script becomes that script's to manage.
    public sealed class EnemyDifficulty
    {
        public readonly uint Model;
        readonly int _baseMax, _baseAccuracy;
        int _lastMax, _lastAccuracy, _extraHealth;
        bool _canSetMax = true, _canSetAccuracy = true;

        public EnemyDifficulty(uint model, int max, int accuracy)
        {
            Model = model; _baseMax = _lastMax = max; _baseAccuracy = _lastAccuracy = accuracy;
        }

        // The native capture or knockout sets the remaining health. Only cap it to the original maximum on restore.
        public void PreserveCaptureHealth() => _extraHealth = 0;

        public void Plan(int max, int health, int accuracy, DifficultyLevel level, int living, bool legacy,
                         out int newMax, out int newHealth, out int newAccuracy)
        {
            if (max != _lastMax) _canSetMax = false;
            if (accuracy != _lastAccuracy) _canSetAccuracy = false;
            newMax = _canSetMax ? PosseDifficultyRules.MaxHealth(_baseMax, level, living) : max;
            newAccuracy = _canSetAccuracy ? PosseDifficultyRules.Accuracy(_baseAccuracy, level, living, legacy) : accuracy;
            newHealth = health;
            if (health > 0 && newMax != max)
            {
                // An unharmed enemy can receive the new pool. An injured one never heals as players come and go.
                // Keep its wounds when reducing the pool, without killing it on a roster change.
                if (newMax < max)
                {
                    int remove = Math.Min(_extraHealth, max - newMax);
                    _extraHealth -= remove;
                    newHealth = Math.Max(1, Math.Min(newMax, health - remove));
                }
                else if (health == max) { _extraHealth += newMax - max; newHealth = newMax; }
            }
            _lastMax = newMax; _lastAccuracy = newAccuracy;
        }
    }
}
