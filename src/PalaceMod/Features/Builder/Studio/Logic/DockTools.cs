using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Pathfinding;
using PalaceMod.Builder.Model.Logic;
using TMPro;
using UnityEngine;

/*
    Docked movers in the Level Studio (docs/builder-primitives.md, section 3): the Docks block of the Mover part, and on
    the map, for the one selected deck:

    - an outline of the deck at every dock with its name, joined by the glide's line;
    - handles: drag a dock's middle to move it, its small knob to turn it (15° steps, Alt: free), Ctrl-click to remove
      it. The dock at the deck's own place has none: dragging the deck moves it, and every dock given as an offset;
    - the edges where a dock meets ground units can stand on: a fence where a barrier will close it while no deck is
      there, a plain line at the dock the deck starts at (and at every one with barriers off);
    - Preview: the deck glides round its docks at its real speed, the barriers shutting and opening as it goes.

    Where a dock meets the ground is worked out from the graphs as they are in edit mode, with the game's own limits
    (DeckOpenings), so it follows sculpting once the paths are up to date.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal sealed class DockTools : IStudioOverlay
    {
        public static readonly DockTools Instance = new();

        private static readonly Color DockColor = new(0.55f, 0.85f, 0.95f), StartColor = new(0.55f, 0.95f, 0.65f), HandleColor = new(1f, 0.95f, 0.75f);
        private static readonly Color GateColor = new(0.95f, 0.45f, 0.3f), LinkColor = new(0.55f, 0.85f, 0.95f, 0.45f);

        internal sealed class Dock
        {
            public string Name;
            public Vector3 Pos;       // the deck's place there
            public float Yaw;
            public bool Home;         // the deck's own place
        }

        // ---- Reading -----------------------------------------------------------------------------------------------

        private static JObject Mover(LogicOwner owner) => PartsPanel.Get(owner, "mover");

        /// <summary>The names a deck can be sent to (its inputs), or none.</summary>
        public static List<string> Names(LogicOwner owner) =>
            owner == null ? [] : (Mover(owner)?["docks"] as JObject)?.Properties().Select(p => p.Name).ToList() ?? [];

        /// <summary>Every dock name in the level's placed things and the pack's templates (for signal pickers).</summary>
        public static IEnumerable<string> AllNames() =>
            (LogicDoc.Places(LogicOwner.LevelLogic())?.OfType<JObject>() ?? [])
                .Select(p => LogicDoc.Effective(LogicOwner.DraftPack, p)?["mover"]?["docks"] as JObject)
                .Where(d => d != null).SelectMany(d => d.Properties().Select(p => p.Name)).Distinct();

        internal static List<Dock> Docks(JObject place, JObject mover)
        {
            var home = PlaceItems.Pos(place);
            float yaw = Num(place["rotY"], 0f);
            var list = new List<Dock>();
            foreach (var p in (mover?["docks"] as JObject)?.Properties() ?? [])
            {
                var d = p.Value as JObject ?? [];
                var at = home;
                if (d["pos"] is JArray { Count: >= 2 } w)
                    at = w.Count >= 3 ? new Vector3(Num(w[0], 0f), Num(w[1], 0f), Num(w[2], 0f)) : StudioScene.Ground(new Vector3(Num(w[0], 0f), 0f, Num(w[1], 0f)));
                else if (d["offset"] is JArray { Count: >= 3 } o) at = home + new Vector3(Num(o[0], 0f), Num(o[1], 0f), Num(o[2], 0f));
                float y = Num(d["rotY"], yaw);
                list.Add(new Dock { Name = p.Name, Pos = at, Yaw = y, Home = (at - home).sqrMagnitude < 0.04f && Mathf.Abs(Mathf.DeltaAngle(y, yaw)) < 1f });
            }
            return list;
        }

        private static float Num(JToken t, float def) => t?.Type is JTokenType.Integer or JTokenType.Float ? (float)t : def;

        private static Dock StartOf(List<Dock> docks, JObject mover) =>
            docks.FirstOrDefault(d => d.Name == (string)mover?["at"]) ?? docks.FirstOrDefault(d => d.Home) ?? docks.FirstOrDefault();

        /// <summary>The deck's box: its width, depth and how high its top is.</summary>
        private static Vector3 Box(JObject node)
        {
            var body = node?["body"] as JObject;
            var b = body?["box"] as JArray;
            return new Vector3(Num(b?.ElementAtOrDefault(0), 4f), Num(body?["height"], 1f), Num(b?.ElementAtOrDefault(1), 4f));
        }

        private static (string Key, LogicOwner Owner, JObject Place, JObject Node, JObject Mover)? Target()
        {
            var sel = Studio.Selection;
            if (sel.Count != 1 || !sel[0].StartsWith(PlaceItems.Prefix)) return null;
            var owner = LogicOwner.ForItem(sel[0]);
            var place = owner?.Read();
            var node = owner?.Effective();
            if (place == null || node?["mover"] is not JObject mover || mover["docks"] is not JObject docks || !docks.HasValues) return null;
            return (sel[0], owner, place, node, mover);
        }

        // ---- Where a dock meets the ground -------------------------------------------------------------------------

        private const float Probe = 0.75f, MaxStep = 2.5f, Step = 0.5f, MinRun = 1f;   // the game's (DeckOpenings)

        /// <summary>The stretches of the deck's edge there that units could step on or off at.</summary>
        internal static List<(Vector3 A, Vector3 B)> Meets(Dock d, Vector3 box)
        {
            var runs = new List<(Vector3, Vector3)>();
            var astar = AstarPath.active;
            if (astar == null) return runs;
            var nn = new NNConstraint { constrainDistance = false, constrainWalkability = true, walkable = true, graphMask = GraphMask.FromGraphName("Enemy Units S") };
            var quad = Quad(d, box);
            float top = d.Pos.y + box.y;
            for (int e = 0; e < 4; e++)
            {
                Vector3 a = quad[e], b = quad[(e + 1) % 4], along = b - a;
                float len = along.magnitude;
                if (len < MinRun) continue;
                along /= len;
                var outward = new Vector3(along.z, 0f, -along.x);
                if (Vector3.Dot(outward, (a + b) / 2f - new Vector3(d.Pos.x, a.y, d.Pos.z)) < 0f) outward = -outward;
                int n = Mathf.CeilToInt(len / Step);
                float from = -1f;
                for (int i = 0; i <= n + 1; i++)
                {
                    float t = Mathf.Min(len, i * len / n);
                    bool open = i <= n && Stands(astar, nn, a + along * Mathf.Clamp(t, 0.2f, len - 0.2f) + outward * Probe, top);
                    if (open && from < 0f) from = t;
                    if (open || from < 0f) continue;
                    float to = Mathf.Min(len, (i - 1) * len / n);
                    if (to - from >= MinRun) runs.Add((a + along * from, a + along * to));
                    from = -1f;
                }
            }
            return runs;
        }

        /// <summary>Puts each dock where the game will: a deck that lies in the ground it spans (placed on a river's bed) is
        /// raised onto it.</summary>
        private static List<Dock> Raised(List<Dock> docks, Vector3 box)
        {
            foreach (var d in docks)
            {
                string key = d.Pos.ToString("F2") + d.Yaw.ToString("F1") + box;
                if (!lifts.TryGetValue(key, out var was) || Time.unscaledTime - was.At > 1f)
                {
                    float top = d.Pos.y + box.y, highest = float.MinValue;
                    var rot = Quaternion.Euler(0f, d.Yaw, 0f);
                    int nx = Mathf.Max(1, Mathf.CeilToInt(box.x / 2f)), nz = Mathf.Max(1, Mathf.CeilToInt(box.z / 2f));
                    for (int i = 0; i <= nx; i++)
                        for (int j = 0; j <= nz; j++)
                            highest = Mathf.Max(highest, StudioScene.GroundY(d.Pos + rot * new Vector3(box.x * ((float)i / nx - 0.5f), 0f, box.z * ((float)j / nz - 0.5f))));
                    float lift = highest - top;
                    if (lifts.Count > 200) lifts.Clear();
                    lifts[key] = was = (Time.unscaledTime, lift > 0.05f && lift <= MaxStep ? lift : 0f);
                }
                d.Pos.y += was.Lift;
            }
            return docks;
        }

        private static readonly Dictionary<string, (float At, float Lift)> lifts = [];

        private static bool Stands(AstarPath astar, NNConstraint nn, Vector3 p, float top)
        {
            float y = StudioScene.GroundY(p);
            // The deck is raised onto ground it digs into by up to MaxStep, so only the size of the step counts.
            if (Mathf.Abs(y - top) > MaxStep) return false;
            p.y = y;
            var hit = astar.GetNearest(p, nn);
            if (hit.node == null || Mathf.Abs(hit.position.y - y) > 1.5f) return false;
            var flat = hit.position - p;
            flat.y = 0f;
            return flat.sqrMagnitude < 0.3f * 0.3f;
        }

        private static List<Vector3> Quad(Dock d, Vector3 box) =>
            DockMath.Footprint(d.Pos.x, d.Pos.z, box.x, box.z, d.Yaw).Select(p => new Vector3((float)p.X, d.Pos.y + box.y, (float)p.Z)).ToList();

        // Worked out again when the deck, its docks or the paths change, not every frame.
        private static string meetsKey;
        private static float meetsAt;
        private static Dictionary<string, List<(Vector3 A, Vector3 B)>> meets = [];

        private static Dictionary<string, List<(Vector3 A, Vector3 B)>> MeetsOf(List<Dock> docks, Vector3 box)
        {
            string key = box + string.Join(";", docks.Select(d => d.Name + d.Pos.ToString("F2") + d.Yaw.ToString("F1")));
            if (key == meetsKey && Time.unscaledTime - meetsAt < 1f) return meets;
            meetsKey = key;
            meetsAt = Time.unscaledTime;
            return meets = docks.ToDictionary(d => d.Name, d => Meets(d, box));
        }

        // ---- Overlay -----------------------------------------------------------------------------------------------

        private static readonly HashSet<string> drawn = [];
        private static HashSet<string> shown = [];
        private static readonly List<TextMeshPro> labels = [];
        private static int usedLabels;

        public void Draw()
        {
            shown = [];
            usedLabels = 0;
            try
            {
                var t = Target();
                if (previewKey != null && previewKey != t?.Key) StopPreview();
                if (t is { } target && Studio.ToolId is "select" or WireTool.ToolId) DrawDocks(target.Key, target.Place, target.Node, target.Mover);
            }
            catch (Exception e) { Log.For<BuilderManager>().Caught("Dock overlay failed", e); }
            foreach (var id in drawn.Where(d => !shown.Contains(d))) StudioGizmos.Polyline(id, null);
            drawn.Clear();
            drawn.UnionWith(shown);
            for (int i = usedLabels; i < labels.Count; i++) if (labels[i] != null) labels[i].gameObject.SetActive(false);
        }

        public void Hide()
        {
            StopPreview();
            dragKey = null;
            foreach (var id in drawn) StudioGizmos.Polyline(id, null);
            drawn.Clear();
            foreach (var l in labels) if (l != null) UnityEngine.Object.Destroy(l.gameObject);
            labels.Clear();
        }

        private static void Line(string id, IReadOnlyList<Vector3> points, bool closed, Color color)
        {
            StudioGizmos.Polyline(id, points, closed, color);
            shown.Add(id);
        }

        private static void DrawDocks(string key, JObject place, JObject node, JObject mover)
        {
            if (dragKey == key)
            {
                mover = (JObject)mover.DeepClone();
                Apply(place, mover, drag, dragAt, dragFree);
            }
            var box = Box(node);
            var docks = Raised(Docks(place, mover), box);
            var start = StartOf(docks, mover);
            bool barriers = mover["barriers"]?.Type != JTokenType.Boolean || (bool)mover["barriers"];
            string open = previewKey == key ? TickPreview(key, docks, mover) : start?.Name;
            var runs = MeetsOf(docks, box);
            for (int i = 0; i < docks.Count; i++)
            {
                var d = docks[i];
                var color = d == start ? StartColor : DockColor;
                Line("dock " + i, Quad(d, box), true, color);
                if (i > 0) Line("dock link " + i, [Up(docks[i - 1], box), Up(d, box)], false, LinkColor);
                int r = 0;
                foreach (var (a, b) in runs[d.Name])
                {
                    string id = $"dock edge {i} {r++}";
                    if (barriers && d.Name != open) Line(id, Fence(a, b), false, GateColor);
                    else Line(id, [a, b], false, Color.white);
                }
                Label(Up(d, box) + (Camera.main != null ? Camera.main.transform.up * 3f : Vector3.up * 2.2f), d.Name + (d == start ? "  (starts here)" : ""), color);
                if (d.Home || previewKey == key) continue;
                Line("dock handle " + i, Ring(Up(d, box), 0.7f * Pick), true, HandleColor);
                Line("dock knob " + i, Ring(Knob(d, box), 0.45f * Pick), true, HandleColor);
            }
        }

        private static float Pick => 0.4f * StudioScene.PickRadius;
        private static Vector3 Up(Dock d, Vector3 box) => d.Pos + Vector3.up * box.y;
        private static Vector3 Knob(Dock d, Vector3 box) => Up(d, box) + Quaternion.Euler(0f, d.Yaw, 0f) * new Vector3(0f, 0f, box.z / 2f + 1.5f);

        private static List<Vector3> Ring(Vector3 c, float r) =>
            Enumerable.Range(0, 24).Select(i => c + new Vector3(Mathf.Cos(i / 24f * Mathf.PI * 2f) * r, 0f, Mathf.Sin(i / 24f * Mathf.PI * 2f) * r)).ToList();

        /// <summary>One line drawing posts and a bar.</summary>
        private static List<Vector3> Fence(Vector3 a, Vector3 b)
        {
            int posts = Mathf.Max(2, Mathf.CeilToInt((b - a).magnitude / 2.5f) + 1);
            var list = new List<Vector3>();
            for (int i = 0; i < posts; i++)
            {
                var p = Vector3.Lerp(a, b, i / (posts - 1f));
                list.Add(p + Vector3.up * 1.1f);
                list.Add(p);
                list.Add(p + Vector3.up * 1.1f);
            }
            return list;
        }

        private static void Label(Vector3 at, string text, Color color)
        {
            if (StudioScene.Root == null) return;
            labels.RemoveAll(l => l == null);
            if (usedLabels >= labels.Count)
            {
                var go = new GameObject("dock label");
                go.transform.SetParent(StudioScene.Root, false);
                var made = go.AddComponent<TextMeshPro>();
                made.font = ModStyle.BoldFont;
                made.alignment = TextAlignmentOptions.Center;
                made.enableWordWrapping = false;
                made.outlineWidth = 0.25f;
                made.outlineColor = new Color32(20, 20, 20, 255);
                labels.Add(made);
            }
            var t = labels[usedLabels++];
            t.gameObject.SetActive(true);
            t.text = LogicFields.Esc(text);
            t.color = color;
            t.fontSize = 9f * Mathf.Max(0.6f, StudioScene.PickRadius / 2f);
            t.transform.position = at;
            if (Camera.main != null) t.transform.rotation = Camera.main.transform.rotation;
        }

        // ---- Dragging ----------------------------------------------------------------------------------------------

        private static string dragKey;
        private static (string Dock, bool Turn) drag;
        private static Vector3 dragAt;
        private static bool dragFree;

        /// <summary>Moves or turns a dock to a ground point.</summary>
        private static void Apply(JObject place, JObject mover, (string Dock, bool Turn) h, Vector3 g, bool free)
        {
            var d = Docks(place, mover).FirstOrDefault(x => x.Name == h.Dock);
            if (d == null || mover["docks"] is not JObject docks) return;
            if (docks[h.Dock] is not JObject def) docks[h.Dock] = def = new JObject();
            static double R(float v) => Math.Round(v, 2);
            if (h.Turn)
            {
                var to = g - d.Pos;
                if (new Vector2(to.x, to.z).sqrMagnitude < 0.25f) return;
                float yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                if (!free) yaw = Mathf.Round(yaw / 15f) * 15f;
                def["rotY"] = R(Mathf.Repeat(yaw, 360f));
                return;
            }
            if (def["pos"] is JArray { Count: >= 2 } pos)
            {
                pos[0] = R(g.x);
                pos[pos.Count - 1] = R(g.z);
                return;
            }
            var home = PlaceItems.Pos(place);
            def["offset"] = new JArray(R(g.x - home.x), R(d.Pos.y - home.y), R(g.z - home.z));
        }

        public static bool HandlePointer(StudioPointer p)
        {
            if (dragKey != null)
            {
                dragFree = p.Alt;
                if (p.Ground is Vector3 g) dragAt = p.Alt || drag.Turn || p.Snapped == null ? g : p.Snapped.Value;
                if (p.LeftUp || !p.LeftHeld) Commit();
                return true;
            }
            if (!p.LeftDown || p.OverUI || p.Shift || p.Ground is not Vector3 at || Target() is not { } t) return false;
            if (previewKey != null) { StopPreview(); return false; }
            var box = Box(t.Node);
            (string, bool)? hit = null;
            float best = Pick * 1.1f;
            foreach (var d in Raised(Docks(t.Place, t.Mover), box).Where(d => !d.Home))
                foreach (var (w, turn) in new[] { (Up(d, box), false), (Knob(d, box), true) })
                {
                    float m = Mathf.Min(Flat(w, at), OnScreen(w, p));
                    if (m < best) { best = m; hit = (d.Name, turn); }
                }
            if (hit is not { } h) return false;
            if (p.Ctrl)
            {
                if (!h.Item2) Remove(t.Owner, h.Item1);
                return true;
            }
            dragKey = t.Key;
            drag = h;
            // Not moved yet: a press without a drag changes nothing.
            var from = Docks(t.Place, t.Mover).First(d => d.Name == h.Item1);
            dragAt = h.Item2 ? Knob(from, box) : from.Pos;
            return true;
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        /// <summary>How far the pointer is from a point as seen (a handle above or below the ground under the pointer), in
        /// metres.</summary>
        private static float OnScreen(Vector3 w, StudioPointer p)
        {
            var cam = Camera.main;
            if (cam == null) return float.MaxValue;
            var ray = cam.ScreenPointToRay(p.Screen);
            return new Plane(Vector3.up, w).Raycast(ray, out float t) ? Flat(ray.GetPoint(t), w) : float.MaxValue;
        }

        public static bool Cancel()
        {
            if (dragKey != null) { dragKey = null; return true; }
            if (previewKey == null) return false;
            StopPreview();
            return true;
        }

        private static void Commit()
        {
            string key = dragKey;
            dragKey = null;
            var owner = LogicOwner.ForItem(key);
            var place = owner?.Read();
            var mover = place == null ? null : Mover(owner);
            if (mover == null) return;
            var after = (JObject)mover.DeepClone();
            Apply(place, after, drag, dragAt, dragFree);
            var was = Docks(place, mover).FirstOrDefault(d => d.Name == drag.Dock);
            var now = Docks(place, after).FirstOrDefault(d => d.Name == drag.Dock);
            if (was == null || now == null || Flat(was.Pos, now.Pos) < 0.05f && Mathf.Abs(Mathf.DeltaAngle(was.Yaw, now.Yaw)) < 0.5f) return;
            var (h, at, free) = (drag, dragAt, dragFree);
            PartsPanel.EditPart(owner, "mover", (h.Turn ? "Turn dock " : "Move dock ") + h.Dock, m => Apply(place, m, h, at, free));
        }

        // ---- Preview -----------------------------------------------------------------------------------------------

        private static string previewKey;
        private static int fromDock, toDock;
        private static float legAt;
        private static bool once;
        private const float Rest = 1.2f;

        public static bool Previewing => previewKey != null;

        /// <summary>Glides the selected deck round its docks (or to one), until it's back, Esc or a click on the map.</summary>
        public static void Preview(LogicOwner owner, string to = null)
        {
            StopPreview();
            if (owner?.StudioKey == null || Studio.Find(owner.StudioKey) == null) return;
            var mover = Mover(owner);
            var docks = Docks(owner.Read(), mover);
            if (docks.Count < 2) { Notify.Show("A glide needs two docks", NotifyKind.Info, 2f, "logic"); return; }
            fromDock = docks.IndexOf(StartOf(docks, mover));
            int target = to == null ? -1 : docks.FindIndex(d => d.Name == to);
            once = target >= 0;
            toDock = once ? target : (fromDock + 1) % docks.Count;
            if (toDock == fromDock) return;
            legAt = Time.unscaledTime;
            previewKey = owner.StudioKey;
        }

        public static void StopPreview()
        {
            if (previewKey == null) return;
            var item = Studio.Find(previewKey);
            previewKey = null;
            if (item?.Proxy != null) item.Proxy.transform.SetPositionAndRotation(item.Pos, Quaternion.Euler(0f, item.Yaw, 0f));
        }

        /// <summary>Moves the deck's stand-in along; returns the dock it's at (null while gliding).</summary>
        private static string TickPreview(string key, List<Dock> docks, JObject mover)
        {
            var proxy = Studio.Find(key)?.Proxy;
            if (proxy == null || fromDock >= docks.Count || toDock >= docks.Count) { StopPreview(); return null; }
            Dock a = docks[fromDock], b = docks[toDock];
            float turn = Mathf.DeltaAngle(a.Yaw, b.Yaw);
            float length = (float)DockMath.Duration((b.Pos - a.Pos).magnitude, turn, Num(mover["speed"], (float)DockMath.DefaultSpeed), Num(mover["turnSpeed"], (float)DockMath.DefaultTurnSpeed));
            float t = Time.unscaledTime - legAt;
            float k = length <= 0f ? 1f : (float)DockMath.Ease(t / length);
            proxy.transform.SetPositionAndRotation(Vector3.Lerp(a.Pos, b.Pos, k), Quaternion.Euler(0f, a.Yaw + turn * k, 0f));
            if (t < length) return null;
            if (t < length + Rest) return b.Name;
            int first = docks.IndexOf(StartOf(docks, mover));
            if (once || toDock == first) { StopPreview(); return docks[first].Name; }
            fromDock = toDock;
            toDock = (toDock + 1) % docks.Count;
            legAt = Time.unscaledTime;
            return b.Name;
        }

        // ---- The Mover part's Docks block ----------------------------------------------------------------------------

        private static ParamUi N(string name, string label) => new() { Name = name, Label = label, Kind = ParamKind.Number };

        public static void Build(ModPage page, LogicOwner owner, PartsPanel.PartSpec _)
        {
            var mover = Mover(owner);
            bool any = (mover?["docks"] as JObject)?.HasValues == true;
            StudioDock.SmallHeader(page, "Docks");
            if (!any)
            {
                page.Text(LogicFields.Dim("None. With docks it's a deck that glides between named places, carrying who stands on it: a ferry, a lift, a drawbridge."));
                AddField(page, owner);
                return;
            }
            var place = owner.Kind == OwnerKind.Place ? owner.Read() : null;
            var docks = Docks(place ?? new JObject(), mover);
            var start = StartOf(docks, mover);
            var body = owner.Effective()?["body"] as JObject;
            if (body?["walkable"]?.Type != JTokenType.Boolean || !(bool)body["walkable"])
                LogicFields.Action(page, LogicFields.Tint("It isn't walkable: make it a deck", LogicFields.WarnColor),
                    () => PartsPanel.EditPart(owner, "body", "Make walkable", b => { b["walkable"] = true; b["box"] ??= new JArray(6, 12); b["height"] ??= 1; }), "Nothing can stand on it until its body is walkable.");
            LogicFields.Buttons(page, ("Preview", place == null ? null : () => Preview(owner), "Glides round its docks at its real speed. Esc stops."));
            var scope = owner.Scope(null);
            var runs = place == null ? null : MeetsOf(Raised(Docks(place, mover), Box(owner.Effective())), Box(owner.Effective()));
            foreach (var d in docks)
            {
                string name = d.Name;
                string note = runs == null ? null : Meeting(runs[name]);
                StudioDock.DetailRow(page, LogicFields.Esc(name) + (d == start ? LogicFields.Dim("  start") : ""), note, d == start, null,
                    () => { if (d == start) Notify.Show($"It starts at {name}", NotifyKind.Info, 2f, "logic"); else PartsPanel.EditPart(owner, "mover", $"Start at {name}", m => m["at"] = name); },
                    () => $"Signal \"{name}\" sends it here. Click to make it the dock it starts at.");
                JObject Def() => (Mover(owner)?["docks"] as JObject)?[name] as JObject;
                void Set(string label, Action<JObject> change, string co) => PartsPanel.EditPart(owner, "mover", label, m =>
                {
                    if (m["docks"] is not JObject all) return;
                    if (all[name] is not JObject def) all[name] = def = new JObject();
                    change(def);
                }, co);
                bool world = Def()?["pos"] is JArray;
                int count = (Def()?["pos"] as JArray)?.Count ?? 3;
                foreach (var (label, axis) in new[] { ("X", 0), ("Height", 1), ("Z", 2) })
                {
                    if (world && count == 2 && axis == 1) continue;
                    int i = world && count == 2 && axis == 2 ? 1 : axis;
                    LogicFields.NumberField(page, $"   {label} (m)", N(label, label), () => (Def()?[world ? "pos" : "offset"] as JArray)?.ElementAtOrDefault(i) ?? 0,
                        (v, l) => Set(l, def =>
                        {
                            if (def[world ? "pos" : "offset"] is not JArray a) def["offset"] = a = new JArray(0, 0, 0);
                            a[i] = v ?? 0;
                        }, $"dock.{name}.{axis}"), scope, world ? "Where it is on the map." : "From where the deck is placed. Or drag the dock on the map.");
                }
                LogicFields.NumberField(page, "   Turn (°)", N("rotY", "Turn"), () => Def()?["rotY"], (v, l) => Set(l, def => { if (v == null) def.Remove("rotY"); else def["rotY"] = v; }, $"dock.{name}.rotY"),
                    scope, "Which way it faces there; empty: as placed. Or drag its knob on the map.");
                if (docks.Count > 1) LogicFields.Action(page, LogicFields.Dim($"   Remove dock {LogicFields.Esc(name)}"), () => Remove(owner, name), null, "×");
            }
            AddField(page, owner);
            page.Choice("Riders", ["Carried", "Ashore"], () => (string)Mover(owner)?["riders"] == "ashore" ? 1 : 0,
                i => PartsPanel.EditPart(owner, "mover", "Set riders", m => { if (i == 1) m["riders"] = "ashore"; else m.Remove("riders"); }),
                tooltip: () => "When it leaves: units and the king on it go along, or are put on the nearest ground first. A deck that sinks always sets them ashore.");
            page.Toggle("Barriers", () => Mover(owner)?["barriers"]?.Type != JTokenType.Boolean || (bool)Mover(owner)["barriers"],
                v => PartsPanel.EditPart(owner, "mover", "Set barriers", m => { if (v) m.Remove("barriers"); else m["barriers"] = false; }),
                () => "A fence closes each dock's edges while no deck is there, so the king can't walk into the gap.");
        }

        /// <summary>Whether a dock is a way across, in words: the ground it meets on one bank, on two, or nowhere.</summary>
        private static string Meeting(List<(Vector3 A, Vector3 B)> runs)
        {
            if (runs.Count == 0) return "meets no ground: units there stay on it";
            // Edges on one bank are joined by the ground round the deck; the graphs know.
            var astar = AstarPath.active;
            if (astar == null || runs.Count == 1) return "meets the ground on one side";
            var mid = runs.Aggregate(Vector3.zero, (sum, r) => sum + (r.A + r.B) / 2f) / runs.Count;
            var first = (runs[0].A + runs[0].B) / 2f - mid;
            bool across = runs.Any(r => Vector3.Dot(((r.A + r.B) / 2f - mid).normalized, first.normalized) < -0.5f);
            return across ? "joins ground on both sides: units cross" : "meets the ground on one side";
        }

        private static void AddField(ModPage page, LogicOwner owner) =>
            page.TextInput("+ dock", () => "", v => Add(owner, v), () => "A dock's name (north, up, sunk…): the signal that sends it there.", 40, () => LogicFields.Dim("name…"));

        /// <summary>Adds a dock: the first is where the deck is placed, the next ones lie beside the last.</summary>
        public static void Add(LogicOwner owner, string name)
        {
            name = name?.Trim();
            if (string.IsNullOrEmpty(name)) return;
            var box = Box(owner.Effective());
            PartsPanel.EditPart(owner, "mover", $"Add dock {name}", m =>
            {
                if (m["docks"] is not JObject docks) m["docks"] = docks = new JObject();
                if (docks[name] != null) return;
                var last = Docks(owner.Kind == OwnerKind.Place ? owner.Read() : new JObject(), m).LastOrDefault();
                var home = owner.Kind == OwnerKind.Place ? PlaceItems.Pos(owner.Read()) : Vector3.zero;
                if (last == null) { docks[name] = new JObject { ["offset"] = new JArray(0, 0, 0) }; return; }
                var at = last.Pos - home + Quaternion.Euler(0f, last.Yaw, 0f) * new Vector3(box.x + 4f, 0f, 0f);
                docks[name] = new JObject { ["offset"] = new JArray(Math.Round(at.x, 2), Math.Round(at.y, 2), Math.Round(at.z, 2)) };
            });
        }

        private static void Remove(LogicOwner owner, string name) => PartsPanel.EditPart(owner, "mover", $"Remove dock {name}", m =>
        {
            (m["docks"] as JObject)?.Remove(name);
            if ((string)m["at"] == name) m.Remove("at");
        });
    }
}
