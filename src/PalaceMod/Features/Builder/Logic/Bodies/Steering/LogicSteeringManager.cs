using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Logic;
using PalaceMod.Builder.Logic.Bodies;
using PalaceMod.Builder.Logic.Bodies.Steering;
using UnityEngine;

/*
    Steering & attacks (docs/builder-engine.md, workstream L2): `targeting`, `movement` and `attacks` components, the
    Move and Team actions, and drift on units. Infrastructure: acts only in a logic session (LogicWorld.Current);
    every patch returns to the game's own code at once outside one, or for objects without an override.

    State is per GameObject (SteerState) and per LogicWorld. Builder units get their components from their template
    JSON on BodyEvents.UnitSpawned; vanilla units and towers get overrides from actions (setTargeting, setMovement,
    taunt, moveTo...).
*/
namespace PalaceMod
{
    public partial class LogicSteeringManager : BaseManager
    {
        private static LogicWorld owner;
        private static readonly Dictionary<int, SteerState> states = [];
        private static readonly HashSet<int> suppressed = [];          // AutoAttacks replaced by Builder attacks
        internal static readonly Dictionary<LogicEntity, (Vector3 pos, Quaternion rot)> Deaths = [];
        private static float pollTimer;
        internal static readonly SteerTargeting TargetingService = new();

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            LogicServices.Targeting = TargetingService;
            LogicServices.TargetOf = TargetOf;
            BodyEvents.UnitSpawned += OnUnitSpawned;
            // attaches (a slot's tower) and placed bodies (a turret prop): their `targeting` and `attacks` (units get
            // theirs from UnitSpawned)
            BodyEvents.EntityBuilt += (e, go) =>
            {
                if (e?.Def == null || e.Kind == "unit" || go == null || (e.Def["targeting"] == null && e.Def["attacks"] == null) || !Live()) return;
                var parts = new JObject();
                foreach (var k in new[] { "targeting", "attacks" }) if (e.Def[k] != null) parts[k] = e.Def[k].DeepClone();
                ApplyComponents(e, go, parts);
            };
            Teams.Convert = (e, go, team) => SteerTeams.Convert(e, go, team);
            SteerActions.Register();
            LogicSaveState.Register("steering", SteerSave.Capture, SteerSave.Restore);
            LogicSaveState.Register("leaps", Leaps.Capture, Leaps.Restore);
            LogicWorld.Ending += _ => Leaps.Clear();
            DevCommands.Register("logic-steer", "logic-steer apply <role> <json> | state <role> | units | leaps   steering (L2): apply a unit template's targeting/movement/attacks to live units, inspect", SteerDev.Run);
        }

        // ------------------------------------------------------------------ registry

        /// <summary>True when a session is running; drops the previous session's state on a new world.</summary>
        internal static bool Live()
        {
            var w = LogicWorld.Current;
            if (w == null) return false;
            if (w != owner)
            {
                owner = w;
                states.Clear();
                suppressed.Clear();
                lastSeek.Clear();
                Deaths.Clear();
                SteerLog.Reset();
            }
            return true;
        }

        internal static SteerState Get(GameObject go)
        {
            if (go == null || states.Count == 0 || !Live()) return null;
            return states.TryGetValue(go.GetInstanceID(), out var st) ? st : null;
        }

        internal static SteerState Get(Component c) => c == null ? null : Get(c.gameObject);

        /// <summary>An attack's state: its own object's, else its unit's or building's (a tower's attack sits on a child).</summary>
        internal static SteerState ForAttack(AutoAttack a)
        {
            if (a == null || states.Count == 0 || !Live()) return null;
            // The state may sit on any ancestor: the unit or tower object, or an attached build slot's root (attach
            // registers the slot, whose tower and AutoAttack are children of it). Not past a unit of its own: a
            // barracks' squad lives under its slot and keeps the game's targeting, not the slot's.
            for (var t = a.transform; t != null; t = t.parent)
                if (states.TryGetValue(t.gameObject.GetInstanceID(), out var st) && st.Go == t.gameObject)
                    return t == a.transform || LogicGame.BelongsTo(a.gameObject, t, st.Entity) ? st : null;
            return null;
        }

        /// <summary>The state for an entity's object, made on first use (null for an entity without a game object).</summary>
        internal static SteerState For(LogicEntity e, GameObject go = null)
        {
            if (!Live()) return null;
            go ??= e.Go();
            if (go == null) return null;
            int key = go.GetInstanceID();
            if (states.TryGetValue(key, out var st) && st.Go == go) return st;
            st = new SteerState
            {
                Entity = e ?? LogicGame.EntityOf(go),
                Go = go,
                Enemy = go.GetComponent<PathfindMovementEnemy>(),
                Player = go.GetComponent<PathfindMovementPlayerunit>(),
            };
            states[key] = st;
            return st;
        }

        internal static void Forget(GameObject go)
        {
            if (go != null) states.Remove(go.GetInstanceID());
        }

        internal static IEnumerable<SteerState> States => states.Values;

        internal static bool Suppress(AutoAttack a) => a != null && suppressed.Add(a.GetInstanceID());
        internal static void Unsuppress(AutoAttack a) { if (a != null) suppressed.Remove(a.GetInstanceID()); }

        // ------------------------------------------------------------------ `.target` and targetChanged

        /// <summary>`.target`: what the entity is attacking (a Builder attack's last target) or walking to.</summary>
        internal static LogicEntity TargetOf(LogicEntity e)
        {
            var go = e?.Go();
            if (go == null) return null;
            foreach (var a in go.GetComponents<BuilderAttack>())
                if (a.LastTarget != null && a.LastTarget.Alive) return a.LastTarget;
            TaggedObject t = go.GetComponent<PathfindMovementEnemy>() is { } en ? SteerMovement.E_seekObj(en)
                : go.GetComponent<PathfindMovementPlayerunit>() is { } pu ? SteerMovement.P_seekObj(pu) : null;
            // A tower (or any building with the game's tower attack) has no mover: what its attack last aimed at.
            if (t == null && go.GetComponent<PathfindMovement>() == null && StatWriter.Of(go) is { } parts)
                foreach (var a in parts.Attacks)
                    if (a is AutoAttackTower tower && tower.isActiveAndEnabled)
                        foreach (var x in towerTargets(tower))
                            if (x != null && x.Hp != null && x.Hp.HpValue > 0) { t = x; break; }
            return t != null ? LogicGame.EntityOf(t.gameObject) : null;
        }

        private static readonly AccessTools.FieldRef<AutoAttackTower, List<TaggedObject>> towerTargets = AccessTools.FieldRefAccess<AutoAttackTower, List<TaggedObject>>("attackTargets");

        private static readonly Dictionary<int, TaggedObject> lastSeek = [];

        /// <summary>Raise `targetChanged` when a unit's move target changes (only while some rule listens).</summary>
        internal static void SeekChanged(Component mover, TaggedObject now)
        {
            var w = LogicWorld.Current;
            if (w == null || !(w.HasListeners("targetChanged") || w.HasOfListeners("targetChanged"))) return;
            int key = mover.gameObject.GetInstanceID();
            lastSeek.TryGetValue(key, out var before);
            if (before == now) return;
            lastSeek[key] = now;
            if (now == null) return;
            var e = LogicGame.EntityOf(mover.gameObject);
            if (e != null) LogicEvents.Raise("targetChanged", e, LogicGame.EntityOf(now.gameObject));
        }

        // ------------------------------------------------------------------ templates

        /// <summary>Apply a template's `targeting`, `movement` and `attacks` to a freshly spawned unit.</summary>
        internal static void OnUnitSpawned(LogicEntity e, GameObject go)
        {
            if (e == null || go == null || !Live()) return;
            if (e.Def != null) ApplyComponents(e, go, e.Def);
            // a neutral unit keeps its side's brain, whose priorities would still walk it to the player: it targets
            // nothing until its template or a rule says what
            if (e.Team == "neutral" && go.GetComponent<PathfindMovement>() != null)
            {
                var st = For(e, go);
                if (st != null) st.Targeting ??= new TargetingState { Base = [] };
            }
        }

        internal static void ApplyComponents(LogicEntity e, GameObject go, JObject def)
        {
            var targeting = def["targeting"];
            var movement = def["movement"] as JObject;
            var attacks = def["attacks"] as JArray;
            if (targeting == null && movement == null && attacks == null) return;
            var st = For(e, go);
            if (st == null) return;
            string id = e.Template ?? e.Id;
            try
            {
                if (targeting != null && targeting.Type != JTokenType.Null)
                {
                    st.Targeting ??= new TargetingState();
                    st.Targeting.Base = TargetRule.ParseList(targeting);
                }
            }
            catch (LogicError ex) { SteerLog.Once($"{id} targeting", $"{id}.targeting: {ex.Message}"); }
            if (movement != null)
            {
                st.MovementBase = movement;
                st.MovementChanged();
                _ = st.Move;
                SteerMovement.ApplyBase(st);
            }
            if (attacks != null) BuilderAttack.AddAll(e, go, attacks, id);
        }

        /// <summary>Remove an entity without a death event, effects or drops (path end `then: destroy`, replace).</summary>
        internal static void DestroySilently(LogicEntity e, GameObject go)
        {
            go ??= e?.Go();
            if (e != null && LogicServices.Factory != null && e.Spawned)
            {
                try { LogicServices.Factory.Despawn(e, effects: false, drops: false); return; }
                catch (Exception ex) { Log.For<LogicSteeringManager>().Warn($"despawn {e.Id}: {ex.Message}"); }
            }
            if (go == null) return;
            Forget(go);
            if (e != null) LogicWorld.Current?.Forget(e);
            var be = go.GetComponent<BuilderEntity>();
            if (be != null) be.Entity = null;
            UnityEngine.Object.Destroy(go);
        }

        // ------------------------------------------------------------------ per frame

        private static readonly List<(Hp hp, float frac, int frame)> pendingHp = [];

        /// <summary>Set a unit's hp fraction now and again after its Start (a new unit's Hp.Start revives it to full).</summary>
        internal static void SetHpFraction(Hp hp, float frac)
        {
            frac = Mathf.Clamp(frac, 0.01f, 1f);
            hp.HpPercentage = frac;
            pendingHp.Add((hp, frac, Time.frameCount + 2));
        }

        public override void Update()
        {
            if (!Live()) return;
            for (int i = pendingHp.Count - 1; i >= 0; i--)
            {
                var (hp, frac, frame) = pendingHp[i];
                if (hp == null) { pendingHp.RemoveAt(i); continue; }
                if (Time.frameCount < frame) continue;
                if (!hp.KnockedOut) hp.HpPercentage = frac;
                pendingHp.RemoveAt(i);
            }
            float dt = Time.deltaTime;
            if (dt <= 0) return;
            if (Leaps.Any) Leaps.Tick(dt);
            if (Drifts.Any) ApplyDrifts(dt);
            pollTimer += dt;
            if (pollTimer < 0.1f) return;
            pollTimer = 0;
            double now = LogicWorld.Current.Time;
            List<int> dead = null;
            foreach (var kv in states)
            {
                var st = kv.Value;
                if (st.Go == null) { (dead ??= []).Add(kv.Key); continue; }
                if (st.HasMovement && (st.Enemy != null || st.Player != null)) SteerMovement.Poll(st, now);
            }
            if (dead != null) foreach (var k in dead) states.Remove(k);
        }

        private static readonly List<LogicEntity> drifting = [];

        /// <summary>Drifts move units (flyers included, not buildings); Bodies moves projectiles.</summary>
        private static void ApplyDrifts(float dt)
        {
            drifting.Clear();
            drifting.AddRange(Drifts.Drifting);
            foreach (var e in drifting)
            {
                if (e == null || e.Kind is not ("unit" or "king")) continue;
                var go = e.Go();
                if (go == null || !e.Alive) continue;
                var v = Drifts.Velocity(e);
                if (v.sqrMagnitude < 1e-6f) continue;
                if (StatusFlags.Has(go, "rooted") || Leaps.Flying(go)) continue;
                var step = new Vector3(v.x, 0, v.z) * dt;
                var pm = go.GetComponent<PathfindMovement>();
                if (pm is PathfindMovementEnemy en) go.transform.position = SnapNear(go.transform.position + step, en.GetNearestGroundPosition(go.transform.position + step), en);
                else if (pm is PathfindMovementPlayerunit pu) go.transform.position = SnapNear(go.transform.position + step, pu.GetNearestGroundPosition(go.transform.position + step), pu);
                else if (go.GetComponent<CharacterController>() is { } cc && cc.enabled) cc.Move(step);
                else go.transform.position += step;
            }
        }

        private static Vector3 SnapNear(Vector3 want, Vector3 nav, Component c)
        {
            bool flyer = c.GetComponent<TaggedObject>()?.Tags.Contains(TagManager.ETag.Flying) ?? false;
            return flyer ? new Vector3(nav.x, want.y, nav.z) : nav;
        }

        // ------------------------------------------------------------------ patches: attack targets

        private static readonly List<TaggedObject> picks = [];

        /// <summary>A parameterless method declared on the type itself (an override), or null; quiet when absent.</summary>
        private static MethodInfo Declared(Type t, string name) =>
            t.GetMethod(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);

        internal static float AttackRange(AutoAttack a)
        {
            float r = 0;
            foreach (var p in a.targetPriorities) if (p != null && p.range > r) r = p.range;
            return r;
        }

        [HarmonyPatch]
        private static class AutoAttackTarget
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(AutoAttack), nameof(AutoAttack.FindAutoAttackTarget), Type.EmptyTypes);
                foreach (var t in typeof(AutoAttack).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AutoAttack))))
                    if (Declared(t, nameof(AutoAttack.FindAutoAttackTarget)) is { } m) yield return m;
            }

            private static bool Prefix(AutoAttack __instance, ref TaggedObject __result)
            {
                if (states.Count == 0) return true;
                var st = ForAttack(__instance);
                if (st?.Targeting == null) return true;
                if (!TargetChooser.Choose(st, __instance.transform.position, AttackRange(__instance), 0, 1, picks)) return true;
                __result = picks.Count > 0 ? picks[0] : null;
                return false;
            }
        }

        [HarmonyPatch(typeof(AutoAttackTower), nameof(AutoAttackTower.FindAutoAttackTargets))]
        private static class TowerTargets
        {
            private static readonly AccessTools.FieldRef<AutoAttackTower, List<TaggedObject>> targets = AccessTools.FieldRefAccess<AutoAttackTower, List<TaggedObject>>("attackTargets");

            private static bool Prefix(AutoAttackTower __instance)
            {
                if (states.Count == 0) return true;
                var st = ForAttack(__instance);
                if (st?.Targeting == null) return true;
                if (!TargetChooser.Choose(st, __instance.transform.position, AttackRange(__instance), 0, Mathf.Max(1, __instance.simultaneousProjectiles), picks)) return true;
                var list = targets(__instance);
                list.Clear();
                list.AddRange(picks);
                return false;
            }
        }

        [HarmonyPatch]
        private static class MultiTargets
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(AutoAttackTwoTargets), "FindAutoAttackTargets");
                yield return AccessTools.Method(typeof(AutoAttackLowestInRangeMulti), "FindAutoAttackTargets");
            }

            private static bool Prefix(AutoAttack __instance, TaggedObject[] outAttacks)
            {
                if (states.Count == 0) return true;
                var st = ForAttack(__instance);
                if (st?.Targeting == null) return true;
                if (!TargetChooser.Choose(st, __instance.transform.position, AttackRange(__instance), 0, outAttacks.Length, picks)) return true;
                for (int i = 0; i < outAttacks.Length; i++) outAttacks[i] = i < picks.Count ? picks[i] : null;
                return false;
            }
        }

        /// <summary>A unit's vanilla attacks stay off while a Builder attack with `replace` stands in for them.</summary>
        [HarmonyPatch]
        private static class ReplacedAttacks
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(AutoAttack), nameof(AutoAttack.Update));
                foreach (var t in typeof(AutoAttack).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(AutoAttack))))
                    if (Declared(t, nameof(AutoAttack.Update)) is { } m) yield return m;
            }

            private static bool Prefix(AutoAttack __instance) => (suppressed.Count == 0 || !suppressed.Contains(__instance.GetInstanceID())) && !Leaps.Held(__instance);
        }

        // ------------------------------------------------------------------ patches: movement

        [HarmonyPatch(typeof(PathfindMovementEnemy), "FindMoveToTarget")]
        private static class EnemyDestination
        {
            private static bool Prefix(PathfindMovementEnemy __instance, ref Vector3 __result)
            {
                if (states.Count == 0) return true;
                var st = Get(__instance);
                if (st == null) return true;
                st.Overriding = false;
                if (!SteerMovement.Destination(st, false, out var dest, out var target, out bool home)) return true;
                st.Overriding = true;
                SteerMovement.E_walkingHome(__instance) = home;
                SteerMovement.E_seekObj(__instance) = target;
                SteerMovement.E_prio(__instance) = null;
                // live-track a moving target (the game does this for the king only)
                SteerMovement.E_chasing(__instance) = target != null && (target.GetComponent<PathfindMovement>() != null || target.Tags.Contains(TagManager.ETag.Player));
                __result = dest;
                return false;
            }

            private static void Postfix(PathfindMovementEnemy __instance, ref Vector3 __result)
            {
                if (LogicWorld.Current != null) SeekChanged(__instance, SteerMovement.E_seekObj(__instance));
                if (states.Count == 0) return;
                var st = Get(__instance);
                if (st == null || st.Overriding || !SteerMovement.E_walkingHome(__instance)) return;
                if (SteerMovement.Wander(st, __instance.transform.position, LogicWorld.Current.Time, out var w)) __result = w;
            }
        }

        [HarmonyPatch(typeof(PathfindMovementPlayerunit), "FindMoveToTarget")]
        private static class PlayerDestination
        {
            private static bool Prefix(PathfindMovementPlayerunit __instance, ref Vector3 __result)
            {
                if (states.Count == 0) return true;
                var st = Get(__instance);
                if (st == null) return true;
                st.Overriding = false;
                if (__instance.FollowingPlayer && st.MoveTo == null) return true;
                if (!SteerMovement.Destination(st, true, out var dest, out _, out bool home)) return true;
                st.Overriding = true;
                SteerMovement.P_walkingHome(__instance) = home;
                SteerMovement.P_seekObj(__instance) = null;
                SteerMovement.P_prio(__instance) = null;
                __result = dest;
                return false;
            }

            private static void Postfix(PathfindMovementPlayerunit __instance, ref Vector3 __result)
            {
                if (LogicWorld.Current != null) SeekChanged(__instance, SteerMovement.P_seekObj(__instance));
                if (states.Count == 0) return;
                var st = Get(__instance);
                if (st == null || st.Overriding || __instance.FollowingPlayer || !__instance.HasReachedHomePositionAlready || !SteerMovement.P_walkingHome(__instance)) return;
                if (SteerMovement.Wander(st, __instance.transform.position, LogicWorld.Current.Time, out var w)) __result = w;
            }
        }

        [HarmonyPatch(typeof(PathfindMovementPlayerunit), nameof(PathfindMovementPlayerunit.FindTargetPosition))]
        private static class PlayerTarget
        {
            private static bool Prefix(PathfindMovementPlayerunit __instance, ref (Vector3, bool) __result)
            {
                if (states.Count == 0) return true;
                var st = Get(__instance);
                if (st?.Targeting == null) return true;
                var pos = __instance.transform.position;
                // holding position: only what comes within the game's small hold radius of home
                float range = __instance.HoldPosition ? 7f + SteerMovement.Flat(pos, __instance.HomePosition) : float.PositiveInfinity;
                if (!TargetChooser.Choose(st, pos, range, 0, 1, picks)) return true;
                if (picks.Count == 0) { SteerMovement.P_seekObj(__instance) = null; __result = (Vector3.negativeInfinity, false); return false; }
                SteerMovement.P_seekObj(__instance) = picks[0];
                __result = (SteerMovement.ClosestPoint(picks[0], pos), true);
                return false;
            }
        }

        [HarmonyPatch]
        private static class MovementUpdate
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(PathfindMovementEnemy), "Update");
                yield return AccessTools.Method(typeof(PathfindMovementPlayerunit), "Update");
            }

            private static bool Prefix(PathfindMovement __instance, out float __state)
            {
                __state = -1;
                if (LogicWorld.Current == null) return true;
                var go = __instance.gameObject;
                if (Leaps.Flying(go)) return false;
                if (StatusFlags.Has(go, "rooted") || StatusFlags.Has(go, "stunned")) return false;
                if (states.Count == 0) return true;
                var st = Get(__instance);
                if (st == null) return true;
                SteerMovement.ApplyBase(st);
                var en = st.Enemy;
                var pu = st.Player;

                // a target the game live-tracks may have been destroyed: pick again instead of reading it
                if (en != null && SteerMovement.E_chasing(en) && SteerMovement.E_seekObj(en) is { } so && !so)
                {
                    SteerMovement.E_chasing(en) = false;
                    SteerMovement.E_seekObj(en) = null;
                    SteerMovement.E_repath(en) = 0;
                }
                // reached a moveTo point or path waypoint: pick the next one now, not at the game's next repath
                var pos = go.transform.position;
                if (st.MoveTo != null && SteerMovement.Flat(pos, st.MoveTo.Point) <= 1.5f) SteerMovement.Repath(st);
                else if (st.PathPoints != null && !st.PathDone && st.PathIndex < st.PathPoints.Count && SteerMovement.Flat(pos, st.PathPoints[st.PathIndex]) <= 1.5f) SteerMovement.Repath(st);

                float baseSpeed = en != null ? en.movementSpeed : pu.movementSpeed;
                // a moveTo speed still feels slows and haste (the stat factor), like the game's own speed field
                float? orderSpeed = st.MoveTo?.Speed * (float)StatsService.Instance.Factor(st.Entity, "moveSpeed");
                // follow: keep the path on the leader's moving slot, and hurry when left behind
                if (orderSpeed == null && st.FollowDest is Vector3 fd && st.FollowLeader is { } leader && leader.Alive)
                {
                    var slot = SteerMovement.FollowSlot(st, leader, pos);
                    if (SteerMovement.Flat(slot, fd) > 0.4f) SteerMovement.Repath(st);
                    // The path's end rides on the moving slot every frame (as the game's own chase does), so it doesn't
                    // stop at where the slot was when the path was asked for.
                    var path = en != null ? SteerMovement.E_path(en) : SteerMovement.P_path(pu);
                    if (path != null && path.Count > 0 && SteerMovement.Flat(path[path.Count - 1], slot) < 1.5f) path[path.Count - 1] = slot;
                    // Hurry as soon as it's a little behind its slot (not a whole spacing behind: that let a walking trail
                    // stretch to twice its spacing, since at the leader's own speed it never closes the gap).
                    if (SteerMovement.Flat(pos, slot) > SteerMovement.FollowTolerance(st.Move)) orderSpeed = baseSpeed * Mathf.Max(1f, st.Move.CatchUp);
                }
                float speed = orderSpeed ?? baseSpeed;
                if (st.Move.Mode == "direct")
                {
                    if (en != null && en.IsSlowed) speed *= SteerMovement.E_speedSlowed(en);
                    var rvo = en != null ? en.RVO : SteerMovement.P_rvo(pu);
                    float keep = en != null ? en.keepDistanceOf : pu.keepDistanceOf;
                    if (en != null && SteerMovement.E_slowedFor(en) > 0) SteerMovement.E_slowedFor(en) -= Time.deltaTime;
                    SteerMovement.DirectUpdate(st, speed, keep, rvo, Time.deltaTime);
                    return false;
                }
                if (orderSpeed is float s)
                {
                    __state = baseSpeed;
                    if (en != null) en.movementSpeed = s; else pu.movementSpeed = s;
                }
                return true;
            }

            private static void Postfix(PathfindMovement __instance, float __state)
            {
                if (__state < 0) return;
                if (__instance is PathfindMovementEnemy en) en.movementSpeed = __state;
                else if (__instance is PathfindMovementPlayerunit pu) pu.movementSpeed = __state;
            }
        }

        // ------------------------------------------------------------------ patches: leaps

        /// <summary>The game's knockback and jumps would fight a leap over the unit's position.</summary>
        [HarmonyPatch]
        private static class LeapOwnsPosition
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(KnockbackBehavior), nameof(KnockbackBehavior.ApplyKnockback));
                yield return AccessTools.Method(typeof(JumpBehaviour), "Update");
                yield return AccessTools.Method(typeof(UnitDashJumpEnemy), "Update");
                yield return AccessTools.Method(typeof(UnitDashJump), "Update");
            }

            private static bool Prefix(MonoBehaviour __instance) => !Leaps.Flying(__instance.gameObject);
        }

        /// <summary>A leaping king isn't steered: he faces and moves the way he flies.</summary>
        [HarmonyPatch(typeof(PlayerMovement), nameof(PlayerMovement.MoveScript))]
        private static class KingLeap
        {
            private static bool Prefix(PlayerMovement __instance)
            {
                if (Leaps.KingVelocity is not { } v) return true;
                Leaps.kingVelocity(__instance) = v;
                Leaps.kingFall(__instance) = 0f;
                return false;
            }
        }

        /// <summary>Where units die (a dead target can still be converted after its object is gone).</summary>
        [HarmonyPatch(typeof(Hp), nameof(Hp.TakeDamage))]
        private static class RecordDeaths
        {
            private static void Prefix(Hp __instance, out bool __state) => __state = LogicWorld.Current != null && __instance.HpValue > 0;

            private static void Postfix(Hp __instance, bool __state)
            {
                if (!__state || __instance.HpValue > 0 || __instance.GetComponent<PathfindMovement>() == null) return;
                var e = LogicGame.EntityOf(__instance.gameObject);
                if (e == null) return;
                if (Deaths.Count > 512) Deaths.Clear();
                Deaths[e] = (__instance.transform.position, __instance.transform.rotation);
            }
        }
    }
}
