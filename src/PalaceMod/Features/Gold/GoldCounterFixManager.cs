using HarmonyLib;
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

/*
    TreasuryUI (the HUD treasure chest and its counters) holds at most PHYSICAL_COIN_LIMIT (200) coins and
    PHYSICAL_ENERGY_CORE_LIMIT (100) energy cores. Its counters are only refreshed while the chest is open, and it only
    opens when a coin drops in or is taken out (or while paying). Past those limits nothing drops, so gaining or losing
    gold leaves the counter on screen frozen at an old value until something else opens the chest.

    This patch opens the chest, the way a coin would, when a counter is out of date and no coin is on its way.
    By day only: the game keeps the chest shut at night, and a balance that changed then is caught up at dawn.
*/
namespace PalaceMod
{
    public class GoldCounterFixManager : BaseManager
    {
        public override string FeatureSection => "Gold counter fix";
        public override string FeatureDescription => "Keeps the gold counter up to date above 200 gold (and the energy core counter above 100), where it otherwise freezes.";

        private static readonly AccessTools.FieldRef<TreasuryUI, float> activationCounter = AccessTools.FieldRefAccess<TreasuryUI, float>("activationCounter");
        private static readonly AccessTools.FieldRef<TreasuryUI, TreasuryUI.AnimationState> currentState = AccessTools.FieldRefAccess<TreasuryUI, TreasuryUI.AnimationState>("currentState");
        private static readonly AccessTools.FieldRef<TreasuryUI, List<GameObject>> instantiatedCoins = AccessTools.FieldRefAccess<TreasuryUI, List<GameObject>>("instantiatedCoins");
        private static readonly AccessTools.FieldRef<TreasuryUI, PlayerInteraction> targetPlayer = AccessTools.FieldRefAccess<TreasuryUI, PlayerInteraction>("targetPlayer");
        private static readonly AccessTools.FieldRef<TreasuryUI, int> displayedGold = AccessTools.FieldRefAccess<TreasuryUI, int>("lastDisplayedBalance");
        private static readonly AccessTools.FieldRef<TreasuryUI, int> displayedCores = AccessTools.FieldRefAccess<TreasuryUI, int>("lastDisplayedEnergyCores");
        private static readonly AccessTools.FieldRef<TreasuryUI, TextMeshProUGUI> coresText = AccessTools.FieldRefAccess<TreasuryUI, TextMeshProUGUI>("energyCoreDisplayText");
        private static readonly Func<TreasuryUI, bool> contentChanging =
            AccessTools.MethodDelegate<Func<TreasuryUI, bool>>(AccessTools.PropertyGetter(typeof(TreasuryUI), "isChestContentChanging"));

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            DevCommands.Register("gold", "gold [amount]          set the player's gold to <amount>; no amount: balances, and what the treasure chest shows", args =>
            {
                if (args.Length == 0) return Status();
                if (args.Length != 1 || !int.TryParse(args[0], out int target) || target < 0) throw new ArgumentException("usage: gold <amount>");
                var player = PlayerInteraction.instance ?? throw new InvalidOperationException("not in a level");
                int delta = target - player.Balance;
                if (delta > 0) player.AddCoin(delta);
                else if (delta < 0) player.SpendCoins(-delta);
                GameplayImpact.Mark("Dev: set gold");
                return $"gold {player.Balance}";
            });
            DevCommands.Register("cores", "cores <amount>         set the player's energy cores to <amount> (Craaghelm)", args =>
            {
                if (args.Length != 1 || !int.TryParse(args[0], out int target) || target < 0) throw new ArgumentException("usage: cores <amount>");
                var player = PlayerInteraction.instance ?? throw new InvalidOperationException("not in a level");
                int delta = target - player.EnergyCoreBalance;
                if (delta > 0) player.AddEnergyCores(delta);
                else if (delta < 0) player.SpendEnergyCores(-delta);
                GameplayImpact.Mark("Dev: set energy cores");
                return $"energy cores {player.EnergyCoreBalance}";
            });
            DevCommands.Register("coins", "coins <amount>         spawn <amount> physical income coins that fly to the king", args =>
            {
                if (args.Length != 1 || !int.TryParse(args[0], out int amount) || amount <= 0) throw new ArgumentException("usage: coins <amount>");
                var player = PlayerInteraction.instance ?? throw new InvalidOperationException("not in a level");
                var spawner = UnityEngine.Object.FindObjectOfType<CoinSpawner>() ?? throw new InvalidOperationException("no active CoinSpawner in the scene");
                spawner.TriggerCoinSpawn(amount, player);
                GameplayImpact.Mark("Dev: spawn coins");
                return $"spawning {amount} coins from {spawner.name}";
            });
        }

        private static string Status()
        {
            var player = PlayerInteraction.instance ?? throw new InvalidOperationException("not in a level");
            var chest = UnityEngine.Object.FindObjectOfType<TreasuryUI>() ?? throw new InvalidOperationException("no treasury in this level");
            var ui = UIFrameManager.instance.TreasureChest;
            return $"gold {player.Balance} (networth {player.Networth}), energy cores {player.EnergyCoreBalance}; chest {currentState(chest)} scale {ui.scaleTarget.localScale.x:0.##} " +
                $"text \"{ui.balanceNumber.text}\"{(ui.EnergyCoreBalanceNumber != null && ui.EnergyCoreBalanceNumber.isActiveAndEnabled ? $" cores \"{ui.EnergyCoreBalanceNumber.text}\"" : "")}, " +
                $"{instantiatedCoins(chest).Count} coins, camera {(chest.renderCamera.activeSelf ? "on" : "off")}, text under chest {ui.balanceNumber.transform.IsChildOf(ui.scaleTarget)}";
        }

        [HarmonyPatch(typeof(TreasuryUI), "Update")]
        private class TreasuryUI_Update_Patch
        {
            private static void Prefix(TreasuryUI __instance)
            {
                var player = targetPlayer(__instance);
                var cycle = DayNightCycle.Instance;
                if (player == null || cycle == null || cycle.CurrentTimestate != DayNightCycle.Timestate.Day) return;
                if (currentState(__instance) != TreasuryUI.AnimationState.Off || activationCounter(__instance) > 0f) return;
                if (!Stale(displayedGold(__instance), player.Balance) &&
                    !(coresText(__instance) != null && Stale(displayedCores(__instance), player.EnergyCoreBalance))) return;
                if (!contentChanging(__instance)) activationCounter(__instance) = __instance.activationLifetime;
            }

            // int.MinValue: nothing shown yet, which the first coin takes care of.
            private static bool Stale(int shown, int balance) => shown != int.MinValue && shown != balance;
        }
    }
}
