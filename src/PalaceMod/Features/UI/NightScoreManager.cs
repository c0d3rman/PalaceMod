using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;

namespace PalaceMod
{
    /// <summary>Keeps the night's score from being lost to a building the game's scoring can't read. At dawn the game
    /// looks each building's interactor up through its parent; a custom level's prop tagged Building stands on its own,
    /// without one, which threw before anything was added to the score. Such props are no buildings of the kingdom, so
    /// they don't count towards the protection bonus either.</summary>
    public class NightScoreManager : BaseManager
    {
        /// <summary>The buildings the protection bonus counts.</summary>
        public static void FindScored(TagManager tags, List<TaggedObject> found, List<TagManager.ETag> must, List<TagManager.ETag> mayNot)
        {
            tags.FindAllTaggedObjectsWithTags(found, must, mayNot);
            found.RemoveAll(b => b == null || b.transform.parent == null);
        }

        [HarmonyPatch(typeof(ScoreManager), nameof(ScoreManager.CalculateEndOfNightScore))]
        private static class EndOfNight_Patch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
            {
                var find = AccessTools.Method(typeof(TagManager), nameof(TagManager.FindAllTaggedObjectsWithTags));
                var list = code.ToList();
                int at = list.FindIndex(c => c.Calls(find));
                if (at < 0) Log.For<NightScoreManager>().Warn("The game's night scoring changed: a prop tagged Building can cost the night's score again");
                else (list[at].opcode, list[at].operand) = (OpCodes.Call, AccessTools.Method(typeof(NightScoreManager), nameof(FindScored)));
                return list;
            }
        }
    }
}
