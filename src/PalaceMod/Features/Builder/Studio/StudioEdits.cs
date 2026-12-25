using System;
using System.Collections.Generic;
using System.Linq;
using PalaceMod.Builder.Level;
using PalaceMod.Builder.Model;
using UnityEngine;

/*
    Every change the Studio makes to the level, as one PackDraft edit (one undo step) each, however many objects it
    touches. The scene follows through StudioScene.Reconcile.
*/
namespace PalaceMod.Builder.Studio
{
    internal static class StudioEdits
    {
        public static void Prune(LevelDef lv) => StudioMath.Prune(lv);

        private static BuildSlotEdit SlotEdit(LevelDef lv, string name)
        {
            lv.BuildSlots ??= new BuildSlotOverlay();
            lv.BuildSlots.Edit ??= [];
            var e = lv.BuildSlots.Edit.FirstOrDefault(x => x?.Ref == name);
            if (e == null) lv.BuildSlots.Edit.Add(e = new BuildSlotEdit { Ref = name });
            return e;
        }

        public static bool Movable(StudioItem i) => i != null && i.Kind != StudioItemKind.Group && !i.Removed && !(i.Locked && i.Kind == StudioItemKind.Slot);

        /// <summary>Writes one item's pose into the level (inside an edit).</summary>
        private static void ApplyPose(LevelDef lv, StudioItem item, Vector3 pos, float yaw)
        {
            yaw = Mathf.Repeat(yaw, 360f);
            float[] p = LayoutScene.FromVector(pos);
            float ry = LayoutScene.Round(yaw);
            switch (item.Kind)
            {
                case StudioItemKind.Slot:
                {
                    var n = StudioScene.NativeFor(item);
                    if (n == null || !n.CanMove) return;
                    var e = SlotEdit(lv, item.Id);
                    bool home = (pos - n.Pos).sqrMagnitude < 0.0004f;
                    bool sameYaw = Mathf.Abs(Mathf.DeltaAngle(yaw, n.Rot.eulerAngles.y)) < 0.05f;
                    e.Pos = home ? null : p;
                    e.RotY = sameYaw ? null : ry;
                    break;
                }
                case StudioItemKind.Added:
                {
                    var a = lv.BuildSlots?.Add?.FirstOrDefault(x => x?.Id == item.Id);
                    if (a != null) { a.Pos = p; a.RotY = ry; }
                    break;
                }
                case StudioItemKind.Prop:
                {
                    var d = lv.Props?.FirstOrDefault(x => x?.Id == item.Id);
                    if (d != null) { d.Pos = p; d.RotY = ry; }
                    break;
                }
                case StudioItemKind.Line:
                {
                    var l = StudioScene.LineFor(item);
                    if (l == null) return;
                    lv.SpawnLines ??= new SpawnLineOverlay();
                    lv.SpawnLines.Edit ??= [];
                    var e = lv.SpawnLines.Edit.FirstOrDefault(x => x?.Ref == item.Id);
                    if (e == null) lv.SpawnLines.Edit.Add(e = new SpawnLineEdit { Ref = item.Id });
                    e.Pos = p;
                    e.RotY = Mathf.Abs(Mathf.DeltaAngle(yaw, 0f)) < 0.05f ? null : LayoutScene.Round(Mathf.DeltaAngle(0f, yaw));
                    if ((pos - l.Center).sqrMagnitude < 0.0004f && e.RotY == null) lv.SpawnLines.Edit.Remove(e);
                    break;
                }
                case StudioItemKind.Place:
                    Studio.SourceFor(item.Key)?.SetPose(lv, item.Id, pos, yaw);
                    break;
            }
        }

        /// <summary>Moves and turns items to new poses in one undo step. Locked ones are skipped with a notice.</summary>
        public static void SetPoses(IReadOnlyList<(StudioItem item, Vector3 pos, float yaw)> poses, string label, string coalesce = null)
        {
            var movable = poses.Where(p => Movable(p.item)).ToList();
            if (poses.Any(p => p.item.IsCastle)) Notify.Show("Castle stays put", NotifyKind.Info, 2f, "builder-studio");
            else if (movable.Count < poses.Count) Notify.Show("Locked pieces stay put", NotifyKind.Info, 2f, "builder-studio");
            if (movable.Count == 0) { StudioScene.RefreshMarkers(); StudioScene.Reconcile(Studio.Level); return; }
            Studio.Edit(label, lv => { foreach (var (item, pos, yaw) in movable) ApplyPose(lv, item, pos, yaw); }, coalesce);
        }

        public static string Count(int n, string one) => n == 1 ? one : $"{n} objects";

        public static void Translate(IEnumerable<StudioItem> items, Vector3 delta, string label = null, string coalesce = null)
        {
            var list = items.ToList();
            SetPoses(list.Select(i => (i, StudioScene.Ground(i.Pos + delta), i.Yaw)).ToList(), label ?? $"Move {Count(list.Count, list.FirstOrDefault()?.Name)}", coalesce);
        }

        /// <summary>Turns items about their common centre (each also turns in place).</summary>
        public static void Rotate(IEnumerable<StudioItem> items, float degrees, string coalesce = null)
        {
            var list = items.Where(Movable).ToList();
            if (list.Count == 0) { if (items.Any(i => i.IsCastle)) Notify.Show("Castle stays put", NotifyKind.Info, 2f, "builder-studio"); return; }
            var center = list.Aggregate(Vector3.zero, (a, i) => a + i.Pos) / list.Count;
            var rot = Quaternion.Euler(0f, degrees, 0f);
            SetPoses(list.Select(i => (i, list.Count == 1 ? i.Pos : StudioScene.Ground(center + rot * (i.Pos - center)), i.Yaw + degrees)).ToList(),
                $"Turn {Count(list.Count, list.First().Name)}", coalesce ?? "turn:" + string.Join(",", list.Select(i => i.Key)));
        }

        public static void ResetPose(StudioItem item)
        {
            if (item.Kind == StudioItemKind.Slot && StudioScene.NativeFor(item) is { } n) SetPoses([(item, n.Pos, n.Rot.eulerAngles.y)], $"Reset {item.Name}");
            else if (item.Kind == StudioItemKind.Line && StudioScene.LineFor(item) is { } l) SetPoses([(item, l.Center, 0f)], $"Reset {item.Name}");
        }

        // ---- Delete -------------------------------------------------------------------------------------------------

        /// <summary>Deletes items in one undo step: added slots and props go, host slots and spawn lines are removed from
        /// the map (or restored if they all were). Runs the delete guards first.</summary>
        public static void Delete(IReadOnlyList<string> keys)
        {
            var items = StudioSelection.Expand(keys).Distinct().Select(StudioScene.Find).Where(i => i != null).ToList();
            if (items.Count == 0) return;
            var list = items.Select(i => i.Key).ToList();
            if (Studio.GuardDelete(list, () => DeleteNow(items))) return;
            DeleteNow(items);
        }

        /// <summary>A host slot or spawn line: deleting it removes it from the map (buildSlots/spawnLines.remove).</summary>
        public static bool IsHostItem(StudioItem i) => i.Kind is StudioItemKind.Slot or StudioItemKind.Line;

        /// <summary>Whether Delete on these would restore them (all host items, all removed).</summary>
        public static bool WouldRestore(IReadOnlyCollection<StudioItem> items) => items.Count > 0 && items.All(i => IsHostItem(i) && i.Removed);

        private static void DeleteNow(List<StudioItem> items)
        {
            bool castle = items.Any(i => i.IsCastle);
            var targets = items.Where(i => !i.IsCastle && !(i.Kind == StudioItemKind.Slot && i.Locked)).ToList();
            // A paired building's halves go together.
            Buildings.BuildingSlots.WithPartners(targets);
            if (castle) Notify.Show("The castle can't be removed", NotifyKind.Info, 2f, "builder-studio");
            if (targets.Count == 0) return;
            // The host's own slots and spawn lines are removed from the map (or restored if they all were).
            var hostItems = targets.Where(IsHostItem).ToList();
            bool restore = hostItems.Count > 0 && hostItems.All(i => i.Removed) && targets.All(i => i.Kind is not StudioItemKind.Added and not StudioItemKind.Prop and not StudioItemKind.Place);
            string label = targets.Count == 1
                ? (IsHostItem(targets[0]) ? (restore ? "Restore " : "Remove ") : "Delete ") + targets[0].Name
                : $"{(restore ? "Restore" : "Delete")} {targets.Count} objects";
            Studio.Edit(label, lv =>
            {
                foreach (var item in targets)
                {
                    switch (item.Kind)
                    {
                        case StudioItemKind.Slot:
                            lv.BuildSlots ??= new BuildSlotOverlay();
                            lv.BuildSlots.Remove ??= [];
                            if (restore) lv.BuildSlots.Remove.Remove(item.Id);
                            else if (!lv.BuildSlots.Remove.Contains(item.Id)) lv.BuildSlots.Remove.Add(item.Id);
                            break;
                        case StudioItemKind.Added:
                            LevelRequirements.ForgetSlot(lv, StudioScene.HostSlots, SlotRefs.Added(item.Id), ForgetMode.CloseUp);
                            lv.BuildSlots?.Add?.RemoveAll(a => a?.Id == item.Id);
                            break;
                        case StudioItemKind.Prop:
                            lv.Props?.RemoveAll(x => x?.Id == item.Id);
                            break;
                        case StudioItemKind.Place:
                            Studio.SourceFor(item.Key)?.Delete(lv, item.Id);
                            break;
                        case StudioItemKind.Line:
                            // Its move (if any) stays, so a restore puts it back where it was.
                            lv.SpawnLines ??= new SpawnLineOverlay();
                            lv.SpawnLines.Remove ??= [];
                            if (restore) lv.SpawnLines.Remove.Remove(item.Id);
                            else if (!lv.SpawnLines.Remove.Contains(item.Id)) lv.SpawnLines.Remove.Add(item.Id);
                            break;
                    }
                }
            });
        }

        // ---- Add ----------------------------------------------------------------------------------------------------

        public static string UniqueId(string prefix, LevelDef lv, ISet<string> extra = null)
        {
            var taken = new HashSet<string>((lv.BuildSlots?.Add ?? []).Select(a => a?.Id).Concat((lv.Props ?? []).Select(p => p?.Id)).Concat((lv.Groups ?? []).Select(g => g?.Id)).Where(x => x != null));
            if (extra != null) taken.UnionWith(extra);
            for (int i = 1; ; i++) if (!taken.Contains($"{prefix}-{i}")) return $"{prefix}-{i}";
        }

        public static string AddSlot(string baseName, Vector3 pos, float yaw)
        {
            var n = StudioScene.Native(baseName);
            if (n == null || !n.CanBase) return null;
            string id = null;
            Studio.Edit($"Add {n.Type}", lv =>
            {
                lv.BuildSlots ??= new BuildSlotOverlay();
                lv.BuildSlots.Add ??= [];
                id = UniqueId("slot", lv);
                var add = new BuildSlotAdd { Id = id, Base = StudioScene.BaseRef(baseName), Pos = LayoutScene.FromVector(pos), RotY = LayoutScene.Round(Mathf.Repeat(yaw, 360f)) };
                // On an empty base the slot it copies is gone, so it would never unlock: it needs the castle instead.
                if (LevelBases.IsEmpty(lv) || n.Standard) add.Requires = LevelRequirements.CastleLevel(1);
                lv.BuildSlots.Add.Add(add);
                Studio.RunPlaceHooks(lv, "add:" + id);
            });
            if (id != null) Studio.RaiseItemPlaced("add:" + id);
            return id == null ? null : "add:" + id;
        }

        public static string AddProp(string baseRef, string name, Vector3 pos, float yaw, float scale)
        {
            string id = null;
            Studio.Edit($"Add {name?.ToLowerInvariant() ?? "scenery"}", lv =>
            {
                lv.Props ??= [];
                id = UniqueId("prop", lv);
                lv.Props.Add(new PropDef { Id = id, Base = baseRef, Pos = LayoutScene.FromVector(pos), RotY = LayoutScene.Round(Mathf.Repeat(yaw, 360f)), Scale = scale });
                Studio.RunPlaceHooks(lv, "prop:" + id);
            });
            if (id != null) Studio.RaiseItemPlaced("prop:" + id);
            return id == null ? null : "prop:" + id;
        }

        /// <summary>Some scenery is huge (cliff rocks): new props start at most about 6 m across.</summary>
        public static float StartScale(PropBase b)
        {
            var size = Vector3.Scale(b.Mesh.bounds.size, b.Scale);
            float fit = Mathf.Min(1f, 6f / Mathf.Max(0.01f, Mathf.Max(size.x, size.y, size.z)));
            return Mathf.Clamp(Mathf.Round(fit * 10f) / 10f, 0.3f, 1f);
        }

        /// <summary>The slot of a kind nearest a spot, to base a copy on (it unlocks along with its neighbours).</summary>
        public static string NearestBase(string type, Vector3 near) =>
            StudioScene.Natives.Where(n => n.CanBase && n.Template == null && n.Type == type).OrderBy(n => n.Standard).ThenBy(n => (n.Pos - near).sqrMagnitude).FirstOrDefault()?.Name;

        // ---- Copy, paste, duplicate -------------------------------------------------------------------------------

        /// <summary>What's on the clipboard: slots as their base and props as their definition, relative to a centre.</summary>
        private sealed class Clip
        {
            public string Template;  // a building of the pack's own, instead of a base
            public string Id, Pair;  // the added slot copied, and the half it's the other half of
            public string Base;      // host slot name (slots) or PropDef base (props)
            public bool IsProp;
            public Vector3 Offset;
            public float Yaw, TiltX, TiltZ, Scale = 1f;
            public bool Solid = true;
            public string Colors;
            public List<UpgradeEdit> Upgrades;
            public SlotRequirement Requires;
            public int? UpgradeCap;
            public List<float[]> Units;
        }

        private static List<Clip> clipboard = [];

        public static int ClipboardCount => clipboard.Count;

        private static List<Clip> Snapshot(IEnumerable<StudioItem> items, out Vector3 center)
        {
            var list = items.Where(i => i.Kind is StudioItemKind.Slot or StudioItemKind.Added or StudioItemKind.Prop).ToList();
            Buildings.BuildingSlots.WithPartners(list);
            center = list.Count == 0 ? Vector3.zero : list.Aggregate(Vector3.zero, (a, i) => a + i.Pos) / list.Count;
            var lv = Studio.Level;
            var clips = new List<Clip>();
            foreach (var i in list)
            {
                if (i.Kind == StudioItemKind.Prop)
                {
                    var d = lv?.Props?.FirstOrDefault(p => p?.Id == i.Id);
                    if (d == null) continue;
                    clips.Add(new Clip { Base = d.Base, IsProp = true, Offset = i.Pos - center, Yaw = i.Yaw, TiltX = d.RotX, TiltZ = d.RotZ, Scale = d.Scale, Solid = d.Solid, Colors = d.Colors });
                }
                else
                {
                    var n = StudioScene.NativeFor(i);
                    if (n == null || !n.CanBase) continue;
                    var edit = i.Kind == StudioItemKind.Slot ? lv?.BuildSlots?.Edit?.FirstOrDefault(e => e?.Ref == i.Id) : null;
                    var add = i.Kind == StudioItemKind.Added ? lv?.BuildSlots?.Add?.FirstOrDefault(a => a?.Id == i.Id) : null;
                    var ups = edit?.Upgrades ?? add?.Upgrades;
                    clips.Add(new Clip
                    {
                        Base = n.Name, Template = n.Template, Id = add?.Id, Pair = add?.Pair, Offset = i.Pos - center, Yaw = i.Yaw,
                        Upgrades = ups?.Select(u => u == null ? null : new UpgradeEdit { Cost = u.Cost, Pay = u.Pay == null ? null : new(u.Pay), Income = u.Income == null ? null : new(u.Income) }).ToList(),
                        Requires = (edit?.Requires ?? add?.Requires)?.Copy(),
                        UpgradeCap = edit?.UpgradeCap ?? add?.UpgradeCap,
                        Units = (edit?.Units ?? add?.Units)?.Select(u => (float[])u?.Clone()).ToList(),
                    });
                }
            }
            return clips;
        }

        public static int Copy(IEnumerable<StudioItem> items)
        {
            var clips = Snapshot(items, out _);
            if (clips.Count > 0) clipboard = clips;
            return clips.Count;
        }

        /// <summary>Pastes the clipboard (or given clips) around a point; returns the new keys.</summary>
        public static List<string> Paste(Vector3 at) => PasteClips(clipboard, at, "Paste");

        private static List<string> PasteClips(List<Clip> clips, Vector3 at, string verb)
        {
            var keys = new List<string>();
            if (clips.Count == 0) return keys;
            Studio.Edit($"{verb} {(clips.Count == 1 ? "1 object" : $"{clips.Count} objects")}", lv =>
            {
                keys.Clear();
                var made = new HashSet<string>();
                var copies = new Dictionary<string, BuildSlotAdd>();
                foreach (var c in clips)
                {
                    if (c.Template != null && Studio.Draft?.Pack.FindSlotTemplate(c.Template) == null) continue;
                    var pos = StudioScene.Ground(at + c.Offset);
                    if (c.IsProp)
                    {
                        lv.Props ??= [];
                        string id = UniqueId("prop", lv, made);
                        made.Add(id);
                        lv.Props.Add(new PropDef { Id = id, Base = c.Base, Pos = LayoutScene.FromVector(pos), RotY = LayoutScene.Round(Mathf.Repeat(c.Yaw, 360f)), RotX = c.TiltX, RotZ = c.TiltZ, Scale = c.Scale, Solid = c.Solid, Colors = c.Colors });
                        keys.Add("prop:" + id);
                    }
                    else
                    {
                        lv.BuildSlots ??= new BuildSlotOverlay();
                        lv.BuildSlots.Add ??= [];
                        string id = UniqueId("slot", lv, made);
                        made.Add(id);
                        var requires = c.Requires?.Copy() ?? (LevelBases.IsEmpty(lv) || BuildingRefs.IsBuilding(c.Base) ? LevelRequirements.CastleLevel(1) : null);
                        if (c.Template != null) requires ??= LevelRequirements.CastleLevel(1);
                        lv.BuildSlots.Add.Add(new BuildSlotAdd { Id = id, Base = c.Template == null ? StudioScene.BaseRef(c.Base) : null, Template = c.Template, Pos = LayoutScene.FromVector(pos), RotY = LayoutScene.Round(Mathf.Repeat(c.Yaw, 360f)), Upgrades = c.Upgrades, Requires = requires, UpgradeCap = c.UpgradeCap, Units = c.Units?.Select(u => (float[])u?.Clone()).ToList() });
                        if (c.Id != null) copies[c.Id] = lv.BuildSlots.Add[lv.BuildSlots.Add.Count - 1];
                        keys.Add("add:" + id);
                    }
                    Studio.RunPlaceHooks(lv, keys[keys.Count - 1]);
                }
                foreach (var c in clips) if (c.Pair != null && copies.TryGetValue(c.Id, out var half) && copies.TryGetValue(c.Pair, out var first)) half.Pair = first.Id;
            });
            foreach (var k in keys) Studio.RaiseItemPlaced(k);
            return keys;
        }

        /// <summary>Copies the items in place (offset 2 m) and returns the copies' keys.</summary>
        public static List<string> Duplicate(IEnumerable<StudioItem> items)
        {
            var list = items.ToList();
            var clips = Snapshot(list, out var center);
            var keys = clips.Count == 0 ? [] : PasteClips(clips, center + new Vector3(2f, 0f, -2f), "Duplicate");
            // Item sources' objects (logic places) copy themselves.
            var places = list.Where(i => i.Kind == StudioItemKind.Place).ToList();
            if (places.Count > 0)
            {
                var made = new List<string>();
                Studio.Edit($"Duplicate {Count(places.Count, places[0].Name)}", lv =>
                {
                    made.Clear();
                    foreach (var i in places)
                        if (Studio.SourceFor(i.Key) is { } source && source.Duplicate(lv, i.Id, new Vector3(2f, 0f, -2f)) is string id) made.Add(source.Prefix + id);
                });
                keys.AddRange(made);
            }
            return keys;
        }

        // ---- Costs and props ------------------------------------------------------------------------------------

        /// <summary>A level's cost override for an item, or null for the base value.</summary>
        public static int? CostOverride(StudioItem item, int level)
        {
            var lv = Studio.Level;
            var list = item.Kind == StudioItemKind.Slot ? lv?.BuildSlots?.Edit?.FirstOrDefault(e => e?.Ref == item.Id)?.Upgrades
                : lv?.BuildSlots?.Add?.FirstOrDefault(a => a?.Id == item.Id)?.Upgrades;
            return list != null && level < list.Count ? list[level]?.Cost : null;
        }

        public static int Cost(StudioItem item, int level) => CostOverride(item, level) ?? (level < item.BaseCosts.Count ? item.BaseCosts[level] : 0);

        /// <summary>Sets one level's cost on several slots (null = back to each one's map value).</summary>
        public static void SetCost(IReadOnlyList<StudioItem> items, int level, int? cost)
        {
            var slots = items.Where(i => (i.Kind is StudioItemKind.Slot or StudioItemKind.Added) && i.BaseCosts.Count > level).ToList();
            if (slots.Count == 0) return;
            string what = level == 0 ? "build cost" : $"upgrade {level} cost";
            string label = slots.Count == 1 ? $"Set {what}" : $"Set {what} on {slots.Count} slots";
            Studio.Edit(label, lv =>
            {
                foreach (var item in slots)
                {
                    List<UpgradeEdit> list;
                    if (item.Kind == StudioItemKind.Slot) list = SlotEdit(lv, item.Id).Upgrades ??= [];
                    else
                    {
                        var a = lv.BuildSlots?.Add?.FirstOrDefault(x => x?.Id == item.Id);
                        if (a == null) continue;
                        list = a.Upgrades ??= [];
                    }
                    while (list.Count <= level) list.Add(null);
                    int? c = cost != null && cost == item.BaseCosts[level] ? null : cost;
                    if (c == null) { if (list[level] != null) list[level].Cost = null; if (list[level] is { IsEmpty: true }) list[level] = null; }
                    else (list[level] ??= new UpgradeEdit()).Cost = c;
                    while (list.Count > 0 && list[list.Count - 1] == null) list.RemoveAt(list.Count - 1);
                }
            }, coalesce: $"cost:{level}:{string.Join(",", slots.Select(s => s.Key))}");
        }

        private static List<UpgradeEdit> Upgrades(LevelDef lv, StudioItem item) => item.Kind == StudioItemKind.Slot
            ? lv?.BuildSlots?.Edit?.FirstOrDefault(e => e?.Ref == item.Id)?.Upgrades : lv?.BuildSlots?.Add?.FirstOrDefault(a => a?.Id == item.Id)?.Upgrades;

        /// <summary>What a slot's level costs (or adds per dawn) in one of the level's resources.</summary>
        public static int Resource(StudioItem item, int level, bool income, string id)
        {
            var u = Upgrades(Studio.Level, item) is { } list && level < list.Count ? list[level] : null;
            return (income ? u?.Income : u?.Pay) is { } map && map.TryGetValue(id, out int n) ? n : 0;
        }

        /// <summary>Sets that on several slots (0 removes it).</summary>
        public static void SetResource(IReadOnlyList<StudioItem> items, int level, bool income, string id, int amount)
        {
            string label = income ? "Set resource income" : "Set resource price";
            Studio.Edit(items.Count == 1 ? label : $"{label} on {items.Count} slots", lv =>
            {
                foreach (var item in items)
                {
                    var added = item.Kind == StudioItemKind.Added ? lv.BuildSlots?.Add?.FirstOrDefault(x => x?.Id == item.Id) : null;
                    if (item.Kind == StudioItemKind.Added && added == null) continue;
                    var list = added != null ? added.Upgrades ??= [] : SlotEdit(lv, item.Id).Upgrades ??= [];
                    while (list.Count <= level) list.Add(null);
                    var u = list[level] ??= new UpgradeEdit();
                    var map = (income ? u.Income : u.Pay) ?? new Dictionary<string, int>();
                    if (amount == 0) map.Remove(id); else map[id] = amount;
                    if (map.Count == 0) map = null;
                    if (income) u.Income = map; else u.Pay = map;
                    if (u.IsEmpty) list[level] = null;
                    while (list.Count > 0 && list[list.Count - 1] == null) list.RemoveAt(list.Count - 1);
                }
            }, coalesce: $"resource:{income}:{id}:{level}:{string.Join(",", items.Select(s => s.Key))}");
        }

        public static PropDef PropDef(StudioItem item) => Studio.Level?.Props?.FirstOrDefault(p => p?.Id == item.Id);

        /// <summary>A tilt angle as stored: -180..180, rounded like poses.</summary>
        public static float TiltAngle(float degrees) => LayoutScene.Round(Mathf.DeltaAngle(0f, degrees));

        /// <summary>Tilts props (others are skipped) in one undo step: axis 1 about their own x, 2 about their own z.</summary>
        public static void SetTilts(IReadOnlyList<(StudioItem item, float tiltX, float tiltZ)> tilts, string label, string coalesce = null)
        {
            var props = tilts.Where(t => t.item.Kind == StudioItemKind.Prop).ToDictionary(t => t.item.Id, t => (TiltAngle(t.tiltX), TiltAngle(t.tiltZ)));
            if (props.Count < tilts.Count) Notify.Show("Only scenery tilts", NotifyKind.Info, 2f, "builder-studio");
            if (props.Count == 0) { StudioScene.Reconcile(Studio.Level); return; }
            Studio.Edit(label, lv =>
            {
                foreach (var d in lv.Props ?? [])
                    if (d?.Id != null && props.TryGetValue(d.Id, out var t)) (d.RotX, d.RotZ) = t;
            }, coalesce);
        }

        public static void SetProps(IReadOnlyList<StudioItem> items, string label, Action<PropDef> change, string coalesce = null)
        {
            var ids = new HashSet<string>(items.Where(i => i.Kind == StudioItemKind.Prop).Select(i => i.Id));
            if (ids.Count == 0) return;
            Studio.Edit(ids.Count == 1 ? label : $"{label} ({ids.Count})", lv => { foreach (var d in lv.Props ?? []) if (d?.Id != null && ids.Contains(d.Id)) change(d); }, coalesce);
        }

        // ---- Groups ---------------------------------------------------------------------------------------------

        public static string Group(IReadOnlyList<string> keys)
        {
            var members = keys.Where(k => StudioScene.Find(k) is { Kind: not StudioItemKind.Group }).Distinct().ToList();
            if (members.Count < 2) { Notify.Show("Select at least 2 objects to group", NotifyKind.Info, 2f, "builder-studio"); return null; }
            string id = null;
            Studio.Edit($"Group {members.Count} objects", lv =>
            {
                id = StudioMath.Group(lv, members, UniqueId("g", lv));
            });
            return id == null ? null : "group:" + id;
        }

        public static void Ungroup(IReadOnlyList<string> keys)
        {
            var groups = keys.Select(StudioScene.GroupOf).Where(g => g != null).Distinct().Select(g => g.Substring("group:".Length)).ToList();
            if (groups.Count == 0) return;
            Studio.Edit(groups.Count == 1 ? "Ungroup" : $"Ungroup {groups.Count} groups", lv => lv.Groups?.RemoveAll(g => groups.Contains(g?.Id)));
        }

        public static void RenameGroup(string groupId, string name) =>
            Studio.Edit("Rename group", lv => { var g = lv.Groups?.FirstOrDefault(x => x?.Id == groupId); if (g != null) g.Name = name; });
    }
}
