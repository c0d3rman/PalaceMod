using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Pathfinding;
using Pathfinding.RVO;
using UnityEngine;

/*
    The `leap` action (docs/builder-primitives.md, section 4): a unit, or the king, arcs through the air to a point, over
    walls, water and buildings, and then goes on with its path or orders. It's the game's own jump (JumpBehaviour, the
    Leap Bot's UnitDashJumpEnemy) for any unit.

    While it's in the air:
    - this owns its position: the game's movement is skipped (LogicSteeringManager.MovementUpdate), its attacks are held,
      its avoidance agent is off, and knockback, pushes and drifts don't move it. The king can't be steered.
    - it can be hit like on the ground (arrows follow it up). Give it a status with `invulnerable` or `untargetable` for
      the leap to change that.
    - if it dies, the body follows the arc down (a knocked-out unit must lie on the ground), but no `land` event comes
      and `then` doesn't run.
    A leap asked for while the unit is being knocked back starts when the knockback is over. A new leap in the air starts
    from where the unit is; `teleport` ends the leap there.

    The landing point is the nearest free walkable ground to `to` (never water, a wall or a building), looked up again on
    landing because something may have been built there. A flyer keeps its height. A part linked to a parent comes off it
    first; its own parts ride along. On a riding deck it lands on the deck, wherever that has moved to.
*/
namespace PalaceMod.Builder.Logic.Bodies.Steering
{
    internal static class Leaps
    {
        private sealed class Leap
        {
            public LogicEntity Entity;
            public GameObject Go;
            public PathfindMovement Move;
            public PlayerMovement King;
            public RVOController Rvo;
            public bool RvoWasOn;
            public readonly List<int> Attacks = [];
            public Vector3 From, To;
            public Transform Deck;            // a riding deck it lands on; DeckAt: the point in the deck's own frame
            public Vector3 DeckAt;
            public float Height, Seconds, T;
            public bool Begun;                // false while a knockback (or the game's own jump) is still running
            public float Waited;
            public JArray Then;               // as written: saved with the leap
            public ActionList Run;
            public LogicContext Context;
        }

        private static readonly List<Leap> leaps = [];
        private static readonly HashSet<int> flying = [];      // game object ids in the air
        private static readonly HashSet<int> held = [];        // AutoAttack ids of what's in the air

        public static bool Any => leaps.Count > 0;
        public static bool Flying(GameObject go) => flying.Count > 0 && go != null && flying.Contains(go.GetInstanceID());
        public static bool Flying(LogicEntity e) => flying.Count > 0 && Flying(e.Go());
        public static bool Held(AutoAttack a) => held.Count > 0 && held.Contains(a.GetInstanceID());
        /// <summary>The king is in the air; his way over the ground, m/s.</summary>
        public static Vector3? KingVelocity { get; private set; }

        public static void Clear()
        {
            foreach (var l in leaps) Release(l);
            leaps.Clear();
            flying.Clear();
            held.Clear();
            KingVelocity = null;
        }

        // ------------------------------------------------------------------ the action

        public static void Act(LogicContext ctx, ActionParams p)
        {
            var e = p.Target ?? throw new LogicError("leap: no target");
            var to = p.Position("to")?.ToVector3() ?? throw new LogicError("leap: `to` is missing or isn't a position");
            var go = e.Go();
            if (go == null || !e.Alive) return;
            var move = go.GetComponent<PathfindMovement>();
            var king = go.GetComponent<PlayerMovement>();
            if (move == null && king == null) return;   // buildings, props and other bodies don't leap: skipped
            // A part leaves its parent to leap; a follower (`follow: none`) moves by itself and stays linked.
            if (e.Parent != null && e.Link is { Moves: true }) ctx.World.Unlink(e, LinkSpec.Stay, ctx.Depth + 1);
            Start(new Leap
            {
                Entity = e, To = to,
                Height = Mathf.Max(0f, (float)p.Number("height", LeapMath.DefaultHeight)),
                Seconds = Mathf.Max(LeapMath.MinSeconds, (float)p.Number("seconds", LeapMath.DefaultSeconds)),
                Then = p.Raw("then") as JArray, Run = p.Actions("then"), Context = ctx.With(),
            }, go);
        }

        private static void Start(Leap l, GameObject go)
        {
            End(l.Entity, settle: false);
            Bind(l, go);
            if (Walkables.RidingDeckUnder(l.To) is { } deck) { l.Deck = deck; l.DeckAt = deck.InverseTransformPoint(l.To); }
            else l.To = Ground(l, l.To);
            leaps.Add(l);
        }

        private static void Bind(Leap l, GameObject go)
        {
            l.Go = go;
            l.Move = go.GetComponent<PathfindMovement>();
            l.King = go.GetComponent<PlayerMovement>();
            l.Rvo = go.GetComponent<RVOController>();
            l.Attacks.Clear();
            l.Attacks.AddRange(go.GetComponentsInChildren<AutoAttack>(true).Select(a => a.GetInstanceID()));
        }

        /// <summary>Ends an entity's leap where it is (a teleport, a new leap). True when it had one.</summary>
        public static bool End(LogicEntity e, bool settle = true)
        {
            int i = leaps.FindIndex(l => l.Entity == e);
            if (i < 0) return false;
            var leap = leaps[i];
            leaps.RemoveAt(i);
            Release(leap);
            if (settle) Settle(leap);
            return true;
        }

        // ------------------------------------------------------------------ per frame

        /// <summary>Every Update, before the units' own movement reads their position again.</summary>
        public static void Tick(float dt)
        {
            KingVelocity = null;
            for (int i = leaps.Count - 1; i >= 0; i--)
            {
                var l = leaps[i];
                var go = l.Entity.Go();
                if (go == null || l.Entity.Destroyed) { leaps.RemoveAt(i); Release(l); continue; }
                if (go != l.Go)
                {
                    // `convert` in the air: the entity's new body flies on
                    Release(l);
                    Bind(l, go);
                    if (l.Begun) Hold(l);
                }
                if (!l.Begun && !TryBegin(l, dt)) continue;
                l.T += dt * BodyTime.Scale(l.Entity) / l.Seconds;
                if (l.Deck != null) l.To = l.Deck.TransformPoint(l.DeckAt);
                if (l.T >= 1f) { leaps.RemoveAt(i); Land(l); continue; }
                if (l.King != null)
                {
                    if (l.King.GetComponent<CharacterController>() is { } cc) cc.enabled = false;
                    var way = l.To - l.From;
                    KingVelocity = new Vector3(way.x, 0f, way.z) / l.Seconds;
                }
                go.transform.position = LeapMath.At(l.From.ToVec(), l.To.ToVec(), l.Height, l.T).ToVector3();
            }
        }

        private static bool TryBegin(Leap l, float dt)
        {
            if (!l.Entity.Alive) { leaps.Remove(l); return false; }
            // A knockback, or the game's own jump (a Leap Bot, the Lava Golem), ends first: both own the position too.
            // Not forever: a unit the game keeps frozen leaps after 3 s all the same.
            l.Waited += dt;
            if (l.Waited < 3f && Busy(l.Go)) return false;
            l.From = l.Go.transform.position;
            if (l.Deck == null && l.Move != null && IsFlyer(l.Go)) l.To.y = l.From.y;
            l.Begun = true;
            Hold(l);
            return true;
        }

        private static readonly AccessTools.FieldRef<KnockbackBehavior, bool> knocking = AccessTools.FieldRefAccess<KnockbackBehavior, bool>("knockingBack");
        private static readonly AccessTools.FieldRef<UnitDashJumpEnemy, bool> dashing = AccessTools.FieldRefAccess<UnitDashJumpEnemy, bool>("dashJumpAnimRunning");

        private static bool Busy(GameObject go) =>
            (go.GetComponent<KnockbackBehavior>() is { } kb && knocking(kb))
            || (go.GetComponent<JumpBehaviour>() is { } jump && jump.IsJumping)
            || (go.GetComponent<UnitDashJumpEnemy>() is { } dash && dashing(dash));

        private static void Hold(Leap l)
        {
            flying.Add(l.Go.GetInstanceID());
            foreach (int a in l.Attacks) held.Add(a);
            l.RvoWasOn = l.Rvo != null && l.Rvo.enabled;
            if (l.RvoWasOn) l.Rvo.enabled = false;   // or walkers would step round a unit that's over their heads
        }

        private static void Release(Leap l)
        {
            if (!l.Begun) return;
            foreach (int a in l.Attacks) held.Remove(a);
            if (l.Go is null) return;
            flying.Remove(l.Go.GetInstanceID());
            if (l.Go == null) return;
            bool alive = l.Go.GetComponent<Hp>() is not { } hp || hp.HpValue > 0f;
            if (l.Rvo != null && (alive || l.King != null)) l.Rvo.enabled = l.RvoWasOn || l.Move != null;
            if (l.King != null && l.King.GetComponent<CharacterController>() is { } cc) cc.enabled = true;
        }

        private static void Land(Leap l)
        {
            Release(l);
            if (l.Deck == null) l.To = Ground(l, l.To);   // something may stand there by now
            l.Go.transform.position = l.To;
            Settle(l);
            if (!l.Entity.Alive) return;
            var w = LogicWorld.Current;
            if (w == null) return;
            w.Raise("land", l.Entity, null, Flat(l.From, l.To), l.To.ToVec(), null, (l.Context?.Depth ?? 0) + 1);
            if (l.Run != null) w.Defer(l.Run, l.Context);
        }

        /// <summary>Back to what it was doing, from where it stands now.</summary>
        private static void Settle(Leap l)
        {
            if (l.Move == null) return;
            if (l.Deck != null && Walkables.OnRidingDeck(l.Go.transform.position)) { DeckCarrier.Board(l.Move); return; }
            SteerActions.Resume(l.Go, l.Move);
            if (LogicSteeringManager.Get(l.Go) is { PathPoints: { } points, PathDone: false } st)
                st.PathIndex = LeapMath.ResumeIndex(points.Select(p => p.ToVec()).ToList(), st.PathIndex, l.Go.transform.position.ToVec());
        }

        // ------------------------------------------------------------------ where it lands

        private static bool IsFlyer(GameObject go) => go.GetComponent<TaggedObject>()?.Tags.Contains(TagManager.ETag.Flying) ?? false;

        private static Vector3 Ground(Leap l, Vector3 at)
        {
            var mask = l.Move != null && l.Go.GetComponent<Seeker>() is { } seeker ? seeker.graphMask : BodyNav.GroundMask();
            var hit = BodyNav.NearestFree(BodyNav.OnGround(at), mask);
            if (hit.node == null) return at;
            return l.Move != null && IsFlyer(l.Go) ? new Vector3(hit.position.x, l.Go.transform.position.y, hit.position.z) : hit.position;
        }

        /// <summary>The ground a unit in the air is put on by the game's own savestate (the leap itself is in ours).</summary>
        public static Vector3? GroundBelow(GameObject go)
        {
            if (!Flying(go)) return null;
            var l = leaps.FirstOrDefault(x => x.Go == go);
            return l == null ? null : Ground(l, new Vector3(go.transform.position.x, 0f, go.transform.position.z));
        }

        private static double Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // ------------------------------------------------------------------ savestates

        private static JArray Json(Vector3 v) => new(v.x, v.y, v.z);
        private static Vector3 Point(JToken t) => new((float)t[0], (float)t[1], (float)t[2]);

        public static JToken Capture(LogicWorld world)
        {
            var arr = new JArray();
            foreach (var l in leaps)
            {
                if (l.Go == null) continue;
                var o = new JObject
                {
                    ["id"] = l.Entity.Id, ["to"] = Json(l.To), ["height"] = l.Height, ["seconds"] = l.Seconds,
                };
                if (l.Begun) { o["from"] = Json(l.From); o["t"] = l.T; }
                if (l.Then is { Count: > 0 }) o["then"] = l.Then.DeepClone();
                var c = l.Context;
                if (c != null)
                {
                    o["self"] = c.Self?.Id;
                    o["other"] = c.Other?.Id;
                    o["it"] = c.It?.Id;
                    if (c.Event != null) o["event"] = new JObject { ["name"] = c.Event.Name, ["value"] = c.Event.Value, ["text"] = c.Event.Text };
                }
                arr.Add(o);
            }
            return arr.Count > 0 ? arr : null;
        }

        public static void Restore(LogicWorld world, JToken state)
        {
            Clear();
            if (state is not JArray arr) return;
            foreach (var o in arr.OfType<JObject>())
            {
                var e = LogicGameWorld.FindSaved(world, (string)o["id"]);
                var go = e?.Go();
                if (go == null || !e.Alive) continue;
                var self = LogicGameWorld.FindSaved(world, (string)o["self"]) ?? e;
                var ev = o["event"] as JObject;
                var l = new Leap
                {
                    Entity = e, To = Point(o["to"]), Height = (float)o["height"], Seconds = (float)o["seconds"],
                    Then = o["then"] as JArray,
                    Context = new LogicContext
                    {
                        World = world, Self = self, Subject = self, Other = LogicGameWorld.FindSaved(world, (string)o["other"]), It = LogicGameWorld.FindSaved(world, (string)o["it"]) ?? e, RuleLabel = "leap.then",
                        Event = new LogicEvent { Name = (string)ev?["name"], Value = (double?)ev?["value"] ?? 0, Text = (string)ev?["text"], Subject = self },
                    },
                };
                if (l.Then != null) l.Run = SteerExpr.Actions(l.Then, "leap.then");
                Start(l, go);
                if (o["from"] == null) continue;
                if (l.Deck == null) l.To = Point(o["to"]);
                l.From = Point(o["from"]);
                l.T = (float)o["t"];
                l.Begun = true;
                Hold(l);
                go.transform.position = LeapMath.At(l.From.ToVec(), l.To.ToVec(), l.Height, l.T).ToVector3();
            }
        }

        public static string Status() => leaps.Count == 0 ? "nobody is leaping" : string.Join("\n", leaps.Select(l =>
            $"{l.Entity.Id} {(l.Begun ? $"{l.T:P0}" : "waiting")} at {(l.Go != null ? l.Go.transform.position.ToString("F1") : "-")} from {l.From:F1} to {l.To:F1} height {l.Height:0.#} seconds {l.Seconds:0.##} hold attacks {l.Attacks.Count}"));

        // ------------------------------------------------------------------ the king's fields (LogicSteeringManager.KingLeap)

        internal static readonly AccessTools.FieldRef<PlayerMovement, Vector3> kingVelocity = AccessTools.FieldRefAccess<PlayerMovement, Vector3>("velocity");
        internal static readonly AccessTools.FieldRef<PlayerMovement, float> kingFall = AccessTools.FieldRefAccess<PlayerMovement, float>("yVelocity");
    }
}
