using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    What a build slot's levels pay and cost in level resources (docs/builder-primitives.md, section 2). The one place
    everything reads it from: the dawn payout, prices (SlotPayManager), the income breakdown and labels, the prompts.
    - `upgrades[i].income` / `.pay` of a slot edit or add: LevelOverlay hands them over with the costs (Apply).
    - Slot templates hand over a branch's income (SetBranchIncome), so a choice can pay its own.
    Nothing is counted up: income is worked out from the slot's level and branches, so undo, savestates and retry day
    need no state of their own. Income is a change per level, as the game's goldIncomeChange is.
*/
namespace PalaceMod.Builder.Logic.Bodies
{
    internal static class SlotResources
    {
        /// <summary>On the slot's object, so it goes with it. Not serialized: a copied slot starts without.</summary>
        private sealed class Levels : MonoBehaviour
        {
            [NonSerialized] public List<UpgradeEdit> Upgrades;
        }

        private static readonly ConditionalWeakTable<BuildSlot.UpgradeBranch, Dictionary<string, int>> branches = new();

        /// <summary>Gives a slot its levels' `income` and `pay` maps (index 0 = the build); null takes them away.</summary>
        public static void Apply(BuildSlot slot, List<UpgradeEdit> upgrades)
        {
            if (slot == null) return;
            bool any = upgrades?.Any(u => u?.Income?.Count > 0 || u?.Pay?.Count > 0) == true;
            var levels = slot.GetComponent<Levels>();
            if (!any) { if (levels != null) levels.Upgrades = null; return; }
            if (levels == null) levels = slot.gameObject.AddComponent<Levels>();
            levels.Upgrades = upgrades;
        }

        /// <summary>What building <paramref name="branch"/> adds to the slot's dawn income in resources, by id.</summary>
        public static void SetBranchIncome(BuildSlot.UpgradeBranch branch, Dictionary<string, int> perDawn)
        {
            if (branch == null) return;
            branches.Remove(branch);
            if (perDawn?.Count > 0) branches.Add(branch, perDawn);
        }

        private static List<UpgradeEdit> Of(BuildSlot slot)
        {
            var levels = slot != null ? slot.GetComponent<Levels>() : null;
            return levels != null ? levels.Upgrades : null;
        }

        /// <summary>What the slot pays at each dawn it stands through, by resource id. Empty for unbuilt slots.</summary>
        public static Dictionary<string, int> IncomeOf(BuildSlot slot)
        {
            if (slot == null || slot.Level <= 0) return [];
            var sum = ResourceMath.IncomeAt(Of(slot), slot.Level);
            var applied = slot.AppliedUpgrades;
            // A slot template's level that's still in work pays nothing yet.
            int done = Level.Templates.TemplateSlot.Of(slot) is { } t ? t.Done : slot.Level;
            for (int i = 0; i < done && i < applied.Count && i < slot.OwnUpgrades.Count; i++)
            {
                var own = slot.OwnUpgrades[i].upgradeBranches;
                if (applied[i] >= 0 && applied[i] < own.Count && branches.TryGetValue(own[applied[i]], out var map)) ResourceMath.Add(sum, map);
            }
            foreach (var id in sum.Where(kv => kv.Value <= 0).Select(kv => kv.Key).ToList()) sum.Remove(id);
            return sum;
        }

        /// <summary>What the slot's next level adds to its income (the same for every branch), by resource id.</summary>
        public static Dictionary<string, int> NextIncome(BuildSlot slot) =>
            Of(slot) is { } u && slot.Level < u.Count && u[slot.Level]?.Income is { } own ? own
            : slot != null && slot.Level < slot.OwnUpgrades.Count && slot.OwnUpgrades[slot.Level].upgradeBranches is { Count: 1 } only && branches.TryGetValue(only[0], out var map) ? map : [];

        /// <summary>What buying the slot's next level costs besides gold, by resource id.</summary>
        public static Dictionary<string, int> NextPay(BuildSlot slot) =>
            slot == null ? [] : ResourceMath.PayAt(Of(slot), slot.Level + 1) ?? [];

        /// <summary>What the slot pays at the coming dawn, as declared resources; empty while a status stops its income.</summary>
        public static List<(ResourceDef Resource, int Amount)> Income(BuildSlot slot)
        {
            var world = LogicWorld.Current;
            if (world == null || world.Resources.Count == 0) return [];
            var income = IncomeOf(slot);
            if (income.Count == 0 || LogicStatsManager.NoIncome(slot)) return [];
            return world.Resources.Values.Where(r => income.ContainsKey(r.Id)).Select(r => (r, income[r.Id])).ToList();
        }
    }
}
