using System;
using System.Linq;

/*
    The validator's checks of `mover.docks` (docs/builder-primitives.md, section 3). agent-kit/palace_logic.py has the
    same checks with the same messages (check_docks).
*/
namespace PalaceMod.Builder.Model.Logic
{
    internal static class DockCheck
    {
        /// <summary><paramref name="p"/> is the mover's path ("....mover").</summary>
        public static void Run(MoverDef mv, bool walkable, string p, Action<string, string> error, Action<string, string> warn)
        {
            if (mv.Docks == null)
            {
                if (mv.At != null) warn(p + ".at", "only does something with \"docks\"");
                if (mv.Riders != null) warn(p + ".riders", "only does something with \"docks\"");
                if (mv.Barriers != null) warn(p + ".barriers", "only does something with \"docks\"");
                return;
            }
            if (mv.Docks.Count == 0) error(p + ".docks", "needs at least one dock");
            if (mv.Path != null || mv.Spin != null || mv.Swing != null || mv.Pose != null || mv.Poses != null)
                error(p + ".docks", "a mover with docks can't also have path, spin, swing or pose");
            if (!walkable) warn(p + ".docks", "the body isn't walkable, so nothing can stand on it: set body.walkable");
            foreach (var kv in mv.Docks)
            {
                string dp = $"{p}.docks.{kv.Key}";
                if (string.IsNullOrWhiteSpace(kv.Key)) error(dp, "a dock needs a name");
                if (LogicSchema.Inputs.Values.Any(x => x.Contains(kv.Key))) error(dp, $"\"{kv.Key}\" is a built-in input; name the dock something else");
                var d = kv.Value;
                if (d == null) continue;
                if (d.Offset != null && d.Offset.Length != 3) error(dp + ".offset", "must be [x, y, z]");
                if (d.Pos != null && d.Pos.Length is not (2 or 3)) error(dp + ".pos", "must be [x, z] or [x, y, z]");
                if (d.Offset != null && d.Pos != null) warn(dp, "give offset or pos, not both (offset is ignored)");
            }
            if (mv.At != null && mv.Docks.Count > 0 && !mv.Docks.ContainsKey(mv.At))
                error(p + ".at", $"no dock \"{mv.At}\" (docks: {string.Join(", ", mv.Docks.Keys)})");
        }
    }
}
