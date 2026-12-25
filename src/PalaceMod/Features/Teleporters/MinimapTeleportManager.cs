using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using PalaceMod.Builder.Level.Templates;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/*
    Click a spot on the pause menu's minimap to send the king there, if he could get there anyway: on foot, or through
    built mine shafts, tunnels and teleporters. WalkSearch finds that out by walking the ground as it is right now, so an
    unbuilt bridge or a cliff keeps its far side out of reach.

    Hovering shows a marker: lit where he can go, red where he can't, grey while that's still being worked out (which
    starts with the hover, so a click usually has its answer already). A click on a building takes him beside it.

    The minimap is drawn through MinimapRenderer's virtual camera, straight onto its texture; the same matrix, turned
    round, gives the ground point under the mouse.
*/
namespace PalaceMod
{
    public class MinimapTeleportManager : BaseManager
    {
        public override string FeatureSection => "Minimap teleport";
        public override bool AffectsRanking => true; // off while "Gameplay-changing features" is off
        public override string FeatureDescription =>
            "Click the pause menu's minimap to teleport the king to any spot he could walk to, mine shafts, tunnels and teleporters included. Using it makes the run unranked.";

        private const string ImpactReason = "Minimap teleport";
        private const float Snap = 3f;               // how far from the click he may end up (more beside a building)
        private const float HoverShare = 0.3f, ClickShare = 0.6f; // of a frame's time spent searching
        private const float MarkerSize = 34f;
        private static readonly Color CantReach = new(0.85f, 0.25f, 0.22f);

        private ConfigEntry<bool> bringFollowers, useAtNight;

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            bringFollowers = plugin.Config.Bind(FeatureSection, "Bring followers", true, new ConfigDescription(
                "Units following the king teleport with him."));
            useAtNight = plugin.Config.Bind(FeatureSection, "Usable at night", true, new ConfigDescription(
                "Whether you can teleport during the night's battle, not only during the day."));
            RegisterDevCommand();
        }

        // ---- Pause menu -------------------------------------------------------------------------------------------

        private UIFrame frame;          // the open menu the fields below belong to
        private RectTransform map;
        private RawImage marker;
        private TextMeshProUGUI caption; // one line under the map
        private WalkSearch search;
        private Vector2 aimed;          // the texture point the search is aimed at
        private bool hasAim, clicked;   // clicked: teleport there as soon as the search says he can

        public override void Update()
        {
            var active = UIFrameManager.instance != null ? UIFrameManager.instance.ActiveFrame : null;
            if (active != frame)
            {
                Close();
                frame = active;
                map = active != null && active.GetComponentInChildren<PauseUILoadoutHelper>(true) is { } pause ? EnemyPreviewManager.Minimap(pause) : null;
            }
            if (map == null) return;
            if (!map.gameObject.activeInHierarchy || Time.timeScale > 0f || SceneTransitionManager.instance.SceneTransitionIsRunning)
            {
                Close();
                return;
            }

            Vector2 mouse = Input.mousePosition;
            // The game hides an idle cursor; a click still counts then.
            bool over = (Cursor.visible || Input.GetMouseButtonDown(0)) && active.CurrentFocus == null && RectTransformUtility.RectangleContainsScreenPoint(map, mouse, null);
            if (Problem() is { } problem)
            {
                Close();
                if (over) ShowCaption(problem);
                return;
            }
            if (over && (!clicked || Input.GetMouseButtonDown(0)))
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(map, mouse, null, out var local);
                var rect = map.rect;
                Aim(new Vector2((local.x - rect.xMin) / rect.width, (local.y - rect.yMin) / rect.height));
                clicked = Input.GetMouseButtonDown(0);
            }
            if (!over && !clicked)
            {
                hasAim = false;
                if (marker != null) marker.gameObject.SetActive(false);
                if (caption != null) caption.gameObject.SetActive(false);
                return;
            }

            var answer = search.Step(Mathf.Clamp(Time.unscaledDeltaTime * 1000f * (clicked ? ClickShare : HoverShare), 3f, 40f));
            ShowMarker(answer);
            ShowCaption(answer switch
            {
                WalkSearch.Answer.Reachable => GameplayImpact.Reasons.Contains(ImpactReason) ? "Click to teleport" : "Click to teleport (makes the run unranked)",
                WalkSearch.Answer.Unreachable => "The king can't get there",
                _ => "Looking for a way there...",
            });
            if (!clicked || answer == WalkSearch.Answer.Searching) return;
            clicked = false;
            if (answer == WalkSearch.Answer.Reachable) Go(search.Landing());
            else Notify.Show("The king can't get there from where he is.", NotifyKind.Warning, key: "minimap-teleport");
        }

        private void Aim(Vector2 uv)
        {
            if (hasAim && uv == aimed) return;
            search ??= NewSearch();
            aimed = uv;
            hasAim = true;
            search.Aim(y => GroundAt(uv, y), SnapAt(uv));
        }

        private void Close()
        {
            search?.Dispose();
            search = null;
            hasAim = clicked = false;
            if (marker != null) UnityEngine.Object.Destroy(marker.gameObject);
            marker = null;
            if (caption != null) UnityEngine.Object.Destroy(caption.gameObject);
            caption = null;
        }

        protected override void OnFeatureDisabled()
        {
            Close();
            frame = null;
            map = null;
        }

        private void ShowMarker(WalkSearch.Answer answer)
        {
            if (marker == null)
            {
                var obj = new GameObject("PalaceMod Teleport Marker", typeof(RectTransform));
                obj.transform.SetParent(map, false);
                marker = obj.AddComponent<RawImage>();
                marker.texture = TeleporterPad.Emblem;
                marker.raycastTarget = false;
                marker.rectTransform.sizeDelta = Vector2.one * MarkerSize;
            }
            marker.gameObject.SetActive(true);
            marker.rectTransform.anchorMin = marker.rectTransform.anchorMax = aimed;
            marker.rectTransform.anchoredPosition = Vector2.zero;
            marker.color = answer switch
            {
                WalkSearch.Answer.Reachable => Color.Lerp(ModStyle.Accent, Color.white, 0.35f),
                WalkSearch.Answer.Unreachable => CantReach,
                _ => new Color(1f, 1f, 1f, 0.45f),
            };
        }

        private void ShowCaption(string text)
        {
            if (caption == null)
            {
                caption = GameWidgets.Text(map, "PalaceMod Teleport Caption", "", ModStyle.BoldFont, 25f, ModStyle.Bright, TextAlignmentOptions.Bottom);
                caption.enableWordWrapping = false;
                var rect = caption.rectTransform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = new Vector2(1f, 0f);
                rect.pivot = new Vector2(0.5f, 0f);
                rect.sizeDelta = new Vector2(0f, 34f);
                rect.anchoredPosition = Vector2.zero;
            }
            caption.gameObject.SetActive(true);
            caption.text = text;
        }

        // ---- Teleporting ------------------------------------------------------------------------------------------

        private static bool Night => DayNightCycle.Instance != null && DayNightCycle.Instance.CurrentTimestate == DayNightCycle.Timestate.Night;

        /// <summary>Why the king can't teleport now, or null.</summary>
        private string Problem()
        {
            var king = PlayerMovement.instance;
            if (king == null || MinimapRenderer.instance == null || LocalGamestate.Instance == null ||
                LocalGamestate.Instance.CurrentState != LocalGamestate.State.InMatch) return "Not now.";
            if (!TeleporterManager.KingAlive(king)) return "Not while the king is down.";
            return Night && !useAtNight.Value ? "Only during the day (see Settings > Mods)." : null;
        }

        private void Go(Vector3 to)
        {
            var king = PlayerMovement.instance;
            var from = king.transform.position;
            Close();
            UIFrameManager.instance.CloseAllFrames();
            king.TeleportTo(to + Vector3.up * 0.05f);
            int moved = bringFollowers.Value ? TeleporterManager.MoveFollowers(from, to) : 0;
            GameplayImpact.Mark(ImpactReason);
            Log.Info($"Teleported {from} -> {to}" + (moved > 0 ? $" with {moved} units" : ""));
        }

        private WalkSearch NewSearch() => new(PlayerMovement.instance, OnMap, Doors(Night));

        private static bool OnMap(Vector3 at)
        {
            var uv = ToTexture(at);
            return uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f;
        }

        private static readonly AccessTools.FieldRef<MineShaft, float> mineDistance = AccessTools.FieldRefAccess<MineShaft, float>("mineEnterDistance");
        private static readonly AccessTools.FieldRef<Tunnel, BuildSlot> tunnelSlot = AccessTools.FieldRefAccess<Tunnel, BuildSlot>("buildSlot");
        private static readonly AccessTools.FieldRef<Tunnel, Hp> tunnelHp = AccessTools.FieldRefAccess<Tunnel, Hp>("hp");
        private static readonly AccessTools.FieldRef<Tunnel, Tunnel> tunnelPair = AccessTools.FieldRefAccess<Tunnel, Tunnel>("pairedTunnel");
        private static readonly AccessTools.FieldRef<Tunnel, Transform> tunnelEntrance = AccessTools.FieldRefAccess<Tunnel, Transform>("tunnelEntrance");
        private static readonly AccessTools.FieldRef<Tunnel, float> tunnelDistance = AccessTools.FieldRefAccess<Tunnel, float>("enterDistance");

        // Everything that would take the king somewhere else right now, with the game's own conditions and exits
        // (MineShaft.Update, Tunnel.Update). Mine shafts and teleporters go round in a cycle, so one leads to all.
        private static List<WalkSearch.Door> Doors(bool night)
        {
            var doors = new List<WalkSearch.Door>();
            var mines = MineShaft.allMineShafts.Where(m => m != null && m.isActiveAndEnabled && m.MyBuildSlot != null && m.MyBuildSlot.Level > 0 &&
                m.buildingInteractor.buildingHP.TaggedObj.Tags.Contains(TagManager.ETag.AUTO_Alive)).ToList();
            foreach (var mine in mines)
                doors.Add(new WalkSearch.Door
                {
                    Name = "mine shaft", At = mine.mineEntrance.position, Into = mine.mineEntrance.forward, Radius = mineDistance(mine),
                    Exits = mines.Where(m => m != mine).Select(m => m.transform.position - m.mineEntrance.forward).ToList(),
                });
            foreach (var tunnel in UnityEngine.Object.FindObjectsOfType<Tunnel>())
            {
                var pair = tunnelPair(tunnel);
                var entrance = tunnelEntrance(tunnel);
                if (pair == null || entrance == null || tunnelSlot(tunnel) == null || tunnelSlot(tunnel).Level <= 0 || tunnelHp(tunnel).KnockedOut || !pair.IsBuilt()) continue;
                doors.Add(new WalkSearch.Door
                {
                    Name = "tunnel", At = entrance.position, Into = entrance.forward, Radius = tunnelDistance(tunnel),
                    Exits = [pair.transform.position - tunnelEntrance(pair).forward],
                });
            }
            foreach (var slot in TemplateSlot.All) // the Builder's paired doors
                if (slot != null && slot.isActiveAndEnabled && slot.CanTravel)
                    doors.Add(new WalkSearch.Door
                    {
                        Name = "paired door", At = slot.TravelEntrance, Into = -slot.Slot.transform.forward, Radius = slot.TravelRadius, Exits = [slot.TravelExit],
                    });
            var pads = Feature<TeleporterManager>.Instance?.Network(night) ?? [];
            foreach (var pad in pads)
                doors.Add(new WalkSearch.Door { Name = "teleporter", At = pad, Radius = TeleporterPad.Radius * 0.75f, Exits = pads.Where(p => p != pad).ToList() });
            return doors;
        }

        // ---- Minimap to ground ------------------------------------------------------------------------------------

        private static readonly AccessTools.FieldRef<MinimapRenderer, Matrix4x4> mapMatrix = AccessTools.FieldRefAccess<MinimapRenderer, Matrix4x4>("worldToRenderTextureMatrix");

        // A world position on the minimap's texture: 0..1 from its bottom left (the matrix gives pixels from the top left).
        private static Vector2 ToTexture(Vector3 world)
        {
            var minimap = MinimapRenderer.instance;
            var pixel = mapMatrix(minimap) * new Vector4(world.x, world.y, world.z, 1f);
            return new Vector2(pixel.x / minimap.renderTexture.width, 1f - pixel.y / minimap.renderTexture.height);
        }

        // The other way round, for a height (the camera is orthographic, so the matrix is linear in x and z).
        private static Vector3 GroundAt(Vector2 uv, float y)
        {
            var minimap = MinimapRenderer.instance;
            var m = mapMatrix(minimap);
            float px = uv.x * minimap.renderTexture.width - m.m01 * y - m.m03;
            float py = (1f - uv.y) * minimap.renderTexture.height - m.m11 * y - m.m13;
            float det = m.m00 * m.m12 - m.m02 * m.m10;
            return new Vector3((px * m.m12 - m.m02 * py) / det, y, (m.m00 * py - px * m.m10) / det);
        }

        // He can't stand in a building, so a click on one accepts the ground around it.
        private static float SnapAt(Vector2 uv)
        {
            float snap = Snap;
            var buildings = new List<TaggedObject>();
            TagManager.instance.FindAllTaggedObjectsWithTag(buildings, TagManager.ETag.Building);
            foreach (var building in buildings)
            {
                var shape = building.colliderForBigOjectsToMeasureDistance;
                if (shape == null) continue;
                var bounds = shape.bounds;
                var at = GroundAt(uv, bounds.center.y);
                if (Mathf.Abs(at.x - bounds.center.x) <= bounds.extents.x && Mathf.Abs(at.z - bounds.center.z) <= bounds.extents.z)
                    snap = Mathf.Max(snap, WalkSearch.Flat(bounds.extents) + Snap);
            }
            return snap;
        }

        // ---- Dev command ------------------------------------------------------------------------------------------

        private void RegisterDevCommand()
        {
            DevCommands.Register("mapport", "mapport check|go <x> <z> | uv <x> <z> | flood [file] | state   minimap teleport: can the king get there (and send him), its spot on the minimap (0-1), everywhere he can get to", args =>
            {
                if (!IsEnabled) throw new InvalidOperationException("Minimap teleport is disabled");
                if (args.Length > 0 && args[0] == "state")
                    return search == null ? $"no search (map {(map == null ? "none" : map.gameObject.activeInHierarchy ? "shown" : "hidden")}, problem {Problem() ?? "none"})" :
                        $"{search.State}, {search.Spots} spots, aimed {hasAim} at {aimed:0.00}, clicked {clicked}, marker {marker?.gameObject.activeSelf}";
                if (Problem() is { } problem) throw new InvalidOperationException(problem);
                float Number(int i) => float.Parse(args[i], CultureInfo.InvariantCulture);
                string sub = args.Length > 0 ? args[0] : "";
                if (sub == "uv")
                {
                    var uv = ToTexture(new Vector3(Number(1), PlayerMovement.instance.transform.position.y, Number(2)));
                    return FormattableString.Invariant($"{uv.x:0.0000} {uv.y:0.0000}");
                }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var doors = Doors(Night);
                using var walk = new WalkSearch(PlayerMovement.instance, OnMap, doors);
                string Summary() => $"{walk.Spots} spots, {clock.ElapsedMilliseconds} ms, doors used: {string.Join(", ", doors.Where(d => d.Used).Select(d => d.Name).DefaultIfEmpty("none"))} of {doors.Count}";
                if (sub == "flood")
                {
                    walk.Finish();
                    if (args.Length > 1) File.WriteAllLines(args[1], walk.AllSpots.Select(p => FormattableString.Invariant($"{p.x:0.0},{p.y:0.0},{p.z:0.0}")));
                    return Summary();
                }
                if (sub != "check" && sub != "go") throw new ArgumentException("mapport check|go|uv|flood");
                var point = ToTexture(new Vector3(Number(1), PlayerMovement.instance.transform.position.y, Number(2)));
                walk.Aim(y => GroundAt(point, y), SnapAt(point));
                var answer = walk.Step(float.MaxValue);
                string result = $"{answer}{(answer == WalkSearch.Answer.Reachable ? $" at {walk.Landing()}" : "")}; {Summary()}";
                if (sub == "go" && answer == WalkSearch.Answer.Reachable) Go(walk.Landing());
                return result;
            });
        }
    }
}
