using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

/*
    The Enemy Studio's phase strip, without the drawing (PhasePanel.cs draws it): where marks sit along the health bar,
    which stretch each phase covers, and what adding, moving and renaming a phase does to the unit's JSON.
*/
namespace PalaceMod.Builder.Studio.Logic
{
    internal static class PhaseMath
    {
        /// <summary>The health fraction at x on a bar this wide (empty on the left), in whole percent.</summary>
        public static double At(float x, float width) => Snap(width > 0 ? x / width : 0);

        public static double Snap(double fraction) => Math.Round(Math.Min(1, Math.Max(0.01, fraction)), 2);

        public static double? Below(JObject phase) => phase?["below"]?.Type is JTokenType.Integer or JTokenType.Float ? (double)phase["below"] : null;

        /// <summary>The stretch of the bar each marked phase starts in: from its mark down to the next one.</summary>
        public static List<(int Index, double From, double To)> Stretches(JArray phases)
        {
            var marks = (phases ?? []).Select((p, i) => (Index: i, Below: Below(p as JObject))).Where(m => m.Below != null)
                .Select(m => (m.Index, Below: m.Below.Value)).OrderByDescending(m => m.Below).ToList();
            return marks.Select((m, i) => (m.Index, m.Below, i + 1 < marks.Count ? marks[i + 1].Below : 0d)).ToList();
        }

        /// <summary>Adds a phase (at a mark, or with none) and returns its place: marks from high to low, then the rest.</summary>
        public static int Add(JObject unit, double? below)
        {
            if (unit["phases"] is not JArray phases) unit["phases"] = phases = new JArray();
            var taken = new HashSet<string>(phases.OfType<JObject>().Select(p => (string)p["id"]).Where(id => id != null));
            int n = phases.Count + 1;
            while (taken.Contains("phase-" + n)) n++;
            var phase = new JObject { ["id"] = "phase-" + n };
            int at = phases.Count;
            if (below is double b)
            {
                phase["below"] = Snap(b);
                for (at = 0; at < phases.Count; at++) if ((Below(phases[at] as JObject) ?? -1) < Snap(b)) break;
            }
            phases.Insert(at, phase);
            return at;
        }

        /// <summary>Gives a phase another id, in its followers' `next` too. False if it's empty, "none" or taken.</summary>
        public static bool Rename(JObject unit, int index, string id)
        {
            var phases = unit["phases"] as JArray;
            if (phases == null || index >= phases.Count || phases[index] is not JObject phase || string.IsNullOrEmpty(id) || id == "none") return false;
            if (phases.OfType<JObject>().Any(p => p != phase && (string)p["id"] == id)) return false;
            string old = (string)phase["id"];
            phase["id"] = id;
            foreach (var p in phases.OfType<JObject>()) if (old != null && (string)p["next"] == old) p["next"] = id;
            return true;
        }

        /// <summary>Removes a phase, and the `next` of those it followed.</summary>
        public static void Remove(JObject unit, int index)
        {
            if (unit["phases"] is not JArray phases || index < 0 || index >= phases.Count) return;
            string id = (string)phases[index]["id"];
            phases.RemoveAt(index);
            foreach (var p in phases.OfType<JObject>()) if (id != null && (string)p["next"] == id) p.Remove("next");
        }

        public static string Percent(double fraction) => Math.Round(fraction * 100) + " %";

        /// <summary>"Below 50 % · Armour · 8 s → rage".</summary>
        public static string Describe(JObject phase, JArray phases, Func<string, string> statusName)
        {
            var parts = new List<string>();
            string id = (string)phase["id"];
            var before = (phases ?? []).OfType<JObject>().Where(p => id != null && (string)p["next"] == id).Select(p => (string)p["name"] ?? (string)p["id"]).ToList();
            parts.Add(Below(phase) is double b ? b >= 1 ? "From the start" : "Below " + Percent(b) : before.Count > 0 ? "After " + string.Join(", ", before) : $"On signal \"{id}\"");
            parts.AddRange((phase["statuses"] as JArray ?? []).Select(s => statusName((string)s)));
            int attacks = (phase["attacks"] as JArray)?.Count ?? 0;
            if (attacks > 0) parts.Add(attacks == 1 ? "1 attack" : attacks + " attacks");
            var until = phase["until"] as JObject;
            var ends = new List<string>();
            if (until?["seconds"] != null) ends.Add(until["seconds"] + " s");
            if (until?["hp"]?.Type is JTokenType.Integer or JTokenType.Float) ends.Add("until " + Percent((double)until["hp"]));
            if (until?["signal"] != null) ends.Add($"until \"{until["signal"]}\"");
            if (ends.Count > 0) parts.Add(string.Join(" or ", ends) + ((string)phase["next"] is { } next ? " → " + next : ""));
            return string.Join(" · ", parts);
        }
    }
}
