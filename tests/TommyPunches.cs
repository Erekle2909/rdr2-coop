using RDR2Coop.Net;

static partial class NetTests
{
    static void TommyPunches()
    {
        foreach (int stage in new[] { 1, 6 })
        {
            Check(TommyFight.PunchDamage(stage, 100, 18) == 18, "ordinary punch keeps the guest's measured damage");
            Check(TommyFight.PunchDamage(stage, 62, Hit.Kill) == 12, "lethal guest animation stops at the script threshold");
            Check(TommyFight.PunchDamage(stage, 51, 25) == 1, "last punch takes Tommy to fifty");
            Check(TommyFight.PunchDamage(stage, 50, 30) == 0, "another guest in the same frame cannot kill him");
            Check(TommyFight.PunchDamage(stage, 0, 30) == 0, "existing death never credits a punch");
        }
        foreach (int stage in new[] { 2, 3, 4, 5, 7, 8, 10, 12, 13, 15 })
            Check(TommyFight.PunchDamage(stage, 100, Hit.Kill) == 0, "Arthur's scripted grapple at stage " + stage);
    }
}
