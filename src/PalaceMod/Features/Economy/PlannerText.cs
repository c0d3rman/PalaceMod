using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using PalaceMod.Economy;
using V = PalaceMod.Economy.PlannerVisuals;

/*
    The planner's words: what a plan item is and does, in one line for chips and the info line, and longer for
    tooltips; perk effects; number formats.
*/
namespace PalaceMod
{
    public partial class EconomyPlannerManager
    {
        internal static readonly string DimHex = ModStyle.Hex(ModStyle.Dim);
        internal static readonly string RedHex = ModStyle.Hex(V.Red);

        /// <summary>Custom levels: says that the level's own resources aren't in the plan (null when it has none).</summary>
        internal static string ResourceNote => Builder.Logic.LogicWorld.Current is { Resources: { Count: > 0 } resources }
            ? $"Not planned: this level also uses {string.Join(", ", resources.Values.Select(r => Builder.Model.Logic.ResourceMath.Word(r, 2)))}. Costs and income here are {Currency.Name} only."
            : null;

        /// <summary>"Build House 3 · north-east" / "Castle to level 3: Builder's Guild" / "Lose Mill" / "Gold found: 12".</summary>
        internal static string Title(ActionResult r)
        {
            var a = r.Action;
            string name = r.Slot?.Label ?? "a building not on this map";
            switch (a.Kind)
            {
                case EconActionKind.KnockOut: return $"Lose {name}";
                case EconActionKind.Gold: return $"{Currency.Title} found: {a.Amount ?? 0}";
                case EconActionKind.Cores: return "Energy cores for boosts";
            }
            string verb = a.Level <= 1 ? $"Build {name}" : $"{name} to level {a.Level}";
            var step = r.Slot != null && a.Level >= 1 && a.Level <= r.Slot.Steps.Count ? r.Slot.Steps[a.Level - 1] : null;
            if (step != null && step.IsChoice) verb += ": " + step.Branches[EconSim.BranchIndex(step, a.Choice)].Name;
            return verb;
        }

        internal static string Detail(ActionResult r)
        {
            switch (r.Status)
            {
                case ActionStatus.AlreadyDone: return r.Reason == "Done" ? "done" : r.Reason;
                case ActionStatus.Past: return $"missed: {r.Reason}";
                case ActionStatus.Blocked: return $"skipped: {r.Reason}";
            }
            switch (r.Action.Kind)
            {
                case EconActionKind.KnockOut: return r.IncomeDelta < 0 || r.CoreDelta < 0 ? $"pays nothing that dawn ({Income(r.IncomeDelta, r.CoreDelta)})" : "pays nothing that dawn";
                case EconActionKind.Gold: return "your estimate";
                case EconActionKind.Cores: return r.Status == ActionStatus.Short ? $"{Cost(0, r.CoreCost)}, {ShortBy(r.Shortfall, r.CoreShortfall)}" : Cost(0, r.CoreCost);
            }
            return string.Join(" · ", new[]
            {
                r.Status == ActionStatus.Short ? $"{Cost(r.Cost, r.CoreCost)}, {ShortBy(r.Shortfall, r.CoreShortfall)}" : Cost(r.Cost, r.CoreCost),
                r.IncomeDelta != 0 || r.CoreDelta != 0 ? $"{Income(r.IncomeDelta, r.CoreDelta)} per dawn" : null,
                r.Branch?.IsWisdom == true ? $"wisdom {Signed(r.Wisdom)} that night{(r.Action.Amount == null ? $" ({r.Branch.WisdomGold} per building lost)" : "")}" : null,
                r.Branch?.Prayers == true ? "shrines pay nothing that dawn" : null,
                Payback(r),
            }.Where(x => x != null));
        }

        internal static string Payback(ActionResult r)
        {
            if (!r.Counts || !r.Action.IsStep || r.IncomeDelta <= 0 && r.ExtraIncome <= 0 || r.Cost <= 0) return null;
            return r.PaybackDawn is int d ? $"pays for itself by dawn {d}" : $"earns back {r.ExtraIncome} of {r.Cost} by the end";
        }

        /// <summary>"build · 8 · +2 per dawn", or why it can't go further.</summary>
        internal static string NextStep(EconWorld state, EconSlot e)
        {
            if (e.Level >= e.MaxLevel) return $"<color=#{DimHex}>level {e.Level}, highest</color>";
            if (EconSim.Blocker(state, e) is { } why) return $"<color=#{DimHex}>{why}</color>";
            var step = e.Steps[e.Level];
            var incomes = step.Branches.Select((b, i) => (Gold: EconSim.StepIncome(e, i), Cores: EconSim.StepCores(e, i))).Distinct().OrderBy(v => v.Gold).ToList();
            string income = incomes.All(v => v.Gold == 0 && v.Cores == 0) ? "" : " · " + string.Join("/", incomes.Select(v => Income(v.Gold, v.Cores))) + " per dawn";
            string what = e.Level == 0 ? "build" : $"to level {e.Level + 1}";
            return $"{what} · {Cost(step.Cost, step.Cores)}{income}";
        }

        internal static string PerkText(EconPerk p, EconWorld w) => p.Kind switch
        {
            EconPerkKind.Interest => $"1 {Currency.Name} at dusk per {p.Each} {Currency.Name} you hold, up to {p.Max}.",
            EconPerkKind.RoyalInterest => $"{p.PerBatch} {Currency.Name} at dusk per full {p.Each} {Currency.Name} you hold, up to {p.Max}.",
            EconPerkKind.Mutator => MutatorText(p, w),
            EconPerkKind.TreasureHunter => $"{p.T1}, {p.T2} and {p.T3} {Currency.Name} at the dawns before the last three nights.",
            EconPerkKind.RoyalMint => $"{p.Amount} more {Currency.Name} at the start.",
            EconPerkKind.Loan => $"{p.Amount} {Currency.Name} at the start, paid back with {p.Amount2} of the first nights' enemy {Currency.Name}.",
            EconPerkKind.RatGod => $"Enemies drop {p.Factor * 100f:0}% of their {Currency.Name}.",
            EconPerkKind.Outpost => "Building an outpost builds some of its towers for free.",
            EconPerkKind.DestructionGod => "Destroyed buildings stay down a second night (and pay nothing at either dawn) unless upgraded the day between.",
            _ => "Changes some buildings' costs or income on this map.",
        };

        private static string MutatorText(EconPerk p, EconWorld w)
        {
            var slots = w.Slots.Where(s => s.MutatorKey == p.Key).ToList();
            if (slots.Count == 0) return "";
            return $"{string.Join(", ", slots.Select(s => s.TypeName).Distinct())}: {slots[0].MutatorGold * 100f:0}% of their {Currency.Name} (at least 1) and {slots[0].MutatorCores} more energy core{(slots[0].MutatorCores == 1 ? "" : "s")} each dawn.";
        }

        internal static string Coin(int amount) => $"{(amount < 0 ? "-" : "")}{Mathf.Abs(amount):N0}{Currency.Icon}";
        internal static string Core(int amount) => $"{(amount < 0 ? "-" : "")}{Mathf.Abs(amount):N0}{Currency.CoreIcon}";

        /// <summary>A price: cores alone for a step that costs any, as the game charges it.</summary>
        internal static string Cost(int gold, int cores) => cores > 0 ? Core(cores) : Coin(gold);

        /// <summary>What several steps cost together, in both currencies.</summary>
        internal static string Total(int gold, int cores) => cores <= 0 ? Coin(gold) : gold <= 0 ? Core(cores) : $"{Coin(gold)} {Core(cores)}";

        /// <summary>"+2", "+2 and +1 core" (the core's icon).</summary>
        internal static string Income(int gold, int cores) => cores == 0 ? Signed(gold) : gold == 0 ? Signed(cores) + Currency.CoreIcon : $"{Signed(gold)} {Signed(cores)}{Currency.CoreIcon}";

        internal static string ShortBy(int gold, int cores) => "short by " + (gold > 0 && cores > 0 ? $"{gold} and {Core(cores)}" : cores > 0 ? Core(cores) : gold.ToString());
        internal static string Gold(int v) => v < 0 ? $"<color=#{RedHex}>{v:N0}</color>" : v.ToString("N0");
        internal static string N(int v) => v.ToString("N0");
        internal static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        internal static string Short(string s, int max) => s == null || s.Length <= max ? s : s.Substring(0, max - 1) + "…";
    }
}
