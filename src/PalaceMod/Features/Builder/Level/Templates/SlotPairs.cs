using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Model;

namespace PalaceMod.Builder.Level.Templates
{
    internal static class SlotPairs
    {
        /// <summary>Ties the two halves of each placed pair together.</summary>
        public static void Join(LevelDef level, IEnumerable<(BuildSlotAdd def, BuildSlot slot)> added)
        {
            var byId = added.Where(a => a.def.Template != null).GroupBy(a => a.def.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var (def, slot) in byId.Values)
                if (Model.Logic.SlotTemplates.Partner(level, def)?.Id is { } other && byId.TryGetValue(other, out var o))
                    TemplateSlot.Of(slot).Partner = TemplateSlot.Of(o.slot);
        }
    }
}
