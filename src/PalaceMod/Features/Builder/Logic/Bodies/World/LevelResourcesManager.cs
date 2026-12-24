using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    The game moments level resources hang on: an enemy's death (its unit's `drops` and its wave group's), the dawn
    (every standing building pays its `income`, then what still lies on the ground comes in), and paid boosts on
    buildings. Infrastructure: acts only while a logic world with resources (or boosts) runs.
*/
namespace PalaceMod
{
    public class LevelResourcesManager : BaseManager
    {
        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            LogicSaveState.Register("resources", _ => LevelResources.Capture(), (_, state) => LevelResources.Restore(state));
            LogicWorld.Ending += _ => LevelResources.Clear();
            DevCommands.Register("resources", "resources | give <id> <n> | drop <id> <n> | icons | boost <building> [id]   the level's resources: amounts, income and drops; add some; leave some 14 m from the king; check the built-in icons; buy a boost", Run);
        }

        public override void Update() => LevelResources.Tick();

        // ------------------------------------------------------------------ drops

        /// <summary>A wave group's drops, on each enemy it spawned (kept by savestates: StateCapture).</summary>
        internal sealed class GroupDrops : MonoBehaviour
        {
            public string Json;
        }

        private static readonly ConditionalWeakTable<Spawn, string> groups = new();

        /// <summary>WaveInjector: the enemies <paramref name="spawn"/> makes carry these.</summary>
        internal static void SetGroup(Spawn spawn, List<DropDef> drops)
        {
            if (drops?.Count > 0) groups.Add(spawn, JsonConvert.SerializeObject(drops));
        }

        internal static void Carry(GameObject enemy, string json)
        {
            if (enemy == null || string.IsNullOrEmpty(json)) return;
            var c = enemy.GetComponent<GroupDrops>();
            if (c == null) c = enemy.AddComponent<GroupDrops>();
            c.Json = json;
        }

        [HarmonyPatch(typeof(TagManager), nameof(TagManager.AddTaggedObject))]
        private static class Spawned
        {
            private static void Postfix(TaggedObject _taggedObject)
            {
                if (LogicWorld.Current == null || _taggedObject == null || LogicManager.CurrentSpawn is not { } spawn) return;
                if (groups.TryGetValue(spawn, out var json)) Carry(StateUtil.EnemyRoot(_taggedObject), json);
            }
        }

        [HarmonyPatch(typeof(Hp), nameof(Hp.TakeDamage))]
        private static class Died
        {
            private static void Postfix(Hp __instance, bool __result)
            {
                var w = LogicWorld.Current;
                if (!__result || w == null || w.Resources.Count == 0) return;
                try
                {
                    var tagged = __instance.TaggedObj;
                    if (tagged == null || !tagged.Tags.Contains(TagManager.ETag.EnemyOwned)) return;
                    var template = LogicGame.OwningBuilder(__instance)?.Entity?.Template;
                    if (template != null && w.Templates.TryGetValue(template, out var def)) Leave(w, def["drops"], __instance.transform.position);
                    var group = __instance.GetComponentInParent<GroupDrops>();
                    if (group == null) return;
                    string json = group.Json;
                    group.Json = null;   // once per enemy, however many parts it has
                    if (json != null) Leave(w, JArray.Parse(json), __instance.transform.position);
                }
                catch (Exception e) { Log.For<LevelResourcesManager>().Error("resource drop", e); }
            }
        }

        private static void Leave(LogicWorld w, JToken drops, Vector3 at)
        {
            foreach (var d in (drops as JArray)?.ToObject<List<DropDef>>() ?? [])
            {
                if (LevelResources.Find(d.Resource) is not { } r) continue;   // the unit comes from a level that has it
                LevelResources.Drop(r, ResourceMath.Rolled(d, d.Chance is null or >= 1 ? 0 : w.Random.NextDouble()), at);
            }
        }

        // ------------------------------------------------------------------ dawn

        [HarmonyPatch(typeof(DayNightCycle), "DawnCallAfterSunrise")]
        private static class Dawn
        {
            /// <summary>After the harvests, before the `dawn` rules and the dawn's snapshot (both run in LateUpdate).</summary>
            private static void Postfix()
            {
                if (LogicWorld.Current is not { } w || w.Resources.Count == 0) return;
                try
                {
                    foreach (var b in IncomeCalculator.All())
                    {
                        if (b.Slot.Interactor != null && b.Slot.Interactor.KnockedOutTonight) continue;
                        foreach (var (r, n) in SlotResources.Income(b.Slot)) LevelResources.Pay(r, n, b.Slot.transform.position);
                    }
                    LevelResources.CollectAll();
                    Log.For<LevelResourcesManager>().Info("Dawn: " + Amounts(w));
                }
                catch (Exception e) { Log.For<LevelResourcesManager>().Error("resource income", e); }
            }
        }

        // ------------------------------------------------------------------ boosts

        private static readonly AccessTools.FieldRef<BuildingInteractor, bool> Waiting = AccessTools.FieldRefAccess<BuildingInteractor, bool>("isWaitingForChoice");

        /// <summary>The boosts on offer at a building now: by day, once nothing can be built there (as with the game's own),
        /// and not while the building has that boost's status.</summary>
        internal static List<BoostDef> Boosts(BuildSlot slot)
        {
            if (LogicWorld.Current == null || slot == null || slot.State != BuildSlot.BuildingState.Built || slot.CanBeUpgraded || slot.IsBoostAvailable || WorldCommon.IsNight) return [];
            var e = slot.GetComponent<BuilderEntity>()?.Entity;
            if (e?.Def?["boosts"] is not JArray list || !e.Enabled) return [];
            return list.ToObject<List<BoostDef>>().Where(b => b?.Status != null && LogicServices.Stats.Stacks(e, b.Status) == 0).ToList();
        }

        private static List<BuilderInteractor.PayItem> Price(BoostDef b) =>
            (b.Pay ?? []).Select(kv => BuilderInteractor.PayItem.Of(kv.Key, kv.Value)).ToList();

        private static string Label(BoostDef b) => b.Label ?? b.Id;

        private static string Lasts(BoostDef b) => ResourceMath.Seconds(b) is double s ? $"for {s:0.#} s" : "until dawn";

        private static string CostLine(BoostDef b) =>
            (b.Cost ?? 0) <= 0 && (b.Pay?.Count ?? 0) == 0 ? "free" : BuilderInteractor.CostText(b.Cost ?? 0, Price(b), goldWord: true);

        /// <summary>Buys a boost: null, or what's missing.</summary>
        private static string Buy(BuildSlot slot, BoostDef b, PlayerInteraction player)
        {
            var e = slot.GetComponent<BuilderEntity>().Entity;
            var pays = Price(b);
            int gold = b.Cost ?? 0;
            var shortOf = BuilderInteractor.Short(pays);
            if (player.Balance < gold) shortOf.Insert(0, $"{gold} gold");
            if (shortOf.Count > 0)
            {
                string missing = string.Join(", ", shortOf);
                Notify.Show($"Not enough: {missing} needed", NotifyKind.Warning, 3f, "builder-interact");
                BodyDev.Raise("interactRefused", e, LogicGame.EntityOf(player.gameObject), gold, slot.transform.position.ToVec(), missing);
                return missing;
            }
            if (gold > 0) player.SpendCoins(gold);
            BuilderInteractor.Charge(pays);
            double? seconds = ResourceMath.Seconds(b);
            LogicStatsManager.Boost(e, b.Status, seconds);
            BodyDev.Raise("interact", e, LogicGame.EntityOf(player.gameObject), gold, slot.transform.position.ToVec(), b.Id);
            string name = UndoUpgradeManager.NameOf(slot);
            UndoUpgradeManager.RecordCustom($"{Label(b)} on {name}", name, gold, slot.transform.position,
                () => slot != null && LogicWorld.Current != null && LogicServices.Stats.Stacks(e, b.Status) > 0,
                () => LogicServices.Stats.RemoveStatus(e, b.Status), resources: pays);
            Log.For<LevelResourcesManager>().Info($"Boost {b.Id} on {slot.name}, {Lasts(b)}");
            TooltipManager.instance?.SetInteractorRefreshFlag();
            slot.Interactor?.UpdateInteractionState();
            return null;
        }

        [HarmonyPatch(typeof(BuildingInteractor))]
        private static class Interactor
        {
            [HarmonyPatch(nameof(BuildingInteractor.CanBeInteractedWith), MethodType.Getter), HarmonyPostfix]
            private static void Can(BuildingInteractor __instance, ref bool __result)
            {
                if (!__result && LogicWorld.Current != null) __result = Boosts(__instance.targetBuilding).Count > 0;
            }

            [HarmonyPatch(nameof(BuildingInteractor.ReturnTooltip)), HarmonyPostfix]
            private static void Tooltip(BuildingInteractor __instance, ref string __result)
            {
                if (!string.IsNullOrEmpty(__result) || LogicWorld.Current == null) return;
                var slot = __instance.targetBuilding;
                var boosts = Boosts(slot);
                if (boosts.Count == 0) return;
                string head = boosts.Count == 1 ? $"{Label(boosts[0])}:" : $"Boost {UndoUpgradeManager.NameOf(slot)}:";
                var lines = boosts.Select(b => boosts.Count == 1
                    ? (string.IsNullOrEmpty(b.Description) ? "" : b.Description + "\n") + $"Costs {CostLine(b)}, lasts {Lasts(b)}"
                    : $"{Label(b)}: {CostLine(b)}, {Lasts(b)}");
                __result = $"<style=\"Tooltip Header\">{head}\n<style=\"Tooltip Default\">{string.Join("\n", lines)}";
            }

            [HarmonyPatch(nameof(BuildingInteractor.InteractionBegin)), HarmonyPrefix]
            private static bool Begin(BuildingInteractor __instance, PlayerInteraction player)
            {
                if (LogicWorld.Current == null || Waiting(__instance)) return true;
                var slot = __instance.targetBuilding;
                var boosts = Boosts(slot);
                if (boosts.Count == 0) return true;
                if (boosts.Count == 1) Buy(slot, boosts[0], player);
                else BodyChoices.Pick(slot, boosts.Select(b => (b.Id, $"{Label(b)} ({CostLine(b)})", b.Description ?? $"Lasts {Lasts(b)}.", LevelResources.Sprite(b))).ToList(),
                    id => { if (slot != null && boosts.Find(b => b.Id == id) is { } b) Buy(slot, b, player); });
                return false;
            }

            /// <summary>The game's "something to buy here" arrow, as over a building it can boost itself.</summary>
            [HarmonyPatch(nameof(BuildingInteractor.UpdateInteractionState)), HarmonyPostfix]
            private static void State(BuildingInteractor __instance)
            {
                if (LogicWorld.Current == null || Waiting(__instance) || Boosts(__instance.targetBuilding).Count == 0) return;
                if (__instance.upgradeCue != null) __instance.upgradeCue.SetActive(!__instance.Focussed);
            }
        }

        // ------------------------------------------------------------------ dev

        private static string Amounts(LogicWorld w) => string.Join(", ", w.Resources.Values.Select(r => $"{r.Id} {LevelResources.Have(r):0.##}{(r.Cap is int c ? "/" + c : "")}"));

        private static string Run(string[] args)
        {
            var w = LogicWorld.Current ?? throw new InvalidOperationException("no custom level running");
            ResourceDef Res() => LevelResources.Find(args.ElementAtOrDefault(1)) ?? throw new ArgumentException($"no resource \"{args.ElementAtOrDefault(1)}\" (has: {string.Join(", ", w.Resources.Keys)})");
            switch (args.FirstOrDefault())
            {
                case null:
                    if (w.Resources.Count == 0) return "no resources";
                    var income = IncomeCalculator.All().Select(b => (b.Slot, SlotResources.Income(b.Slot))).Where(x => x.Item2.Count > 0);
                    return string.Join("\n", w.Resources.Values.Select(r => $"{r.Id}: {LevelResources.Have(r):0.##}, on the ground {LevelResources.OnGround(r.Id)}, counter \"{LevelResources.Counter(r)}\""))
                        + string.Concat(income.Select(x => $"\nincome {x.Slot.name} level {x.Slot.Level}: {string.Join(", ", x.Item2.Select(i => $"{i.Resource.Id} {i.Amount}"))}"));
                case "give":
                    GameplayImpact.Mark("Dev: gave resources");
                    LevelResources.Give(Res(), double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
                    return Amounts(w);
                case "drop":
                    GameplayImpact.Mark("Dev: gave resources");
                    LevelResources.Drop(Res(), int.Parse(args[2]), PlayerInteraction.instance.transform.position + Vector3.right * 14f);
                    return "dropped";
                case "icons":
                    return string.Join("\n", ResourceIcons.All.Select(i => $"{i.Name}: {(LevelResources.BuiltIn(i.Name) is { } s ? $"{s.name} {s.rect.width:0}px mips {s.texture.mipmapCount}" : "MISSING")}"));
                case "boost":
                {
                    var player = PlayerInteraction.instance;
                    var slot = UnityEngine.Object.FindObjectsOfType<BuildSlot>().Where(s => s.name.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0 && Boosts(s).Count > 0)
                        .OrderBy(s => Vector3.Distance(s.transform.position, player.transform.position)).FirstOrDefault() ?? throw new InvalidOperationException($"no boost on offer at \"{args[1]}\"");
                    var b = args.Length > 2 ? Boosts(slot).Find(x => x.Id == args[2]) ?? throw new ArgumentException($"no boost \"{args[2]}\"") : Boosts(slot)[0];
                    return Buy(slot, b, player) is string missing ? "short of " + missing : $"boosted {slot.name} with {b.Id}; {Amounts(w)}";
                }
                default: throw new ArgumentException("resources | give <id> <n> | drop <id> <n> | icons | boost <building> [id]");
            }
        }
    }
}
