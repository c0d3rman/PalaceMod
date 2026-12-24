using System.Linq;
using PalaceMod.Builder.Logic;

namespace PalaceMod.Tests
{
    /// <summary>The `camera` action's order of cues, moves and skips (Runtime/CameraCueTrack.cs).</summary>
    public static class CameraCueTests
    {
        private static CameraCue Cue(float x, float seconds = 2, float move = 0.5f) => new() { At = new Vec(x, 0, 0), Seconds = seconds, In = move, Out = move };

        public static void MovesHoldsAndReturns()
        {
            var t = new CameraCueTrack();
            t.Step(0.1f);
            Assert.Equal(CuePhase.Idle, t.Phase, "nothing to show");
            t.Add(Cue(1));
            t.Step(0.1f);
            Assert.Equal(CuePhase.In, t.Phase, "leaves");
            Assert.Equal(0f, t.Ease, "from where it is");
            Assert.True(t.TakeMove() && !t.TakeMove(), "one move to start");
            t.Step(0.25f);
            Assert.Equal(0.5f, t.Ease, "half way");
            t.Step(0.25f);
            Assert.Equal(CuePhase.Hold, t.Phase, "there");
            Assert.True(t.Freeze, "the king is held");
            t.Step(2f);
            Assert.Equal(CuePhase.Out, t.Phase, "returns");
            Assert.True(t.Freeze, "still held");
            t.Step(0.6f);
            Assert.Equal(CuePhase.Idle, t.Phase, "back");
            Assert.True(!t.Freeze, "and free");
        }

        public static void QueuedCuesFollowOnAndASkipDropsThemAll()
        {
            var t = new CameraCueTrack();
            t.Add(Cue(1)); t.Add(Cue(2)); t.Add(Cue(3));
            t.Step(0); t.Step(0.5f); t.Step(2f);
            Assert.Equal(2f, t.Cue.At.X, "straight to the second");
            Assert.Equal(CuePhase.In, t.Phase, "no return between them");
            Assert.True(t.Skip(), "skipped");
            Assert.Equal(CuePhase.Out, t.Phase, "returns at once");
            Assert.Equal(0, t.Waiting, "the third is dropped");
            Assert.True(!t.Skip(), "nothing more to skip");
            t.Step(CameraCueTrack.SkipOut);
            Assert.Equal(CuePhase.Idle, t.Phase, "quickly");
        }

        public static void AKeyAlreadyBeingPressedDoesNotSkip()
        {
            var t = new CameraCueTrack();
            t.Add(Cue(1));
            t.Step(0.016f);
            t.Step(0.2f);
            Assert.True(!t.CanSkip, "too soon");
            t.Step(0.3f);
            Assert.True(t.CanSkip, "now it does");
        }

        public static void ACueDuringTheReturnTurnsTheCameraRound()
        {
            var t = new CameraCueTrack();
            t.Add(Cue(1));
            t.Step(0); t.Step(0.5f); t.Step(2f); t.Step(0.1f);
            t.Add(Cue(2));
            t.Step(0.1f);
            Assert.True(t.Phase == CuePhase.In && t.Cue.At.X == 2f, "goes to the new one");
        }

        public static void CutsAndTheQueueLimit()
        {
            var t = new CameraCueTrack();
            t.Add(Cue(1, 1, 0));
            t.Step(0.1f);
            Assert.Equal(1f, t.Ease, "a cut is there at once");
            Assert.True(Enumerable.Range(0, CameraCueTrack.MaxQueued).All(i => t.Add(Cue(i))), "16 wait");
            Assert.True(!t.Add(Cue(0)), "a 17th doesn't");
        }

        public static void ASavestateKeepsWhatIsLeft()
        {
            var t = new CameraCueTrack();
            t.Add(Cue(1)); t.Add(Cue(2));
            t.Step(0); t.Step(0.5f); t.Step(1.5f);
            var left = t.Left();
            Assert.Equal(2, left.Count, "the running one and the next");
            Assert.Equal(0.5f, left[0].Seconds, "with the hold it had left");
            t.Skip();
            Assert.Equal(0, t.Left().Count, "a returning camera is over");
        }
    }
}
