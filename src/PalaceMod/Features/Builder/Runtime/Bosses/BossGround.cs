using System.Collections.Generic;
using System.Linq;
using Pathfinding;
using PalaceMod.Builder.Level;
using UnityEngine;

namespace PalaceMod.Builder.Bosses
{
    /// <summary>The ground a boss can stand on in the loaded level: spots on its own pathfinding graph, joined to where
    /// it appears, with room around them and no building on top.</summary>
    internal static class BossGround
    {
        private const float MinStep = 5f, BuildingRoom = 7f;

        public static Spot ToSpot(this Vector3 v) => new(v.x, v.y, v.z);
        public static Vector3 ToVector(this Spot s) => new(s.X, s.Y, s.Z);

        public static Vector3 Castle(GameObject boss) =>
            CastleCenter.instance != null ? CastleCenter.instance.transform.position : PathCheck.Castle(boss.scene) ?? Vector3.zero;

        /// <summary>The nearest point the boss can stand on, as its movement script finds it.</summary>
        public static Vector3 Snap(GameObject boss, Vector3 p)
        {
            var mover = boss.GetComponent<PathfindMovementEnemy>();
            if (mover == null || AstarPath.active == null) return p;
            var at = mover.GetNearestGroundPosition(p);
            return float.IsInfinity(at.x) || float.IsNaN(at.x) ? p : at;
        }

        public static List<Spot> Find(GameObject boss)
        {
            var found = new List<Spot>();
            var astar = AstarPath.active;
            var seeker = boss.GetComponent<Seeker>();
            if (astar == null || seeker == null) return found;
            var walk = NearestNodeConstraint.Walkable;
            walk.graphMask = seeker.graphMask;
            var home = astar.GetNearest(boss.transform.position, walk);
            if (home.node == null || !(AstarData.GetGraph(home.node) is NavmeshBase graph)) return found;
            var box = graph.bounds;
            walk.distanceMetric = DistanceMetric.ClosestAsSeenFromAbove();

            float step = Mathf.Max(MinStep, Mathf.Max(box.size.x, box.size.z) / 40f);
            int nx = Mathf.CeilToInt(box.size.x / step), nz = Mathf.CeilToInt(box.size.z / step);
            var grid = new Vector3?[nx, nz];
            float y = Castle(boss).y;
            for (int x = 0; x < nx; x++)
                for (int z = 0; z < nz; z++)
                {
                    var p = new Vector3(box.min.x + (x + 0.5f) * step, y, box.min.z + (z + 0.5f) * step);
                    var hit = astar.GetNearest(p, walk);
                    if (hit.node == null || hit.node.Area != home.node.Area) continue;
                    var off = hit.position - p;
                    if (off.x * off.x + off.z * off.z < 0.25f) grid[x, z] = hit.position;
                }

            var buildings = new List<TaggedObject>();
            TagManager.instance?.FindAllTaggedObjectsWithTags(buildings, [TagManager.ETag.PlayerOwned, TagManager.ETag.Building], []);
            var open = new List<Spot>();
            for (int x = 0; x < nx; x++)
                for (int z = 0; z < nz; z++)
                {
                    if (!(grid[x, z] is Vector3 p)) continue;
                    found.Add(p.ToSpot());
                    if (x == 0 || z == 0 || x == nx - 1 || z == nz - 1 || grid[x - 1, z] == null || grid[x + 1, z] == null || grid[x, z - 1] == null || grid[x, z + 1] == null) continue;
                    if (buildings.Any(b => b != null && Flat(b.transform.position, p) < BuildingRoom)) continue;
                    open.Add(p.ToSpot());
                }
            return open.Count >= 4 ? open : found;
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
