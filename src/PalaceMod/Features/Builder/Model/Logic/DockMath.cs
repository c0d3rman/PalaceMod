using System;
using System.Collections.Generic;

/*
    The geometry and ordering of docked movers (`mover.docks`; docs/builder-primitives.md, section 3), without Unity so
    the tests and the Studio's preview use the same code as the game: how long a glide takes and how it eases, a deck's
    footprint at a dock, what is left of an empty dock's footprint where another deck covers part of it, and which
    decks wait for each other's docks in a ring (they go together, or none ever would).
*/
namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>A point on the ground (x, z).</summary>
    public readonly struct P2(double x, double z)
    {
        public readonly double X = x, Z = z;
        public override string ToString() => $"({X:0.##}, {Z:0.##})";
    }

    public static class DockMath
    {
        public const double DefaultSpeed = 4, DefaultTurnSpeed = 60;

        /// <summary>Seconds a glide takes: the longer of its travel and its turn.</summary>
        public static double Duration(double metres, double degrees, double speed, double turnSpeed)
        {
            double t = speed > 0 ? metres / speed : 0;
            double r = turnSpeed > 0 ? Math.Abs(degrees) / turnSpeed : 0;
            return Math.Max(t, r);
        }

        /// <summary>Progress 0..1 with a soft start and stop.</summary>
        public static double Ease(double t)
        {
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            return t * t * (3 - 2 * t);
        }

        /// <summary>The corners of a box (w along x, d along z at yaw 0) round (x, z), turned by yaw degrees clockwise.</summary>
        public static List<P2> Footprint(double x, double z, double w, double d, double yaw)
        {
            double a = yaw * Math.PI / 180, s = Math.Sin(a), c = Math.Cos(a);
            var list = new List<P2>(4);
            foreach (var (lx, lz) in new[] { (-w / 2, -d / 2), (-w / 2, d / 2), (w / 2, d / 2), (w / 2, -d / 2) })
                list.Add(new P2(x + lx * c + lz * s, z - lx * s + lz * c));
            return list;
        }

        public static double Area(IReadOnlyList<P2> poly)
        {
            double sum = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                sum += p.X * q.Z - q.X * p.Z;
            }
            return Math.Abs(sum) / 2;
        }

        /// <summary>The convex pieces of <paramref name="a"/> outside <paramref name="b"/> (both convex). Slivers under
        /// <paramref name="min"/> square metres are dropped.</summary>
        public static List<List<P2>> Subtract(IReadOnlyList<P2> a, IReadOnlyList<P2> b, double min = 0.01)
        {
            var pieces = new List<List<P2>>();
            if (Overlap(a, b) < min) { pieces.Add([.. a]); return pieces; }
            var rest = new List<P2>(a);
            for (int i = 0; i < b.Count && rest.Count >= 3; i++)
            {
                Split(rest, b, i, out var inside, out var outside);
                if (outside.Count >= 3 && Area(outside) >= min) pieces.Add(outside);
                rest = inside;
            }
            return pieces;
        }

        /// <summary>What is left of <paramref name="a"/> outside every one of <paramref name="covers"/>.</summary>
        public static List<List<P2>> SubtractAll(IReadOnlyList<P2> a, IEnumerable<IReadOnlyList<P2>> covers)
        {
            var pieces = new List<List<P2>> { new(a) };
            foreach (var b in covers)
            {
                var next = new List<List<P2>>();
                foreach (var p in pieces) next.AddRange(Subtract(p, b));
                pieces = next;
            }
            return pieces;
        }

        /// <summary>Square metres two convex shapes share.</summary>
        public static double Overlap(IReadOnlyList<P2> a, IReadOnlyList<P2> b)
        {
            var rest = new List<P2>(a);
            for (int i = 0; i < b.Count; i++)
            {
                Split(rest, b, i, out rest, out _);
                if (rest.Count < 3) return 0;
            }
            return Area(rest);
        }

        private static void Split(List<P2> poly, IReadOnlyList<P2> b, int edge, out List<P2> inside, out List<P2> outside)
        {
            var p0 = b[edge]; var p1 = b[(edge + 1) % b.Count];
            // The side the rest of b is on counts as inside, whichever way it winds.
            double cx = 0, cz = 0;
            foreach (var p in b) { cx += p.X / b.Count; cz += p.Z / b.Count; }
            double Side(P2 p) => (p1.X - p0.X) * (p.Z - p0.Z) - (p1.Z - p0.Z) * (p.X - p0.X);
            double sign = Side(new P2(cx, cz)) >= 0 ? 1 : -1;
            inside = []; outside = [];
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                double fp = Side(p) * sign, fq = Side(q) * sign;
                if (fp >= 0) inside.Add(p);
                if (fp <= 0) outside.Add(p);
                if (fp > 0 && fq < 0 || fp < 0 && fq > 0)
                {
                    double t = fp / (fp - fq);
                    var x = new P2(p.X + (q.X - p.X) * t, p.Z + (q.Z - p.Z) * t);
                    inside.Add(x);
                    outside.Add(x);
                }
            }
        }

        /// <summary>Following who blocks whom from <paramref name="start"/>: the ring that leads back to it (start
        /// first), or null when the chain ends or runs into a ring start isn't part of.</summary>
        public static List<T> Ring<T>(T start, Func<T, T> blockedBy) where T : class
        {
            var ring = new List<T>();
            for (var at = start; at != null; at = blockedBy(at))
            {
                if (ring.Count > 0 && ReferenceEquals(at, start)) return ring;
                if (ring.Contains(at)) return null;
                ring.Add(at);
            }
            return null;
        }
    }
}
