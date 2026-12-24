using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>Slot templates (SlotTemplateDefs.cs) and where levels place them.</summary>
    public static partial class LogicValidator
    {
        private sealed partial class Walker
        {
            private void CheckSlotTemplates()
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < (pack.SlotTemplates?.Count ?? 0); i++)
                {
                    string p = $"slotTemplates[{i}]";
                    var t = pack.SlotTemplates[i];
                    if (t == null) { Error(p, "is empty"); continue; }
                    if (!Ids.IsValid(t.Id)) Error(p + ".id", "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'");
                    else if (!ids.Add(t.Id)) Error(p + ".id", $"\"{t.Id}\" is used twice");
                    CheckSlotTemplate(t, p);
                }
                for (int i = 0; i < (pack.Levels?.Count ?? 0); i++)
                {
                    var l = pack.Levels[i];
                    for (int j = 0; j < (l?.BuildSlots?.Add?.Count ?? 0); j++)
                        if (l.BuildSlots.Add[j] is { } a) CheckPlacedPair(l, a, $"levels[{i}].buildSlots.add[{j}]");
                }
            }

            private void CheckPlacedPair(LevelDef l, BuildSlotAdd a, string p)
            {
                var t = pack.FindSlotTemplate(a.Template);
                if (a.Pair != null)
                {
                    var other = l.BuildSlots.Add.Find(x => x?.Id == a.Pair);
                    if (a.Template == null) Error(p + ".pair", "only a slot template with a pair block comes in halves");
                    else if (a.Pair == a.Id) Error(p + ".pair", "names itself");
                    else if (other == null) Error(p + ".pair", $"no added slot \"{a.Pair}\" on this level");
                    else if (other.Template != a.Template) Error(p + ".pair", $"\"{a.Pair}\" isn't a \"{a.Template}\"");
                    else if (other.Pair != null && other.Pair != a.Id || l.BuildSlots.Add.Exists(x => x != null && x != a && x.Id != a.Pair && x.Pair == a.Pair))
                        Error(p + ".pair", $"\"{a.Pair}\" already belongs to another half");
                }
                if (t?.Pair != null && SlotTemplates.Partner(l, a) == null)
                    Warn(p + ".pair", $"\"{t.Id}\" comes in two halves; this one has no other half (add another and name it in \"pair\"), so it leads nowhere");
            }

            private void CheckSlotTemplate(SlotTemplateDef t, string p)
            {
                if (string.IsNullOrWhiteSpace(t.Name)) Warn(p + ".name", "has no name; the prompt shows its id");
                var owner = new Owner { Path = p, Kind = "building", Vars = VarSet(t.Vars), Rules = t.Rules };
                var scope = Scope(owner, null);
                CheckVarDecls(t.Vars, p + ".vars");
                CheckLabels(t.Labels, p + ".labels");
                CheckRules(owner);
                CheckParts(t.Parts, p + ".parts", scope);
                var names = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < (t.Parts?.Count ?? 0); i++)
                    if (t.Parts[i] != null && !names.Add(SlotTemplates.PartName(t, i))) Error($"{p}.parts[{i}].name", $"another part is named \"{t.Parts[i].Name}\"");
                CheckLook(t.Visual, p + ".visual");
                if (t.Empty != null) CheckLook(t.Empty.Visual, p + ".empty.visual");
                Between(t.Hp, 1, 1000000, p + ".hp");
                if (t.Body is { } b)
                {
                    if (b.Box != null && (b.Box.Length != 2 || b.Box.Any(x => float.IsNaN(x) || x < 0.5f || x > 60f))) Error(p + ".body.box", "must be [width, depth], each 0.5 to 60 m");
                    Between(b.Height, 0.2f, 60, p + ".body.height");
                    for (int i = 0; i < (b.Tags?.Count ?? 0); i++)
                        if (!LogicSchema.Tags.Contains(b.Tags[i])) Error($"{p}.body.tags[{i}]", $"unknown game tag \"{b.Tags[i]}\"" + ExprChecker.Suggest(b.Tags[i], LogicSchema.Tags));
                }
                if (t.Pair is { } pair)
                {
                    if (pair.Offset != null && pair.Offset.Length != 3) Error(p + ".pair.offset", "must be [x, y, z]");
                    Between(pair.Radius, 0.5f, 10, p + ".pair.radius");
                }

                int count = t.Levels?.Count ?? 0;
                if (count == 0) Error(p + ".levels", "needs at least one level (the build)");
                if (count > SlotTemplates.MaxLevels) Error(p + ".levels", $"at most {SlotTemplates.MaxLevels} levels");
                bool look = t.Visual is { Count: > 0 };
                for (int i = 0; i < count; i++)
                {
                    var l = t.Levels[i];
                    string lp = $"{p}.levels[{i}]";
                    if (l == null) { Error(lp, "is empty"); continue; }
                    Between(l.Cost, 0, 1000, lp + ".cost");
                    Between(l.Days, 0, SlotTemplates.MaxDays, lp + ".days");
                    if (l.Repeat != null)
                    {
                        Between(l.Repeat, 1, SlotTemplates.MaxRepeat, lp + ".repeat");
                        if (i < count - 1 && l.Repeat > 1) Error(lp + ".repeat", "only the last level can repeat");
                    }
                    CheckSlotPay(l.Pay, lp + ".pay", scope);
                    CheckStep(t, l, lp, owner, names);
                    if (l.Choices != null)
                    {
                        if (l.Choices.Count is < 2 or > SlotTemplates.MaxChoices) Error(lp + ".choices", $"2 to {SlotTemplates.MaxChoices} choices (or leave choices out)");
                        var choiceIds = new HashSet<string>(StringComparer.Ordinal);
                        for (int c = 0; c < l.Choices.Count; c++)
                        {
                            var ch = l.Choices[c];
                            string cp = $"{lp}.choices[{c}]";
                            if (ch == null) { Error(cp, "is empty"); continue; }
                            if (!Ids.IsValid(ch.Id) || !choiceIds.Add(ch.Id)) Error(cp + ".id", "each choice needs its own id (a-z, 0-9, '.', '_', '-')");
                            if (string.IsNullOrWhiteSpace(ch.Label)) Warn(cp + ".label", "has no label; the popup shows its id");
                            if (ch.Icon?.StartsWith("asset:") == true) { if (pack.Assets?.ContainsKey(ch.Icon.Substring(6)) != true) Error(cp + ".icon", $"no asset \"{ch.Icon.Substring(6)}\" in this pack's \"assets\""); }
                            else if (ch.Icon != null && ResourceIcons.Find(ch.Icon) == null) Error(cp + ".icon", $"no icon \"{ch.Icon}\" (built in: {string.Join(", ", ResourceIcons.Names)}; or \"asset:<key>\")");
                            foreach (var field in new[] { "cost", "pay", "days", "repeat" })
                                if (ch.Extra?.ContainsKey(field) == true) Error($"{cp}.{field}", $"\"{field}\" belongs to the level: every choice costs the same (it's paid before the popup opens)");
                            CheckStep(t, ch, cp, owner, names);
                        }
                    }
                    bool gone = l.Gone == true && (l.Choices ?? []).All(c => c?.Gone != false);
                    if (!look && !gone && l.Visual is not { Count: > 0 } && i == 0 && (l.Choices ?? []).All(c => c?.Visual is not { Count: > 0 }))
                        Warn(p + ".visual", "has no look: the finished building is invisible (give it a visual, parts, or \"gone\")");
                }
            }

            private void CheckStep(SlotTemplateDef t, SlotStep s, string p, Owner owner, HashSet<string> parts)
            {
                CheckLook(s.Visual, p + ".visual");
                Between(s.Hp, -1000000, 1000000, p + ".hp");
                foreach (var (list, key) in new[] { (s.Show, "show"), (s.Hide, "hide") })
                    for (int i = 0; i < (list?.Count ?? 0); i++)
                        if (list[i] == null || !parts.Contains(list[i])) Error($"{p}.{key}[{i}]", $"no part named \"{list[i]}\"" + ExprChecker.Suggest(list[i] ?? "", parts));
                switch (s.Income)
                {
                    case null: break;
                    case JValue v when v.Type is JTokenType.Integer or JTokenType.Float: Between((float)v, -1000, 1000, p + ".income"); break;
                    case JObject o:
                        foreach (var kv in o.Properties())
                        {
                            if (kv.Value.Type is not (JTokenType.Integer or JTokenType.Float)) Error($"{p}.income.{kv.Name}", "must be a number");
                            if (kv.Name != "gold") CheckIncomeName(kv.Name.TrimStart('$'), $"{p}.income.{kv.Name}");
                        }
                        break;
                    default: Error(p + ".income", "must be a number of gold, or { \"gold\": 1, \"<resource>\": 1 }"); break;
                }
                var scope = Scope(owner, LogicSchema.Events["signal"]);
                foreach (var (list, key) in new[] { (s.Do, "do"), (s.Undo, "undo") })
                    if (list != null) Actions(list, $"{p}.{key}", scope, owner, new HashSet<string>());
                if (s.Undo != null && s.Do == null) Warn(p + ".undo", "undo takes back what `do` did, and there's no `do`");
            }

            private void CheckSlotPay(JToken pay, string p, CheckScope scope)
            {
                switch (pay)
                {
                    case null: return;
                    case JObject o:
                        foreach (var kv in o.Properties())
                        {
                            CheckResourceName(kv.Name, $"{p}.{kv.Name}");
                            if (kv.Value.Type == JTokenType.String && ((string)kv.Value).StartsWith("=")) Expression(((string)kv.Value).Substring(1), $"{p}.{kv.Name}", scope, LType.Number);
                            else if (kv.Value.Type is not (JTokenType.Integer or JTokenType.Float) || (double)kv.Value < 0) Error($"{p}.{kv.Name}", "must be a number, 0 or more");
                        }
                        return;
                    case JArray a:
                        CheckPay(a.Select(x => (x as JObject)?.ToObject<PayDef>(Serializer)).ToList(), p, scope);
                        return;
                    default: Error(p, "must be { \"<resource>\": amount } or a list of { var, amount, label }"); return;
                }
            }

            /// <summary>A resource is a level variable; each level that places the template has to declare it.</summary>
            private void CheckResourceName(string name, string p)
            {
                name = name.TrimStart('$');
                if (!VarName.IsMatch(name)) { Error(p, "a resource is a level variable: letters, digits and '_'"); return; }
                if (pack.Levels?.Any(l => l != null) == true && !allLevelVars.Contains(name)) Error(p, $"no level variable \"{name}\" (declare it in logic.vars)");
            }

            /// <summary>Income is paid in declared resources only (a plain variable has no payout).</summary>
            private void CheckIncomeName(string name, string p)
            {
                if (pack.Levels?.Any(l => l != null) == true && !pack.Levels.SelectMany(ResourceValidator.Ids).Contains(name)) Error(p, $"no resource \"{name}\" (declare it in logic.resources)");
            }

            private void CheckLook(List<VisualsDef> look, string p)
            {
                if (look == null) return;
                if (look.Count > 24) Error(p, "at most 24 models in one look");
                for (int i = 0; i < look.Count; i++)
                {
                    var v = look[i];
                    string vp = look.Count == 1 ? p : $"{p}[{i}]";
                    if (v?.Mesh == null) { Error(vp + ".mesh", "needs a model: \"mesh:<scenery mesh>\", \"asset:<key>\" or \"vanilla:<unit id>\""); continue; }
                    if (v.Tint != null && !ParamForms.TryParseColor(v.Tint, out _, out _, out _, out _)) Error(vp + ".tint", "must be a colour: " + ParamForms.ColorHelp);
                    if (ModelRef.Kind(v.Mesh, out string uid) == ModelKind.Invalid) Error(vp + ".mesh", "must be \"asset:<key>\", \"mesh:<scenery mesh>\" or \"vanilla:<unit id>\"");
                    else if (game != null && ModelRef.Kind(v.Mesh) == ModelKind.Unit && !game.HasVanillaUnit(uid, null)) Error(vp + ".mesh", Validator.Unavailable(game, uid, $"no vanilla unit \"{uid}\""));
                    else if (ModelRef.Kind(v.Mesh) == ModelKind.Scenery && (game as IDlcContext)?.DlcOf(v.Mesh) != null) Error(vp + ".mesh", Validator.Unavailable(game, v.Mesh, null));
                    if (v.MeshOffset != null && v.MeshOffset.Length != 3) Error(vp + ".meshOffset", "must be [x, y, z]");
                    Between(v.MeshScale, 0.001f, 1000, vp + ".meshScale");
                }
            }

            private void Between(float? v, float min, float max, string p)
            {
                if (v is float x && (float.IsNaN(x) || x < min || x > max)) Error(p, $"must be between {min:0.###} and {max:0.###}");
            }
        }
    }
}
