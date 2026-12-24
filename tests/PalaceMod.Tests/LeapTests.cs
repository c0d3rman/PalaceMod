using System.Collections.Generic;
using PalaceMod.Builder.Logic;

namespace PalaceMod.Tests
{
    /// <summary>The `leap` action's arc and where a path walker goes on after landing (Runtime/LeapMath.cs).</summary>
    public static class LeapTests
    {
        public static void ArcStartsPeaksAndEndsWhereItShould()
        {
            Vec a = new(0, 1, 0), b = new(10, 3, 20);
            Assert.Equal(a, LeapMath.At(a, b, 6, 0), "take-off");
            Assert.Equal(b, LeapMath.At(a, b, 6, 1), "landing");
            Assert.Equal(new Vec(5, 8, 10), LeapMath.At(a, b, 6, 0.5f), "the peak is `height` above the middle of the line");
            Assert.Equal(b, LeapMath.At(a, b, 6, 3), "never past the end");
        }

        public static void PathGoesOnAheadNeverBack()
        {
            var path = new List<Vec> { new(0, 0, 0), new(10, 0, 0), new(20, 0, 0), new(30, 0, 0) };
            Assert.Equal(3, LeapMath.ResumeIndex(path, 1, new Vec(26, 0, 1)), "a leap ahead skips the waypoints it passed");
            Assert.Equal(2, LeapMath.ResumeIndex(path, 2, new Vec(1, 0, 0)), "a leap back doesn't undo reached waypoints");
            Assert.Equal(1, LeapMath.ResumeIndex(path, 1, new Vec(5, 0, 3)), "beside its stretch: the same waypoint");
            Assert.Equal(3, LeapMath.ResumeIndex(path, 3, new Vec(0, 0, 0)), "already on the last stretch");
        }
    }
}
