// Partners' names over their heads ([Visuals] Names): the game's own overhead marker and its body font, with a
// shadow so a name reads over grass and sky alike. A downed partner gets the game's revive marker, and any
// partner's tag reaches further while they're down (NameTag.Level). Not during story cutscenes, on a black screen,
// while our own menu covers the screen, or past NameTag.Range.
// The game's real player tags (HUD._CREATE_MP_GAMER_TAG_ON_ENTITY) were tried first: they look perfect but crash
// this game in Story Mode (two crashes on 3 Dec), so the mod draws its own.
using System;
using System.Collections.Generic;
using System.Drawing;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class NameTags
    {
        static readonly Color Colour = Color.FromArgb(235, 255, 255, 255);
        static readonly Color Shadow = Color.FromArgb(160, 0, 0, 0);
        const string Dict = "overhead";
        const string NormalIcon = "overhead_normal", ReviveIcon = "overhead_revive";

        public static unsafe void Draw(IDictionary<byte, Puppet> puppets, Func<byte, string> nameOf, Func<byte, bool> isDown, Vector3 me, bool menusOpen)
        {
            if (puppets.Count == 0 || menusOpen || HUD.IS_PAUSE_MENU_ACTIVE() || MissionProbe.InMissionScene
                || CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT()) return;
            foreach (var kv in puppets)
            {
                var p = kv.Value;
                if (!p.Exists) continue;
                var at = p.Position + new Vector3(0f, 0f, 1.1f);   // just over their head, on foot or riding
                float d = at.DistanceTo(me);
                bool down = isDown(kv.Key);
                var level = NameTag.Level(d, down);
                if (level == TagLevel.Hidden || !ENTITY.IS_ENTITY_ON_SCREEN(p.Handle)) continue;
                float x = 0f, y = 0f;
                if (!GRAPHICS.GET_SCREEN_COORD_FROM_WORLD_COORD(at, &x, &y)) continue;
                string name = NameTag.Clean(nameOf(kv.Key));
                float scale = NameTag.Scale(d);

                // The game's own overhead marker: the revive one on a partner who's down (also the icon-only level).
                float iw = 60f * scale, ih = 44f * scale, px = x * 1280f, py = y * 720f;
                Ui.Sprite(Dict, down ? ReviveIcon : NormalIcon, px - iw / 2f, py - 100f * scale, iw, ih, Colour);
                if (level < TagLevel.Full || name.Length == 0) continue;

                // Roughly centred over them, sitting on that point (text hangs down from y), over a black shadow.
                float tx = x - name.Length * 0.00875f * scale, ty = y - 0.07f * scale;
                Ui.Text(name, tx + 1f / 1280f, ty + 1f / 720f, scale, Shadow, Ui.BodyFont);
                Ui.Text(name, tx, ty, scale, Colour, Ui.BodyFont);
            }
        }
    }
}
