using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace PalaceMod
{
    /// <summary>The build slots the player can have. Craaghelm's maps also hold switched-off ones, which nothing in the
    /// game lets anyone build: each Royal Forge carries a second slot from before it got its boost, and each drawbridge one
    /// from when it was a building (it now stands from the start, and the king pays to close or open it, see
    /// CutOpenPathInteractor). Those look buildable, but building one throws halfway.</summary>
    internal static class LiveSlots
    {
        public static bool IsLive(this BuildSlot slot) => slot.enabled;

        public static IEnumerable<BuildSlot> All(bool includeInactive = false) =>
            Object.FindObjectsOfType<BuildSlot>(includeInactive).Where(s => s.IsLive());
    }
}
