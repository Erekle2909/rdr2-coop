using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    // Flat JSON arguments parsed before the game changes anything.
    public sealed class DevActionArgs
    {
        public string Action, Model, Weather;
        public Vec3 Position;
        public int Target, Hour = -1, Minute, DurationMs;
        public float Distance;
        public bool Armed;

        public static DevActionArgs Parse(string path, IReadOnlyDictionary<string, string> args)
        {
            var result = new DevActionArgs();
            string Value(string key) => args.TryGetValue(key, out string value) ? value : null;
            void Keys(params string[] allowed)
            {
                foreach (string key in args.Keys)
                    if (!allowed.Contains(key)) throw new ArgumentException("Unexpected field: " + key);
            }
            int Integer(string key, int min, int max)
            {
                if (!int.TryParse(Value(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
                    throw new ArgumentException($"{key} must be an integer from {min} to {max}");
                return n;
            }
            float Number(string key, float min, float max)
            {
                if (!float.TryParse(Value(key), NumberStyles.Float, CultureInfo.InvariantCulture, out float n)
                    || float.IsNaN(n) || n < min || n > max) throw new ArgumentException($"{key} is missing or outside its range");
                return n;
            }
            switch (path)
            {
                case "/nearby":
                    Keys();
                    break;
                case "/act/move":
                    result.Action = Value("action");
                    if (result.Action == "stop") { Keys("action"); break; }
                    if (result.Action != "walk" && result.Action != "teleport") throw new ArgumentException("action must be walk, teleport or stop");
                    Keys("action", "x", "y", "z");
                    result.Position = new Vec3(Number("x", -10000, 10000), Number("y", -10000, 10000), Number("z", -1000, 4000));
                    break;
                case "/act/combat":
                    Keys("action", "target", "durationMs");
                    result.Action = Value("action");
                    if (result.Action != "aim" && result.Action != "shoot") throw new ArgumentException("action must be aim or shoot");
                    result.Target = Integer("target", 1, int.MaxValue);
                    result.DurationMs = args.ContainsKey("durationMs") ? Integer("durationMs", 100, 5000) : 1000;
                    break;
                case "/act/support":
                    result.Action = args.ContainsKey("action") ? Value("action") : "interact";
                    if (result.Action == "interact") { Keys("action"); break; }
                    if (result.Action != "tonic" && result.Action != "ammo") throw new ArgumentException("action must be interact, tonic or ammo");
                    Keys("action", "target");
                    result.Target = Integer("target", 1, 254);
                    break;
                case "/world/spawn":
                    Keys("kind", "model", "distance", "armed");
                    result.Action = Value("kind");
                    if (args.ContainsKey("armed") && (result.Action != "hostile" || !bool.TryParse(Value("armed"), out result.Armed)))
                        throw new ArgumentException("armed must be a boolean for a hostile ped");
                    if (result.Action != "ped" && result.Action != "hostile" && result.Action != "vehicle")
                        throw new ArgumentException("kind must be ped, hostile or vehicle");
                    result.Model = Value("model");
                    if (string.IsNullOrEmpty(result.Model) || result.Model.Length > 64 || !result.Model.All(c => c == '_' || c < 128 && char.IsLetterOrDigit(c)))
                        throw new ArgumentException("model must be a game model name");
                    result.Distance = args.ContainsKey("distance") ? Number("distance", 3, 80) : 8;
                    break;
                case "/world/env":
                    Keys("hour", "minute", "weather");
                    if (args.ContainsKey("hour")) result.Hour = Integer("hour", 0, 23);
                    if (args.ContainsKey("minute"))
                    {
                        if (result.Hour < 0) throw new ArgumentException("minute requires hour");
                        result.Minute = Integer("minute", 0, 59);
                    }
                    if (args.ContainsKey("weather"))
                    {
                        result.Weather = Value("weather");
                        if (string.IsNullOrEmpty(result.Weather) || result.Weather.Length > 32 || !result.Weather.All(c => c < 128 && char.IsLetter(c)))
                            throw new ArgumentException("weather must be a game weather name");
                    }
                    if (result.Hour < 0 && result.Weather == null) throw new ArgumentException("provide hour or weather");
                    break;
                default:
                    throw new ArgumentException("Unknown dev action path");
            }
            return result;
        }
    }
}
