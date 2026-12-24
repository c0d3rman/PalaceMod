using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

/*
    Slot templates (docs/builder-primitives.md, section 6): a build slot an author defines from scratch instead of
    copying a building. A library item like an entity (pack "slotTemplates", library/slots/<id>.json); a level places it
    with buildSlots.add[].template. The runtime (Level/Templates) makes a real BuildSlot from it, so the game's own
    build prompt, coins, upgrade popup, tooltip, repair and save drive it.

    Plain data; SlotTemplates.cs has what's worked out from it.
*/
namespace PalaceMod.Builder.Model.Logic
{
    public sealed class SlotTemplateDef
    {
        [JsonProperty("id", Order = -10)] public string Id { get; set; }
        /// <summary>The building's name, in the prompt and the popup.</summary>
        [JsonProperty("name", Order = -9)] public string Name { get; set; }
        /// <summary>What it is (the Studio's palette).</summary>
        [JsonProperty("description")] public string Description { get; set; }
        /// <summary>The finished building's look at level 1 (levels can change it): one model, or a list of models
        /// put together.</summary>
        [JsonProperty("visual"), JsonConverter(typeof(OneOrManyVisuals))] public List<VisualsDef> Visual { get; set; }
        /// <summary>What stands there before the first level is done (rubble); null = the game's plain blueprint mark.</summary>
        [JsonProperty("empty")] public SlotEmptyDef Empty { get; set; }
        [JsonProperty("body")] public SlotBodyDef Body { get; set; }
        /// <summary>Hit points at level 1 (default 20, a house's); a level's `hp` adds to it.</summary>
        [JsonProperty("hp")] public float? Hp { get; set; }
        [JsonProperty("levels")] public List<SlotLevelDef> Levels { get; set; }
        /// <summary>Objects that belong to the building: they stand at their offset, turn and move with it, and are
        /// copied with it. One named in a level's `show` appears when that level is done.</summary>
        [JsonProperty("parts")] public List<PartDef> Parts { get; set; }
        /// <summary>The building comes in two linked halves (a tunnel).</summary>
        [JsonProperty("pair")] public SlotPairDef Pair { get; set; }
        [JsonProperty("vars")] public Dictionary<string, JToken> Vars { get; set; }
        [JsonProperty("labels")] public List<string> Labels { get; set; }
        /// <summary>Rules of the building (owner: a building; `built`, `upgraded`, `near`, `dawn`...).</summary>
        [JsonProperty("rules")] public List<RuleDef> Rules { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    public sealed class SlotEmptyDef
    {
        [JsonProperty("visual"), JsonConverter(typeof(OneOrManyVisuals))] public List<VisualsDef> Visual { get; set; }
        /// <summary>Blocks the king, units and enemies until the first level is done (default true).</summary>
        [JsonProperty("solid")] public bool? Solid { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    public sealed class SlotBodyDef
    {
        /// <summary>[width, depth] in metres; null = as big as the first look.</summary>
        [JsonProperty("box")] public float[] Box { get; set; }
        [JsonProperty("height")] public float? Height { get; set; }
        /// <summary>Units walk round the finished building (default true); false: everyone walks over it (a trap).</summary>
        [JsonProperty("solid")] public bool? Solid { get; set; }
        /// <summary>Enemies attack it (default true).</summary>
        [JsonProperty("hittable")] public bool? Hittable { get; set; }
        /// <summary>Game tags it has besides a building's own (TagManager names, e.g. "InfrastructureEconomy").</summary>
        [JsonProperty("tags")] public List<string> Tags { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>What a level and a choice of a level have in common.</summary>
    public abstract class SlotStep
    {
        /// <summary>What the purchase says about itself in the prompt (a level) or the popup (a choice).</summary>
        [JsonProperty("description")] public string Description { get; set; }
        /// <summary>What it adds to the building's income each dawn: gold, or { "gold": 1, "cores": 1 }.</summary>
        [JsonProperty("income")] public JToken Income { get; set; }
        /// <summary>Hit points it adds.</summary>
        [JsonProperty("hp")] public float? Hp { get; set; }
        /// <summary>The look from here on; null keeps the one before.</summary>
        [JsonProperty("visual"), JsonConverter(typeof(OneOrManyVisuals))] public List<VisualsDef> Visual { get; set; }
        /// <summary>Names of parts that appear, and that go.</summary>
        [JsonProperty("show")] public List<string> Show { get; set; }
        [JsonProperty("hide")] public List<string> Hide { get; set; }
        /// <summary>Actions run when it's done (self = the building).</summary>
        [JsonProperty("do")] public List<ActionDef> Do { get; set; }
        /// <summary>Actions that take `do` back when the player undoes the purchase. Without them a purchase whose `do`
        /// has run can't be undone.</summary>
        [JsonProperty("undo")] public List<ActionDef> Undo { get; set; }
        /// <summary>Nothing stands there any more once it's done (cleared rubble): no look, no body, nothing to attack.</summary>
        [JsonProperty("gone")] public bool? Gone { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>One purchase: the build (the first) or an upgrade.</summary>
    public sealed class SlotLevelDef : SlotStep
    {
        /// <summary>A short name for the Studio's list.</summary>
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("cost")] public int? Cost { get; set; }
        /// <summary>Level variables paid as well: { "wood": 2 }, or a list as in logic.attach's `pay`.</summary>
        [JsonProperty("pay")] public JToken Pay { get; set; }
        /// <summary>How many dawns the work takes (default 0: done at once). Nothing else can be bought meanwhile, and
        /// its income, looks, parts and `do` wait until it's done.</summary>
        [JsonProperty("days")] public int? Days { get; set; }
        /// <summary>How often this purchase can be made in a row (the last level only; default 1).</summary>
        [JsonProperty("repeat")] public int? Repeat { get; set; }
        /// <summary>2 to 4 options: the player picks one in the upgrade popup.</summary>
        [JsonProperty("choices")] public List<SlotChoiceDef> Choices { get; set; }
    }

    public sealed class SlotChoiceDef : SlotStep
    {
        [JsonProperty("id", Order = -10)] public string Id { get; set; }
        [JsonProperty("label")] public string Label { get; set; }
        /// <summary>A pack image for the popup.</summary>
        [JsonProperty("icon")] public string Icon { get; set; }
    }

    /// <summary>Two linked halves: placed together, bought, undone, destroyed and repaired as one (the second is
    /// free); the king walks into one and comes out of the other.</summary>
    public sealed class SlotPairDef
    {
        /// <summary>Where a new second half is put, from the first ([x, y, z], x right, z ahead).</summary>
        [JsonProperty("offset")] public float[] Offset { get; set; }
        [JsonProperty("rotY")] public float? RotY { get; set; }
        /// <summary>false: only linked, no walking through (default true).</summary>
        [JsonProperty("travel")] public bool? Travel { get; set; }
        /// <summary>How near the front the king has to be (default 1.6 m).</summary>
        [JsonProperty("radius")] public float? Radius { get; set; }
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; }
    }

    /// <summary>A look written as one model or a list of them.</summary>
    public sealed class OneOrManyVisuals : JsonConverter<List<VisualsDef>>
    {
        public override List<VisualsDef> ReadJson(JsonReader reader, Type objectType, List<VisualsDef> existing, bool hasExisting, JsonSerializer serializer)
        {
            var t = JToken.Load(reader);
            return t switch
            {
                JObject o => [o.ToObject<VisualsDef>(serializer)],
                JArray a => a.OfType<JObject>().Select(o => o.ToObject<VisualsDef>(serializer)).ToList(),
                _ => null,
            };
        }

        public override void WriteJson(JsonWriter writer, List<VisualsDef> value, JsonSerializer serializer)
        {
            if (value == null) writer.WriteNull();
            else if (value.Count == 1) serializer.Serialize(writer, value[0]);
            else
            {
                writer.WriteStartArray();
                foreach (var v in value) serializer.Serialize(writer, v);
                writer.WriteEndArray();
            }
        }
    }
}
