using HarmonyLib;

namespace PalaceMod
{
    /// <summary>Lets a thief rob a custom level's prop tagged Building. The game's coin effect looks the building's coin
    /// spawner up through its parent; a prop stands on its own, without one, which threw every frame and kept the thief
    /// from ever finishing. Without a parent there is no coin spawner either, so only the effect is left out.</summary>
    public class ThiefPropManager : BaseManager
    {
        [HarmonyPatch(typeof(ThiefFX), "PlayCoinStealFX")]
        private static class CoinSteal_Patch
        {
            private static bool Prefix(PathfindMovementThief ____pathfindMovement) =>
                ____pathfindMovement.SeekToTargetObj is { } target && target != null && target.transform.parent != null;
        }
    }
}
