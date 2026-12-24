using System;
using System.Collections.Generic;
using System.Linq;

/*
    The `camera` action's pure part (docs/builder-primitives.md, section 8): which cue shows, how far its move is, and
    what a skip does. The game side (Logic/Bodies/World/CameraCues.cs) turns that into a camera position every frame.
*/
namespace PalaceMod.Builder.Logic
{
    public sealed class CameraCue
    {
        public Vec At;
        /// <summary>The entity it follows while that lives (null: it stays at <see cref="At"/>).</summary>
        public LogicEntity On;
        public float Zoom = 1.4f, Seconds = 3f, In = 0.6f, Out = 0.6f;
        public bool Freeze = true;
    }

    public enum CuePhase { Idle, In, Hold, Out }

    /// <summary>The running cue and those behind it. One goes straight to the next; only the last returns.</summary>
    public sealed class CameraCueTrack
    {
        public const int MaxQueued = 16;
        /// <summary>A skip returns at least this quickly, s.</summary>
        public const float SkipOut = 0.25f;
        /// <summary>Presses this soon after the camera leaves don't skip: the player was pressing the key already.</summary>
        public const float SkipGrace = 0.4f;

        private readonly Queue<CameraCue> waiting = new();
        private float outSeconds;

        public CuePhase Phase { get; private set; }
        public CameraCue Cue { get; private set; }
        /// <summary>Seconds into the phase, and since the camera left.</summary>
        public float Time { get; private set; }
        public float Away { get; private set; }
        public int Waiting => waiting.Count;
        public bool Freeze => Phase != CuePhase.Idle && Cue is { Freeze: true };
        public bool CanSkip => Phase is CuePhase.In or CuePhase.Hold && Away >= SkipGrace;
        private bool moved;

        /// <summary>A move began since the last call: the camera's place now is where it starts.</summary>
        public bool TakeMove()
        {
            bool m = moved;
            moved = false;
            return m;
        }

        /// <summary>How far the move is, 0..1, eased like the game's own camera moves.</summary>
        public float Ease
        {
            get
            {
                float len = Phase == CuePhase.In ? Cue.In : Phase == CuePhase.Out ? outSeconds : 0f;
                float t = len <= 0f ? 1f : Math.Min(1f, Time / len);
                return t * t * (3f - 2f * t);
            }
        }

        /// <summary>False when too many wait already (the cue is dropped).</summary>
        public bool Add(CameraCue cue)
        {
            if (waiting.Count >= MaxQueued) return false;
            waiting.Enqueue(cue);
            return true;
        }

        public void Step(float dt)
        {
            if (Phase == CuePhase.Idle)
            {
                if (waiting.Count == 0) return;
                Away = 0f;
                Next();
                return;
            }
            Time += dt;
            Away += dt;
            // A cue that comes while the camera returns turns it round.
            if (Phase == CuePhase.Out && waiting.Count > 0) { Next(); return; }
            if (Phase == CuePhase.In && Time >= Cue.In) { Phase = CuePhase.Hold; Time -= Cue.In; }
            if (Phase == CuePhase.Hold && Time >= Cue.Seconds)
            {
                if (waiting.Count > 0) Next();
                else Return(Cue.Out);
            }
            else if (Phase == CuePhase.Out && Time >= outSeconds) Clear();
        }

        /// <summary>End the cue and everything waiting behind it. False when there's nothing to skip.</summary>
        public bool Skip()
        {
            if (Phase is not (CuePhase.In or CuePhase.Hold)) return false;
            waiting.Clear();
            Return(Math.Min(Cue.Out, SkipOut));
            return true;
        }

        public void Clear()
        {
            waiting.Clear();
            Phase = CuePhase.Idle;
            Cue = null;
            Time = 0f;
        }

        /// <summary>What a savestate keeps: the running cue with the hold it has left, and those behind it.</summary>
        public List<CameraCue> Left()
        {
            var list = new List<CameraCue>();
            if (Phase is CuePhase.In or CuePhase.Hold)
                list.Add(new CameraCue
                {
                    At = Cue.At, On = Cue.On, Zoom = Cue.Zoom, In = Cue.In, Out = Cue.Out, Freeze = Cue.Freeze,
                    Seconds = Phase == CuePhase.Hold ? Math.Max(0f, Cue.Seconds - Time) : Cue.Seconds,
                });
            return list.Concat(waiting).ToList();
        }

        private void Next()
        {
            Cue = waiting.Dequeue();
            Phase = CuePhase.In;
            Time = 0f;
            moved = true;
        }

        private void Return(float seconds)
        {
            Phase = CuePhase.Out;
            Time = 0f;
            outSeconds = seconds;
            moved = true;
        }
    }
}
