namespace RDR2Coop.Net
{
    static class PosseJobSites
    {
        public sealed class Site
        {
            public readonly string Name;
            public readonly Vec3 At;
            public readonly uint GuardModel;
            public Site(string name, float x, float y, float z, uint guards = 0)
            { Name = name; At = new Vec3(x, y, z); GuardModel = guards; }
        }

        // Outdoor encounter locations, kept clear of the gang's changing story camps.
        static readonly Site[] Camps = {
            new Site("Six Point Cabin", -76.31f, 1227.41f, 168.56f, 0x14B7F44D),
            new Site("Hanging Dog Ranch", -2207.69f, 726.97f, 122.82f, 0x14B7F44D),
            new Site("Fort Brennand", 2453.91f, 258.71f, 67.92f, 0x5B44EF58),
            new Site("Fort Mercer", -4204.41f, -3438.81f, 37.07f, 0x19486791),
            new Site("Gaptooth Breach", -5983.89f, -3276.78f, -21.54f, 0x19486791),
            new Site("Lonnie's Shack", 1616.29f, -373.51f, 74.91f, 0x5B44EF58)
        };
        // The delivery radius includes the street outside the office, so a mounted player can hand over a prisoner.
        static readonly Site[] Sheriffs = {
            new Site("Valentine sheriff", -278.21f, 807.05f, 119.38f),
            new Site("Rhodes sheriff", 1359.58f, -1301.45f, 77.77f),
            new Site("Saint Denis police", 2519.44f, -1309.52f, 48.98f),
            new Site("Strawberry sheriff", -1809.93f, -349.49f, 164.66f),
            new Site("Blackwater police", -761.40f, -1269.26f, 44.07f),
            new Site("Tumbleweed sheriff", -5527.66f, -2952.76f, -0.70f),
            new Site("Armadillo sheriff", -3621.78f, -2603.33f, -13.29f),
            new Site("Annesburg sheriff", 2906.60f, 1312.02f, 44.94f)
        };
        public static Site Camp(Vec3 at) => Nearest(Camps, at);
        public static Site Drop(Vec3 at) => Nearest(Sheriffs, at);
        static Site Nearest(Site[] sites, Vec3 at)
        {
            Site pick = sites[0]; float best = float.MaxValue;
            foreach (var site in sites)
            {
                float distance = Vec3.Distance(at, site.At);
                if (distance < best) { pick = site; best = distance; }
            }
            return pick;
        }
    }
}
