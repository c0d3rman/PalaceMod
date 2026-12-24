using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using TMPro;
using UnityEngine;

/*
    The `camera` action (docs/builder-primitives.md, section 8): the camera goes to a point or an entity, holds, and
    returns; the player can skip it with the interact or back key. Which cue shows and when is CameraCueTrack.

    It's laid over the game's camera rather than taking it (CameraRig.overrideCameraTarget): each frame the rig is put
    back to where the game had it, the game moves it as always (following the king, the player's zoom level, the
    minigun's zoom, a boss cutscene, the Studio's pivot), and the cue's own view is drawn over that. So whatever else
    moves or zooms the camera goes on underneath, and the cue returns to where that is by then.

    The cue runs on game time: a pause holds it, and the game's speed applies. `freeze` (on by default) keeps the king
    still and unhurt until the camera is back; the rest of the level goes on. The end of the level ends the cue.
*/
namespace PalaceMod
{
    public class LogicCameraManager : BaseManager
    {
        private static readonly CameraCueTrack track = new();
        private static bool held;                    // the king is frozen by us
        private static CameraRig rig;
        private static bool laid;                    // the rig shows the cue's view, not the game's
        private static Vector3 basePos, shownPos, fromPos;
        private static float baseSize, shownSize, fromSize;
        private static GameObject hint;

        private static readonly AccessTools.FieldRef<CameraRig, List<Camera>> cameras = AccessTools.FieldRefAccess<CameraRig, List<Camera>>("cameras");
        private static readonly AccessTools.FieldRef<CameraRig, float[]> zoomLevels = AccessTools.FieldRefAccess<CameraRig, float[]>("zoomLevels");
        private static readonly AccessTools.FieldRef<CameraRig, Transform> kingTarget = AccessTools.FieldRefAccess<CameraRig, Transform>("cameraTarget");
        private static readonly AccessTools.FieldRef<CameraRig, bool> turning = AccessTools.FieldRefAccess<CameraRig, bool>("transitionRunning");
        private static readonly Action<CameraRig> setShadows = AccessTools.MethodDelegate<Action<CameraRig>>(AccessTools.Method(typeof(CameraRig), "SetCameraShadows"));

        public static bool Running => track.Phase != CuePhase.Idle;

        /// <summary>The king can't be hurt while a cue holds him still.</summary>
        internal static bool Shields(Hp hp) => held && PlayerMovement.instance != null && hp.gameObject == PlayerMovement.instance.gameObject;

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            LogicActions.Register("camera", Act);
            WorldSession.Reset += Clear;
            LogicWorld.Ending += _ => Clear();
            LogicSaveState.Register("camera", _ => Capture(), Restore);
            DevCommands.Register("logic-camera", "logic-camera [status | skip]   the `camera` action: the running cue, the game's view under it, the king's freeze", args =>
                args.FirstOrDefault() == "skip" ? track.Skip() ? "skipped" : "nothing to skip" : Status());
        }

        public override void OnDestroy() => Clear();

        private static void Act(LogicContext ctx, ActionParams p)
        {
            WorldCommon.RequireMatch("camera");
            LogicEntity on = null;
            if (p.Has("at"))
            {
                var v = p.Get("at");
                on = v.Kind == ValueKind.Entity ? v.AsEntity : v.Kind == ValueKind.Set && v.AsSet.Count > 0 ? v.AsSet[0] : null;
            }
            else if (ctx.Self?.Kind != "level") on = ctx.Self;
            var at = WorldCommon.At(ctx, p) ?? throw new LogicError("camera: needs \"at\" (a position or an entity)");
            var cue = new CameraCue
            {
                At = at.ToVec(), On = on,
                Zoom = Mathf.Clamp((float)p.Number("zoom", 1.4), 0.25f, 5f),
                Seconds = Mathf.Clamp((float)p.Number("seconds", 3), 0f, 60f),
                In = Mathf.Clamp((float)p.Number("in", 0.6), 0f, 10f),
                Out = Mathf.Clamp((float)p.Number("out", 0.6), 0f, 10f),
                Freeze = p.Bool("freeze", true),
            };
            if (!track.Add(cue)) throw new LogicError($"camera: more than {CameraCueTrack.MaxQueued} cues waiting; dropped");
        }

        private static void Clear()
        {
            Lift();
            track.Clear();
            Hold(false);
            if (hint != null) UnityEngine.Object.Destroy(hint);
            hint = null;
        }

        // ------------------------------------------------------------------ the king

        private static void Hold(bool on)
        {
            var state = LocalGamestate.Instance;
            var frame = UIFrameManager.instance != null ? UIFrameManager.instance.ActiveFrame : null;
            if (on)
            {
                if (!held && PlayerInteraction.instance is { FocussedInteractor: { } slot } king && Plugin.Input?.GetButton("Interact") == true)
                    slot.InteractionEnd(king);   // or a half-paid building would keep its coins: the game never sees the release
                held = true;
                // Every frame: closing a menu unfreezes him.
                if (state != null && !state.PlayerFrozen) state.SetPlayerFreezeState(true);
            }
            else if (held)
            {
                held = false;
                if (state != null) state.SetPlayerFreezeState(frame != null && frame.freezePlayer);
            }
        }

        // ------------------------------------------------------------------ the view

        /// <summary>Put the rig back to the game's own view. What moved it meanwhile (a shake) is kept.</summary>
        private static void Lift()
        {
            if (!laid) return;
            laid = false;
            if (rig == null) return;
            rig.transform.position = basePos;
            float moved = cameras(rig).Count > 0 && cameras(rig)[0] != null ? cameras(rig)[0].orthographicSize - shownSize : 0f;
            Size(baseSize + moved);
        }

        private static void Size(float size)
        {
            foreach (var cam in cameras(rig)) if (cam != null) cam.orthographicSize = size;
            setShadows(rig);
        }

        private static void Lay()
        {
            var cams = cameras(rig);
            if (cams.Count == 0 || cams[0] == null) return;
            basePos = rig.transform.position;
            baseSize = cams[0].orthographicSize;
            if (track.TakeMove())
            {
                // The first cue leaves from the game's view; a later one, and the return, from what's shown.
                bool first = track.Phase == CuePhase.In && track.Away == 0f;
                fromPos = first ? basePos : shownPos;
                fromSize = first ? baseSize : shownSize;
            }
            Vector3 toPos = basePos;
            float toSize = baseSize;
            if (track.Phase is CuePhase.In or CuePhase.Hold)
            {
                var cue = track.Cue;
                if (cue.On is { Exists: true } e) cue.At = e.Position;
                // The rig looks at a point a little off the king's feet; the same for the cue's point.
                var king = PlayerMovement.instance;
                var lift = king != null && kingTarget(rig) is { } t && t != null ? t.position - king.transform.position : Vector3.zero;
                toPos = cue.At.ToVector3() + lift;
                toSize = zoomLevels(rig)[0] / cue.Zoom;
            }
            float ease = track.Phase == CuePhase.Hold ? 1f : track.Ease;
            shownPos = Vector3.Lerp(fromPos, toPos, ease);
            shownSize = Mathf.Lerp(fromSize, toSize, ease);
            rig.transform.position = shownPos;
            Size(shownSize);
            laid = true;
        }

        private static void Tick(CameraRig on)
        {
            if (rig != on) { rig = on; if (on.GetComponent<CueDriver>() == null) on.gameObject.AddComponent<CueDriver>(); }
            if (track.Phase == CuePhase.Idle && track.Waiting == 0) return;
            if (!WorldCommon.InMatch) { track.Clear(); Hold(false); Hint(false); return; }
            track.Step(Time.deltaTime);
            bool menu = UIFrameManager.instance != null && UIFrameManager.instance.ActiveFrame != null;
            if (!menu && track.CanSkip && Plugin.Input?.GetButtonDown("Interact") == true) track.Skip();
            Hold(track.Freeze);
            Hint(!menu && track.CanSkip);
            if (Running) Lay();
        }

        // ------------------------------------------------------------------ the skip hint

        private static void Hint(bool show)
        {
            if (hint == null)
            {
                if (!show) return;
                hint = LevelHud.NewPanel("PalaceMod camera skip hint", InputActionGlyph.GetActionGlyph("Interact", InputActionGlyph.InputPriority.PrioritizeKeyboardAndMouse) + "  Skip");
                if (hint == null) return;
                var panel = (RectTransform)hint.transform;
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0f);
                panel.anchoredPosition = new Vector2(0f, 40f);
            }
            if (hint.activeSelf != show) hint.SetActive(show);
        }

        // ------------------------------------------------------------------ savestates and dev

        private static JToken Capture()
        {
            var left = track.Left();
            return left.Count == 0 ? null : new JArray(left.Select(c => new JObject
            {
                ["at"] = new JArray(c.At.X, c.At.Y, c.At.Z), ["on"] = c.On?.Id, ["zoom"] = c.Zoom, ["seconds"] = c.Seconds,
                ["in"] = c.In, ["out"] = c.Out, ["freeze"] = c.Freeze,
            }));
        }

        private static void Restore(LogicWorld world, JToken state)
        {
            WorldSession.Sync();
            Clear();
            foreach (var o in (state as JArray)?.OfType<JObject>() ?? [])
                track.Add(new CameraCue
                {
                    At = new Vec((float)o["at"][0], (float)o["at"][1], (float)o["at"][2]), On = LogicGameWorld.FindSaved(world, (string)o["on"]),
                    Zoom = (float)o["zoom"], Seconds = (float)o["seconds"], In = (float)o["in"], Out = (float)o["out"], Freeze = (bool)o["freeze"],
                });
        }

        private static string Status()
        {
            var state = LocalGamestate.Instance;
            string king = $"king frozen={(state != null && state.PlayerFrozen)} shielded={held}";
            string size = rig != null && cameras(rig).Count > 0 ? $" view {rig.transform.position:F1} size {cameras(rig)[0].orthographicSize:0.0}" : "";
            if (!Running) return $"no cue; {king}{size}";
            return $"{track.Phase} {track.Time:0.00}s ease {track.Ease:0.00} at {track.Cue.At}{(track.Cue.On != null ? $" on {track.Cue.On.Id}" : "")} waiting {track.Waiting}; {king};{size}; game's view {basePos:F1} size {baseSize:0.0}; hint {(hint != null && hint.activeSelf)}";
        }

        // ------------------------------------------------------------------ patches

        [HarmonyPatch(typeof(CameraRig), "Update")]
        private static class OverRig
        {
            private static void Prefix() => Lift();
            private static void Postfix(CameraRig __instance) => Tick(__instance);
        }

        /// <summary>The rig's own long moves (to a boss cutscene and back) run as a coroutine after Update: laid again over that.</summary>
        internal sealed class CueDriver : MonoBehaviour
        {
            private void LateUpdate()
            {
                if (laid && rig != null && turning(rig)) Lay();
            }
        }

        /// <summary>The back key skips a cue: B on a controller, Esc on the keyboard (which would open the pause menu;
        /// the next press does). A controller's menu button still pauses.</summary>
        [HarmonyPatch(typeof(UIFrameManager))]
        private static class BackSkips
        {
            [HarmonyPatch("Cancel"), HarmonyPrefix]
            private static bool Cancel(UIFrame ___activeFrame) => ___activeFrame != null || !(track.CanSkip && track.Skip());

            [HarmonyPatch("OpenMenu"), HarmonyPrefix]
            private static bool OpenMenu(UIFrame ___activeFrame) =>
                ___activeFrame != null || Plugin.Input?.controllers.GetLastActiveController()?.type == Rewired.ControllerType.Joystick || !(track.CanSkip && track.Skip());
        }

        [HarmonyPatch(typeof(Hp), nameof(Hp.TakeDamage))]
        private static class KingUnhurt
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(Hp __instance, float _amount, ref bool __result)
            {
                if (!held || _amount <= 0f || LogicStatsManager.killing || !Shields(__instance)) return true;
                __result = false;
                return false;
            }
        }
    }
}
