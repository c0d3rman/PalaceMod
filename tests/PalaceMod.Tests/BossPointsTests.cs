using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Bosses;

namespace PalaceMod.Tests
{
    /// <summary>Where a boss borrowed from Craaghelm jumps, lands and walks on another map.</summary>
    public static class BossPointsTests
    {
        private static readonly Spot castle = new(10, 0, -5);

        private static List<Spot> Field(float half, float cell = 5)
        {
            var ground = new List<Spot>();
            for (float x = -half; x <= half; x += cell)
                for (float z = -half; z <= half; z += cell) ground.Add(new Spot(castle.X + x, 0, castle.Z + z));
            return ground;
        }

        public static void RingKeepsItsDistanceFromTheCastle()
        {
            var ring = BossPoints.Ring(Field(120), castle);
            Assert.True(ring.Count > 0 && ring.All(s => s.Flat(castle) is >= BossPoints.Near and <= BossPoints.Far), "35-80 m out");
            var small = BossPoints.Ring(Field(20), castle);
            Assert.True(small.Count > 0 && small.All(s => s.Flat(castle) >= 10f), "a small field still has a ring");
            Assert.True(BossPoints.Ring([], castle).Count == 0, "no ground, no ring");
        }

        public static void SpreadPicksAreFarApart()
        {
            var start = new Spot(80, 0, -5);
            var picks = BossPoints.Spread(BossPoints.Ring(Field(120), castle), start, 4);
            Assert.True(picks.Count == 4, "as many as asked");
            for (int i = 0; i < picks.Count; i++)
            {
                Assert.True(picks[i].Flat(start) > 40, "away from where the boss is");
                for (int k = 0; k < i; k++) Assert.True(picks[i].Flat(picks[k]) > 40, "and from each other");
            }
            var few = BossPoints.Spread([castle], start, 3);
            Assert.True(few.Count == 3 && few.All(s => s.Flat(castle) < 0.01f), "repeats when there are too few");
            Assert.True(BossPoints.Spread([], start, 2).All(s => s.Flat(start) < 0.01f), "no ground: stays put");
        }

        public static void SpiralCirclesInOnTheCastle()
        {
            var start = new Spot(castle.X + 80, 0, castle.Z);
            var way = BossPoints.Spiral(Field(120), castle, start, 5);
            Assert.True(way.Count >= 3, "a few steps");
            for (int i = 1; i < way.Count; i++) Assert.True(way[i].Flat(castle) < way[i - 1].Flat(castle) + 5f, "each closer in");
            Assert.True(way[^1].Flat(castle) < 40f, "ends near the castle");
        }
    }
}
