using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Pathfinding;

/*
    Leaving a level stops the A* path threads, and A* gives each 200 ms to end before it logs "Could not terminate
    pathfinding thread" and aborts it. The threads are idle by then, but one that ends while an incremental garbage
    collection is unfinished has to finish that collection first, which takes 100 to 300 ms on a full heap. The game does
    this without the mod too; the mod's larger heap makes it more likely. So wait longer: a thread that ends normally
    still takes under a millisecond.
*/
namespace PalaceMod
{
    public class PathThreadShutdownManager : BaseManager
    {
        private const int GameWaitMs = 200;
        private const int WaitMs = 5000;

        [HarmonyPatch(typeof(PathProcessor), nameof(PathProcessor.StopThreads))]
        private static class StopThreads_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                bool found = false;
                foreach (var code in instructions)
                {
                    if (code.LoadsConstant(GameWaitMs))
                    {
                        found = true;
                        yield return new CodeInstruction(OpCodes.Ldc_I4, WaitMs) { labels = code.labels, blocks = code.blocks };
                    }
                    else yield return code;
                }
                if (!found) Log.For<PathThreadShutdownManager>().Warn("PathProcessor.StopThreads no longer waits 200 ms; its wait is unchanged");
            }
        }
    }
}
