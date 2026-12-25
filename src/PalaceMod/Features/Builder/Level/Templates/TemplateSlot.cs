using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Model;
using PalaceMod.Builder.Model.Logic;
using UnityEngine;

/*
    The template's side of a slot made by SlotChassis. The game's BuildSlot keeps the level that was bought; `done` here
    is the level that's finished. They differ while work takes days. Everything shown (looks, parts, the empty look, the
    body) follows `done` and is worked out again every frame from it, so undo, a savestate, retry day and Continue only
    have to put the two numbers back: undo lowers BuildSlot's level and this follows.

    Income: the game adds a purchase's income at once; while it's in work it's taken back (withheld) and given when the
    work is done, before that dawn's harvest.

    Driven by SlotTemplatesManager, not Update: a slot that isn't unlocked yet is an inactive object.
*/
namespace PalaceMod.Builder.Level.Templates
{
    internal sealed class TemplateSlot : MonoBehaviour, ISaveLoad
    {
        internal static readonly List<TemplateSlot> All = [];

        public BuildSlot Slot;
        public SlotTemplateDef Def;
        public List<SlotLevelDef> Purchases;
        /// <summary>The free half of a pair (the add that names the other).</summary>
        public bool Second;
        public TemplateSlot Partner;
        public MeshFilter Main;
        public MeshRenderer MainRenderer;
        public GameObject Blueprint, Empty;
        public PackEntry Pack;
        public Matrix4x4 ToMesh;
        public Hp Hp;
        public Vector2 Box;
        public ProductionBar Bar;

        private int done, daysLeft, withheld;
        private List<int> donePicks = [];
        private bool working, loading, hooked, mirroring, partsDawn;
        private int loadFrame, loadedDone = -1, loadedDays;
        private readonly Dictionary<string, GameObject> ghosts = new(StringComparer.Ordinal);
        /// <summary>Parts put up, by name. One that was destroyed stays listed until dawn puts it back.</summary>
        private readonly Dictionary<string, LogicEntity> parts = new(StringComparer.Ordinal);
        private float doorTime;
        private float doorWait;

        private static readonly AccessTools.FieldRef<BuildSlot, BuildSlot.Upgrade> upgradeSelected = AccessTools.FieldRefAccess<BuildSlot, BuildSlot.Upgrade>("upgradeSelected");

        /// <summary>The level that's finished (what stands there).</summary>
        public int Done => done;
        public bool IsWorking => working;
        public int DaysLeft => working ? daysLeft : 0;
        public LogicEntity Entity => Slot != null && Slot.GetComponent<BuilderEntity>() is { } b ? b.Entity : null;
        private bool KnockedOut => done > 0 && Hp != null && Hp.gameObject.activeInHierarchy && Hp.TaggedObj != null && Hp.KnockedOut;

        public static TemplateSlot Of(BuildSlot slot) => slot != null ? slot.GetComponent<TemplateSlot>() : null;

        /// <summary>Income of purchases still in work (gold and level resources): the slot doesn't pay it yet.</summary>
        public Dictionary<string, int> PendingIncome
        {
            get
            {
                var d = new Dictionary<string, int>(StringComparer.Ordinal);
                if (Slot == null || Second) return d;
                for (int i = done; i < Slot.Level && i < Purchases.Count; i++)
                    foreach (var kv in SlotTemplates.Income(Purchases[i], i < Slot.AppliedUpgrades.Count ? Slot.AppliedUpgrades[i] : 0))
                        d[kv.Key] = (d.TryGetValue(kv.Key, out int n) ? n : 0) + kv.Value;
                return d;
            }
        }

        /// <summary>Dawns purchase i (0-based) keeps the building busy, for the planner; null for other slots.</summary>
        public static int? DaysOf(BuildSlot slot, int i) => Of(slot) is { } t && i < t.Purchases.Count ? t.Purchases[i].Days ?? 0 : null;

        // ---- Looks ---------------------------------------------------------------------------------------------------

        public SlotLook Look(int level, IReadOnlyList<int> picks, List<string> notes) => SlotLook.Get(SlotTemplates.Look(Def, level, picks), Pack, notes);

        /// <summary>A shape without a renderer where a part will stand: the game draws it with an upgrade's preview.</summary>
        public GameObject Ghost(string part, List<string> notes)
        {
            if (ghosts.TryGetValue(part, out var g)) return g;
            int i = Def.Parts?.FindIndex(p => p?.Name == part) ?? -1;
            if (i < 0) return null;
            var p = Def.Parts[i];
            var visual = BuilderServices.Sessions.Current?.Pack?.Entities?.Find(e => e?.Id == p.Entity)?.Visual;
            var look = visual?.Mesh != null ? SlotLook.Get([visual], Pack, notes) : null;
            if (look == null) return ghosts[part] = null;
            g = new GameObject("part " + part);
            g.transform.SetParent(transform, false);
            if (p.Offset is { Length: 3 } o) g.transform.localPosition = new Vector3(o[0], o[1], o[2]);
            g.transform.localRotation = Quaternion.Euler(0f, p.RotY ?? 0f, 0f);
            g.AddComponent<MeshFilter>().sharedMesh = look.Preview;
            g.SetActive(false);
            return ghosts[part] = g;
        }

        // ---- Every frame ---------------------------------------------------------------------------------------------

        public void Tick()
        {
            if (!hooked)
            {
                hooked = true;
                Slot.OnUpgradeEarly.AddListener(Mirror);
                Slot.OnUpgrade.AddListener(Sync);
                Slot.OnAfterDelayedLoadFinished.AddListener(Loaded);
                Hp.OnKillOrKnockout.AddListener(Fell);
            }
            if (loading)
            {
                // The game puts a loaded slot's upgrades back a frame after loading (not at all while it's locked).
                if (Time.frameCount <= loadFrame + 3 || Slot.gameObject.activeInHierarchy && Slot.Level > 0) { if (Slot.Level > 0) return; }
                else Loaded();
            }
            Sync();
            Parts();
            if (working) DrawWork();
            Travel();
        }

        /// <summary>Follows BuildSlot's level: starts work, finishes, or takes back what was undone.</summary>
        private void Sync()
        {
            if (loading) return;
            int level = Slot.Level;
            if (level < done)
            {
                for (int n = done; n > level; n--) Signal(n, false);
                done = level;
                donePicks = donePicks.Take(done).ToList();
                StopWork();
                withheld = Pending(level);
            }
            else if (level == done && working)
            {
                // The purchase in work was undone; undo put the income back as it was before.
                StopWork();
                withheld = 0;
            }
            while (done < level && !working)
            {
                int days = Purchases[Math.Min(done, Purchases.Count - 1)].Days ?? 0;
                if (days > 0)
                {
                    working = true;
                    daysLeft = days;
                }
                else Finish();
            }
            Withhold();
            Show();
        }

        private void StopWork()
        {
            working = false;
            daysLeft = 0;
        }

        private void Finish()
        {
            donePicks = Slot.AppliedUpgrades.Take(done + 1).ToList();
            done++;
            StopWork();
            Signal(done, true);
        }

        private int Pending(int level)
        {
            int sum = 0;
            for (int i = done; i < level && i < Slot.OwnUpgrades.Count; i++)
            {
                var branches = Slot.OwnUpgrades[i].upgradeBranches;
                int pick = i < Slot.AppliedUpgrades.Count ? Slot.AppliedUpgrades[i] : 0;
                sum += branches[Math.Min(Math.Max(0, pick), branches.Count - 1)].goldIncomeChange;
            }
            return sum;
        }

        private void Withhold()
        {
            int pending = Pending(Slot.Level);
            if (pending == withheld) return;
            Slot.GoldIncome -= pending - withheld;
            withheld = pending;
        }

        /// <summary>Tells the building's compiled `do` (or `undo`) rules. The free half stays quiet.</summary>
        private void Signal(int level, bool isDone)
        {
            var w = LogicWorld.Current;
            var e = Entity;
            if (w == null || e == null || Second) return;
            var picks = isDone ? (IReadOnlyList<int>)Slot.AppliedUpgrades : donePicks;
            string choice = SlotTemplates.Pick(Purchases[level - 1], level - 1 < picks.Count ? picks[level - 1] : 0)?.Id;
            string Name(string c) => isDone ? SlotTemplates.DoneSignal(level, c) : SlotTemplates.UndoneSignal(level, c);
            w.Signal(Name(null), [e], level, e);
            if (choice != null) w.Signal(Name(choice), [e], level, e);
        }

        private int shownPreview = -1;
        private SlotLook shownLook;
        private bool shownWorking;

        private void Show()
        {
            bool standing = done > 0 && !SlotTemplates.Gone(Def, done, donePicks);
            if (Empty != null && Empty.activeSelf != (done == 0)) Empty.SetActive(done == 0);
            if (Slot.Level > 0)
            {
                var built = Slot.BuildingParent;
                if (built.activeSelf != standing)
                {
                    // Its Hp may never have started: a building at 0 HP counts as knocked out for its own rules.
                    if (!standing && Hp.HpValue <= 0f) Hp.SetHpToMaxHp();
                    built.SetActive(standing);
                }
                bool mark = done == 0 && Empty == null;
                if (Blueprint.activeSelf != mark) Blueprint.SetActive(mark);
                shownPreview = -1;
                var look = Look(Math.Max(1, done), donePicks, null)?.In(ToMesh);
                if (look != null && (shownLook != look || Main.sharedMesh != look.Mesh))
                {
                    Main.sharedMesh = look.Mesh;
                    MainRenderer.sharedMaterials = look.Materials;
                    shownLook = look;
                }
            }
            else
            {
                // The build prompt's preview draws the main mesh: the look of the choice being shown.
                int n = Purchases[0].Choices?.Count ?? 1;
                int pick = n > 1 ? BuildingInteractor.CurrentUpgradePreviewBranchNumber % n : 0;
                if (pick != shownPreview)
                {
                    shownPreview = pick;
                    Main.sharedMesh = Look(1, [pick], null)?.In(ToMesh).Preview;
                    shownLook = null;
                }
            }
            var bi = Slot.Interactor;
            if (bi != null && (shownWorking != working || bi.buildingIsCurrentlyBusyAndCantBeUpgraded != working))
            {
                shownWorking = bi.buildingIsCurrentlyBusyAndCantBeUpgraded = working;
                if (Slot.gameObject.activeInHierarchy && bi.targetBuilding.buildingInteractor != null) bi.UpdateInteractionState();
            }
            if (Bar != null)
            {
                int days = working ? Math.Max(1, Purchases[done].Days ?? 1) : 1;
                Bar.UpdateVisual(working ? Mathf.Clamp01((days - daysLeft + 0.35f) / days) : 0f);
            }
        }

        /// <summary>Work in progress: what's being built, in the game's preview material.</summary>
        private void DrawWork()
        {
            if (!Slot.gameObject.activeInHierarchy || SlotTemplates.Gone(Def, done + 1, Slot.AppliedUpgrades)) return;
            var look = Look(done + 1, Slot.AppliedUpgrades, null);
            var mat = Slot.Interactor != null ? Slot.Interactor.previewMaterial : null;
            if (look == null || mat == null || done > 0 && look.In(ToMesh) == shownLook) return;
            Graphics.DrawMesh(look.Preview, Slot.transform.localToWorldMatrix, mat, 0);
        }

        /// <summary>Before each sunrise: a day of work is done, unless the building was knocked out last night.</summary>
        public void Dawn()
        {
            partsDawn = true;
            // The game repairs what's the player's; a building enemies leave alone isn't, but its own rules can break it.
            if (KnockedOut && !SlotChassis.Hittable(Def)) Hp.Revive();
            if (!working || loading || Slot.Interactor != null && Slot.Interactor.KnockedOutTonight) return;
            if (--daysLeft > 0) return;
            string name = Purchases[done].Name;
            Finish();
            Sync();
            if (!Second) Notify.Show($"{Def.Name ?? Def.Id}: {(name is { Length: > 0 } ? $"\"{name}\" is" : "the work is")} done", NotifyKind.Info, 4f, "slot-" + GetInstanceID());
        }

        // ---- Parts -----------------------------------------------------------------------------------------------------

        private void Parts()
        {
            var w = LogicWorld.Current;
            var e = Entity;
            if (Def.Parts == null || Def.Parts.Count == 0 || w == null || e == null || !Slot.gameObject.activeInHierarchy) return;
            if (partsDawn && DayNightCycle.Instance.CurrentTimestate == DayNightCycle.Timestate.Day && !KnockedOut)
            {
                partsDawn = false;
                foreach (var dead in parts.Where(p => p.Value == null || !p.Value.Exists).Select(p => p.Key).ToList()) parts.Remove(dead);
            }
            var want = SlotTemplates.Parts(Def, done, donePicks).ToDictionary(i => SlotTemplates.PartName(Def, i), i => i, StringComparer.Ordinal);
            foreach (var gone in parts.Keys.Where(k => !want.ContainsKey(k)).ToList())
            {
                if (parts[gone] is { Exists: true } old) LogicServices.Factory?.Despawn(old, false, false);
                parts.Remove(gone);
            }
            if (KnockedOut || done > 0 && !e.Alive) return;
            foreach (var kv in want)
            {
                if (parts.ContainsKey(kv.Key)) continue;
                parts[kv.Key] = null;   // tried: not again before dawn
                var def = JObject.FromObject(Def.Parts[kv.Value]);
                try
                {
                    var spec = LinkSpec.FromJson(def);
                    // Before the build the slot counts as not alive, and a dead parent takes its parts along.
                    if (done == 0) spec.OnParentDeath = LinkSpec.Stay;
                    var at = Slot.transform.position + Slot.transform.rotation * spec.Offset.ToVector3();
                    string team = (string)def["team"] is { } t && t != "owner" ? t : e.Team;
                    var part = w.Spawn(Def.Parts[kv.Value].Entity, at.ToVec(), Heading.Yaw(e) + spec.RotY, team, e);
                    if (part == null) continue;
                    part.Labels.Add(kv.Key);
                    if (done > 0) { w.LinkTo(part, e, spec); Links.Place(part); }
                    parts[kv.Key] = part;
                }
                catch (LogicError ex) { w.TraceAdd(e.Id, null, $"slotTemplates.{Def.Id}.parts[{kv.Value}]", "parts", TraceOutcome.Error, ex.Message, 0, null); }
            }
        }

        /// <summary>Savestates keep the parts as ordinary spawned entities; this is which one is which.</summary>
        public JObject SaveParts()
        {
            var o = new JObject();
            foreach (var kv in parts) o[kv.Key] = kv.Value is { Exists: true } e ? e.Id : null;
            return o;
        }

        public void LoadParts(JObject saved, LogicWorld w)
        {
            parts.Clear();
            foreach (var p in saved.Properties()) parts[p.Name] = p.Value.Type == JTokenType.String ? w.Find((string)p.Value) : null;
        }

        // ---- Pairs -----------------------------------------------------------------------------------------------------

        /// <summary>The other half is built along, in the same call, so undo sees one action.</summary>
        private void Mirror()
        {
            if (Partner == null || mirroring) return;
            var other = Partner.Slot;
            while (other.Level < Slot.Level && other.Level < other.OwnUpgrades.Count)
            {
                Partner.mirroring = true;
                try
                {
                    if (!other.gameObject.activeSelf) other.ActivateIgrnoringActivatorLevel();
                    var up = other.OwnUpgrades[other.Level];
                    int pick = other.Level < Slot.AppliedUpgrades.Count ? Slot.AppliedUpgrades[other.Level] : 0;
                    upgradeSelected(other) = up;
                    other.OnUpgradeChoiceComplete(up.upgradeBranches[Math.Min(pick, up.upgradeBranches.Count - 1)].choiceDetails);
                }
                finally { Partner.mirroring = false; }
            }
            if (other.Interactor != null)
            {
                other.Interactor.MarkAsHarvested();
                other.Interactor.UpdateInteractionState();
            }
        }

        private void Fell()
        {
            if (Partner == null || Partner.Hp == null || Partner.Hp.HpValue <= 0f || !Partner.Hp.gameObject.activeInHierarchy) return;
            Partner.Hp.TakeDamage(Partner.Hp.HpValue + 1f);
        }

        public Vector3 Front(float beyond) => Slot.transform.position + Slot.transform.forward * (Box.y / 2f + beyond);

        /// <summary>The king can walk in here and come out of the other half.</summary>
        internal bool CanTravel => Partner != null && Def.Pair?.Travel != false && done >= 1 && Partner.done >= 1 && !KnockedOut && !Partner.KnockedOut &&
            !SlotTemplates.Gone(Def, done, donePicks);

        internal float TravelRadius => Def.Pair?.Radius ?? 1.6f;
        internal Vector3 TravelEntrance => Front(0.3f);
        internal Vector3 TravelExit => LayoutScene.Ground(Partner.Front(1.6f)) + Vector3.up * 0.1f;

        /// <summary>The king walks into the front and comes out of the other half's.</summary>
        private void Travel()
        {
            if (!CanTravel) return;
            doorWait -= Time.deltaTime;
            var king = PlayerManager.Instance != null ? PlayerManager.Instance.RegisteredPlayers.FirstOrDefault() : null;
            if (king == null || doorWait > 0f) return;
            var to = king.transform.position - TravelEntrance;
            bool entering = new Vector2(to.x, to.z).magnitude < TravelRadius && Mathf.Abs(to.y) < 4f &&
                Vector3.Dot(-Slot.transform.forward, king.Velocity.normalized) > 0.7f;
            doorTime = entering ? doorTime + Time.deltaTime : 0f;
            if (doorTime < 0.35f) return;
            doorTime = 0f;
            doorWait = Partner.doorWait = 1f;
            king.TeleportTo(TravelExit);
        }

        // ---- Save --------------------------------------------------------------------------------------------------------

        public void OnBeforeMainLoadPass(string guid) { }
        public void OnAfterMainLoadPass(string guid) { }

        public void OnSave(string guid)
        {
            MatchSaveLoadHandler.SaveValue(guid, "pb_done", done);
            MatchSaveLoadHandler.SaveValue(guid, "pb_days", working ? daysLeft : 0);
        }

        public void OnLoad(string guid)
        {
            loadedDone = -1;
            loadedDays = 0;
            MatchSaveLoadHandler.TryLoadValue(guid, "pb_done", ref loadedDone);
            MatchSaveLoadHandler.TryLoadValue(guid, "pb_days", ref loadedDays);
            loading = true;
            loadFrame = Time.frameCount;
        }

        private void Loaded()
        {
            if (!loading) return;
            loading = false;
            int level = Slot.Level;
            done = loadedDone < 0 ? level : Math.Min(loadedDone, level);
            donePicks = Slot.AppliedUpgrades.Take(done).ToList();
            withheld = 0;
            working = done < level && loadedDays > 0;
            daysLeft = working ? loadedDays : 0;
            Sync();
        }

        // ---- Undo ---------------------------------------------------------------------------------------------------------

        /// <summary>Why the purchase just made can't be undone, or null.</summary>
        public static string UndoBlocker(BuildSlot slot)
        {
            var t = Of(slot);
            if (t == null || t.working || t.done < 1 || t.done > t.Purchases.Count) return null;
            var l = t.Purchases[t.done - 1];
            var pick = SlotTemplates.Pick(l, t.done - 1 < t.donePicks.Count ? t.donePicks[t.done - 1] : 0);
            return new SlotStep[] { l, pick }.Any(s => s?.Do is { Count: > 0 } && s.Undo == null) ? "what it did can't be taken back" : null;
        }

        public string Describe() =>
            $"{Slot.name} ({Def.Id}): level {Slot.Level}/{Purchases.Count}, done {done}" + (working ? $", working, {daysLeft} days left, {withheld} income withheld" : "") +
            $", income {Slot.GoldIncome}, hp {(Hp.gameObject.activeInHierarchy ? $"{Hp.HpValue:0}/{Hp.maxHp:0}" : "not standing")}, picks [{string.Join(",", Slot.AppliedUpgrades)}]" +
            $", mesh {(Main.sharedMesh != null ? $"{Main.sharedMesh.vertexCount}v x{MainRenderer.sharedMaterials.Length}" : "none")}" +
            (Empty != null ? $", empty look {(Empty.activeInHierarchy ? "on" : "off")}" : "") +
            (parts.Count > 0 ? $", parts {string.Join(" ", parts.Select(p => p.Key + "=" + (p.Value is { Exists: true } e ? e.Id : "gone")))}" : "") +
            (Partner != null ? $", paired with {Partner.Slot.name}" : "");
    }
}
