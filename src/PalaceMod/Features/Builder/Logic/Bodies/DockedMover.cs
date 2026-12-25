using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic.Bodies.Steering;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    `mover.docks` (docs/builder-primitives.md, section 3): a walkable deck that glides between named docks, one object
    all the way: ferries, lifts, drawbridges, siege towers.
    - Every dock is on the ground graphs from the level-start scan (a ghost deck; Walkables, DeckOpenings), hidden by
      navmesh cuts while the deck isn't there. So units path over the deck only while it is docked, and a move costs
      two cut updates, not a rescan. A dock that meets no ground (sunk, or an anchorage in mid-river) stays off the
      graphs.
    - The signal of a dock's name is the order to go there. The latest order wins, also in mid-glide. A dock another
      deck is at or heading for is taken: the deck waits where it is (or finishes its glide) and goes when it's free;
      decks that wait for each other in a ring go together.
    - While it glides, its riders ride (DeckCarrier: they don't walk, they're carried), four rails keep the king
      aboard, and buildings and things standing on it move with it. `riders: "ashore"` sets everyone down at the dock
      it leaves instead; so does a deck about to sink (its next dock meets no ground and lies lower).
    - An empty dock's open edges have barriers (DockGates) for the king; units keep off by the graphs.
    - Events: `depart` and `dock`, event.name = the dock. Inputs: the docks, goto (value = index), reverse (back to
      the dock it came from), start / stop / toggle (hold the glide).
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    [DefaultExecutionOrder(50)]   // after the king's own movement, before DeckCarrier (100) carries the riders
    internal sealed class DockedMover : MonoBehaviour
    {
        internal sealed class Dock
        {
            public string Name;
            public int Index;
            public Vector3? Pos, Offset;
            public float? RotY;
            public DockedMover Owner;
            public Vector3 Point;                 // the body's place there (raised to rest on the ground it spans)
            public Quaternion Rot;
            public GameObject Ghost;              // the pose's root; its deck is Top.Mesh
            public DeckOpenings.Top Top;
            public bool Away;                     // meets no ground: off the graphs
            public GameObject GatesFor;           // the edges the barriers were built from
            public readonly List<DockGates.Gate> Gates = [];
            public readonly List<Pathfinding.NavmeshCut> Cuts = [];
            public string CutKey = "";
            public List<P2> Quad = [];
            public float Y;

            /// <summary>The deck is at this dock, switched on, and the dock is on the graphs.</summary>
            public bool Shown => Owner != null && Owner.Now == this && !Away;
        }

        public LogicEntity Entity;
        public readonly List<Dock> Docks = [];
        public float Speed = (float)DockMath.DefaultSpeed, TurnSpeed = (float)DockMath.DefaultTurnSpeed;
        public bool Ashore, Barriers = true, Paused;
        /// <summary>The Studio's stand-in for the route check: it never touches the level's buildings.</summary>
        public bool StandIn;

        /// <summary>The dock it is at; null while it glides.</summary>
        public Dock At { get; private set; }
        /// <summary>The night check asks what the graphs are with its deck elsewhere (NightRoutes): that dock, or null for
        /// switched off, stands in for where it is until <see cref="EndPreview"/>.</summary>
        private static readonly Dictionary<DockedMover, Dock> preview = [];
        /// <summary>The dock its deck covers on the graphs now.</summary>
        private Dock Now => preview.TryGetValue(this, out var d) ? d : isActiveAndEnabled ? At : null;
        internal void Preview(bool on, string dock) => preview[this] = on ? Docks.FirstOrDefault(d => d.Name == dock) ?? At : null;
        internal static void EndPreview() => preview.Clear();
        private Dock from, to, wanted, previous;
        private float elapsed, duration, settle, repathIn = -1f;
        private Vector3 startPos, home;
        private Quaternion startRot, homeRot;
        private string startName;
        private BuilderBody body;
        private Walkables.Deck deck;
        private readonly List<BoxCollider> rails = [];
        private readonly List<Transform> cargo = [];
        private readonly HashSet<Transform> freed = [];
        private bool slotsAboard, regather;

        public static readonly List<DockedMover> All = [];

        /// <summary>Its riders are carried and don't walk: gliding, at a dock off the graphs, or just docked and the
        /// graphs don't show the deck yet.</summary>
        public bool Rides => to != null || settle > 0f || At is { Away: true };
        public bool Gliding => to != null;

        public void Configure(LogicEntity e, JObject m)
        {
            Entity = e;
            body = GetComponent<BuilderBody>();
            Speed = m.Value<float?>("speed") ?? Speed;
            TurnSpeed = m.Value<float?>("turnSpeed") ?? TurnSpeed;
            Ashore = (string)m["riders"] == "ashore";
            Barriers = m.Value<bool?>("barriers") ?? true;
            Paused = m.Value<bool?>("running") == false;
            startName = (string)m["at"];
            home = transform.position;
            homeRot = transform.rotation;
            foreach (var kv in (JObject)m["docks"])
            {
                var d = kv.Value as JObject ?? [];
                Docks.Add(new Dock { Name = kv.Key, Index = Docks.Count, Owner = this, Pos = V(d["pos"]), Offset = V(d["offset"]), RotY = d.Value<float?>("rotY") });
                BodyActions.RegisterInput(kv.Key);
            }
            Place();
            if (!body.Walkable) SetPose(At);
            if (!All.Contains(this)) All.Add(this);
        }

        private static Vector3? V(JToken t) => t is JArray a && a.Count >= 2
            ? a.Count == 2 ? new Vector3((float)a[0], float.NaN, (float)a[1]) : new Vector3((float)a[0], (float)a[1], (float)a[2])
            : null;

        /// <summary>Works out where each dock is from the place the deck was put, and which one it starts at.</summary>
        private void Place()
        {
            foreach (var d in Docks)
            {
                d.Point = d.Pos ?? home + (d.Offset ?? Vector3.zero);
                if (float.IsNaN(d.Point.y)) d.Point.y = BodyGround.Below(new Vector3(d.Point.x, 0f, d.Point.z), out float g) ? g : home.y;
                d.Rot = d.RotY is float y ? Quaternion.Euler(0f, y, 0f) : homeRot;
            }
            At = Docks.FirstOrDefault(d => d.Name == startName)
                ?? Docks.FirstOrDefault(d => (d.Point - home).sqrMagnitude < 0.04f && Quaternion.Angle(d.Rot, homeRot) < 1f)
                ?? Docks[0];
        }

        // ---- the decks at the docks (Walkables) --------------------------------------------------------------------

        /// <summary>Walkables made the deck: leave a ghost of it at every dock and start at one of them.</summary>
        internal void Build(Walkables.Deck d)
        {
            deck = d;
            foreach (var k in Docks)
            {
                // A dock under the ground it spans (a pier at the river bed's height) rests on it; a sunk one is left alone.
                float lift = Walkables.Lift(body, d.Size, d.Center, Matrix4x4.TRS(k.Point, k.Rot, transform.lossyScale));
                if (lift > 0.05f && lift <= 2.5f) k.Point += Vector3.up * lift;
                k.Ghost = new GameObject($"PalaceBuilder dock {k.Name} of {name}");
                k.Ghost.transform.SetPositionAndRotation(k.Point, k.Rot);
                k.Ghost.transform.localScale = transform.lossyScale;
                k.Top = new DeckOpenings.Top { Mesh = Walkables.MakeDeck(k.Ghost.transform, d.Size, d.Center, body.Height, collider: false), Dock = k };
                k.Top.Update();
                k.Quad = Quad(k.Top.Corners);
                k.Y = k.Top.Y;
                d.Tops.Add(k.Top);
            }
            MakeRails();
            SetPose(At);
            if (!StandIn) SlotsOnto(At);
            foreach (var o in All)
                if (o != this && o.At != null && At != null && Shares(o.At, At))
                    Log.For<LogicBodiesManager>().Warn($"{Entity?.Id} and {o.Entity?.Id} both start at the same dock ({At.Name})");
        }

        internal static List<P2> Quad(Vector3[] corners) => corners.Select(c => new P2(c.x, c.z)).ToList();

        /// <summary>Takes a stand-in away; one that was never switched on gets no OnDestroy.</summary>
        internal void Discard()
        {
            All.Remove(this);
            Unbuild();
        }

        internal void Unbuild()
        {
            foreach (var k in Docks)
            {
                foreach (var c in k.Cuts) if (c != null) DestroyImmediate(c.gameObject);
                k.Cuts.Clear();
                k.CutKey = "";
                k.Gates.Clear();
                k.GatesFor = null;
                if (k.Ghost != null) DestroyImmediate(k.Ghost);
                k.Top = null;
            }
            foreach (var r in rails) if (r != null) Destroy(r.gameObject);
            rails.Clear();
            deck = null;
        }

        private void OnDestroy()
        {
            All.Remove(this);
            // Riders of a deck that's gone walk again (DeckCarrier lands them); the cuts go with the docks (Walkables.Remove).
            if (deck != null) Unbuild();
            RefreshAll();
        }

        private void OnDisable() => RefreshAll();
        private void OnEnable() { if (deck != null) RefreshAll(); }

        /// <summary>Every frame (Walkables.Tick): barriers for the edges the last scan found.</summary>
        internal static void AfterScan()
        {
            bool any = false;
            foreach (var m in All)
                foreach (var k in m.Docks)
                {
                    if (k.Top?.Edges == null || k.GatesFor == k.Top.Edges) continue;
                    k.GatesFor = k.Top.Edges;
                    DockGates.Build(k, m.Barriers);
                    any = true;
                }
            if (any) RefreshAll();
        }

        /// <summary>
        /// Cuts, barriers and colliders of every dock, to match where the decks are. An empty dock is cut out of the
        /// graphs except where another deck lies over it (a shared dock, a bridge that turns about its middle).
        /// </summary>
        internal static void RefreshAll()
        {
            if (All.Count == 0) return;
            var covers = Covers();
            bool freedSome = false;
            foreach (var m in All)
            {
                if (m == null || m.deck == null) continue;
                foreach (var r in m.rails) if (r != null) r.enabled = m.Rides;
                foreach (var k in m.Docks)
                {
                    if (k.Top == null) continue;
                    DockGates.SetSolid(k, k.Shown);
                    foreach (var g in k.Gates) g.Set(m.Barriers && !Covered(covers, g.Inside, k.Y));
                    var pieces = k.Shown || k.Away ? [] : DockMath.SubtractAll(k.Quad, covers.Where(c => Mathf.Abs(c.y - k.Y) < 1.2f).Select(c => (IReadOnlyList<P2>)c.quad));
                    string key = string.Join("|", pieces.Select(p => string.Join(" ", p)));
                    if (key == k.CutKey) continue;
                    freedSome |= k.Cuts.Count > 0;
                    k.CutKey = key;
                    foreach (var c in k.Cuts) if (c != null) DestroyImmediate(c.gameObject);
                    k.Cuts.Clear();
                    foreach (var p in pieces) k.Cuts.Add(MakeCut(p, k.Y));
                }
            }
            if (freedSome) AstarPath.active?.navmeshUpdates.ForceUpdate();
        }

        /// <summary>The decks that are on the graphs now: docked ones, and those that never move.</summary>
        private static List<(List<P2> quad, float y)> Covers()
        {
            var list = new List<(List<P2>, float)>();
            foreach (var m in All)
                if (m != null && m.Now is { Shown: true } k) list.Add((k.Quad, k.Y));
            foreach (var t in Walkables.NavTops())
                if (t.Dock == null && t.Live && t.Update() && t.Mesh.activeInHierarchy) list.Add((Quad(t.Corners), t.Y));
            return list;
        }

        private static bool Covered(List<(List<P2> quad, float y)> covers, Vector3 p, float y)
        {
            var dot = DockMath.Footprint(p.x, p.z, 0.2, 0.2, 0);
            return covers.Any(c => Mathf.Abs(c.y - y) < 1.2f && DockMath.Overlap(dot, c.quad) > 0.02);
        }

        private static Pathfinding.NavmeshCut MakeCut(List<P2> piece, float y)
        {
            var holder = new GameObject("PalaceBuilder dock hide");
            var c = new Vector3((float)piece.Average(p => p.X), y, (float)piece.Average(p => p.Z));
            holder.transform.position = c;
            holder.SetActive(false);
            var mesh = new Mesh { name = "PalaceBuilder dock hide", vertices = piece.Select(p => new Vector3((float)p.X - c.x, 0f, (float)p.Z - c.z)).ToArray() };
            var tris = new List<int>();
            for (int i = 1; i + 1 < piece.Count; i++) { tris.Add(0); tris.Add(i); tris.Add(i + 1); }
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            var cut = holder.AddComponent<Pathfinding.NavmeshCut>();
            cut.type = Pathfinding.NavmeshCut.MeshType.CustomMesh;
            cut.mesh = mesh;
            cut.useRotationAndScale = false;
            cut.height = 1.2f;
            cut.radiusExpansionMode = Pathfinding.NavmeshCut.RadiusExpansionMode.DontExpand;
            cut.graphMask = BodyNav.GroundMask();
            holder.SetActive(true);
            cut.ForceUpdate();
            return cut;
        }

        /// <summary>Four walls round the live deck for the king, on while its riders ride.</summary>
        private void MakeRails()
        {
            var t = deck.Proxy.transform;
            for (int i = 0; i < 4; i++)
            {
                bool alongX = i < 2;
                float side = i % 2 == 0 ? -0.5f : 0.5f;
                var go = new GameObject("PalaceBuilder glide rail") { layer = Level.LayoutScene.ObstacleLayer };
                go.transform.SetParent(transform, false);
                go.transform.localPosition = t.localPosition + new Vector3(alongX ? 0f : side * deck.Size.x, deck.Size.y / 2f + 0.9f, alongX ? side * deck.Size.z : 0f);
                var c = go.AddComponent<BoxCollider>();
                c.size = alongX ? new Vector3(deck.Size.x, 2.2f, 0.2f) : new Vector3(0.2f, 2.2f, deck.Size.z);
                c.enabled = false;
                rails.Add(c);
            }
        }

        // ---- orders ------------------------------------------------------------------------------------------------

        public static readonly string[] BuiltInInputs = ["start", "stop", "toggle", "reverse", "goto"];
        public IEnumerable<string> Inputs => BuiltInInputs.Concat(Docks.Select(d => d.Name));

        public bool Input(string name, double value)
        {
            switch (name)
            {
                case "start": Paused = false; return true;
                case "stop": Paused = true; return true;
                case "toggle": Paused = !Paused; return true;
                case "goto": Order(Docks[Mathf.Clamp((int)value, 0, Docks.Count - 1)]); return true;
                case "reverse":
                    // Back where it came from; one that hasn't moved yet goes to its next dock.
                    Order(to != null ? from ?? to : previous ?? Docks[(At.Index + 1) % Docks.Count]);
                    return true;
            }
            var d = Docks.FirstOrDefault(x => x.Name == name);
            if (d == null) return false;
            Order(d);
            return true;
        }

        private void Order(Dock d)
        {
            wanted = null;
            if (d == At || d == to) return;
            if (!isActiveAndEnabled)
            {
                // Switched off: it's simply there when it comes back.
                previous = At ?? from;
                from = to = null;
                settle = 0f;
                At = d;
                SetPose(d);
                RefreshAll();
                return;
            }
            wanted = d;
            TryGo();
        }

        /// <summary>The deck that is at, heading for or still leaving a place that overlaps this dock.</summary>
        private DockedMover Taker(Dock d)
        {
            foreach (var o in All)
            {
                if (o == null || o == this || !o.isActiveAndEnabled) continue;
                if (o.At != null ? Shares(o.At, d) : Shares(o.to, d) || Overlaps(o.LiveQuad(), o.LiveY(), d)) return o;
            }
            return null;
        }

        private static bool Shares(Dock a, Dock b) => a != null && Overlaps(a.Quad, a.Y, b);
        private static bool Overlaps(List<P2> quad, float y, Dock b) => quad.Count > 0 && b.Quad.Count > 0 && Mathf.Abs(y - b.Y) < 2f && DockMath.Overlap(quad, b.Quad) > 0.5;
        private float LiveY() => deck != null ? deck.Proxy.transform.TransformPoint(Vector3.up * 0.5f).y : transform.position.y;

        private List<P2> LiveQuad()
        {
            if (deck == null) return [];
            var t = new DeckOpenings.Top { Mesh = deck.Proxy };
            t.Update();
            return Quad(t.Corners);
        }

        private void TryGo()
        {
            if (wanted == null || Paused) return;
            var taker = Taker(wanted);
            if (taker == null) { Go(wanted); return; }
            // Waiting for a deck that waits for this one (or round a longer ring): they all go at once.
            var ring = DockMath.Ring(this, m => m.At != null && m.wanted != null && !m.Paused ? m.Taker(m.wanted) : null);
            if (ring == null || At == null) return;
            foreach (var m in ring) m.Go(m.wanted);
        }

        private void Go(Dock d)
        {
            wanted = null;
            var leaving = At;
            if (leaving != null)
            {
                bool sinks = d.Away && d.Y < leaving.Y - 1f;
                BodyDev.Raise("depart", Entity, null, 0, transform.position.ToVec(), leaving.Name);
                if (deck != null)
                {
                    if ((Ashore || sinks) && !leaving.Away) SetAshore(leaving);
                    else DeckCarrier.BoardAll(deck.Proxy.transform);
                    ClearKing(leaving);
                    Gather();
                }
                from = previous = leaving;
                At = null;
            }
            to = d;
            settle = 0f;
            elapsed = 0f;
            startPos = transform.position;
            startRot = transform.rotation;
            duration = (float)DockMath.Duration(Vector3.Distance(startPos, d.Point), Quaternion.Angle(startRot, d.Rot), Speed, TurnSpeed);
            RefreshAll();
            // The graphs lose the dock now: their own update comes up to 0.25 s of real time later, which is seconds of a
            // sped-up game, and whoever set out over the deck meanwhile would end up stranded in mid-air.
            if (leaving is { Away: false } && deck != null && AstarPath.active is { } astar)
            {
                astar.navmeshUpdates.ForceUpdate();
                astar.FlushWorkItems();
            }
            // And again a moment later, for paths that were being worked out just then.
            RepathAll();
            repathIn = 0.4f;
            Log.For<LogicBodiesManager>().Debug($"{Entity?.Id}: {leaving?.Name ?? "turned round"} -> {d.Name}, {duration:0.0} s, {DeckCarrier.Riding.Count} riding, {cargo.Count} things aboard");
        }

        // ---- gliding -----------------------------------------------------------------------------------------------

        private void LateUpdate()
        {
            if (Entity == null) return;
            if (regather) { regather = false; Gather(); }
            if (repathIn > 0f && (repathIn -= Time.deltaTime) <= 0f) RepathAll();
            if (settle > 0f)
            {
                settle -= Time.deltaTime;
                if (settle <= 0f || OnGraphs())
                {
                    settle = 0f;
                    foreach (var r in rails) r.enabled = Rides;
                    RepathAll();
                }
            }
            if (wanted != null) TryGo();
            if (to == null || Paused) return;
            elapsed += Time.deltaTime * BodyTime.Scale(Entity);
            float t = duration <= 0f ? 1f : Mathf.Clamp01(elapsed / duration);
            if (t >= 1f) { Arrive(); return; }
            float e = (float)DockMath.Ease(t);
            MoveTo(Vector3.Lerp(startPos, to.Point, e), Quaternion.Slerp(startRot, to.Rot, e));
        }

        private void SetPose(Dock d) { if (d != null) transform.SetPositionAndRotation(d.Point, d.Rot); }

        private void MoveTo(Vector3 pos, Quaternion rot)
        {
            var before = transform.localToWorldMatrix;
            var turn = rot * Quaternion.Inverse(transform.rotation);
            transform.SetPositionAndRotation(pos, rot);
            if (cargo.Count == 0) return;
            var move = transform.localToWorldMatrix * before.inverse;
            foreach (var c in cargo)
                if (c != null) c.SetPositionAndRotation(move.MultiplyPoint3x4(c.position), turn * c.rotation);
        }

        private void Arrive()
        {
            var d = to;
            MoveTo(d.Point, d.Rot);
            At = d;
            var left = from;
            to = null;
            from = null;
            if (deck != null)
            {
                settle = d.Away ? 0f : 1f;
                LiftOnto(d);
                RefreshAll();
                if (slotsAboard)
                {
                    foreach (var c in cargo) if (c != null && c.GetComponentInChildren<CastleCenter>(true) is { } castle) CastleCenter.CastleCenterPosition = castle.transform.position;
                    // Buildings are part of the graphs: rebuild them where they were and where they are.
                    if (!deck.InSpace) Level.GroundGraphs.UpdateArea(new[] { left, d }.Where(k => k is { Away: false }).Distinct().Select(k => Walkables.AreaAround(k.Top.Mesh)).ToArray());
                }
                RepathAll();
            }
            BodyDev.Raise("dock", Entity, null, 0, transform.position.ToVec(), d.Name);
        }

        /// <summary>The graphs show the deck at its dock (the cut that hid it is gone).</summary>
        private bool OnGraphs()
        {
            var astar = AstarPath.active;
            if (astar == null || At?.Top == null) return true;
            var nn = Pathfinding.NearestNodeConstraint.Walkable;
            nn.graphMask = BodyNav.GroundMask();
            var c = At.Top.Corners;
            for (int i = 0; i < 5; i++)
            {
                // The middle, then half way to each corner (a building may stand in the middle).
                var mid = (c[0] + c[2]) / 2f;
                var hit = astar.GetNearest(i == 0 ? mid : (mid + c[i - 1]) / 2f, nn);
                if (hit.node != null && Mathf.Abs(hit.position.y - At.Y) < 0.6f && At.Top.Inside(hit.position.x, hit.position.z)) return true;
            }
            return false;
        }

        private static void RepathAll()
        {
            foreach (var en in FindObjectsOfType<PathfindMovementEnemy>()) SteerMovement.E_repath(en) = 0;
            foreach (var pu in FindObjectsOfType<PathfindMovementPlayerunit>()) SteerMovement.P_repath(pu) = 0;
        }

        // ---- riders ------------------------------------------------------------------------------------------------

        /// <summary>Everyone on the deck is set down on the ground beside the dock it's about to leave.</summary>
        private void SetAshore(Dock d)
        {
            if (d.Top.Runs.Count == 0) { DeckCarrier.BoardAll(deck.Proxy.transform); return; }
            foreach (var m in DeckCarrier.OnDeck(deck.Proxy.transform))
            {
                var at = Landing(d, m.transform.position, m.GetComponent<Pathfinding.Seeker>()?.graphMask);
                DeckCarrier.Shift(m, at - m.transform.position, p => d.Top.Inside(p.x, p.z) && Mathf.Abs(p.y - d.Y) < 1.5f);
                m.transform.position = at;
                m.ClearCurrentPath();
            }
            if (KingAboard() is { } king) king.TeleportTo(Landing(d, king.transform.position, null) + Vector3.up * 0.1f);
        }

        /// <summary>The nearest standing place beside a dock's open edges.</summary>
        private static Vector3 Landing(Dock d, Vector3 from, Pathfinding.GraphMask? mask)
        {
            var run = d.Top.Runs.OrderBy(r => (r.Nearest(from) - from).sqrMagnitude).First();
            var edge = run.Nearest(from);
            Vector3 last = edge;
            foreach (float step in new[] { 1.2f, 2.5f, 4f, 6f })
            {
                var p = edge + run.Outward * step;
                p.y = d.Y + run.Step;
                last = p;
                var hit = BodyNav.NearestFree(p, mask ?? BodyNav.GroundMask());
                if (hit.node == null || d.Top.Inside(hit.position.x, hit.position.z)) continue;
                if (new Vector2(hit.position.x - p.x, hit.position.z - p.z).sqrMagnitude < 0.8f * 0.8f && Mathf.Abs(hit.position.y - p.y) < 3f) return hit.position;
            }
            return BodyNav.UnitGround(last, mask);
        }

        private PlayerMovement KingAboard()
        {
            var king = PlayerMovement.instance;
            return king != null && deck != null && DeckCarrier.OnTop(deck.Proxy.transform.worldToLocalMatrix, king.transform.position) ? king : null;
        }

        /// <summary>The king stands clear of the edges that close: a rider a step inside the deck, one outside a step back
        /// from the barrier.</summary>
        private void ClearKing(Dock d)
        {
            var king = PlayerMovement.instance;
            if (king == null) return;
            var p = king.transform.position;
            if (KingAboard() != null)
            {
                var l = deck.Proxy.transform.InverseTransformPoint(p);
                float mx = Mathf.Max(0f, 0.5f - 0.7f / deck.Size.x), mz = Mathf.Max(0f, 0.5f - 0.7f / deck.Size.z);
                var inside = new Vector3(Mathf.Clamp(l.x, -mx, mx), l.y, Mathf.Clamp(l.z, -mz, mz));
                if ((inside - l).sqrMagnitude > 1e-8f) king.TeleportTo(deck.Proxy.transform.TransformPoint(inside));
                return;
            }
            if (!Barriers || d.Top == null || Mathf.Abs(p.y - d.Y) > 3f) return;
            foreach (var r in d.Top.Runs)
            {
                var n = r.Nearest(p);
                float outward = Vector3.Dot(p - n, r.Outward);
                var flat = p - n; flat.y = 0f;
                if (flat.magnitude > 1f || outward > 0.8f) continue;
                king.TeleportTo(p + r.Outward * (0.8f - outward));
                return;
            }
        }

        /// <summary>Whoever stands under the arriving deck (on a slip or river bed a little below its top) steps onto it.</summary>
        private void LiftOnto(Dock d)
        {
            bool Under(Vector3 p) => d.Top.Inside(p.x, p.z) && p.y < d.Y - 0.05f && p.y > d.Y - 2f;
            foreach (var m in FindObjectsOfType<PathfindMovement>())
                if (Under(m.transform.position) && !DeckCarrier.Riding.Contains(m.gameObject.GetInstanceID()))
                {
                    var p = m.transform.position;
                    m.transform.position = new Vector3(p.x, d.Y, p.z);
                    DeckCarrier.Board(m);
                }
            var king = PlayerMovement.instance;
            if (king != null && Under(king.transform.position)) king.TeleportTo(new Vector3(king.transform.position.x, d.Y + 0.05f, king.transform.position.z));
        }

        // ---- things aboard -----------------------------------------------------------------------------------------

        /// <summary>The build slots and placed things standing on the deck: they move with it.</summary>
        private void Gather()
        {
            cargo.Clear();
            slotsAboard = false;
            if (deck == null) return;
            var inv = deck.Proxy.transform.worldToLocalMatrix;
            foreach (var root in SlotRoots())
            {
                if (!DeckCarrier.OnTop(inv, root.position)) continue;
                cargo.Add(root);
                slotsAboard = true;
                if (freed.Add(root)) BuildingMover.Uncombine(root.gameObject, moving: true);
            }
            if (LogicWorld.Current is { } world)
                foreach (var e in world.Entities)
                {
                    var go = e.Go();
                    if (go == null || go == gameObject || e.Parent != null || cargo.Contains(go.transform)) continue;
                    if (go.GetComponent<BuilderBody>() == null || go.GetComponent<BuilderMover>() != null || go.GetComponent<DockedMover>() != null || go.GetComponent<BuilderProjectile>() != null) continue;
                    if (DeckCarrier.OnTop(inv, go.transform.position)) cargo.Add(go.transform);
                }
        }

        /// <summary>Slots placed where the deck starts stand on it: the level put them on the ground there, which is the
        /// river bed or the shaft under the deck.</summary>
        private void SlotsOnto(Dock d)
        {
            foreach (var root in SlotRoots())
            {
                var p = root.position;
                if (!d.Top.Inside(p.x, p.z) || p.y > d.Y - 0.05f || p.y < d.Y - 6f) continue;
                if (freed.Add(root)) BuildingMover.Uncombine(root.gameObject, moving: true);
                root.position = new Vector3(p.x, d.Y, p.z);
            }
            Physics.SyncTransforms();
        }

        private static IEnumerable<Transform> SlotRoots()
        {
            var seen = new HashSet<Transform>();
            foreach (var s in FindObjectsOfType<BuildSlot>(true))
            {
                var slot = s;
                while (slot.transform.parent != null && slot.transform.parent.GetComponentInParent<BuildSlot>(true) is { } owner) slot = owner;
                if (seen.Add(slot.transform)) yield return slot.transform;
            }
        }

        private void Start()
        {
            Gather();
            // Its buildings are rebuilt on the graphs at every arrival: tiles keep that to tens of milliseconds.
            if (slotsAboard) Walkables.PrepareRuntimeDecks();
        }

        // ---- savestates --------------------------------------------------------------------------------------------

        public JObject Capture()
        {
            var o = new JObject
            {
                ["docked"] = true, ["at"] = At?.Name, ["from"] = from?.Name, ["to"] = to?.Name, ["wanted"] = wanted?.Name, ["previous"] = previous?.Name,
                ["elapsed"] = elapsed, ["duration"] = duration, ["paused"] = Paused,
                ["startPos"] = J(startPos), ["startRot"] = startRot.eulerAngles.y, ["home"] = J(home), ["homeRot"] = homeRot.eulerAngles.y,
            };
            if (KingAboard() is { } king && Rides) o["king"] = J(transform.InverseTransformPoint(king.transform.position));
            var slots = new JArray();
            if (deck != null)
                foreach (var root in SlotRoots())
                    if (root.GetComponent<BuildSlot>() is { } s && DeckCarrier.OnTop(deck.Proxy.transform.worldToLocalMatrix, root.position))
                        slots.Add(new JObject { ["path"] = SaveStates.PathOf(s), ["pos"] = J(transform.InverseTransformPoint(root.position)), ["rotY"] = Mathf.DeltaAngle(transform.eulerAngles.y, root.eulerAngles.y) });
            if (slots.Count > 0) o["slots"] = slots;
            return o;
        }

        /// <summary>BodySave has put the body where it was; the glide goes on from there.</summary>
        public void Restore(JObject o)
        {
            if (P(o["home"]) is Vector3 h && ((h - home).sqrMagnitude > 1e-4f || Mathf.Abs(Mathf.DeltaAngle(homeRot.eulerAngles.y, (float?)o["homeRot"] ?? 0f)) > 0.1f))
            {
                // A spawned deck comes back where it was, not where it was spawned: its docks belong to the old spot.
                var (pos, rot) = (transform.position, transform.rotation);
                home = h;
                homeRot = Quaternion.Euler(0f, (float?)o["homeRot"] ?? 0f, 0f);
                Place();
                if (deck != null) Walkables.Redock(this);
                transform.SetPositionAndRotation(pos, rot);
            }
            Dock Named(string key) => Docks.FirstOrDefault(d => d.Name == (string)o[key]);
            to = Named("to");
            At = to != null ? null : Named("at") ?? At;
            from = Named("from");
            wanted = Named("wanted");
            previous = Named("previous");
            elapsed = (float?)o["elapsed"] ?? 0f;
            duration = (float?)o["duration"] ?? 0f;
            Paused = (bool?)o["paused"] ?? false;
            startPos = P(o["startPos"]) ?? transform.position;
            startRot = Quaternion.Euler(0f, (float?)o["startRot"] ?? 0f, 0f);
            settle = At is { Away: false } ? 1f : 0f;
            if (At != null) SetPose(At);
            if (o["slots"] is JArray slots)
            {
                var byPath = SaveStates.FindByPath<BuildSlot>();
                foreach (var s in slots.OfType<JObject>())
                    if ((string)s["path"] is { } path && byPath.TryGetValue(path, out var slot) && P(s["pos"]) is Vector3 local)
                    {
                        if (freed.Add(slot.transform)) BuildingMover.Uncombine(slot.gameObject, moving: true);
                        slot.transform.SetPositionAndRotation(transform.TransformPoint(local), Quaternion.Euler(0f, transform.eulerAngles.y + ((float?)s["rotY"] ?? 0f), 0f));
                    }
            }
            Physics.SyncTransforms();
            if (deck != null && Rides) DeckCarrier.BoardAll(deck.Proxy.transform);
            if (P(o["king"]) is Vector3 k && PlayerMovement.instance != null) PlayerMovement.instance.TeleportTo(transform.TransformPoint(k));
            regather = true;
            RefreshAll();
        }

        private static JArray J(Vector3 v) => new(v.x, v.y, v.z);
        private static Vector3? P(JToken t) => t is JArray { Count: 3 } a ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : null;

        // ---- the king passes what he's carried through --------------------------------------------------------------

        private static readonly HashSet<Collider> passing = [];
        private static readonly Collider[] near = new Collider[64];

        /// <summary>
        /// After the riders were carried: while the king rides a gliding deck, the walls, barriers and buildings it passes
        /// don't stop him (its own rails do). Set again every frame: switching his collider off to carry him forgets it.
        /// </summary>
        internal static void KingPass()
        {
            var king = PlayerInteraction.instance != null ? PlayerInteraction.instance.GetComponent<CharacterController>() : null;
            if (king == null) { passing.Clear(); return; }
            var ride = All.FirstOrDefault(m => m != null && m.isActiveAndEnabled && m.Rides && m.KingAboard() != null);
            if (ride == null && passing.Count == 0) return;
            var now = new HashSet<Collider>();
            if (ride != null)
            {
                int n = Physics.OverlapSphereNonAlloc(king.transform.position, 4f, near, 1 << Level.LayoutScene.ObstacleLayer, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                    if (!near[i].transform.IsChildOf(ride.transform) && !ride.cargo.Any(c => c != null && near[i].transform.IsChildOf(c))) now.Add(near[i]);
            }
            foreach (var c in passing) if (c != null && !now.Contains(c) && !DeckOpenings.Ignores(c)) Physics.IgnoreCollision(king, c, false);
            passing.Clear();
            foreach (var c in now) { Physics.IgnoreCollision(king, c, true); passing.Add(c); }
        }

        internal static void ClearAll() { passing.Clear(); }

        public string Describe()
        {
            string where = At != null ? "@" + At.Name + (At.Away ? " (off the graphs)" : "") : $"{from?.Name}->{to?.Name} {(duration > 0 ? elapsed / duration : 1f):0%}";
            string gates = string.Join(" ", Docks.Select(d => $"{d.Name}:{(d.Away ? "away" : $"{d.Gates.Count(g => g.Closed)}/{d.Gates.Count} shut")},{d.Cuts.Count} cuts"));
            var p = transform.position;
            return $"{Entity?.Id} {where}{(wanted != null ? " waits for " + wanted.Name : "")}{(Paused ? " paused" : "")}{(Rides ? " rides" : "")}{(KingAboard() != null ? " king aboard" : "")} at ({p.x:0.0},{p.y:0.0},{p.z:0.0}) aboard {(deck != null ? DeckCarrier.OnDeck(deck.Proxy.transform).Count(m => !Rides || DeckCarrier.Riding.Contains(m.gameObject.GetInstanceID())) : 0)} units {cargo.Count} things [{gates}]";
        }
    }
}
