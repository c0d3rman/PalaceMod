using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>
    /// One stage of a boss fight (a unit's `phases`; docs/builder-primitives.md, section 5). One phase is active at a
    /// time. It starts when the unit's health drops below its mark, when the unit gets a signal named like it, or as
    /// another phase's `next`; it ends at its `until`, when another takes over, or with the unit.
    /// </summary>
    public sealed class PhaseDef
    {
        /// <summary>The id of no phase, in the `phase` event and `self.phase`.</summary>
        public const string None = "none";

        [JsonProperty("id")] public string Id { get; set; }
        /// <summary>Shown on the boss bar while it's active.</summary>
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>Health fraction it starts below (once; 1 = from the start).</summary>
        [JsonProperty("below")] public double? Below { get; set; }
        /// <summary>Its mark works again each time the unit is healed above it.</summary>
        [JsonProperty("repeat")] public bool? Repeat { get; set; }
        /// <summary>Statuses it has while the phase lasts (whatever their own duration).</summary>
        [JsonProperty("statuses")] public List<string> Statuses { get; set; }
        /// <summary>Attacks it has while the phase lasts, on top of its own; "replace": true rests all its others.</summary>
        [JsonProperty("attacks")] public List<AttackDef> Attacks { get; set; }
        /// <summary>Movement fields laid over its own while the phase lasts.</summary>
        [JsonProperty("movement")] public MovementDef Movement { get; set; }
        /// <summary>A look while the phase lasts, like a status's.</summary>
        [JsonProperty("visual")] public StatusVisualDef Visual { get; set; }
        /// <summary>When it ends (none: when another phase takes over).</summary>
        [JsonProperty("until")] public PhaseUntilDef Until { get; set; }
        /// <summary>The phase that follows when `until` is met (none: back to its normal self).</summary>
        [JsonProperty("next")] public string Next { get; set; }
        /// <summary>Actions when it starts.</summary>
        [JsonProperty("do")] public List<ActionDef> Do { get; set; }
        /// <summary>Actions when it ends (not when the unit dies).</summary>
        [JsonProperty("exit")] public List<ActionDef> Exit { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>What ends a phase; the first of several.</summary>
    public sealed class PhaseUntilDef
    {
        [JsonProperty("seconds")] public LNum Seconds { get; set; }
        /// <summary>Its health passes this fraction: falls to it, or rises to it if it was lower when the phase began.</summary>
        [JsonProperty("hp")] public double? Hp { get; set; }
        [JsonProperty("signal")] public string Signal { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>A unit's `bossBar` when it isn't just `true`.</summary>
    public sealed class BossBarDef
    {
        /// <summary>The name on the bar (default: the unit's).</summary>
        [JsonProperty("name")] public string Name { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }
}
