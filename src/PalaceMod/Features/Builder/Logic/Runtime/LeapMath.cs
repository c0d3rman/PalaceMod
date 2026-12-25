using System;
using System.Collections.Generic;

/*
    The `leap` action's pure part (docs/builder-primitives.md, section 4): the arc, and where a unit that walks a path
    takes it up again after it lands. The game side is Logic/Bodies/Steering/Leaps.cs.
*/
namespace PalaceMod.Builder.Logic
{
    public static class LeapMath
    {
        public const float DefaultHeight = 6f, DefaultSeconds = 1.2f, MinSeconds = 0.1f;

        /// <summary>The body's place at <paramref name="t"/> (0 = take-off, 1 = landing): straight across, with a parabola
        /// that rises <paramref name="height"/> above the line between the two ends.</summary>
        public static Vec At(Vec from, Vec to, float height, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return new Vec(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t + 4f * height * t * (1f - t), from.Z + (to.Z - from.Z) * t);
        }

        /// <summary>
        /// The waypoint a path walker heads for after landing at <paramref name="pos"/>: the end of the stretch nearest to
        /// it, from the waypoint it was heading for on. So a leap ahead doesn't walk it back to a waypoint it jumped over,
        /// and a leap back never undoes waypoints it has reached.
        /// </summary>
        public static int ResumeIndex(IReadOnlyList<Vec> points, int index, Vec pos)
        {
            if (points == null || index >= points.Count - 1 || index < 0) return index;
            int best = index;
            double bestAt = index > 0 ? SegmentDistance(points[index - 1], points[index], pos) : Vec.FlatDistance(points[0], pos);
            for (int i = index + 1; i < points.Count; i++)
            {
                double d = SegmentDistance(points[i - 1], points[i], pos);
                if (d < bestAt - 1e-4) { best = i; bestAt = d; }
            }
            return best;
        }

        private static double SegmentDistance(Vec a, Vec b, Vec p)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z, len = dx * dx + dz * dz;
            double t = len < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Z - a.Z) * dz) / len));
            double x = a.X + dx * t - p.X, z = a.Z + dz * t - p.Z;
            return Math.Sqrt(x * x + z * z);
        }
    }
}
