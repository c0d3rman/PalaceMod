using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using Object = UnityEngine.Object;

/*
    Where can the king get to on foot right now? Walks an invisible copy of his CharacterController over a grid from
    where he stands (step, then fall), so cliffs, water, walls, gates and unbuilt bridges count exactly as they do for
    him. Doors (mine shafts, tunnels, teleporters) join the search once the walk gets close enough to use one: it then
    goes on from the door's exits too.

    The search is aimed: it always goes on from the spot nearest the aimed-at point, so a reachable point is found
    after walking little more than the way there. Only finding out that a point can't be reached takes the whole map
    (about 2 s of work on Uferwind), so Step runs for a time budget and what was walked is kept for the next aim. That
    is only right while the world stands still: drop the search when the game resumes.
*/
namespace PalaceMod
{
    internal sealed class WalkSearch : IDisposable
    {
        /// <summary>A way through: whoever gets within Radius of At (moving along Into, unless zero) can come out at Exits.</summary>
        internal sealed class Door
        {
            public string Name;
            public Vector3 At, Into;
            public float Radius;
            public List<Vector3> Exits = [];
            public bool Used;
        }

        internal enum Answer { Searching, Reachable, Unreachable }

        private const float Cell = 1.5f;
        private const float Exact = Cell * 0.75f;   // a grid spot this near the aim: the rest is walked straight
        private const int SettleSteps = 60;         // spots to go on with once near the aim, to get nearer still
        private static readonly Vector3[] Directions = MakeDirections();

        private readonly GameObject body;
        private readonly CharacterController controller;
        private readonly float yFall;
        private readonly Func<Vector3, bool> onMap;
        private readonly List<Door> doors;
        private readonly Dictionary<(int, int, int), Vector3> spots = [];
        private readonly List<Vector3> frontier = [];

        private Func<float, Vector3> aim;           // the aimed-at point at a given height
        private float snap;
        private Vector3 best;
        private float bestDistance = float.MaxValue;
        private int settling;

        public int Spots => spots.Count;
        public IEnumerable<Vector3> AllSpots => spots.Values;
        public bool Exhausted => frontier.Count == 0;

        /// <param name="onMap">Spots for which this is false aren't walked on from.</param>
        public WalkSearch(PlayerMovement king, Func<Vector3, bool> onMap, List<Door> doors)
        {
            this.onMap = onMap;
            this.doors = doors;
            yFall = king.yFallThroughMapDetection;
            var original = king.GetComponent<CharacterController>();
            body = new GameObject("PalaceMod Walk Search") { layer = king.gameObject.layer, hideFlags = HideFlags.DontSave };
            body.transform.position = king.transform.position;
            body.transform.localScale = king.transform.lossyScale;
            controller = body.AddComponent<CharacterController>();
            controller.radius = original.radius;
            controller.height = original.height;
            controller.center = original.center;
            controller.slopeLimit = original.slopeLimit;
            controller.stepOffset = original.stepOffset;
            controller.skinWidth = original.skinWidth;
            controller.minMoveDistance = original.minMoveDistance;
            controller.detectCollisions = false; // nothing in the game may notice it
            foreach (var own in king.GetComponentsInChildren<Collider>(true)) Physics.IgnoreCollision(controller, own);
            Enter(king.transform.position);
        }

        public void Dispose()
        {
            if (body == null) return;
            controller.enabled = false;
            Object.Destroy(body);
        }

        /// <param name="aim">The point to get to, at a given height.</param>
        /// <param name="snap">How far from it the king may end up (flat).</param>
        public void Aim(Func<float, Vector3> aim, float snap)
        {
            this.aim = aim;
            this.snap = snap;
            bestDistance = float.MaxValue;
            settling = 0;
            foreach (var spot in spots.Values) Consider(spot);
        }

        public Answer State =>
            aim == null ? Answer.Searching
            : bestDistance <= Exact || (bestDistance <= snap && (settling >= SettleSteps || Exhausted)) ? Answer.Reachable
            : Exhausted ? Answer.Unreachable : Answer.Searching;

        /// <summary>Goes on searching for up to <paramref name="milliseconds"/>, or until the aim's answer is known.</summary>
        public Answer Step(float milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (State == Answer.Searching && clock.Elapsed.TotalMilliseconds < milliseconds) Expand();
            return State;
        }

        /// <summary>Walks everything there is.</summary>
        public void Finish()
        {
            while (!Exhausted) Expand();
        }

        /// <summary>Where the king ends up for a reachable aim: as near to it as walking straight on from the nearest spot gets him.</summary>
        public Vector3 Landing()
        {
            var end = WalkTo(best, aim(best.y));
            return Settled(end) && Distance(end) < bestDistance ? end : best;
        }

        // ---- Walking ----------------------------------------------------------------------------------------------

        private void Expand()
        {
            int next = 0;
            float nearest = float.MaxValue;
            for (int i = 0; aim != null && i < frontier.Count; i++)
            {
                float d = Distance(frontier[i]);
                if (d < nearest) { nearest = d; next = i; }
            }
            var from = frontier[next];
            frontier[next] = frontier[^1];
            frontier.RemoveAt(frontier.Count - 1);
            if (bestDistance <= snap) settling++;

            foreach (var direction in Directions)
            {
                var to = Walk(from, direction * Cell);
                if (Flat(to - from) < Cell * 0.3f) continue; // walked into something
                Add(to);
            }
        }

        private void Add(Vector3 at)
        {
            if (!Settled(at) || !onMap(at)) return;
            if (!spots.TryAdd((Mathf.RoundToInt(at.x / Cell), Mathf.RoundToInt(at.z / Cell), Mathf.RoundToInt(at.y / 3f)), at)) return;
            frontier.Add(at);
            Consider(at);
            foreach (var door in doors)
            {
                if (door.Used || Flat(door.At - at) > door.Radius + Cell || !Enters(door, at)) continue;
                door.Used = true;
                foreach (var exit in door.Exits) Enter(exit);
            }
        }

        private bool Enters(Door door, Vector3 from)
        {
            var at = WalkTo(from, door.At);
            return (door.At - at).magnitude < door.Radius && (door.Into == Vector3.zero || Vector3.Dot(door.At - from, door.Into) > 0f);
        }

        // The king is put here (where he starts, or by a door) and drops to the ground.
        private void Enter(Vector3 at) => Add(Walk(at, Vector3.zero));

        private void Consider(Vector3 spot)
        {
            if (aim == null) return;
            float d = Distance(spot);
            if (d >= bestDistance) return;
            bestDistance = d;
            best = spot;
        }

        private float Distance(Vector3 spot) => Flat(aim(spot.y) - spot);

        private bool landed;

        // In small steps, like real frames: one long Move can't climb ramps.
        private Vector3 Walk(Vector3 from, Vector3 delta)
        {
            Put(from);
            for (int i = 0; i < 4; i++)
            {
                controller.Move(delta * 0.25f);
                if (i < 3) controller.Move(Vector3.down);
            }
            return Fall();
        }

        private Vector3 WalkTo(Vector3 from, Vector3 to)
        {
            Put(from);
            const float step = 0.375f;
            for (int i = Mathf.CeilToInt(Flat(to - from) / step) + 4; i > 0; i--)
            {
                var way = to - body.transform.position;
                way.y = 0f;
                if (way.magnitude < 0.05f) break;
                controller.Move(Vector3.ClampMagnitude(way, step));
                controller.Move(Vector3.down);
            }
            return Fall();
        }

        private void Put(Vector3 at)
        {
            body.transform.position = at;
            Physics.SyncTransforms();
        }

        private Vector3 Fall()
        {
            landed = false;
            while (!landed && body.transform.position.y >= yFall)
                landed = (controller.Move(Vector3.down * 40f) & CollisionFlags.Below) != 0;
            return body.transform.position;
        }

        // The last walk ended on ground, not in a fall off the map.
        private bool Settled(Vector3 at) => landed && at.y >= yFall;

        internal static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        private static Vector3[] MakeDirections()
        {
            var result = new Vector3[8];
            for (int i = 0; i < result.Length; i++) result[i] = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
            return result;
        }
    }
}
