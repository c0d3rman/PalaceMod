using System;
using System.Collections.Generic;
using System.Linq;

/*
    Where a borrowed boss jumps, lands and picks up its parts on a map that wasn't made for it. Game-independent
    (unit-tested in tests/PalaceMod.Tests/BossPointsTests.cs): BossGround supplies the walkable spots, this picks among
    them. Everything is measured on the ground (x, z).

    On its own map a boss's points lie well away from the castle, near the lanes, and far from each other, so that is
    what the picks aim for: a ring around the castle (Ring), and in it the spots furthest from the ones already taken.
*/
namespace PalaceMod.Builder.Bosses
{
    internal readonly struct Spot
    {
        public readonly float X, Y, Z;
        public Spot(float x, float y, float z) { X = x; Y = y; Z = z; }
        public float Flat(Spot o) => MathF.Sqrt((X - o.X) * (X - o.X) + (Z - o.Z) * (Z - o.Z));
        public override string ToString() => $"({X:0.#}, {Y:0.#}, {Z:0.#})";
    }

    internal static class BossPoints
    {
        /// <summary>The ring's outer edge at most, m from the castle: the Craaghelm bosses walk 3 m/s.</summary>
        public const float Far = 80f;
        /// <summary>The ring's inner edge at most.</summary>
        public const float Near = 35f;

        /// <summary>The spots in a ring around the castle, sized to the ground there is. All of them when it has none.</summary>
        public static List<Spot> Ring(IReadOnlyList<Spot> ground, Spot castle)
        {
            if (ground.Count == 0) return [];
            float reach = Math.Min(Far, ground.Max(s => s.Flat(castle)));
            float inner = Math.Min(Near, reach * 0.5f);
            var ring = ground.Where(s => s.Flat(castle) is var d && d >= inner && d <= reach).ToList();
            return ring.Count > 0 ? ring : ground.ToList();
        }

        /// <summary><paramref name="count"/> spots of <paramref name="from"/>, each the one furthest from
        /// <paramref name="start"/> and the spots before it. Repeats spots when there are too few.</summary>
        public static List<Spot> Spread(IReadOnlyList<Spot> from, Spot start, int count)
        {
            var picked = new List<Spot>();
            if (from.Count == 0) { for (int i = 0; i < count; i++) picked.Add(start); return picked; }
            var gap = from.Select(s => s.Flat(start)).ToArray();
            for (int i = 0; i < count; i++)
            {
                int best = 0;
                for (int k = 1; k < gap.Length; k++) if (gap[k] > gap[best]) best = k;
                if (gap[best] <= 0.01f && picked.Count > 0) { picked.Add(picked[i % picked.Count]); continue; }
                picked.Add(from[best]);
                for (int k = 0; k < gap.Length; k++) gap[k] = Math.Min(gap[k], from[k].Flat(from[best]));
            }
            return picked;
        }

        /// <summary>The spot nearest a place.</summary>
        public static Spot Nearest(IReadOnlyList<Spot> from, float x, float z, Spot fallback)
        {
            var at = new Spot(x, 0f, z);
            float best = float.MaxValue;
            foreach (var s in from)
                if (s.Flat(at) is var d && d < best) { best = d; fallback = s; }
            return fallback;
        }

        /// <summary>A way that circles in on the castle from <paramref name="start"/>: each step 70 degrees further round
        /// and closer, ending near the inner edge. Spots that would be passed anyway (close to the one before) are
        /// left out.</summary>
        public static List<Spot> Spiral(IReadOnlyList<Spot> ground, Spot castle, Spot start, int steps)
        {
            var way = new List<Spot>();
            if (ground.Count == 0) return way;
            float reach = Math.Min(Far, ground.Max(s => s.Flat(castle)));
            float outer = Math.Min(reach, Math.Max(Near, start.Flat(castle))), inner = Math.Min(30f, reach * 0.4f);
            double angle = Math.Atan2(start.Z - castle.Z, start.X - castle.X);
            var last = start;
            for (int i = 1; i <= steps; i++)
            {
                float r = outer + (inner - outer) * i / steps;
                double a = angle + i * 70.0 * Math.PI / 180.0;
                var s = Nearest(ground, castle.X + r * (float)Math.Cos(a), castle.Z + r * (float)Math.Sin(a), last);
                if (s.Flat(last) < 12f) continue;
                way.Add(s);
                last = s;
            }
            return way;
        }
    }
}
