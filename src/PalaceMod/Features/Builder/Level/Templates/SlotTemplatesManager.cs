using System;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Level.Templates;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;
using UnityEngine.SceneManagement;

/*
    Runs the slots made from templates (Level/Templates): their frame and dawn, their texts, the tooltip's extra lines,
    and what savestates keep of their parts. Infrastructure: does nothing on a level without template slots.
*/
namespace PalaceMod
{
    public class SlotTemplatesManager : BaseManager
    {
        public override void Awake(Plugin plugin)
        {
            SceneManager.sceneUnloaded += _ => Prune();
            LogicSaveState.Register("slot-parts",
                _ =>
                {
                    var o = new JObject();
                    foreach (var t in Live) o[t.Slot.name] = t.SaveParts();
                    return o.Count > 0 ? o : null;
                },
                (w, saved) =>
                {
                    foreach (var t in Live) if (saved[t.Slot.name] is JObject s) t.LoadParts(s, w);
                });
            DevCommands.Register("slot-template", "slot-template [list]   the level's slots made from templates: level, work, parts, pair | slot-template front <name>: the point a pair's door is entered from", args =>
            {
                if (args.Length > 1 && args[0] == "front")
                {
                    var t = Live.FirstOrDefault(x => x.Slot.name.EndsWith(" " + args[1])) ?? throw new ArgumentException("no template slot " + args[1]);
                    var p = t.Front(2.5f);
                    return FormattableString.Invariant($"{p.x:0.00} {p.z:0.00} facing {-t.Slot.transform.forward.x:0.00} {-t.Slot.transform.forward.z:0.00}");
                }
                var lines = Live.Select(t => t.Describe()).ToList();
                return lines.Count > 0 ? "\n" + string.Join("\n", lines) : "no template slots on this level";
            });
        }

        private static System.Collections.Generic.IEnumerable<TemplateSlot> Live => TemplateSlot.All.Where(t => t != null && t.Slot != null);

        private static void Prune()
        {
            TemplateSlot.All.RemoveAll(t => t == null);
            if (TemplateSlot.All.Count == 0) SlotLook.Clear();
        }

        public override void Update()
        {
            if (TemplateSlot.All.Count == 0 || DayNightCycle.Instance == null) return;
            for (int i = 0; i < TemplateSlot.All.Count; i++)
                if (TemplateSlot.All[i] != null && TemplateSlot.All[i].Slot != null) TemplateSlot.All[i].Tick();
        }

        [HarmonyPatch(typeof(DayNightCycle), "DawnCallBeforeSunrise")]
        private static class Dawn_Patch
        {
            private static void Prefix()
            {
                foreach (var t in Live.ToList())
                {
                    try { t.Dawn(); }
                    catch (Exception e) { Log.For<SlotTemplatesManager>().Error($"Dawn of {t.Slot.name}", e); }
                }
            }
        }

        [HarmonyPatch(typeof(TextTranslator), nameof(TextTranslator.Translate))]
        private static class Translate_Patch
        {
            private const string Prefix_ = "Building/" + SlotChassis.NamePrefix;

            private static bool Prefix(string locaKey, ref string __result)
            {
                if (locaKey == null || !locaKey.StartsWith(Prefix_, StringComparison.Ordinal) || !SlotChassis.Texts.TryGetValue(locaKey, out var text)) return true;
                __result = text;
                return false;
            }
        }

        /// <summary>The build tooltip: how long the work takes, and no hit points for something that will be gone.</summary>
        [HarmonyPatch(typeof(BuildSlot), nameof(BuildSlot.ReturnTooltip))]
        private static class Tooltip_Patch
        {
            [HarmonyPriority(Priority.High)]
            private static void Postfix(BuildSlot __instance, ref string __result)
            {
                if (string.IsNullOrEmpty(__result) || TemplateSlot.Of(__instance) is not { } t || __instance.Level >= t.Purchases.Count) return;
                var l = t.Purchases[__instance.Level];
                // "Build Rubble:" reads as the level's own name when it has one.
                int head = __result.IndexOf(":\n", StringComparison.Ordinal);
                if (l.Name is { Length: > 0 } name && head > 0) __result = $"<style=\"Tooltip Header\">{t.Def.Name ?? t.Def.Id}: {name}" + __result.Substring(head + 1);
                if (l.Gone == true)
                {
                    int at = __result.IndexOf("<style=\"Tooltip Numerals\">", StringComparison.Ordinal);
                    if (at > 0) __result = __result.Substring(0, at).TrimEnd('\n');
                }
                if (l.Days > 0) __result += $"\n<style=\"Tooltip Default\">Takes {(l.Days == 1 ? "a day" : l.Days + " days")}";
            }
        }
    }
}
