using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

/*
    Reads the Builder's catalogues out of the player's own game files: every map with its colour scheme, every scenery
    mesh the maps place (with its materials and how it stands), and every building the game keeps as a Resources prefab.
    Nothing here knows a map, mesh or DLC by name, so a game update or a later DLC needs no new code; GameContent adds
    which DLC each entry needs.

    A map is a scene of the build that isn't a menu ("_...") or a variant of another ("Nordfels Bow Micro"). Scenery is
    a mesh object outside build slots, units, traps and spawners, without a collider, on a non-UI/FX layer, 0.4-40 m
    across: the game marks nearly all of it for merging (StaticMeshFusionSource); anything else counts only when no
    script of the game's drives it.

    A scan reads about 400 MB and takes a few seconds, so it runs off the main thread and its result is cached as JSON
    until the game's files change (Key). Pure C# so it's unit-testable against an installed game.
*/
namespace PalaceMod.Builder.Library
{
    internal sealed class ScannedMap
    {
        [JsonProperty("scene")] public string Scene = null;
        /// <summary>Where the map's Colorscheme asset is; null if it has none.</summary>
        [JsonProperty("scheme")] public SchemeRef Scheme = null;
    }

    internal sealed class ScannedBuilding
    {
        /// <summary>The prefab's Resources path.</summary>
        [JsonProperty("path")] public string Path = null;
        /// <summary>BuildSlot.buildingName ("House"); several prefabs share one.</summary>
        [JsonProperty("name")] public string Name = null;
    }

    internal sealed class GameScan
    {
        /// <summary>Bump when a change here gives another result for the same game files.</summary>
        public const int ScanVersion = 3;

        [JsonProperty("key")] public string Key;
        [JsonProperty("unity")] public string Unity;
        [JsonProperty("maps")] public List<ScannedMap> Maps = [];
        /// <summary>Scene name → the DLC it's part of, for every DLC scene; from the running game, not the files.</summary>
        [JsonProperty("mapDlc")] public Dictionary<string, string> MapDlc = [];
        [JsonProperty("meshes")] public List<SceneryEntry> Meshes = [];
        [JsonProperty("buildings")] public List<ScannedBuilding> Buildings = [];
        /// <summary>Shader object ("file:id") → names of materials that use it and no other shader: a loaded one of them
        /// is how a material from another map finds its shader.</summary>
        [JsonProperty("shaders")] public Dictionary<string, List<string>> Shaders = [];

        private const int GameObjectClass = 1, TransformClass = 4, MeshRendererClass = 23, MeshFilterClass = 33, MonoScriptClass = 115,
            BuildSettingsClass = 141, ResourceManagerClass = 147, RectTransformClass = 224;

        /// <summary>UI, FX, unit and helper layers (the same as LayoutScene.Props).</summary>
        private const int WaterLayer = 4, GroundLayer = 6, ObstacleLayer = 7;
        private static readonly HashSet<int> NonPropLayers = [4, 5, 6, 10, 11, 12, 13, 18, 21, 24, 29, 31];

        /// <summary>What an object under one of these is part of isn't scenery. Matched as the start of the class name:
        /// the DLC extends several of them ("BuildSlotExt", "HpPlayerUnitExt").</summary>
        private static readonly string[] Blocking = ["BuildSlot", "Hp", "EnemySpawner", "PlayerMovement", "PathfindMovement", "TrapController", "TreasuryUI"];

        /// <summary>Scripts a plain piece of scenery can have or stand under: rendering, pathfinding and moving decor.</summary>
        private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
        {
            "StaticMeshFusionSource", "GPUInstanced", "RecastNavmeshModifier", "ScreenMarkerIcon", "DestroyOrDisableOnEnable",
            "ElevatorAnimatorHandler", "LavaRiverController", "LavaRiverScrollFX", "SaveLoadEntity",
        };

        private const string FusionSource = "StaticMeshFusionSource";

        // ---- The cache key -----------------------------------------------------------------------------------------

        /// <summary>Changes whenever the game's files or this scanner do: every scene and asset file's name, size and
        /// time, and which maps are a DLC's.</summary>
        public static string KeyOf(string dataFolder, IReadOnlyDictionary<string, string> mapDlc)
        {
            var files = new DirectoryInfo(dataFolder).GetFiles()
                .Where(f => f.Name.StartsWith("level", StringComparison.Ordinal) || f.Name.StartsWith("globalgamemanagers", StringComparison.Ordinal) || f.Name.EndsWith(".assets", StringComparison.Ordinal))
                .OrderBy(f => f.Name, StringComparer.Ordinal);
            ulong h = Fnv.Start;
            foreach (var f in files) h = Fnv.Add(h, $"{f.Name}|{f.Length}|{f.LastWriteTimeUtc.Ticks}\n");
            foreach (var kv in mapDlc.OrderBy(kv => kv.Key, StringComparer.Ordinal)) h = Fnv.Add(h, $"{kv.Key}|{kv.Value}\n");
            return $"{ScanVersion}-{h:x16}";
        }

        // ---- The scan ----------------------------------------------------------------------------------------------

        public static GameScan Run(string dataFolder, IReadOnlyDictionary<string, string> mapDlc, Action<string> warn = null)
        {
            using var scanner = new Scanner(dataFolder, mapDlc, warn ?? (_ => { }));
            return scanner.Run();
        }

        /// <summary>The build's maps in build order, from its scene list.</summary>
        internal static List<(string scene, int level)> MapsOf(IReadOnlyList<string> scenes)
        {
            var names = scenes.Select(s => Path.GetFileNameWithoutExtension(s)).ToList();
            var maps = names.Select((n, i) => (n, i)).Where(x => !string.IsNullOrEmpty(x.n) && x.n[0] != '_');
            return maps.Where(x => !names.Any(o => o.Length > 0 && x.n.StartsWith(o + " ", StringComparison.Ordinal))).ToList();
        }

        private sealed class Scanner : IDisposable
        {
            private readonly string folder;
            private readonly IReadOnlyDictionary<string, string> mapDlc;
            private readonly Action<string> warn;
            private readonly Dictionary<string, AssetFileReader> files = new(StringComparer.Ordinal);
            private readonly Dictionary<(string, long), string> classNames = [];
            private readonly Dictionary<(string, long), MeshInfo> meshes = [];
            private readonly Dictionary<(string, long), string> materialNames = [];
            private readonly List<MeshInfo> order = [];
            private readonly HashSet<(string, long)> baseMaterials = [];
            private byte[] shared;

            private sealed class MeshInfo
            {
                public SceneryEntry Entry;     // null: not usable as scenery
                public float[] Size;
                public bool Shown;             // some map draws it (else it's an invisible helper)
                public bool Dlc;               // every placement so far is on a DLC's map
                public readonly List<float[]> Rotations = [], Scales = [];
            }

            public Scanner(string folder, IReadOnlyDictionary<string, string> mapDlc, Action<string> warn)
            {
                this.mapDlc = mapDlc;
                this.folder = folder;
                this.warn = warn;
            }

            public void Dispose()
            {
                foreach (var f in files.Values) f?.Dispose();
            }

            private AssetFileReader File(string name)
            {
                if (name == null) return null;
                if (files.TryGetValue(name, out var f)) return f;
                string path = Path.Combine(folder, name);
                try { f = System.IO.File.Exists(path) ? new AssetFileReader(path) : null; }
                catch (InvalidDataException e) { warn($"{name}: {e.Message}"); }
                return files[name] = f;
            }

            public GameScan Run()
            {
                var managers = File("globalgamemanagers") ?? throw new FileNotFoundException("no globalgamemanagers in " + folder);
                var result = new GameScan { Key = KeyOf(folder, mapDlc), Unity = managers.UnityVersion, MapDlc = mapDlc.ToDictionary(kv => kv.Key, kv => kv.Value) };
                foreach (var (scene, level) in MapsOf(Scenes(managers)))
                {
                    try { result.Maps.Add(ScanMap(scene, "level" + level)); }
                    catch (Exception e) when (e is IOException or InvalidDataException) { warn($"{scene}: {e.Message}"); }
                }
                shared = null;
                foreach (var m in order.Where(m => m.Shown)) result.Meshes.Add(Finish(m));
                result.Buildings = ScanBuildings(managers);
                result.Shaders = ScanShaders();
                return result;
            }

            private static List<string> Scenes(AssetFileReader managers)
            {
                foreach (var o in managers.Objects)
                {
                    if (o.ClassId != BuildSettingsClass) continue;
                    managers.Open(o);
                    var list = new List<string>();
                    for (int n = managers.Count(4); n > 0; n--) list.Add(managers.AlignedString());
                    return list;
                }
                throw new InvalidDataException("the build has no scene list");
            }

            /// <summary>The class name of each of a file's MonoBehaviour types.</summary>
            private string[] ScriptsOf(AssetFileReader f) => f.Scripts.Select(s =>
            {
                string file = f.FileOf(s.file);
                if (classNames.TryGetValue((file, s.pathId), out var name)) return name;
                try
                {
                    var r = File(file);
                    if (r != null && r.ClassOf(s.pathId) == MonoScriptClass)
                    {
                        r.Open(s.pathId, MonoScriptClass, "MonoScript");
                        r.AlignedString();     // m_Name
                        r.Move(4 + 16);        // m_ExecutionOrder, m_PropertiesHash
                        name = r.AlignedString();
                    }
                }
                catch (InvalidDataException e) { warn($"script {file}:{s.pathId}: {e.Message}"); }
                return classNames[(file, s.pathId)] = name ?? "?";
            }).ToArray();

            private struct Node
            {
                public long GameObject, Father;
                public float[] Rotation, Scale;
            }

            private sealed class Thing
            {
                public int Layer;
                public bool Active;
                public long[] Components;
                public long Transform;
                public long Renderer, Filter;
                public bool Collider;
                public string[] Scripts = [];
            }

            private ScannedMap ScanMap(string scene, string file)
            {
                using var f = new AssetFileReader(Path.Combine(folder, file));
                f.LoadAll(ref shared);
                var scripts = ScriptsOf(f);
                var map = new ScannedMap { Scene = scene };
                var things = new Dictionary<long, Thing>();
                var nodes = new Dictionary<long, Node>();
                var types = new Dictionary<long, (int ClassId, int Script)>();
                foreach (var o in f.Objects)
                {
                    types[o.PathId] = (o.ClassId, o.Script);
                    if (o.ClassId == GameObjectClass)
                    {
                        f.Open(o);
                        var t = new Thing { Components = new long[f.Count(12)] };
                        for (int i = 0; i < t.Components.Length; i++) { f.I32(); t.Components[i] = f.I64(); }
                        t.Layer = (int)f.U32();
                        f.AlignedString();     // m_Name
                        f.Move(2);             // m_Tag
                        t.Active = f.U8() != 0;
                        things[o.PathId] = t;
                    }
                    else if (o.ClassId is TransformClass or RectTransformClass)
                    {
                        f.Open(o);
                        f.I32();
                        var n = new Node { GameObject = f.I64(), Rotation = [f.F32(), f.F32(), f.F32(), f.F32()] };
                        f.Move(12);            // m_LocalPosition
                        n.Scale = [f.F32(), f.F32(), f.F32()];
                        f.Move(f.Count(12) * 12);
                        f.I32();
                        n.Father = f.I64();
                        nodes[o.PathId] = n;
                    }
                    else if (o.ClassId == AssetFileReader.MonoBehaviourClassId && map.Scheme == null && o.Script >= 0 && scripts[o.Script] == "ColorAndLightManager")
                        map.Scheme = SchemeOf(f, o);
                }
                foreach (var t in things.Values)
                {
                    List<string> own = null;
                    foreach (long c in t.Components)
                    {
                        if (!types.TryGetValue(c, out var type)) continue;
                        switch (type.ClassId)
                        {
                            case TransformClass or RectTransformClass: t.Transform = c; break;
                            case MeshRendererClass: t.Renderer = c; break;
                            case MeshFilterClass: t.Filter = c; break;
                            // BoxCollider, MeshCollider, SphereCollider, CapsuleCollider, TerrainCollider, CharacterController
                            case 65 or 64 or 135 or 136 or 154 or 143: t.Collider = true; break;
                            case AssetFileReader.MonoBehaviourClassId: (own ??= []).Add(type.Script >= 0 ? scripts[type.Script] : "?"); break;
                        }
                    }
                    if (own != null) t.Scripts = own.ToArray();
                }
                Look(f, map, things, nodes);
                // File order, so the typical pose (Finish) comes out the same on every machine.
                foreach (var o in f.Objects)
                {
                    if (o.ClassId != MeshFilterClass) continue;
                    f.Open(o);
                    f.I32();
                    long go = f.I64();
                    int meshFile = f.I32();
                    long meshId = f.I64();
                    if (meshId == 0 || !things.TryGetValue(go, out var t) || t.Filter != o.PathId || t.Renderer == 0 || t.Collider || NonPropLayers.Contains(t.Layer)) continue;
                    string from = f.FileOf(meshFile);
                    // The engine's own cubes and spheres are in a file that isn't an asset file of the game's.
                    if (from == null || meshFile == 0 || !IsScenery(t, things, nodes)) continue;
                    var info = Mesh(from, meshId);
                    if (info.Entry == null) continue;
                    var (rotation, scale) = World(t.Transform, nodes);
                    float size = 0f;
                    for (int i = 0; i < 3; i++) size = Math.Max(size, info.Size[i] * Math.Abs(scale[i]));
                    if (size < 0.4f || size > 40f) continue;
                    bool shown = Renderer(f, t.Renderer, out var materials);
                    if (materials.Count == 0) continue;
                    info.Shown |= shown;
                    if (info.Entry.Maps.Count == 0)
                    {
                        order.Add(info);
                        info.Entry.MaterialRefs = materials;
                        info.Entry.Materials = materials.Select(MaterialName).ToList();
                    }
                    // How the base maps place it wins: a DLC's maps don't change how a base level's scenery stands.
                    bool dlc = mapDlc.ContainsKey(scene);
                    if (info.Dlc && !dlc) { info.Rotations.Clear(); info.Scales.Clear(); }
                    if (info.Rotations.Count == 0) info.Dlc = dlc;
                    if (info.Dlc == dlc) { info.Rotations.Add(rotation); info.Scales.Add(scale); }
                    info.Entry.Maps[scene] = info.Entry.Maps.TryGetValue(scene, out int n) ? n + 1 : 1;
                }
                return map;
            }

            /// <summary>Which materials the map's landscape is drawn with (MapLook), for a DLC's maps.</summary>
            private void Look(AssetFileReader f, ScannedMap map, Dictionary<long, Thing> things, Dictionary<long, Node> nodes)
            {
                bool dlc = mapDlc.ContainsKey(map.Scene);
                var drawn = new Dictionary<(string, long), MapLook.Drawn>();
                foreach (var t in things.Values)
                {
                    if (t.Renderer == 0 || t.Filter == 0) continue;
                    if (!Renderer(f, t.Renderer, out var materials)) continue;
                    if (!dlc)
                    {
                        foreach (var m in materials) baseMaterials.Add((m.File, m.PathId));
                        continue;
                    }
                    f.Open(t.Filter, MeshFilterClass, "MeshFilter");
                    f.Move(12);
                    string from = f.FileOf(f.I32());
                    long meshId = f.I64();
                    double area = 0;
                    if (from != null && meshId != 0)
                    {
                        float[] size = Mesh(from, meshId).Size ?? [1f, 1f, 1f];   // the engine's own cube
                        var (q, scale) = World(t.Transform, nodes);
                        area = Footprint(size, q, scale);
                    }
                    foreach (var m in materials)
                    {
                        if (!drawn.TryGetValue((m.File, m.PathId), out var d))
                        {
                            if (MaterialName(m) is not { } name) continue;
                            drawn[(m.File, m.PathId)] = d = new MapLook.Drawn { At = m, Name = name, Shared = baseMaterials.Contains((m.File, m.PathId)) };
                        }
                        double part = area / materials.Count;
                        switch (t.Layer)
                        {
                            case GroundLayer: d.Ground += part; break;
                            case ObstacleLayer: d.Obstacle += part; break;
                            case WaterLayer: d.Water += part; break;
                            default: d.Other += part; break;
                        }
                    }
                }
                if (dlc && map.Scheme != null) map.Scheme.Look = MapLook.Of(map.Scene, drawn.Values.ToList());
            }

            /// <summary>How much of the map a box covers seen from above.</summary>
            private static double Footprint(float[] size, float[] q, float[] scale)
            {
                double x = q[0], y = q[1], z = q[2], w = q[3];
                double a = Math.Abs(size[0] * scale[0]), b = Math.Abs(size[1] * scale[1]), c = Math.Abs(size[2] * scale[2]);
                double wide = Math.Abs(1 - 2 * (y * y + z * z)) * a + Math.Abs(2 * (x * y - w * z)) * b + Math.Abs(2 * (x * z + w * y)) * c;
                double deep = Math.Abs(2 * (x * z - w * y)) * a + Math.Abs(2 * (y * z + w * x)) * b + Math.Abs(1 - 2 * (x * x + y * y)) * c;
                return wide * deep;
            }

            private static bool IsScenery(Thing t, Dictionary<long, Thing> things, Dictionary<long, Node> nodes)
            {
                bool fused = Array.IndexOf(t.Scripts, FusionSource) >= 0, harmless = true;
                for (long at = t.Transform; at != 0 && nodes.TryGetValue(at, out var n); at = n.Father)
                {
                    if (!things.TryGetValue(n.GameObject, out var up)) continue;
                    foreach (var s in up.Scripts)
                    {
                        foreach (var b in Blocking) if (s.StartsWith(b, StringComparison.Ordinal)) return false;
                        // A mesh drawn in batches inside an obstacle is a piece of a figure (a statue's hands, its axe).
                        harmless &= Harmless.Contains(s) || (s == "NavmeshCut" && Array.IndexOf(t.Scripts, "GPUInstanced") < 0);
                    }
                }
                return fused || harmless;
            }

            private static (float[] rotation, float[] scale) World(long at, Dictionary<long, Node> nodes)
            {
                float[] rot = [0f, 0f, 0f, 1f], scale = [1f, 1f, 1f];
                for (; at != 0 && nodes.TryGetValue(at, out var n); at = n.Father)
                {
                    rot = Multiply(n.Rotation, rot);
                    for (int i = 0; i < 3; i++) scale[i] *= n.Scale[i];
                }
                return (rot, scale);
            }

            /// <summary>A renderer's materials, and whether it's switched on.</summary>
            private static bool Renderer(AssetFileReader f, long id, out List<AssetRef> materials)
            {
                materials = [];
                f.Open(id, MeshRendererClass, "MeshRenderer");
                f.Move(12);
                bool on = f.U8() != 0;
                f.Move(12);                    // the other one-byte settings, up to m_SmallMeshCulling
                f.Align();
                f.Move(2);                     // m_ForceMeshLod
                f.Align();
                f.Move(4 + 4 + 4 + 2 + 2 + 16 + 16);   // LOD bias, layer mask, priority, lightmap indices and offsets
                for (int n = f.Count(12); n > 0; n--)
                {
                    string file = f.FileOf(f.I32());
                    materials.Add(new AssetRef { File = file, PathId = f.I64() });
                }
                return on;
            }

            private string MaterialName(AssetRef r)
            {
                if (r.File == null || r.PathId == 0) return null;
                if (materialNames.TryGetValue((r.File, r.PathId), out var name)) return name;
                try { if (File(r.File) is { } f && f.ClassOf(r.PathId) == AssetFileReader.MaterialClassId) name = f.ReadName(r.PathId); }
                catch (InvalidDataException) { }
                return materialNames[(r.File, r.PathId)] = name;
            }

            private MeshInfo Mesh(string file, long pathId)
            {
                if (meshes.TryGetValue((file, pathId), out var info)) return info;
                meshes[(file, pathId)] = info = new MeshInfo();
                var f = File(file);
                if (f == null) return info;
                RawMesh raw;
                try { raw = f.ReadMesh(pathId); }
                catch (InvalidDataException e)
                {
                    warn($"mesh {file}:{pathId}: {e.Message}");
                    return info;
                }
                // Merged meshes and the flat quads of effects and borders.
                if (string.IsNullOrWhiteSpace(raw.Name) || raw.Name.StartsWith("Combined", StringComparison.Ordinal) || raw.Name.StartsWith("quad", StringComparison.Ordinal)) return info;
                info.Size = [2 * raw.Extent[0], 2 * raw.Extent[1], 2 * raw.Extent[2]];
                info.Entry = new SceneryEntry { Name = raw.Name, File = file, PathId = pathId, Vertices = raw.VertexCount, Hash = Fnv.Of(raw), Size = info.Size.Select(v => Round(v, 3)).ToArray() };
                return info;
            }

            /// <summary>Works out an entry's typical pose from all its placements: the median-sized one's rotation without
            /// its heading, and its scale.</summary>
            private static SceneryEntry Finish(MeshInfo m)
            {
                static double Volume(float[] s) => Math.Abs((double)s[0] * s[1] * s[2]);
                int pick = Enumerable.Range(0, m.Scales.Count).OrderBy(i => Volume(m.Scales[i])).ElementAt(m.Scales.Count / 2);
                var rot = m.Rotations[pick];
                double half = -Yaw(rot) / 2;
                m.Entry.Upright = Multiply([0f, (float)Math.Sin(half), 0f, (float)Math.Cos(half)], rot).Select(v => Round(v, 5)).ToArray();
                m.Entry.Scale = m.Scales[pick].Select(v => Round(v, 4)).ToArray();
                m.Entry.Category = SceneryKinds.Of(m.Entry.Name, m.Entry.Materials);
                return m.Entry;
            }

            private static float Round(float v, int digits) => (float)Math.Round(v, digits);

            private static float[] Multiply(float[] a, float[] b) =>
            [
                a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1],
                a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0],
                a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3],
                a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2],
            ];

            /// <summary>The heading (radians) of a rotation's forward axis, or its right axis when forward points up or down.</summary>
            private static double Yaw(float[] q)
            {
                double x = q[0], y = q[1], z = q[2], w = q[3];
                double fx = 2 * (x * z + w * y), fz = 1 - 2 * (x * x + y * y);
                if (fx * fx + fz * fz >= 1e-6) return Math.Atan2(fx, fz);
                return Math.Atan2(-2 * (x * z - w * y), 1 - 2 * (y * y + z * z));
            }

            /// <summary>The Colorscheme a map's ColorAndLightManager names: its first two fields are the sun and the scheme.</summary>
            private SchemeRef SchemeOf(AssetFileReader f, in AssetFileReader.Obj o)
            {
                try
                {
                    f.Open(o);
                    f.SkipBehaviourHeader();
                    f.AlignedString();
                    f.Move(12);                // sunlight
                    string file = f.FileOf(f.I32());
                    long id = f.I64();
                    var target = File(file);
                    if (target == null || target.ClassOf(id) != AssetFileReader.MonoBehaviourClassId) return null;
                    target.Open(id, AssetFileReader.MonoBehaviourClassId, "Colorscheme");
                    target.SkipBehaviourHeader();
                    string name = target.AlignedString();
                    target.ReadColorscheme(id, name);   // throws when the layout isn't the one this mod knows
                    return new SchemeRef { File = file, PathId = id, Name = name };
                }
                catch (InvalidDataException e)
                {
                    warn($"{f.Name}'s colour scheme: {e.Message}");
                    return null;
                }
            }

            // ---- Buildings -----------------------------------------------------------------------------------------

            /// <summary>Every Resources prefab with a build slot in it. Most are the slot itself; some are a small scene
            /// around one (a drawbridge with its lever) or two (a tunnel).</summary>
            private List<ScannedBuilding> ScanBuildings(AssetFileReader managers)
            {
                var found = new List<(ScannedBuilding b, string root, List<string> slots)>();
                foreach (var o in managers.Objects)
                {
                    if (o.ClassId != ResourceManagerClass) continue;
                    managers.Open(o);
                    var entries = new List<(string path, string file, long id)>();
                    for (int n = managers.Count(16); n > 0; n--)
                    {
                        string path = managers.AlignedString();
                        entries.Add((path, managers.FileOf(managers.I32()), managers.I64()));
                    }
                    foreach (var g in entries.GroupBy(e => e.file))
                    {
                        var f = File(g.Key);
                        if (f == null) continue;
                        var scripts = ScriptsOf(f);
                        // Most files hold no prefab with a slot at all.
                        var slotTypes = new HashSet<int>(Enumerable.Range(0, scripts.Length).Where(i => scripts[i].StartsWith("BuildSlot", StringComparison.Ordinal)));
                        if (slotTypes.Count == 0) continue;
                        var slotIds = new HashSet<long>(f.Objects.Where(x => x.ClassId == AssetFileReader.MonoBehaviourClassId && slotTypes.Contains(x.Script)).Select(x => x.PathId));
                        foreach (var e in g)
                        {
                            if (f.ClassOf(e.id) != GameObjectClass) continue;
                            try { if (Prefab(f, e.path, e.id, slotIds) is { } p) found.Add(p); }
                            catch (InvalidDataException x) { warn($"{e.path}: {x.Message}"); }
                        }
                    }
                }
                // A slot that some prefab wraps doesn't work without what that prefab puts beside it: only the wrapper counts.
                string Folder(string path) => path.Substring(0, path.IndexOf('/') + 1);
                var wrappers = found.Where(p => p.slots.Count > 1 || p.slots[0] != p.root).ToList();
                bool Wrapped((ScannedBuilding b, string root, List<string> slots) p) => !wrappers.Contains(p) && wrappers.Any(w =>
                    Folder(w.b.Path) == Folder(p.b.Path) && w.b.Name == p.b.Name && (w.slots.Count > 1 || w.slots.Any(s => p.root.StartsWith(s, StringComparison.Ordinal))));
                return found.Where(p => !Wrapped(p)).Select(p => p.b).OrderBy(b => b.Path, StringComparer.Ordinal).ToList();
            }

            private static (ScannedBuilding, string, List<string>)? Prefab(AssetFileReader f, string path, long root, HashSet<long> slotIds)
            {
                string rootName = null, building = null;
                var slots = new List<string>();
                var todo = new Stack<long>();
                todo.Push(root);
                while (todo.Count > 0)
                {
                    f.Open(todo.Pop(), GameObjectClass, "GameObject");
                    var components = new long[f.Count(12)];
                    for (int i = 0; i < components.Length; i++) { f.I32(); components[i] = f.I64(); }
                    f.U32();
                    string name = f.AlignedString();
                    rootName ??= name;
                    bool slot = false;
                    foreach (long c in components)
                    {
                        if (!slotIds.Contains(c)) continue;
                        f.Open(c, AssetFileReader.MonoBehaviourClassId, "BuildSlot");
                        f.SkipBehaviourHeader();
                        f.AlignedString();
                        building ??= f.AlignedString();   // buildingName, the class's first field
                        slots.Add(name);
                        slot = true;
                    }
                    if (slot) continue;                   // what's inside a slot is the building
                    foreach (long c in components)
                    {
                        if (f.ClassOf(c) is not (TransformClass or RectTransformClass)) continue;
                        f.Open(c, f.ClassOf(c), "Transform");
                        f.Move(12 + 16 + 12 + 12);
                        var children = new long[f.Count(12)];
                        for (int i = 0; i < children.Length; i++) { f.I32(); children[i] = f.I64(); }
                        for (int i = children.Length - 1; i >= 0; i--)
                        {
                            f.Open(children[i], f.ClassOf(children[i]), "Transform");
                            f.I32();
                            todo.Push(f.I64());
                        }
                    }
                }
                // The bare template has no name. The castle and the walls (pieces of their gate) are the map's own.
                if (slots.Count == 0 || string.IsNullOrEmpty(building) || building is "Castle Center" or "Wall") return null;
                return (new ScannedBuilding { Path = path, Name = building }, rootName, slots);
            }

            // ---- Shaders -------------------------------------------------------------------------------------------

            private Dictionary<string, List<string>> ScanShaders()
            {
                var byName = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var f in files.Values.Where(f => f != null).ToList())
                    foreach (var o in f.Objects)
                    {
                        if (o.ClassId != AssetFileReader.MaterialClassId) continue;
                        try
                        {
                            f.Open(o);
                            string name = f.AlignedString(), key = $"{f.FileOf(f.I32())}:{f.I64()}";
                            if (!byName.TryGetValue(name, out var set)) byName[name] = set = [];
                            set.Add(key);
                        }
                        catch (InvalidDataException) { }
                    }
                return byName.Where(kv => kv.Value.Count == 1).GroupBy(kv => kv.Value.First())
                    .ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).OrderBy(n => n, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
            }
        }

        // ---- The cache file ----------------------------------------------------------------------------------------

        /// <summary>The cached scan if it's of these game files, else null.</summary>
        public static GameScan Load(string file, string key)
        {
            if (!System.IO.File.Exists(file)) return null;
            try
            {
                var s = JsonConvert.DeserializeObject<GameScan>(System.IO.File.ReadAllText(file));
                return s?.Key == key && s.Maps.Count > 0 ? s : null;
            }
            catch (JsonException) { return null; }
        }

        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + ".tmp";
            System.IO.File.WriteAllText(temp, JsonConvert.SerializeObject(this));
            if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
            System.IO.File.Move(temp, file);
        }
    }

    /// <summary>The 64-bit FNV-1a hash: cheap, and the same on every machine.</summary>
    internal static class Fnv
    {
        public const ulong Start = 14695981039346656037;

        public static ulong Add(ulong h, byte[] data)
        {
            foreach (byte b in data) h = (h ^ b) * 1099511628211;
            return h;
        }

        public static ulong Add(ulong h, string text) => Add(h, System.Text.Encoding.UTF8.GetBytes(text));

        /// <summary>A mesh's fingerprint: its vertices and triangles, eight hex digits.</summary>
        public static string Of(RawMesh m)
        {
            ulong h = Add(Add(Add(Start, BitConverter.GetBytes(m.VertexCount)), m.VertexData), m.IndexBuffer);
            return ((uint)(h ^ h >> 32)).ToString("x8");
        }
    }
}
