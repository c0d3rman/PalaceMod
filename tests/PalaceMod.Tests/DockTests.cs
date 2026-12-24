using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Model.Logic;

namespace PalaceMod.Tests
{
    /// <summary>Docked movers: glide timing, footprints, covered docks, waiting rings.</summary>
    internal static class DockTests
    {
        private static void Near(double want, double got, string what)
        {
            if (Math.Abs(want - got) > 1e-6) throw new Exception($"{what}: wanted {want}, got {got}");
        }

        private static List<P2> Box(double x, double z, double w, double d, double yaw = 0) => DockMath.Footprint(x, z, w, d, yaw);

        public static void GlideTakesTheLongerOfTravelAndTurn()
        {
            Near(5, DockMath.Duration(20, 0, 4, 60), "travel");
            Near(3, DockMath.Duration(4, -180, 4, 60), "turn");
            Near(0, DockMath.Duration(0, 0, 4, 60), "nowhere to go");
        }

        public static void GlideStartsAndStopsSoftly()
        {
            Near(0, DockMath.Ease(-1), "before"); Near(1, DockMath.Ease(2), "after"); Near(0.5, DockMath.Ease(0.5), "halfway");
            Assert.True(DockMath.Ease(0.1) < 0.05, "a slow start");
        }

        public static void FootprintTurnsClockwiseLikeTheGame()
        {
            // A 2 x 10 deck turned a quarter lies along x.
            var p = Box(5, 5, 2, 10, 90);
            Near(10, p.Max(c => c.X), "east end"); Near(6, p.Max(c => c.Z), "north side");
            Near(20, DockMath.Area(p), "area");
        }

        public static void AFreeDockIsHiddenWhole()
        {
            var left = DockMath.SubtractAll(Box(0, 0, 4, 10), [Box(20, 0, 4, 10)]);
            Assert.Equal(1, left.Count, "one piece");
            Near(40, left.Sum(DockMath.Area), "all of it");
        }

        public static void ACoveredDockHidesNothing() =>
            Assert.Equal(0, DockMath.SubtractAll(Box(3, 3, 4, 10, 30), [Box(3, 3, 4, 10, 30)]).Count, "the deck there covers it");

        public static void ATurnedBridgeKeepsTheMiddleItCovers()
        {
            // A swing bridge: the two docks share the pivot, the other one hides only its two arms.
            var left = DockMath.SubtractAll(Box(0, 0, 4, 12), [Box(0, 0, 4, 12, 90)]);
            Near(32, left.Sum(DockMath.Area), "two 4 x 4 arms");
            foreach (var piece in left) Near(0, DockMath.Overlap(piece, Box(0, 0, 4, 12, 90)), "nothing under the deck");
        }

        public static void WaitingDecksInARingAreFound()
        {
            var next = new Dictionary<string, string> { ["a"] = "b", ["b"] = "c", ["c"] = "a", ["d"] = "a", ["e"] = "f" };
            Assert.Equal("a,b,c", string.Join(",", DockMath.Ring("a", k => next.GetValueOrDefault(k))), "ring");
            Assert.True(DockMath.Ring("d", k => next.GetValueOrDefault(k)) == null, "d waits for the ring but isn't in it");
            Assert.True(DockMath.Ring("e", k => next.GetValueOrDefault(k)) == null, "a chain that ends");
        }

        private static List<string> Check(MoverDef mv, bool walkable = true)
        {
            var list = new List<string>();
            DockCheck.Run(mv, walkable, "m", (p, m) => list.Add("E " + p), (p, m) => list.Add("W " + p));
            return list;
        }

        public static void ValidatorKnowsDocks()
        {
            var good = new MoverDef { At = "north", Docks = new() { ["north"] = new DockDef { Pos = [1, 2] }, ["sunk"] = new DockDef { Offset = [0, -9, 0] } } };
            Assert.Equal("", string.Join("; ", Check(good)), "a good one");
            Assert.Equal("W m.docks", string.Join("; ", Check(good, walkable: false)), "not walkable");
            var bad = new MoverDef { At = "east", Spin = 3, Docks = new() { ["stop"] = new DockDef { Pos = [1] }, ["b"] = new DockDef { Offset = [1, 2] } } };
            Assert.Equal("E m.docks; E m.docks.stop; E m.docks.stop.pos; E m.docks.b.offset; E m.at", string.Join("; ", Check(bad)), "a bad one");
            Assert.Equal("W m.at; W m.riders", string.Join("; ", Check(new MoverDef { At = "x", Riders = "carry" })), "without docks");
        }
    }
}
