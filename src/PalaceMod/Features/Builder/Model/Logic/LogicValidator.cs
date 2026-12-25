using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PalaceMod.Builder.Model.Logic
{
    /// <summary>
    /// Validator.ValidateLogic (docs/builder-engine.md, "Validation and errors"): checks every rule, action, component,
    /// status, preset use and expression in a pack against LogicSchema, with JSON paths (and a column for expressions)
    /// so the Studio's Problems popup can open the right card. Runs on the preset-expanded pack; rules from a preset
    /// carry the path of their use.
    /// </summary>
    public static partial class LogicValidator
    {
        public static void Validate(DesignPack pack, IValidationContext game, List<ValidationIssue> issues)
        {
            if (pack == null || !HasLogic(pack)) return;
            var expanded = Presets.Expand(pack, issues);
            if (expanded == null) return;
            new Walker(pack, expanded, game, issues).Run();
            UnknownFields(JObject.FromObject(pack, Serializer), "pack", "", issues);
        }

        /// <summary>Warns about fields no def knows (a typo like "hitable" would otherwise be silently kept), walking
        /// LogicSchema.Components. Fields starting with '_' are tool marks and skipped.</summary>
        public static void UnknownFields(JToken node, string comp, string path, List<ValidationIssue> issues)
        {
            if (node is not JObject o || !LogicSchema.Components.TryGetValue(comp, out var spec)) return;
            foreach (var p in o.Properties())
            {
                string here = path.Length == 0 ? p.Name : $"{path}.{p.Name}";
                if (spec.Children.TryGetValue(p.Name, out var child)) { UnknownFields(p.Value, child, here, issues); continue; }
                if (spec.Children.TryGetValue(p.Name + "[]", out child))
                {
                    if (p.Value is JArray a) for (int i = 0; i < a.Count; i++) UnknownFields(a[i], child, $"{here}[{i}]", issues);
                    continue;
                }
                if (spec.Children.TryGetValue(p.Name + "{}", out child))
                {
                    if (p.Value is JObject m) foreach (var q in m.Properties()) UnknownFields(q.Value, child, comp == "logic" && p.Name == "attach" ? $"{here}[\"{q.Name}\"]" : $"{here}.{q.Name}", issues);
                    continue;
                }
                if (p.Name.StartsWith("_") || spec.Fields.Contains(p.Name)) continue;
                // Only the behaviour engine's blocks are checked; the older pack fields keep their own validation.
                if (comp is "pack" or "unit" or "level" or "visual") continue;
                issues.Add(new ValidationIssue(Severity.Warning, here, $"unknown field \"{p.Name}\"" + ExprChecker.Suggest(p.Name, spec.Fields) + " (it's kept but does nothing)"));
            }
        }

        /// <summary>Whether the pack uses the behaviour engine at all (rules, logic, templates, statuses or presets).</summary>
        public static bool HasLogic(DesignPack pack) =>
            (pack.Entities?.Count ?? 0) > 0 || (pack.Statuses?.Count ?? 0) > 0 || (pack.Presets?.Count ?? 0) > 0 || (pack.SlotTemplates?.Count ?? 0) > 0 ||
            (pack.Units ?? []).Any(u => u != null && (u.Rules != null || u.Vars != null || u.Labels != null || u.Targeting != null || u.Movement != null || u.Attacks != null || u.Statuses != null || u.Counterpart != null || u.Phases != null || u.BossBar != null)) ||
            (pack.Levels ?? []).Any(l => l?.Logic != null);

        private static readonly Regex VarName = new("^[A-Za-z_][A-Za-z0-9_]*$");
        private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

        private sealed class Owner
        {
            public string Path;
            /// <summary>unit, prop, projectile, area, pickup, logic, path, point, building, line, level, status.</summary>
            public string Kind;
            public ISet<string> Vars;
            public bool LevelScript;
            public LevelCtx Level;
            public List<RuleDef> Rules;
        }

        private sealed class LevelCtx
        {
            public string Path;
            public LevelDef Def;
            public HashSet<string> Vars = new(StringComparer.Ordinal);
            public HashSet<string> Names = new(StringComparer.Ordinal);
            public Dictionary<string, ISet<string>> NamedVars = new(StringComparer.Ordinal);
        }

        private sealed partial class Walker
        {
            private readonly DesignPack original, pack;
            private readonly IValidationContext game;
            private readonly List<ValidationIssue> issues;
            private readonly HashSet<string> units = new(StringComparer.Ordinal), entities = new(StringComparer.Ordinal), statuses = new(StringComparer.Ordinal);
            private readonly HashSet<string> templates = new(StringComparer.Ordinal);
            private readonly HashSet<string> anyEntityVars = new(StringComparer.Ordinal);
            private readonly HashSet<string> allLevelVars = new(StringComparer.Ordinal);
            private readonly HashSet<string> ruleIds = new(StringComparer.Ordinal);
            private readonly Dictionary<string, ISet<string>> templateVars = new(StringComparer.Ordinal);
            private readonly List<LevelCtx> levels = [];
            /// <summary>For the loop check: (owner path, listened signal or null, signals sent without a wait).</summary>
            private readonly List<(string Path, string Hears, HashSet<string> Sends)> signalEdges = [];

            public Walker(DesignPack original, DesignPack pack, IValidationContext game, List<ValidationIssue> issues)
            {
                this.original = original; this.pack = pack; this.game = game; this.issues = issues;
                names = game as ILogicNamesContext;
            }

            /// <summary>The game's effect and sound names, when the validator runs with the game (null offline).</summary>
            private readonly ILogicNamesContext names;

            private void Error(string path, string msg) => issues.Add(new ValidationIssue(Severity.Error, path, msg));
            private void Warn(string path, string msg) => issues.Add(new ValidationIssue(Severity.Warning, path, msg));

            public void Run()
            {
                Collect();
                for (int i = 0; i < (pack.Units?.Count ?? 0); i++)
                {
                    var u = pack.Units[i];
                    if (u == null) continue;
                    string p = $"units[{i}]";
                    var owner = new Owner { Path = p, Kind = "unit", Vars = templateVars.TryGetValue(u.Id ?? "", out var tv) ? tv : null, Rules = u.Rules };
                    CheckLabels(u.Labels, p + ".labels");
                    CheckVarDecls(u.Vars, p + ".vars");
                    CheckTargeting(u.Targeting, p + ".targeting", owner);
                    CheckMovement(u.Movement, p + ".movement", owner);
                    CheckAttacks(u.Attacks, p + ".attacks", owner);
                    CheckStatusRefs(u.Statuses, p + ".statuses");
                    CheckPhases(u, p, owner);
                    if (u.Interact != null) CheckInteract(u.Interact, p + ".interact", Scope(owner, null));
                    CheckParts(u.Parts, p + ".parts", Scope(owner, null));
                    if (u.Counterpart != null) CheckTemplate(u.Counterpart, p + ".counterpart", Scope(owner, null));
                    CheckLight(u.Light, p + ".light", Scope(owner, null));
                    CheckRules(owner, LogicLowering.LoweredRuleIndex(u, LogicLowering.IsUnitIn(pack)));
                }
                for (int i = 0; i < (pack.Entities?.Count ?? 0); i++)
                {
                    var e = pack.Entities[i];
                    if (e == null) { Error($"entities[{i}]", "is empty"); continue; }
                    CheckTemplateFields(e, $"entities[{i}]", templateVars.TryGetValue(e.Id ?? "", out var tv) ? tv : null, null, place: false);
                }
                for (int i = 0; i < (pack.Statuses?.Count ?? 0); i++) CheckStatus(pack.Statuses[i], $"statuses[{i}]");
                for (int i = 0; i < (pack.Presets?.Count ?? 0); i++) CheckPresetDef(pack.Presets[i], $"presets[{i}]");
                foreach (var lv in levels) CheckLevel(lv);
                CheckSlotTemplates();
                CheckLoops();
            }

            // ---- Declarations ---------------------------------------------------------------------------------

            private void Collect()
            {
                foreach (var u in pack.Units ?? [])
                {
                    if (u?.Id == null) continue;
                    units.Add(u.Id);
                    templateVars[u.Id] = VarSet(u.Vars);
                }
                for (int i = 0; i < (pack.Entities?.Count ?? 0); i++)
                {
                    var e = pack.Entities[i];
                    string p = $"entities[{i}].id";
                    if (e == null) continue;
                    if (!Ids.IsValid(e.Id)) { Error(p, "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'"); continue; }
                    if (units.Contains(e.Id)) Error(p, $"\"{e.Id}\" is also a unit's id; templates share one namespace");
                    else if (!entities.Add(e.Id)) Error(p, $"\"{e.Id}\" is used twice");
                    templateVars[e.Id] = VarSet(e.Vars);
                }
                templates.UnionWith(units);
                templates.UnionWith(entities);
                for (int i = 0; i < (pack.Statuses?.Count ?? 0); i++)
                {
                    var s = pack.Statuses[i];
                    if (s == null) continue;
                    if (!Ids.IsValid(s.Id)) Error($"statuses[{i}].id", "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'");
                    else if (!statuses.Add(s.Id)) Error($"statuses[{i}].id", $"\"{s.Id}\" is used twice");
                }
                var presetIds = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < (original.Presets?.Count ?? 0); i++)
                {
                    var pr = original.Presets[i];
                    if (pr == null) continue;
                    if (!Ids.IsValid(pr.Id)) Error($"presets[{i}].id", "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'");
                    else if (!presetIds.Add(pr.Id)) Error($"presets[{i}].id", $"\"{pr.Id}\" is used twice");
                }
                foreach (var set in templateVars.Values) anyEntityVars.UnionWith(set);
                foreach (var r in AllRules()) if (r?.Id != null) ruleIds.Add(r.Id);

                for (int i = 0; i < (pack.Levels?.Count ?? 0); i++)
                {
                    var l = pack.Levels[i];
                    if (l?.Logic == null) continue;
                    var ctx = new LevelCtx { Path = $"levels[{i}].logic", Def = l };
                    foreach (var k in l.Logic.Vars?.Keys ?? Enumerable.Empty<string>()) ctx.Vars.Add(k);
                    ctx.Vars.UnionWith(ResourceValidator.Ids(l));
                    allLevelVars.UnionWith(ctx.Vars);
                    foreach (var place in l.Logic.Places ?? [])
                    {
                        if (place == null) continue;
                        var vars = VarSet(place.Vars);
                        if (place.Entity != null && templateVars.TryGetValue(place.Entity, out var tv)) vars.UnionWith(tv);
                        anyEntityVars.UnionWith(vars);
                        foreach (var n in new[] { place.Id, place.Name }.Where(n => n != null))
                        {
                            ctx.Names.Add(n);
                            ctx.NamedVars[n] = vars;
                        }
                    }
                    foreach (var kv in l.Logic.Attach ?? [])
                    {
                        var vars = VarSet(kv.Value?.Vars);
                        anyEntityVars.UnionWith(vars);
                        if (kv.Value?.Name != null) { ctx.Names.Add(kv.Value.Name); ctx.NamedVars[kv.Value.Name] = vars; }
                    }
                    levels.Add(ctx);
                }
            }

            private static HashSet<string> VarSet(Dictionary<string, JToken> vars) => new(vars?.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal);

            private IEnumerable<RuleDef> AllRules()
            {
                foreach (var u in pack.Units ?? []) foreach (var r in u?.Rules ?? []) yield return r;
                foreach (var e in pack.Entities ?? []) foreach (var r in e?.Rules ?? []) yield return r;
                foreach (var s in pack.Statuses ?? []) foreach (var r in s?.Rules ?? []) yield return r;
                foreach (var l in pack.Levels ?? [])
                {
                    if (l?.Logic == null) continue;
                    foreach (var r in l.Logic.Rules ?? []) yield return r;
                    foreach (var p in l.Logic.Places ?? []) foreach (var r in p?.Rules ?? []) yield return r;
                    foreach (var a in l.Logic.Attach ?? []) foreach (var r in a.Value?.Rules ?? []) yield return r;
                }
            }

            private void CheckVarDecls(Dictionary<string, JToken> vars, string path)
            {
                foreach (var kv in vars ?? [])
                {
                    string p = $"{path}.{kv.Key}";
                    if (!VarName.IsMatch(kv.Key)) Error(p, "variable names use letters, digits and '_' and don't start with a digit");
                    var v = kv.Value;
                    switch (v?.Type)
                    {
                        case JTokenType.Integer: case JTokenType.Float: case JTokenType.Boolean: case JTokenType.Array: break;
                        case JTokenType.String:
                        {
                            var list = new List<ExprIssue>();
                            ExprChecker.Check((string)v, new CheckScope(), list, out _);
                            Report(p, list);
                            break;
                        }
                        case JTokenType.Object:
                        {
                            string t = (string)v["type"];
                            if (!new[] { "number", "bool", "text", "position", "entity", "set", "list", "template" }.Contains(t))
                                Error(p + ".type", "must be number, bool, text, position, entity, set, list or template");
                            break;
                        }
                        default: Error(p, "start value must be a number, bool, \"expression\", [] or {\"type\", \"value\"}"); break;
                    }
                }
            }

            private void CheckLabels(List<string> labels, string path)
            {
                for (int i = 0; i < (labels?.Count ?? 0); i++)
                    if (string.IsNullOrWhiteSpace(labels[i]) || labels[i].Any(c => char.IsWhiteSpace(c) || c == '#'))
                        Error($"{path}[{i}]", "a label is one word without '#' (filters write it #label)");
            }

            private void CheckStatusRefs(List<string> refs, string path)
            {
                for (int i = 0; i < (refs?.Count ?? 0); i++)
                    if (!statuses.Contains(refs[i])) Error($"{path}[{i}]", $"no status \"{refs[i]}\"" + ExprChecker.Suggest(refs[i], statuses));
            }

            // ---- Scopes ---------------------------------------------------------------------------------------

            private CheckScope Scope(Owner owner, EventSpec ev) => new()
            {
                Event = ev,
                LevelScript = owner.LevelScript,
                LevelVars = owner.Level != null ? owner.Level.Vars : pack.Levels?.Any(l => l?.Logic != null) == true ? allLevelVars : null,
                SelfVars = owner.LevelScript ? null : owner.Vars ?? (owner.Kind == "status" ? anyEntityVars : null),
                AnyEntityVars = anyEntityVars,
                Names = owner.Level?.Names ?? (levels.Count > 0 ? new HashSet<string>(levels.SelectMany(l => l.Names)) : null),
                NamedVars = owner.Level?.NamedVars,
                Templates = templates,
                Statuses = statuses,
            };

            private void Report(string path, List<ExprIssue> list)
            {
                foreach (var i in list)
                    issues.Add(new ValidationIssue(i.Warning ? Severity.Warning : Severity.Error, path, $"col {i.Col + 1}: {i.Message}"));
            }

            private LType Expression(string src, string path, CheckScope scope, LType want, string what = null)
            {
                var list = new List<ExprIssue>();
                var t = ExprChecker.Check(src, scope, list, out var node);
                Report(path, list);
                if (node != null && list.Count == 0 && !ExprChecker.Accepts(want, t) && !(want == LType.Set && t == LType.Level))
                    Error(path, $"{what ?? "this"} needs a {LogicSchema.TypeName(want)}, but \"{src}\" is a {LogicSchema.TypeName(t)}");
                return t;
            }

            private void FilterString(string src, string path, CheckScope scope)
            {
                var list = new List<ExprIssue>();
                ExprChecker.CheckFilter(src, scope, list);
                Report(path, list);
            }

            private void Text(string src, string path, CheckScope scope)
            {
                if (src == null) return;
                if (src.StartsWith("=")) { Expression(src.Substring(1), path, scope, LType.Any); return; }
                var parts = Expr.ParseInterp(src, out string err, out int col);
                if (parts == null) { Error(path, $"col {col + 1}: {err}"); return; }
                foreach (var node in parts.OfType<ExprNode>())
                {
                    var c = new ExprChecker(scope);
                    c.Visit(node);
                    Report(path, c.Issues);
                }
            }

            // ---- Rules ----------------------------------------------------------------------------------------

            private void CheckRules(Owner owner, int skipIndex = -1)
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < (owner.Rules?.Count ?? 0); i++)
                {
                    var r = owner.Rules[i];
                    string p = r?.Extra != null && r.Extra.TryGetValue(Presets.SourceField, out var src) ? (string)src : $"{owner.Path}.rules[{i}]";
                    if (r == null) { Error(p, "is empty"); continue; }
                    if (r.Id != null && !ids.Add(r.Id)) Warn(p + ".id", $"another rule here has the id \"{r.Id}\" (enableRule/disableRule act on both)");
                    if (i == skipIndex) continue; // checked as a unit ref by Validator
                    CheckRule(r, p, owner);
                }
            }

            private void CheckRule(RuleDef r, string p, Owner owner)
            {
                if (r.Preset != null) return; // reported by Presets.Expand
                if (r.When?.On == null) { Error(p + ".when", "needs an event (\"when\": \"death\" or {\"on\": ...})"); return; }
                if (!LogicSchema.Events.TryGetValue(r.When.On, out var ev))
                {
                    Error(p + ".when", $"unknown event \"{r.When.On}\"" + ExprChecker.Suggest(r.When.On, LogicSchema.Events.Keys) + " (made with a newer PalaceMod?)");
                    return;
                }
                var scope = Scope(owner, ev);
                var w = r.When;
                if (w.Of != null) FilterString(w.Of, p + ".when.of", scope);
                if (w.Of != null && ev.OwnOnly) Error(p + ".when.of", $"\"{ev.Name}\" only hears its owner's own; put the rule on the entity itself");
                // "range" is the `of` listener's radius, except on events that take a range param themselves (near).
                bool ownRange = ev.Params.Any(x => x.Name == "range");
                if (w.Range != null) Num(w.Range, p + ".when.range", scope, 0, null);
                if (w.Range != null && w.Of == null && !ownRange) Warn(p + ".when.range", "range only applies with \"of\"");
                foreach (var prop in w.Params.Properties())
                {
                    var spec = ev.Params.FirstOrDefault(x => x.Name == prop.Name);
                    if (spec == null) { Warn($"{p}.when.{prop.Name}", $"the event \"{ev.Name}\" has no param \"{prop.Name}\"" + ExprChecker.Suggest(prop.Name, ev.Params.Select(x => x.Name))); continue; }
                    Param(spec, prop.Value, $"{p}.when.{prop.Name}", scope, owner, null);
                }
                foreach (var spec in ev.Params.Where(x => x.Required && w.Params[x.Name] == null && !(x.Name == "range" && w.Range != null)))
                    Error(p + ".when", $"the event \"{ev.Name}\" needs \"{spec.Name}\" ({spec.Description})");
                if (ev.Name == "every" && w.Params["seconds"] is JValue sec && (sec.Type == JTokenType.Integer || sec.Type == JTokenType.Float) && (double)sec < 0.1)
                    Warn(p + ".when.seconds", "every is clamped to 0.1 s");
                if (owner.LevelScript && !ev.Global && w.Of == null)
                    Error(p + ".when", $"the level script hears \"{ev.Name}\" only from entities: give \"of\" (e.g. {{\"on\": \"{ev.Name}\", \"of\": \"enemy\"}})");
                else if (!owner.LevelScript && w.Of == null && !ev.Owners.Contains("any") && !ev.Owners.Contains(owner.Kind) && owner.Kind != "status")
                    Warn(p + ".when", $"\"{ev.Name}\" fires on {string.Join("/", ev.Owners)} entities, not on this {owner.Kind}; add \"of\" to hear others'");
                if (ev.Name == "kingAction" && owner.Level != null && w.Params["action"] is JValue ka && ka.Type == JTokenType.String &&
                    !(owner.Level.Def.Logic.KingActions ?? []).Any(k => k?.Id == (string)ka))
                    Error(p + ".when.action", $"no king action \"{ka}\" in logic.kingActions");
                if (ev.Name == "varChanged" && w.Params["name"] is JValue vn && vn.Type == JTokenType.String)
                {
                    var known = owner.LevelScript ? scope.LevelVars : owner.Vars;
                    string name = ((string)vn).TrimStart('$');
                    if (known != null && !known.Contains(name)) Error(p + ".when.name", $"unknown variable \"{name}\"" + ExprChecker.Suggest(name, known));
                }
                foreach (var (c, idx) in r.Conditions().Select((c, idx) => (c, idx)))
                    Expression(c, r.If?.Type == JTokenType.Array ? $"{p}.if[{idx}]" : p + ".if", scope, LType.Bool, "a condition");
                if (r.If != null && r.If.Type != JTokenType.String && r.If.Type != JTokenType.Array && r.If.Type != JTokenType.Boolean)
                    Error(p + ".if", "must be an expression or a list of expressions");
                if (r.Cooldown is double cd && cd < 0) Error(p + ".cooldown", "must be 0 or more");
                if (r.Do == null || r.Do.Count == 0) Warn(p + ".do", "does nothing");
                var sends = new HashSet<string>(StringComparer.Ordinal);
                Actions(r.Do, p + ".do", scope, owner, sends);
                signalEdges.Add((p, ev.Name == "signal" ? (string)w.Params["name"] : null, sends));
            }

            private void Actions(List<ActionDef> list, string path, CheckScope scope, Owner owner, HashSet<string> sends)
            {
                bool waited = false;
                for (int i = 0; i < (list?.Count ?? 0); i++)
                {
                    var a = list[i];
                    string p = $"{path}[{i}]";
                    if (a == null) { Error(p, "is empty"); continue; }
                    if (a.Do == "wait") waited = true;
                    Action(a, p, scope, owner, waited ? null : sends);
                }
            }

            private void Action(ActionDef a, string p, CheckScope scope, Owner owner, HashSet<string> sends)
            {
                if (a.Do == null) { Error(p, "needs \"do\": the action's name"); return; }
                if (!LogicSchema.Actions.TryGetValue(a.Do, out var spec))
                {
                    Error(p + ".do", $"unknown action \"{a.Do}\"" + ExprChecker.Suggest(a.Do, LogicSchema.Actions.Keys) + " (made with a newer PalaceMod?)");
                    return;
                }
                foreach (var kv in a.Params ?? new Dictionary<string, JToken>())
                    if (kv.Key != Presets.SourceField && spec.Param(kv.Key) == null)
                        Warn($"{p}.{kv.Key}", $"\"{a.Do}\" has no param \"{kv.Key}\"" + ExprChecker.Suggest(kv.Key, spec.Params.Select(x => x.Name)));
                foreach (var ps in spec.Params.Where(x => x.Required && a.Get(x.Name) == null))
                    Error(p, $"\"{a.Do}\" needs \"{ps.Name}\" ({ps.Description})");
                // Params of an action applied to a set are evaluated per member, with `it` bound.
                var inner = a.Get("target") != null && spec.Targeted ? scope.With(s => s.HasIt = true) : scope;
                foreach (var ps in spec.Params)
                {
                    var v = a.Get(ps.Name);
                    if (v == null || v.Type == JTokenType.Null) continue;
                    Param(ps, v, $"{p}.{ps.Name}", ps.Name == "target" ? scope : inner, owner, a, sends);
                }
                switch (a.Do)
                {
                    case "setStat":
                    {
                        int n = new[] { "value", "add", "mult" }.Count(k => a.Get(k) != null);
                        if (n != 1) Error(p, "setStat needs exactly one of value, add or mult");
                        break;
                    }
                    case "signal":
                        if (sends != null && a.GetString("name") is string sig) sends.Add(sig);
                        break;
                    case "spawn":
                    case "launch":
                    {
                        string e = a.GetString("entity");
                        if (e != null && !e.StartsWith("=") && pack.FindEntity(e)?.Body?.Walkable == true)
                            Warn(p + ".entity", $"\"{e}\" has a walkable body: each time one appears or goes at runtime the pathfinding round it is rebuilt (30-100 ms); fine now and then, not many times a second (a fixed one belongs in logic.places)");
                        if (a.Do != "launch") break;
                        if (e != null && !e.StartsWith("=") && pack.FindEntity(e) is { } ent && ent.Projectile == null)
                            Warn(p + ".entity", $"\"{e}\" has no projectile block, so it flies with the defaults");
                        break;
                    }
                    case "drift":
                        if (a.Get("dir") == null && a.Get("toward") == null && a.Get("from") == null) Error(p, "drift needs dir, toward or from");
                        break;
                    case "setTargeting":
                        if (a.Get("targeting") == null && a.Get("prepend") == null && a.Get("remove") == null) Error(p, "setTargeting needs targeting, prepend or remove");
                        break;
                    case "listRemove":
                        if (a.Get("value") == null && a.Get("index") == null) Error(p, "listRemove needs value or index");
                        break;
                    case "waves":
                    {
                        string op = a.GetString("op");
                        if (op == "addSpawn" && (a.Get("unit") == null)) Error(p, "addSpawn needs \"unit\"");
                        if (op is "scaleCount" or "scaleHp" && a.Get("value") == null) Error(p, $"{op} needs \"value\"");
                        if (op == "removeUnit" && a.Get("unit") == null) Error(p, "removeUnit needs \"unit\"");
                        break;
                    }
                    case "building":
                    {
                        string op = a.GetString("op");
                        if (op is "setCost" or "setIncome" && a.Get("value") == null) Error(p, $"{op} needs \"value\"");
                        break;
                    }
                }
            }

            private void Param(ParamSpec ps, JToken v, string p, CheckScope scope, Owner owner, ActionDef action, HashSet<string> sends = null)
            {
                bool isString = v.Type == JTokenType.String;
                string s = isString ? (string)v : null;
                // How the game reads it (ParamForms: the runtime's own rule). `src` is the expression without its `=`.
                var form = ParamForms.Classify(ps.Type, ps.Name, v, out string src);
                if (isString && form == ParamForm.Expression && ps.Type is "color" or "fx" or "sound" or "enum")
                {
                    Expression(src, p, scope, LType.Text, ps.Name);
                    return;
                }
                switch (ps.Type)
                {
                    case "number": case "int":
                        if (isString) Expression(src, p, scope, LType.Number, ps.Name);
                        else if (v.Type == JTokenType.Integer || v.Type == JTokenType.Float)
                        {
                            double d = (double)v;
                            if (ps.Min is double lo && d < lo) { if (ps.Name is "seconds" or "every" or "times") Warn(p, $"clamped to {lo.ToString(CultureInfo.InvariantCulture)}"); else Error(p, $"must be at least {lo.ToString(CultureInfo.InvariantCulture)}"); }
                            if (ps.Max is double hi && d > hi) { if (ps.Name is "times" or "count" or "limit") Warn(p, $"clamped to {hi.ToString(CultureInfo.InvariantCulture)}"); else Error(p, $"must be at most {hi.ToString(CultureInfo.InvariantCulture)}"); }
                            if (ps.Type == "int" && d != Math.Floor(d)) Error(p, "must be a whole number");
                        }
                        else Error(p, "must be a number or an expression");
                        break;
                    case "bool":
                        if (isString) Expression(src, p, scope, LType.Bool, ps.Name);
                        else if (v.Type != JTokenType.Boolean) Error(p, "must be true, false or an expression");
                        break;
                    case "text":
                        if (isString) Text(s, p, scope);
                        else if (v.Type is JTokenType.Integer or JTokenType.Float or JTokenType.Boolean) { }
                        else Error(p, "must be text");
                        break;
                    case "position":
                        if (isString) Expression(src, p, scope, LType.Position, ps.Name);
                        else if (v is JArray arr) { if (arr.Count < 2 || arr.Count > 3 || arr.Any(x => x.Type != JTokenType.Integer && x.Type != JTokenType.Float)) Error(p, "must be [x, z] or [x, y, z]"); }
                        else Error(p, "must be an expression (an entity or vec(...)) or [x, y, z]");
                        break;
                    case "entity":
                        if (isString) Expression(src, p, scope, LType.Entity, ps.Name);
                        else Error(p, "must be a selector expression (self, other, @name, nearest('foe', 10)...)");
                        break;
                    case "entities":
                        if (!isString) { Error(p, "must be a selector expression"); break; }
                        if (form == ParamForm.Literal) break;   // signal's to: "all"
                        Expression(src, p, scope, LType.Set, ps.Name);
                        break;
                    case "template":
                        if (!isString) { Error(p, "must be a template id or \"=expression\""); break; }
                        CheckTemplate(s, p, scope);
                        break;
                    case "filter":
                        if (!isString) { Error(p, "must be a filter string"); break; }
                        FilterString(s, p, scope);
                        break;
                    case "status":
                        if (!isString) { Error(p, "must be a status id"); break; }
                        if (s.StartsWith("=")) Expression(s.Substring(1), p, scope, LType.Text);
                        else if (!statuses.Contains(s)) Error(p, $"no status \"{s}\"" + ExprChecker.Suggest(s, statuses) + " (add it to the pack's statuses)");
                        break;
                    case "rule":
                        if (!isString) { Error(p, "must be a rule id"); break; }
                        if (!ruleIds.Contains(s)) Warn(p, $"no rule has the id \"{s}\"" + ExprChecker.Suggest(s, ruleIds));
                        break;
                    case "var":
                    {
                        if (!isString) { Error(p, "must be a variable name"); break; }
                        string name = s.TrimStart('$');
                        string target = action?.GetString("target");
                        bool level = s.StartsWith("$") || target == "level" || owner.LevelScript && target == null;
                        ISet<string> known = level ? scope.LevelVars : target == null || target == "self" ? owner.Vars ?? (owner.Kind == "status" ? anyEntityVars : null) : anyEntityVars;
                        if (!VarName.IsMatch(name)) Error(p, "variable names use letters, digits and '_'");
                        else if (known != null && !known.Contains(name))
                            Error(p, $"unknown variable \"{(level ? "$" : "")}{name}\"" + ExprChecker.Suggest(name, known) + (level ? " (declare it in logic.vars)" : " (declare it in vars)"));
                        break;
                    }
                    case "signal": case "label":
                        if (!isString || string.IsNullOrWhiteSpace(s)) Error(p, $"must be a {ps.Type} name");
                        else Text(s, p, scope);
                        break;
                    case "enum":
                    {
                        var opts = action?.Do == "setStat" && ps.Name == "stat" ? LogicSchema.Stats.Keys.ToArray() : ps.Options;
                        string val = isString ? s : v.Type == JTokenType.Boolean ? ((bool)v ? "true" : "false") : null;
                        if (val == null || opts != null && !opts.Contains(val))
                            Error(p, $"must be one of {string.Join(", ", opts ?? [])}" + (val != null ? ExprChecker.Suggest(val, opts) : ""));
                        break;
                    }
                    case "actions":
                    {
                        if (v is not JArray va) { Error(p, "must be a list of actions"); break; }
                        var list = ActionList(va);
                        var inner = scope;
                        if (ps.Binds == "spawned")
                        {
                            string ent = action?.GetString("entity") ?? action?.GetString("with");
                            ISet<string> vars = ent != null && !ent.StartsWith("=") && templateVars.TryGetValue(ContentRef.Parse(ent).Id ?? ent, out var tv) ? tv : null;
                            if (ent != null && ent.StartsWith("=")) vars = anyEntityVars;
                            inner = scope.With(x => { x.HasSpawned = true; x.SpawnedVars = vars; if (action?.Do == "launch" && ps.Name == "onImpact" && x.Event?.Other == null) x.ExtraRoles = new() { ["other"] = LType.Entity }; });
                        }
                        if (action?.Do == "forEach")
                        {
                            string loopVar = action.GetString("as");
                            inner = scope.With(x =>
                            {
                                x.HasIt = true;
                                if (loopVar != null && Expr.IsIdentifier(loopVar))
                                    x.ExtraRoles = new Dictionary<string, LType>(x.ExtraRoles ?? new Dictionary<string, LType>()) { [loopVar] = LType.Entity };
                            });
                        }
                        Actions(list, p, inner, owner, sends);
                        break;
                    }
                    case "options":
                    {
                        if (v is not JArray opts) { Error(p, "must be [{ \"weight\": n, \"do\": [...] }, ...]"); break; }
                        for (int i = 0; i < opts.Count; i++)
                        {
                            if (opts[i] is not JObject o) { Error($"{p}[{i}]", "must be { \"weight\": n, \"do\": [...] }"); continue; }
                            if (o["weight"] != null) Param(new ParamSpec { Name = "weight", Type = "number", Min = 0 }, o["weight"], $"{p}[{i}].weight", scope, owner, null);
                            if (o["do"] is JArray d) Actions(ActionList(d), $"{p}[{i}].do", scope, owner, sends);
                            else Error($"{p}[{i}].do", "needs a list of actions");
                        }
                        break;
                    }
                    case "targeting":
                        if (v is not JArray tlist) { Error(p, "must be a list of filters or {\"filter\", \"range\", \"prefer\"}"); break; }
                        CheckTargeting(tlist.Select(x => x.Type is JTokenType.String or JTokenType.Object ? x.ToObject<TargetingDef>(Serializer) : null).ToList(), p, owner, scope);
                        break;
                    case "movement":
                        if (v is not JObject) { Error(p, "must be a movement block"); break; }
                        CheckMovement(v.ToObject<MovementDef>(Serializer), p, owner, scope);
                        break;
                    case "any":
                        if (isString) Expression(src, p, scope, LType.Any);
                        break;
                    case "for":
                        if (isString && (s == "night" || s == "day")) break;
                        Param(new ParamSpec { Name = ps.Name, Type = "number", Min = 0 }, v, p, scope, owner, action);
                        break;
                    case "night":
                        if (isString && s == "current") break;
                        Param(new ParamSpec { Name = ps.Name, Type = "int", Min = 1 }, v, p, scope, owner, action);
                        break;
                    case "slot":
                        if (!isString) { Error(p, "must be an expression giving a slot (@name, it, nearest(...)) or a Studio key (\"slot:Tower 3\")"); break; }
                        if (form == ParamForm.Literal) break;   // a Studio key
                        Expression(src, p, scope, LType.Entity, "slot");
                        break;
                    case "types":
                        if (v is not JArray ta || ta.Any(x => x.Type != JTokenType.String)) Error(p, "must be a list of labels, e.g. [\"fire\"]");
                        break;
                    case "keep":
                        if (v is not JArray ka || ka.Any(x => x.Type != JTokenType.String || ps.Options != null && !ps.Options.Contains((string)x)))
                            Error(p, $"must be a list of {string.Join(", ", ps.Options ?? [])}");
                        break;
                    case "color":
                        if (ps.Name == "glow" && v.Type is JTokenType.Boolean or JTokenType.Integer or JTokenType.Float) break;   // on/off or a strength
                        if (!isString || !ParamForms.TryParseColor(s, out _, out _, out _, out _)) Error(p, "must be a colour: " + ParamForms.ColorHelp + ", or \"=expression\"");
                        break;
                    case "fx": case "sound":
                    {
                        string what = ps.Type == "fx" ? "effect" : "sound";
                        if (!isString || string.IsNullOrWhiteSpace(s)) { Error(p, $"must be a {what} name"); break; }
                        // Game names: the game's own list when the validator runs in it (or palace.py with a ref cache).
                        var known = ps.Type == "fx" ? names?.Effects : names?.Sounds;
                        if (known != null && !(ps.Type == "sound" && s.StartsWith("asset:")) && !known.Any(k => string.Equals(k, s, StringComparison.OrdinalIgnoreCase)))
                            Error(p, $"no game {what} \"{s}\"" + ExprChecker.Suggest(s, known) + $" (`palace.py ref {what}s` lists them)");
                        break;
                    }
                    case "local":
                        if (!isString || !Expr.IsIdentifier(s)) Error(p, "must be a plain name (letters, digits and '_')");
                        else if (Expr.Roles.Contains(s) || LogicSchema.RoleAliases.ContainsKey(s) || LogicSchema.Globals.ContainsKey(s) || LogicSchema.Functions.ContainsKey(s) || s is "true" or "false" or "and" or "or" or "not")
                            Error(p, $"\"{s}\" is already a name in expressions; pick another");
                        break;
                }
            }

            /// <summary>An action list as defs; an entry that isn't an object becomes null (reported as empty).</summary>
            private static List<ActionDef> ActionList(JArray a) => a.Select(x => x is JObject o ? o.ToObject<ActionDef>(Serializer) : null).ToList();

            private void CheckTemplate(string s, string p, CheckScope scope)
            {
                if (s.StartsWith("=")) { Expression(s.Substring(1), p, scope, LType.Template, "a template"); return; }
                var r = ContentRef.Parse(s);
                switch (r.Kind)
                {
                    case RefKind.Vanilla:
                        if (game != null && !game.HasVanillaUnit(r.Id, null)) Error(p, Validator.Unavailable(game, r.Id, $"no vanilla unit \"{r.Id}\" (`builder dump` lists them)"));
                        break;
                    case RefKind.LocalUnit:
                        if (!templates.Contains(r.Id)) Error(p, $"no template \"{r.Id}\" in this pack" + ExprChecker.Suggest(r.Id, templates) + " (a unit or entity id, or \"vanilla:<id>\")");
                        break;
                    case RefKind.PackUnit:
                        if (r.Pack == pack.Id) goto case RefKind.LocalUnit;
                        if (game != null && !game.HasPackUnit(r.Pack, r.Id)) Error(p, $"pack \"{r.Pack}\" with unit \"{r.Id}\" isn't installed");
                        break;
                    default:
                        Error(p, $"\"{s}\" isn't a template (a unit or entity id, \"vanilla:<id>\", or \"=expression\")");
                        break;
                }
            }

            /// <summary>A `light` block (docs/builder-engine.md, "Light").</summary>
            private void CheckLight(LightDef l, string p, CheckScope scope)
            {
                if (l == null) return;
                if (l.Color != null && !Validator.TryParseColor(l.Color, out _)) Error(p + ".color", "must be \"#rrggbb\"");
                Num(l.Intensity, p + ".intensity", scope, 0, 4);
                Num(l.Range, p + ".range", scope, 0.5, 200);
                Num(l.Cone, p + ".cone", scope, 1, 179);
                Num(l.Height, p + ".height", scope, 0, 60);
                Num(l.Flicker, p + ".flicker", scope, 0, 1);
                Num(l.Aim, p + ".aim", scope, -360, 360);
                if (l.Aim != null && l.Cone == null) Warn(p + ".aim", "aim only turns a cone (give cone)");
            }

            private void Num(LNum n, string p, CheckScope scope, double? min, double? max)
            {
                if (n == null) return;
                if (n.IsExpr) { Expression(n.Expr, p, scope, LType.Number); return; }
                if (n.Value is double d)
                {
                    if (min is double lo && d < lo) Error(p, $"{d.ToString(CultureInfo.InvariantCulture)} is below {lo.ToString(CultureInfo.InvariantCulture)}");
                    if (max is double hi && d > hi) Error(p, $"{d.ToString(CultureInfo.InvariantCulture)} is outside {(min ?? 0).ToString(CultureInfo.InvariantCulture)}..{hi.ToString(CultureInfo.InvariantCulture)}");
                }
            }

            /// <summary>logic.game: each rule a literal of its type or an expression (LogicSchema.GameRules).</summary>
            private void CheckGameRules(GameRulesDef g, string p, CheckScope scope)
            {
                if (g == null) return;
                var values = JObject.FromObject(g);
                foreach (var spec in LogicSchema.GameRules)
                {
                    var v = values[spec.Name];
                    if (v == null || v.Type == JTokenType.Null) continue;
                    string path = $"{p}.{spec.Name}";
                    switch (spec.Type)
                    {
                        case "enum":
                            if (v.Type != JTokenType.String) { Error(path, $"must be one of {string.Join(", ", spec.Options)}"); break; }
                            string s = (string)v;
                            if (s.StartsWith("=")) Expression(s.Substring(1), path, scope, LType.Text, spec.Name);
                            else Enum(s, path, spec.Options);
                            break;
                        case "bool":
                            if (v.Type == JTokenType.String) Expression((string)v, path, scope, LType.Bool, spec.Name);
                            else if (v.Type != JTokenType.Boolean) Error(path, "must be true, false or a condition");
                            break;
                        case "number":
                            if (v.Type == JTokenType.String) Expression((string)v, path, scope, LType.Number, spec.Name);
                            else if (v.Type is not (JTokenType.Integer or JTokenType.Float)) Error(path, "must be a number or a formula");
                            else if (spec.Min is double min && (double)v < min) Error(path, $"must be {min} or more");
                            break;
                    }
                }
            }

            private void Enum(string v, string p, params string[] options)
            {
                if (v != null && !options.Contains(v)) Error(p, $"must be one of {string.Join(", ", options)}" + ExprChecker.Suggest(v, options));
            }

            // ---- Components -----------------------------------------------------------------------------------

            private void CheckTargeting(List<TargetingDef> list, string p, Owner owner, CheckScope scope = null)
            {
                scope ??= Scope(owner, null);
                for (int i = 0; i < (list?.Count ?? 0); i++)
                {
                    var t = list[i];
                    string tp = $"{p}[{i}]";
                    if (t?.Filter == null) { Error(tp, "needs a filter"); continue; }
                    FilterString(t.Filter, tp + ".filter", scope);
                    Num(t.Range, tp + ".range", scope, 0, null);
                    Enum(t.Prefer, tp + ".prefer", "nearest", "farthest", "weakest", "strongest", "random", "best");
                    if (t.Prefer == "best" && t.Score == null) Error(tp + ".score", "prefer best needs a score (an expression over `it`)");
                    if (t.Score != null && t.Prefer != null && t.Prefer != "best")
                        Error(tp + ".score", $"a score ranks targets only with prefer \"best\" (the default when a score is given); drop prefer \"{t.Prefer}\" or the score");
                    if (t.Score != null) Expression(t.Score, tp + ".score", scope.With(s => s.HasIt = true), LType.Number, "score");
                }
            }

            private void CheckMovement(MovementDef m, string p, Owner owner, CheckScope scope = null)
            {
                if (m == null) return;
                scope ??= Scope(owner, null);
                Enum(m.Mode, p + ".mode", "pathfind", "direct", "hold", "path", "follow");
                if (m.Mode == "follow" && string.IsNullOrWhiteSpace(m.Leader)) Error(p + ".leader", "mode follow needs a leader (an entity expression, e.g. \"self.parent\")");
                if (m.Leader != null) Expression(m.Leader, p + ".leader", scope, LType.Entity, "leader");
                Num(m.Spacing, p + ".spacing", scope, 0, 100);
                Num(m.CatchUp, p + ".catchUp", scope, 1, 5);
                if (m.Offset != null && m.Offset.Length != 2) Error(p + ".offset", "must be [x, z] in the leader's frame (x right, z ahead)");
                if (m.Mode != "follow" && (m.Leader != null || m.Spacing != null || m.Offset != null || m.CatchUp != null)) Warn(p + ".leader", "leader, spacing, offset and catchUp only apply to mode follow");
                Enum(m.Then, p + ".then", "pathfind", "hold", "destroy");
                if (m.Mode == "path" && m.Path == null) Error(p + ".path", "mode path needs a path (@name or [[x, z], ...])");
                CheckPath(m.Path, p + ".path", scope);
                Num(m.Speed, p + ".speed", scope, 0, 100);
                Num(m.KeepDistance, p + ".keepDistance", scope, 0, 200);
                if (m.Kite != null) { Num(m.Kite.Below, p + ".kite.below", scope, 0, 200); Num(m.Kite.For, p + ".kite.for", scope, 0, 60); }
                if (m.Flee != null)
                {
                    if (m.Flee.When != null) Expression(m.Flee.When, p + ".flee.when", scope, LType.Bool, "flee.when");
                    if (m.Flee.From != null) FilterString(m.Flee.From, p + ".flee.from", scope);
                    if (m.Flee.To != null) Expression(m.Flee.To, p + ".flee.to", scope, LType.Position, "flee.to");
                }
                if (m.Wander != null) Num(m.Wander.Radius, p + ".wander.radius", scope, 0, 200);
                if (m.Home is JValue hv && hv.Type == JTokenType.String && (string)hv != "spawn") Expression((string)hv, p + ".home", scope, LType.Position, "home");
                foreach (var kv in m.Surfaces ?? [])
                    if (!(kv.Value?.Type == JTokenType.Boolean || (kv.Value?.Type is JTokenType.Integer or JTokenType.Float && (double)kv.Value > 0)))
                        Error($"{p}.surfaces.{kv.Key}", "true (may walk it), false (may not) or a path cost above 0");
            }

            private void CheckPath(JToken path, string p, CheckScope scope)
            {
                if (path == null) return;
                if (path.Type == JTokenType.String) { Expression((string)path, p, scope, LType.Entity, "path"); return; }
                if (path is not JArray pts || pts.Count < 1 || pts.Any(x => x is not JArray xa || xa.Count < 2 || xa.Count > 3))
                    Error(p, "must be @name or [[x, z] | [x, y, z], ...]");
            }

            private void CheckAttacks(List<AttackDef> list, string p, Owner owner)
            {
                var scope = Scope(owner, null);
                for (int i = 0; i < (list?.Count ?? 0); i++)
                {
                    var a = list[i];
                    string ap = $"{p}[{i}]";
                    if (a == null) { Error(ap, "is empty"); continue; }
                    Num(a.Cooldown, ap + ".cooldown", scope, 0.05, 600);
                    Num(a.Jitter, ap + ".jitter", scope, 0, 1);
                    Num(a.Range, ap + ".range", scope, 0, 200);
                    Num(a.MinRange, ap + ".minRange", scope, 0, 200);
                    Enum(a.When, ap + ".when", "night", "always", "day");
                    CheckTargeting(a.Targeting, ap + ".targeting", owner);
                    if (a.Launch == null && a.Weapon == null && a.Do == null) Error(ap, "needs launch, weapon or do");
                    if (a.Launch != null)
                    {
                        if (a.Launch.Entity == null) Error(ap + ".launch.entity", "needs a template");
                        else CheckTemplate(a.Launch.Entity, ap + ".launch.entity", scope);
                        if (a.Launch.From != null && a.Launch.From.Length != 3) Error(ap + ".launch.from", "must be [x, y, z]");
                    }
                    if (a.Weapon != null && a.Weapon != "inherit")
                    {
                        var w = ContentRef.Parse(a.Weapon);
                        if (w.Kind != RefKind.Vanilla) Error(ap + ".weapon", "must be \"inherit\" or \"vanilla:<weapon>\"");
                        else if (game != null && !game.HasVanillaWeapon(w.Id)) Error(ap + ".weapon", Validator.Unavailable(game, w.Id, $"no vanilla weapon \"{w.Id}\""));
                    }
                    if (a.Do != null)
                    {
                        var ev = LogicSchema.Events["attack"];
                        Actions(a.Do, ap + ".do", Scope(owner, ev), owner, new HashSet<string>());
                    }
                }
            }

            private void CheckPhases(UnitDef u, string unit, Owner owner)
            {
                if (u.BossBar is { Type: not JTokenType.Null and not JTokenType.Boolean and not JTokenType.Object }) Error(unit + ".bossBar", "must be true, false or {\"name\": \"...\"}");
                if (u.Phases == null) return;
                var scope = Scope(owner, LogicSchema.Events["phase"]);
                var ids = u.Phases.Where(x => x?.Id != null).Select(x => x.Id).ToList();
                bool heard = u.Phases.Any(x => x?.Below != null);
                for (int i = 0; i < u.Phases.Count; i++)
                {
                    var ph = u.Phases[i];
                    string p = $"{unit}.phases[{i}]";
                    if (ph == null) { Error(p, "is empty"); continue; }
                    if (!Ids.IsValid(ph.Id)) Error(p + ".id", "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'");
                    else if (ph.Id == PhaseDef.None) Error(p + ".id", $"\"{PhaseDef.None}\" means no phase; pick another id");
                    else if (LogicSchema.Inputs.Values.Any(x => x.Contains(ph.Id))) Error(p + ".id", $"\"{ph.Id}\" is a built-in input, so the signal that starts it would do that too; pick another id");
                    else if (ids.IndexOf(ph.Id) != ids.LastIndexOf(ph.Id) && u.Phases.FindIndex(x => x?.Id == ph.Id) != i) Error(p + ".id", $"\"{ph.Id}\" is used twice");
                    if (ph.Below is double b)
                    {
                        if (b <= 0 || b > 1) Error(p + ".below", "must be above 0 and at most 1 (a health fraction)");
                        int same = u.Phases.FindIndex(x => x?.Below == b);
                        if (same < i) Warn(p + ".below", $"\"{u.Phases[same].Id}\" starts at the same mark: both start, in list order, and this one is what stays");
                    }
                    if (ph.Repeat == true && ph.Below == null) Warn(p + ".repeat", "repeat only applies to a health mark (below)");
                    CheckStatusRefs(ph.Statuses, p + ".statuses");
                    CheckAttacks(ph.Attacks, p + ".attacks", owner);
                    CheckMovement(ph.Movement, p + ".movement", owner);
                    if (ph.Visual?.Tint != null && !ParamForms.TryParseColor(ph.Visual.Tint, out _, out _, out _, out _)) Error(p + ".visual.tint", "must be a colour: " + ParamForms.ColorHelp);
                    if (ph.Until is { } until)
                    {
                        if (until.Seconds == null && until.Hp == null && until.Signal == null) Error(p + ".until", "needs seconds, hp or signal");
                        Num(until.Seconds, p + ".until.seconds", scope, 0, 3600);
                        if (until.Hp is double h && (h <= 0 || h > 1)) Error(p + ".until.hp", "must be above 0 and at most 1 (a health fraction)");
                        if (until.Signal != null && ids.Contains(until.Signal)) Warn(p + ".until.signal", $"\"{until.Signal}\" is a phase: the signal starts it, whatever phase it's in");
                    }
                    if (ph.Next != null)
                    {
                        if (!ids.Contains(ph.Next)) Error(p + ".next", $"no phase \"{ph.Next}\"" + ExprChecker.Suggest(ph.Next, ids));
                        else if (ph.Next == ph.Id) Error(p + ".next", "is the phase itself; leave until out to stay in it");
                        if (ph.Until == null) Warn(p + ".next", "never follows: the phase has no until");
                    }
                    var sends = new HashSet<string>(StringComparer.Ordinal);
                    Actions(ph.Do, p + ".do", scope, owner, sends);
                    Actions(ph.Exit, p + ".exit", scope, owner, new HashSet<string>());
                    signalEdges.Add((p, ph.Id, sends));
                }
                if (u.Phases.Count > 0 && !heard) Warn(unit + ".phases", "no phase has a health mark (below): they only start by a signal of their id");
            }

            private void CheckTemplateFields(TemplateFields e, string p, ISet<string> vars, LevelCtx level, bool place)
            {
                string kind = e.Kind;
                if (!place && kind == null) Error(p + ".kind", $"needs a kind: {string.Join(", ", EntityKinds.Templates)}");
                else if (kind != null) Enum(kind, p + ".kind", place ? EntityKinds.Places : EntityKinds.Templates);
                // A place that names a template is that template's kind (a unit template places a unit).
                string ownerKind = kind ?? (place && e is PlaceDef pd && pd.Entity != null
                    ? pack.FindEntity(pd.Entity)?.Kind ?? (pack.FindUnit(ContentRef.Parse(pd.Entity).Id ?? pd.Entity) != null || pd.Entity.StartsWith("vanilla:") ? "unit" : null)
                    : null) ?? "prop";
                var owner = new Owner { Path = p, Kind = ownerKind, Vars = vars, Level = level, Rules = e.Rules };
                var scope = Scope(owner, null);
                CheckLabels(e.Labels, p + ".labels");
                CheckVarDecls(e.Vars, p + ".vars");
                Enum(e.Team, p + ".team", Teams.All);
                Num(e.Lifetime, p + ".lifetime", scope, 0, 3600);
                if (e.MaxAlive is int ma && (ma < 1 || ma > LogicCapsDef.Max.PerTemplate)) Error(p + ".maxAlive", $"must be 1..{LogicCapsDef.Max.PerTemplate}");
                if (e.Visual != null)
                {
                    if (e.Visual.Tint != null && !ParamForms.TryParseColor(e.Visual.Tint, out _, out _, out _, out _)) Error(p + ".visual.tint", "must be a colour: " + ParamForms.ColorHelp);
                    if (e.Visual.Mesh != null && ModelRef.Kind(e.Visual.Mesh) == ModelKind.Invalid)
                        Error(p + ".visual.mesh", "must be \"asset:<key>\", \"mesh:<scenery mesh>\" or \"vanilla:<unit id>\"");
                    else if (game != null && ModelRef.Kind(e.Visual.Mesh, out string uid) == ModelKind.Unit && !game.HasVanillaUnit(uid, null)) Error(p + ".visual.mesh", Validator.Unavailable(game, uid, $"no vanilla unit \"{uid}\""));
                    else if (ModelRef.Kind(e.Visual.Mesh) == ModelKind.Scenery && (game as IDlcContext)?.DlcOf(e.Visual.Mesh) != null) Error(p + ".visual.mesh", Validator.Unavailable(game, e.Visual.Mesh, null));
                }
                if (e.Body != null)
                {
                    Num(e.Body.Radius, p + ".body.radius", scope, 0.05, 100);
                    Num(e.Body.Height, p + ".body.height", scope, 0, 100);
                    Num(e.Body.Hp, p + ".body.hp", scope, 1, 1000000);
                    if (e.Body.Box != null && e.Body.Box.Length != 2) Error(p + ".body.box", "must be [width, depth]");
                    if (e.Body.Hp != null && e.Body.Hittable != true) Warn(p + ".body.hp", "hp only matters when hittable is true");
                    for (int i = 0; i < (e.Body.Tags?.Count ?? 0); i++)
                        if (!LogicSchema.Tags.Contains(e.Body.Tags[i])) Error($"{p}.body.tags[{i}]", $"unknown game tag \"{e.Body.Tags[i]}\"" + ExprChecker.Suggest(e.Body.Tags[i], LogicSchema.Tags));
                    if (e.Body.Tags != null && e.Body.Hittable != true) Warn(p + ".body.tags", "tags only matter when hittable is true");
                }
                if (e.CountsAsEnemy == true && (e.Body?.Hittable != true || e.Team != Teams.Enemy))
                    Warn(p + ".countsAsEnemy", "only a hittable enemy-team entity keeps the night open");
                if (e.Projectile is { } pr)
                {
                    Num(pr.Speed, p + ".projectile.speed", scope, 0, 500);
                    Num(pr.Homing, p + ".projectile.homing", scope, 0, 1);
                    Num(pr.Arc, p + ".projectile.arc", scope, 0, 10);
                    Num(pr.Gravity, p + ".projectile.gravity", scope, 0, 200);
                    Num(pr.HitRadius, p + ".projectile.hitRadius", scope, 0, 50);
                    Num(pr.Range, p + ".projectile.range", scope, 0, 1000);
                    Enum(pr.Face, p + ".projectile.face", "travel", "fixed", "spin");
                    Enum(pr.OnGround, p + ".projectile.onGround", "impact", "stick", "bounce", "pass");
                    if (pr.Hits != null) FilterString(pr.Hits, p + ".projectile.hits", scope);
                    if (pr.Pierce is int pi && pi < -1) Error(p + ".projectile.pierce", "must be -1 (all) or more");
                    if (pr.Spin != null && pr.Spin.Length != 3) Error(p + ".projectile.spin", "must be [x, y, z] degrees per second");
                    if (pr.Warn is { } warn && !(warn.Type == JTokenType.Boolean || warn.Type is JTokenType.Integer or JTokenType.Float && (float)warn >= 0 && (float)warn <= 50))
                        Error(p + ".projectile.warn", "must be a radius (0..50 m) or true/false");
                    if (pr.ImpactFx is { } ifx)
                    {
                        var known = names?.Effects;
                        if (string.IsNullOrWhiteSpace(ifx)) Error(p + ".projectile.impactFx", "must be an effect name or \"none\"");
                        else if (ifx != "none" && known != null && !known.Any(k => string.Equals(k, ifx, StringComparison.OrdinalIgnoreCase)))
                            Error(p + ".projectile.impactFx", $"no game effect \"{ifx}\"" + ExprChecker.Suggest(ifx, known) + " (`palace.py ref effects` lists them)");
                    }
                }
                if (e.Mover is { } mv)
                {
                    CheckPath(mv.Path, p + ".mover.path", scope);
                    Enum(mv.Mode, p + ".mover.mode", "loop", "pingpong", "once");
                    Num(mv.Speed, p + ".mover.speed", scope, 0, 100);
                    Num(mv.Wait, p + ".mover.wait", scope, 0, 600);
                    if (e.Body?.Walkable == true && mv.Path != null) Warn(p + ".mover", "a walkable mover gliding on a path carries the king and units standing on it, but paths are only on its deck where it started: pathing units on it snap back to the ground when they walk (riders should hold)");
                    Num(mv.TurnSpeed, p + ".mover.turnSpeed", scope, 0, 3600);
                    if (mv.Pose != null && mv.Poses != null) Warn(p + ".mover.poses", "give \"pose\" or \"poses\", not both (\"poses\" is ignored)");
                    string poseKey = mv.Pose != null ? "pose" : "poses";
                    foreach (var pose in mv.Pose ?? mv.Poses ?? [])
                    {
                        string pp = $"{p}.mover.{poseKey}.{pose.Key}";
                        if (LogicSchema.Inputs.Values.Any(x => x.Contains(pose.Key))) Error(pp, $"\"{pose.Key}\" is a built-in input; name the pose something else");
                        if (pose.Value?.Offset != null && pose.Value.Offset.Length != 3) Error(pp + ".offset", "must be [x, y, z]");
                        if (pose.Value?.Pos != null && pose.Value.Pos.Length != 3) Error(pp + ".pos", "must be [x, y, z]");
                        if (pose.Value?.Offset != null && pose.Value?.Pos != null) Warn(pp, "give offset or pos, not both");
                    }
                    Enum(mv.Riders, p + ".mover.riders", "carry", "ashore");
                    DockCheck.Run(mv, e.Body?.Walkable == true, p + ".mover", Error, Warn);
                }
                if (e.Area is { } ar)
                {
                    var sh = ar.Shape;
                    int shapes = sh == null ? 0 : new object[] { sh.Circle, sh.Rect, sh.Polygon, sh.Sector }.Count(x => x != null);
                    if (shapes != 1) Error(p + ".area.shape", "needs exactly one of circle {radius}, rect {size: [w, d]}, polygon {points} or sector {radius, angle}");
                    if (sh?.Sector != null)
                    {
                        Num(sh.Sector.Radius, p + ".area.shape.sector.radius", scope, 0.1, 500);
                        Num(sh.Sector.Angle, p + ".area.shape.sector.angle", scope, 1, 360);
                    }
                    if (sh?.Circle != null) Num(sh.Circle.Radius, p + ".area.shape.circle.radius", scope, 0.1, 500);
                    if (sh?.Rect != null && (sh.Rect.Size == null || sh.Rect.Size.Length != 2)) Error(p + ".area.shape.rect.size", "must be [width, depth]");
                    if (sh?.Polygon != null && (sh.Polygon.Points == null || sh.Polygon.Points.Count < 3 || sh.Polygon.Points.Any(x => x == null || x.Length != 2)))
                        Error(p + ".area.shape.polygon.points", "must be at least 3 [x, z] points");
                    if (ar.Watch != null) FilterString(ar.Watch, p + ".area.watch", scope);
                    Enum(ar.Show, p + ".area.show", "none", "outline", "fill");
                    if (ar.Color != null && !ParamForms.TryParseColor(ar.Color, out _, out _, out _, out _)) Error(p + ".area.color", "must be a colour: " + ParamForms.ColorHelp);
                    Num(ar.Tick, p + ".area.tick", scope, 0.1, 600);
                    switch (ar.Surface)
                    {
                        case null: break;
                        case JValue sv when sv.Type == JTokenType.String:
                            if (string.IsNullOrWhiteSpace((string)sv)) Error(p + ".area.surface", "needs a name");
                            break;
                        case JObject so:
                            if (so["name"]?.Type != JTokenType.String) Error(p + ".area.surface.name", "needs a name");
                            if (so["allow"] is JToken al) { if (al.Type == JTokenType.String) FilterString((string)al, p + ".area.surface.allow", scope); else Error(p + ".area.surface.allow", "must be a filter"); }
                            if (so["cost"] is JToken co && !(co.Type is JTokenType.Integer or JTokenType.Float && (double)co > 0)) Error(p + ".area.surface.cost", "must be a number above 0");
                            break;
                        default: Error(p + ".area.surface", "must be a name or {\"name\", \"allow\", \"cost\"}"); break;
                    }
                }
                else if (kind == EntityKinds.Area && !place) Error(p + ".area", "an area template needs an area block");
                CheckLight(e.Light, p + ".light", scope);
                if (e.Pickup is { } pk)
                {
                    if (pk.By != null) FilterString(pk.By, p + ".pickup.by", scope);
                    Num(pk.Radius, p + ".pickup.radius", scope, 0.1, 50);
                    Num(pk.Magnet, p + ".pickup.magnet", scope, 0, 100);
                }
                if (e.Interact is { } it) CheckInteract(it, p + ".interact", scope);
                CheckParts(e.Parts, p + ".parts", scope);
                CheckAttacks(e.Attacks, p + ".attacks", owner);
                CheckTargeting(e.Targeting, p + ".targeting", owner);
                CheckMovement(e.Movement, p + ".movement", owner);
                CheckStatusRefs(e.Statuses, p + ".statuses");
                CheckSchedule(e.Schedule, e, p, owner);
                CheckRules(owner);
            }

            /// <summary>`schedule` on a place, a template or an attached object (ScheduleCheck).</summary>
            private void CheckSchedule(List<ScheduleDef> schedule, object def, string p, Owner owner, string attachKey = null)
            {
                if (schedule == null) return;
                var json = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore });
                var template = def is PlaceDef { Entity: { } id } ? (object)pack.FindEntity(id) ?? pack.FindUnit(id) : null;
                var o = ScheduleTimeline.Describe(attachKey ?? "place:", attachKey, JObject.FromObject(def, json), template == null ? null : JObject.FromObject(template, json));
                var rules = (owner.Rules ?? []).Concat((template as TemplateFields)?.Rules ?? (template as UnitDef)?.Rules ?? []);
                var nights = owner.Level == null ? null : pack.FindWaveSet(owner.Level.Def.WaveSet)?.Nights;
                ScheduleCheck.Run(schedule, o, p + ".schedule", rules, nights?.Count ?? 0, Error, Warn,
                    (src, path) => Expression(src, path, Scope(owner, null), LType.Bool, "a schedule's if"));
                if (attachKey == null || nights == null) return;
                foreach (var (_, message) in ScheduleCheck.ClosedLines(o, n => nights[n - 1]?.Spawns?.Where(s => s?.Count > 0).Select(s => s.Line) ?? [], nights.Count))
                    Warn(p + ".schedule", message);
            }

            private const int MaxChoicePool = 32;

            private void CheckInteract(InteractDef it, string p, CheckScope scope)
            {
                if (it.Prompt != null) Text(it.Prompt, p + ".prompt", scope.With(x => x.ExtraRoles = new() { ["cost"] = LType.Number }));
                Num(it.Cost, p + ".cost", scope, 0, 100000);
                Enum(it.When, p + ".when", "day", "night", "always");
                Num(it.Radius, p + ".radius", scope, 0.5, 30);
                CheckPay(it.Pay, p + ".pay", scope);
                if (it.Offer != null && it.Choices == null) Error(p + ".offer", "offer picks from choices: add the choices");
                if (it.Choices != null)
                {
                    // A dynamic list (offer, or choices with if) is a pool: the popup shows up to 4 of it at a time.
                    bool dynamic = it.Offer != null || it.Choices.Exists(c => c?.If != null);
                    if (it.Choices.Count < 1 || it.Choices.Count > (dynamic ? MaxChoicePool : 4))
                        Error(p + ".choices", dynamic ? $"1 to {MaxChoicePool} choices (up to 4 are shown at once)" : "1 to 4 choices (more with offer or a choice's if: up to 4 are shown at once)");
                    var ids = new HashSet<string>();
                    for (int i = 0; i < it.Choices.Count; i++)
                    {
                        var c = it.Choices[i];
                        if (c?.Id == null || !ids.Add(c.Id)) Error($"{p}.choices[{i}].id", "each choice needs its own id");
                        Num(c?.Cost, $"{p}.choices[{i}].cost", scope, 0, 100000);
                        CheckPay(c?.Pay, $"{p}.choices[{i}].pay", scope);
                        if (c?.If != null) Expression(c.If, $"{p}.choices[{i}].if", scope, LType.Bool, "a choice's if");
                    }
                    if (it.Offer != null) Expression(it.Offer, p + ".offer", scope, LType.List, "offer");
                }
            }

            private void CheckPay(List<PayDef> pay, string p, CheckScope scope, bool slot = false)
            {
                for (int i = 0; i < (pay?.Count ?? 0); i++)
                {
                    var x = pay[i];
                    string pp = $"{p}[{i}]";
                    if (x?.Var == null || !x.Var.StartsWith("$") || !VarName.IsMatch(x.Var.Substring(1))) { Error(pp + ".var", "needs a level variable: \"$name\""); continue; }
                    string name = x.Var.Substring(1);
                    if (scope.LevelVars != null && !scope.LevelVars.Contains(name))
                        Error(pp + ".var", $"no level variable \"{name}\" (declare it in logic.vars or logic.resources)");
                    Num(x.Amount, pp + ".amount", scope, 0, 100000);
                    if (x.Level != null && !slot) Error(pp + ".level", "level is for a build slot's pay (attach pay); an interact pays every time");
                    else if (x.Level is < 1 or > 10) Error(pp + ".level", "1 (the build) to 10");
                }
            }

            private void CheckParts(List<PartDef> parts, string p, CheckScope scope)
            {
                if (parts == null) return;
                if (parts.Count > 32) Error(p, "at most 32 parts");
                for (int i = 0; i < parts.Count; i++)
                {
                    var x = parts[i];
                    string pp = $"{p}[{i}]";
                    if (x == null) { Error(pp, "is empty"); continue; }
                    if (x.Entity == null) Error(pp + ".entity", "needs a template");
                    else CheckTemplate(x.Entity, pp + ".entity", scope);
                    if (x.Offset != null && x.Offset.Length != 3) Error(pp + ".offset", "must be [x, y, z]");
                    Enum(x.Team, pp + ".team", Teams.All);
                    Enum(x.Follow, pp + ".follow", "rigid", "position", "none");
                    Enum(x.OnParentDeath, pp + ".onParentDeath", "die", "drop", "stay");
                    if (x.DamageToParent < 0) Error(pp + ".damageToParent", "must be 0 or more");
                    if (x.DamageToGroup is < 0 or > 1) Error(pp + ".damageToGroup", "must be 0..1");
                    if (x.DamageKept < 0) Error(pp + ".damageKept", "must be 0 or more");
                }
            }

            private void CheckStatus(StatusDef s, string p)
            {
                if (s == null) { Error(p, "is empty"); return; }
                var owner = new Owner { Path = p, Kind = "status", Rules = s.Rules };
                var scope = Scope(owner, null);
                Num(s.Duration, p + ".duration", scope, 0.05, 36000);
                Num(s.Tick, p + ".tick", scope, 0.1, 3600);
                Enum(s.Stacking, p + ".stacking", "refresh", "add", "extend", "ignore");
                if (s.MaxStacks is int ms && (ms < 1 || ms > 100)) Error(p + ".maxStacks", "must be 1..100");
                foreach (var kv in s.Mods ?? [])
                {
                    string mp = $"{p}.mods.{kv.Key}";
                    var m = kv.Value;
                    if (kv.Key == "drift")
                    {
                        if (m?.Toward == null && m?.Away == null && m?.Dir == null) Error(mp, "drift needs toward, away or dir");
                        foreach (var (src, k) in new[] { (m?.Toward, "toward"), (m?.Away, "away"), (m?.Dir, "dir") })
                            if (src != null) Expression(src, $"{mp}.{k}", scope.With(x => x.ExtraRoles = new() { ["other"] = LType.Entity }), LType.Position, k);
                        if (m?.Speed == null) Error(mp + ".speed", "drift needs a speed (m/s)");
                        continue;
                    }
                    if (!LogicSchema.Stats.ContainsKey(kv.Key)) { Error(mp, $"unknown stat \"{kv.Key}\"" + ExprChecker.Suggest(kv.Key, LogicSchema.Stats.Keys.Append("drift"))); continue; }
                    if (m == null) { Error(mp, "is empty"); continue; }
                    int n = new object[] { m.Mult, m.Add, m.Value }.Count(x => x != null);
                    if (n != 1) Error(mp, "needs exactly one of mult, add or value");
                    bool dmg = kv.Key is "damageTaken" or "damageMult";
                    if (!dmg && (m.From != null || m.When != null || m.Types != null || m.Chance != null))
                        Error(mp, "from, types, chance and when only apply to damageTaken and damageMult");
                    var modScope = scope.With(x => x.ExtraRoles = new() { ["attacker"] = LType.Entity, ["victim"] = LType.Entity, ["dist"] = LType.Number });
                    if (m.From != null) FilterString(m.From, mp + ".from", scope);
                    if (m.When != null) Expression(m.When, mp + ".when", modScope, LType.Bool, "when");
                    Num(m.Chance, mp + ".chance", scope, 0, 1);
                }
                for (int i = 0; i < (s.Flags?.Count ?? 0); i++)
                    if (!LogicSchema.Flags.ContainsKey(s.Flags[i])) Error($"{p}.flags[{i}]", $"unknown flag \"{s.Flags[i]}\"" + ExprChecker.Suggest(s.Flags[i], LogicSchema.Flags.Keys));
                if (s.Visual?.Tint != null && !ParamForms.TryParseColor(s.Visual.Tint, out _, out _, out _, out _)) Error(p + ".visual.tint", "must be a colour: " + ParamForms.ColorHelp);
                CheckRules(owner);
            }

            private void CheckPresetDef(PresetDef pr, string p)
            {
                if (pr == null) return;
                foreach (var kv in pr.Params ?? [])
                {
                    if (!VarName.IsMatch(kv.Key)) Error($"{p}.params.{kv.Key}", "param names use letters, digits and '_'");
                    if (kv.Value?.Type != null && !LogicSchema.ParamTypes.Contains(kv.Value.Type)) Error($"{p}.params.{kv.Key}.type", $"unknown type \"{kv.Value.Type}\"" + ExprChecker.Suggest(kv.Value.Type, LogicSchema.ParamTypes));
                }
                if (pr.Kind != null) Enum(pr.Kind, p + ".kind", EntityKinds.Places);
                // The preset's rules are checked where it's used (with its params filled in).
            }

            // ---- Levels ---------------------------------------------------------------------------------------

            private void CheckLevel(LevelCtx lv)
            {
                var logic = lv.Def.Logic;
                string p = lv.Path;
                CheckVarDecls(logic.Vars, p + ".vars");
                if (logic.Caps != null)
                {
                    foreach (var (name, value, def, max) in logic.Caps.Fields())
                    {
                        if (value is not int v) continue;
                        if (v < 1) Error($"{p}.caps.{name}", "must be at least 1");
                        else if (v > max) Error($"{p}.caps.{name}", $"{v} is above the hard limit {max}");
                        else if (v > def) Warn($"{p}.caps.{name}", $"{v} is above the default {def}: may lag");
                    }
                }
                var levelOwner = new Owner { Path = p, Kind = "level", LevelScript = true, Level = lv, Rules = logic.Rules };
                var levelScope = Scope(levelOwner, null);
                CheckGameRules(logic.Game, p + ".game", levelScope);
                var hudIds = new HashSet<string>();
                for (int i = 0; i < (logic.Hud?.Count ?? 0); i++)
                {
                    var h = logic.Hud[i];
                    string hp = $"{p}.hud[{i}]";
                    if (h?.Id == null || !hudIds.Add(h.Id)) Error(hp + ".id", "each HUD line needs its own id");
                    if (h?.Text != null) Text(h.Text, hp + ".text", levelScope);
                    if (h?.Visible != null) Expression(h.Visible, hp + ".visible", levelScope, LType.Bool, "visible");
                }
                if ((logic.KingActions?.Count ?? 0) > 3) Error(p + ".kingActions", "at most 3 king actions (three keys)");
                var kaIds = new HashSet<string>();
                for (int i = 0; i < (logic.KingActions?.Count ?? 0); i++)
                {
                    var k = logic.KingActions[i];
                    string kp = $"{p}.kingActions[{i}]";
                    if (k?.Id == null || !kaIds.Add(k.Id)) Error(kp + ".id", "each king action needs its own id");
                    Enum(k?.When, kp + ".when", "day", "night", "always");
                    if (k?.Uses != null) { Enum(k.Uses.Per, kp + ".uses.per", "day", "night", "run"); if (k.Uses.Count < 1) Error(kp + ".uses.count", "must be at least 1"); }
                    if (k?.Cooldown is double c && c < 0) Error(kp + ".cooldown", "must be 0 or more");
                }
                var placeIds = new HashSet<string>(StringComparer.Ordinal);
                var names = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < (logic.Places?.Count ?? 0); i++)
                {
                    var pl = logic.Places[i];
                    string pp = $"{p}.places[{i}]";
                    if (pl == null) { Error(pp, "is empty"); continue; }
                    if (!Ids.IsValid(pl.Id)) Error(pp + ".id", "must be 1-64 characters of a-z, 0-9, '.', '_' or '-'");
                    else if (!placeIds.Add(pl.Id)) Error(pp + ".id", $"\"{pl.Id}\" is used twice");
                    if (pl.Name != null && pl.Name != pl.Id && !names.Add(pl.Name)) Error(pp + ".name", $"another object is named \"{pl.Name}\"");
                    foreach (var (n, key) in new[] { (pl.Id, "id"), (pl.Name, "name") })
                        if (n != null && n.Contains('.')) Warn($"{pp}.{key}", $"\"{n}\" has a '.', so expressions can't name it (@{n} reads as @{n.Split('.')[0]} . {n.Split('.')[1]})");
                    if (pl.Pos == null && pl.Kind != EntityKinds.Path) Error(pp + ".pos", "needs a position [x, y, z]");
                    else if (pl.Pos != null && (pl.Pos.Length < 2 || pl.Pos.Length > 3)) Error(pp + ".pos", "must be [x, z] or [x, y, z]");
                    if (pl.Kind == EntityKinds.Path && (pl.Points == null || pl.Points.Count < 2 || pl.Points.Any(x => x == null || x.Length < 2 || x.Length > 3)))
                        Error(pp + ".points", "a path needs at least 2 [x, z] or [x, y, z] points");
                    var vars = new HashSet<string>(VarSet(pl.Vars));
                    if (pl.Entity != null)
                    {
                        if (!templates.Contains(pl.Entity) && ContentRef.Parse(pl.Entity).Kind != RefKind.Vanilla)
                            Error(pp + ".entity", $"no template \"{pl.Entity}\"" + ExprChecker.Suggest(pl.Entity, templates));
                        if (templateVars.TryGetValue(pl.Entity, out var tv))
                        {
                            foreach (var v in pl.Vars?.Keys ?? Enumerable.Empty<string>())
                                if (!tv.Contains(v)) Warn($"{pp}.vars.{v}", $"\"{pl.Entity}\" doesn't declare \"{v}\"; it's added for this copy only");
                            vars.UnionWith(tv);
                        }
                    }
                    else if (pl.Kind == null && pl.Extra?.ContainsKey("_preset") != true) Error(pp, "needs \"entity\" (a template), \"preset\", or an inline \"kind\"");
                    CheckTemplateFields(pl, pp, vars, lv, place: true);
                }
                foreach (var kv in logic.Attach ?? [])
                {
                    string ap = $"{p}.attach[\"{kv.Key}\"]";
                    var a = kv.Value;
                    if (a == null) { Error(ap, "is empty"); continue; }
                    string kind = AttachKind(kv.Key, lv.Def, out string err);
                    if (err != null) Error(ap, err);
                    if (a.Name != null)
                    {
                        if (!Ids.IsValid(a.Name) && !VarName.IsMatch(a.Name)) Error(ap + ".name", "names use letters, digits, '-' and '_'");
                        if (placeIds.Contains(a.Name) || !names.Add(a.Name)) Error(ap + ".name", $"another object is named \"{a.Name}\"");
                    }
                    CheckLabels(a.Labels, ap + ".labels");
                    CheckVarDecls(a.Vars, ap + ".vars");
                    CheckStatusRefs(a.Statuses, ap + ".statuses");
                    var owner = new Owner { Path = ap, Kind = kind ?? "building", Vars = VarSet(a.Vars), Level = lv, Rules = a.Rules };
                    CheckTargeting(a.Targeting, ap + ".targeting", owner);
                    CheckLight(a.Light, ap + ".light", Scope(owner, null));
                    if (a.Interact != null) CheckInteract(a.Interact, ap + ".interact", Scope(owner, null));
                    if (a.Pay != null)
                    {
                        if (!(kv.Key == "castle" || kv.Key.StartsWith("slot:") || kv.Key.StartsWith("add:")))
                            Error(ap + ".pay", "item costs go on a build slot (slot:, add: or castle)");
                        CheckPay(a.Pay, ap + ".pay", Scope(owner, null), slot: true);
                    }
                    CheckSchedule(a.Schedule, a, ap, owner, kv.Key);
                    CheckRules(owner);
                }
                CheckRules(levelOwner);
            }

            /// <summary>The kind of object an attach key names, checking what can be checked offline.</summary>
            private static string AttachKind(string key, LevelDef level, out string error)
            {
                error = null;
                if (key == "castle") return "building";
                int colon = key.IndexOf(':');
                string prefix = colon > 0 ? key.Substring(0, colon) : null, id = colon > 0 ? key.Substring(colon + 1) : null;
                switch (prefix)
                {
                    case "slot": return "building"; // host slot names need the game (the Studio checks them)
                    case "add":
                        if (level.BuildSlots?.Add?.Any(a => a?.Id == id) != true) error = $"no added slot \"{id}\" on this level";
                        return "building";
                    case "prop":
                        if (level.Props?.Any(a => a?.Id == id) != true) error = $"no prop \"{id}\" on this level";
                        return "prop";
                    case "line":
                        return "line";
                }
                error = "attach keys are \"slot:<name>\", \"add:<id>\", \"prop:<id>\", \"line:<name>\" or \"castle\"";
                return null;
            }

            /// <summary>A rule that hears signal A and, without waiting, sends B, where some rule hearing B sends A
            /// without waiting: the loop runs until the chain-depth cap.</summary>
            private void CheckLoops()
            {
                var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var (_, hears, sends) in signalEdges)
                    if (hears != null) { if (!graph.TryGetValue(hears, out var set)) graph[hears] = set = new HashSet<string>(StringComparer.Ordinal); set.UnionWith(sends); }
                var reported = new HashSet<string>();
                foreach (var (path, hears, _) in signalEdges)
                {
                    if (hears == null || reported.Contains(hears)) continue;
                    var seen = new HashSet<string>();
                    var stack = new Stack<string>(graph.TryGetValue(hears, out var first) ? first : []);
                    while (stack.Count > 0)
                    {
                        string s = stack.Pop();
                        if (s == hears)
                        {
                            Warn(path, $"the signal \"{hears}\" leads back to itself with no wait: this loop runs until the chain-depth cap (add a wait, a cooldown or a condition)");
                            reported.Add(hears);
                            break;
                        }
                        if (!seen.Add(s)) continue;
                        if (graph.TryGetValue(s, out var next)) foreach (var x in next) stack.Push(x);
                    }
                }
            }
        }
    }
}
