using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PalaceMod.Builder.Library;
using PalaceMod.Builder.Model;

namespace PalaceMod.Tests
{
    /// <summary>
    /// The scenery library's file reader and catalog. A synthetic format-22 file covers the layout; if the game is
    /// installed (PALACEMOD_GAME_DATA, else the default Steam path on a Mac) the whole scan also runs on it.
    /// </summary>
    public static class SceneryLibraryTests
    {
        public static void RefsParse()
        {
            Assert.True(SceneryCatalog.TryParseRef("mesh:Rock A", out var n, out var m) && n == "Rock A" && m == null, "plain ref");
            Assert.True(SceneryCatalog.TryParseRef("mesh:Rock A@Moorweg", out n, out m) && n == "Rock A" && m == "Moorweg", "ref with a map");
            Assert.True(SceneryCatalog.TryParseRef("mesh:Defense Tower lvl 2 ", out n, out _) && n == "Defense Tower lvl 2 ", "trailing space kept");
            Assert.True(!SceneryCatalog.TryParseRef("mesh:", out _, out _), "empty name");
            Assert.True(!SceneryCatalog.TryParseRef("mesh:@Moorweg", out _, out _), "only a map");
            Assert.True(!SceneryCatalog.TryParseRef("asset:x", out _, out _), "other kind");
            Assert.Equal("Neuland", SceneryCatalog.DisplayMap("Neuland(Tutorial)"));
        }

        // ---- The installed game's catalogue ----------------------------------------------------------------------

        private static GameScan scan;

        /// <summary>The installed game's catalogue as the mod builds it, or null when no game is installed.</summary>
        private static SceneryCatalog Catalog()
        {
            string data = GameData();
            if (!Directory.Exists(data)) { Console.WriteLine("        (game not installed; skipped)"); return null; }
            if (scan == null)
            {
                var warnings = new List<string>();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                scan = GameScan.Run(data, Enumerable.Range(1, 8).ToDictionary(i => $"Craaghelm_map0{i}", _ => "Craaghelm"), warnings.Add);
                Console.WriteLine($"        scanned {data} in {watch.ElapsedMilliseconds} ms: {scan.Maps.Count} maps, {scan.Meshes.Count} meshes, {scan.Buildings.Count} buildings, {warnings.Count} warnings");
                foreach (var w in warnings) Console.WriteLine("          " + w);
            }
            // A fresh copy each time: the catalog completes the entries.
            var copy = JsonConvert.DeserializeObject<GameScan>(JsonConvert.SerializeObject(scan));
            return SceneryCatalog.From(copy);
        }

        private sealed class Legacy
        {
            public string name = null, home = null, category = null, file = null;
            public long pathId = 0;
            public int vertices = 0;
            public Dictionary<string, int> maps = null;
            public List<string> materials = null;
            public float[] upright = null, scale = null, size = null;
        }

        /// <summary>Every mesh a level could name before the catalogue was read from the game still means the same mesh,
        /// drawn the same way.</summary>
        public static void OldLevelsKeepTheirScenery()
        {
            var c = Catalog();
            if (c == null) return;
            var old = JObject.Parse(File.ReadAllText(Path.Combine(TestData(), "scenery-before-scan.json")))["meshes"].ToObject<List<Legacy>>();
            Assert.Equal(45, old.Count);
            foreach (var o in old)
            {
                var e = c.Find("mesh:" + o.name);
                Assert.True(e != null, $"{o.name}: missing");
                Assert.Equal("mesh:" + o.name, e.Ref);
                Assert.True(e.Dlc == null, $"{o.name}: needs no DLC");
                Assert.Equal(o.home, e.Home);
                Assert.Equal(o.vertices, e.Vertices);
                Assert.True(e.Materials.SequenceEqual(o.materials), $"{o.name}: materials {string.Join(",", e.Materials)}");
                foreach (var kv in o.maps)
                {
                    Assert.True(e.Maps.TryGetValue(kv.Key, out int n) && n == kv.Value, $"{o.name}: {kv.Key} x{kv.Value}, now {n}");
                    Assert.True(c.Find($"mesh:{o.name}@{SceneryCatalog.Short(kv.Key)}") == e, $"{o.name}@{kv.Key}");
                }
                Assert.True(Near(e.Upright, o.upright) && Near(e.Scale, o.scale) && Near(e.Size, o.size), $"{o.name}: pose {string.Join(",", e.Upright)} / {string.Join(",", e.Scale)} / {string.Join(",", e.Size)}");
                if (e.Category != o.category) Console.WriteLine($"        {o.name}: {o.category} -> {e.Category}");
            }
            var more = c.Meshes.Where(m => m.Dlc == null && old.All(o => o.name != m.Name)).Select(m => m.Name).ToList();
            Console.WriteLine("        new base scenery: " + string.Join(", ", more));
        }

        private static bool Near(float[] a, float[] b) => a.Length == b.Length && a.Zip(b, (x, y) => Math.Abs(x - y)).All(d => d < 0.002f);

        private static string TestData()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "tests/PalaceMod.Tests/data"))) dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir ?? throw new DirectoryNotFoundException("tests/PalaceMod.Tests/data"), "tests/PalaceMod.Tests/data");
        }

        public static void DlcContentSaysSo()
        {
            var c = Catalog();
            if (c == null) return;
            var dlc = c.Meshes.Where(m => m.Dlc != null).ToList();
            Console.WriteLine($"        {c.Meshes.Count} meshes, {dlc.Count} of the DLC: {string.Join(", ", c.Meshes.GroupBy(m => m.Category).Select(g => $"{g.Key} {g.Count()}"))}");
            Assert.True(c.Meshes.Select(m => m.Ref).Distinct().Count() == c.Meshes.Count, "refs are unique");
            foreach (var m in c.Meshes) Assert.True(c.Find(m.Ref) == m && c.DlcOf(m.Ref) == m.Dlc, m.Ref);
            foreach (var m in dlc) Assert.True(m.Ref.Contains("@Craaghelm_map"), $"{m.Ref} names its map");
            Assert.Equal(8, c.MapDlc.Count);
            Assert.True(dlc.Count > 300 && c.MapDlc.Keys.All(map => dlc.Any(m => m.Maps.ContainsKey(map))), "every DLC map has scenery");
            Assert.True(c.Maps.All(m => c.Colorschemes.ContainsKey(m)), "every map has colours");
            // The first of a name is found by it alone; what isn't in the game still says which DLC it was for.
            Assert.Equal("Craaghelm", c.DlcOf("mesh:Gone@Craaghelm_map03"));
            Assert.True(c.DlcOf("mesh:Gone") == null && c.DlcOf("Nordfels") == null, "base content");
            Assert.Equal("Craaghelm", c.DlcOf("Craaghelm_map01"));
            // A DLC mesh with a base mesh's name doesn't take it over.
            Assert.True(c.Find("mesh:Cone Tree").Dlc == null, "Cone Tree is the base game's");
        }

        public static void BuildingKindsFromTheGame()
        {
            var c = Catalog();
            if (c == null) return;
            foreach (var g in c.Buildings.GroupBy(b => b.Dlc)) Console.WriteLine($"        {g.Key ?? "base"}: {string.Join(", ", g.Select(b => b.Id))}");
            var published = "archery-range barracks barricades blacksmith bridge defense-tower field gold-mine harbour heros-quarter house mill royal-forge shrine summoning-circle temple".Split(' ');
            Assert.Equal(string.Join(" ", published), string.Join(" ", c.Buildings.Where(b => b.Dlc == null).Select(b => b.Id).OrderBy(i => i, StringComparer.Ordinal)));
            foreach (var id in published) Assert.Equal(BuildingRefs.PathOf(id), c.Building(id).Path);
            foreach (var id in new[] { "dwarf-archer-hut", "dwarf-brewery", "dwarfhouse", "ancestral-workshop", "energy-pole", "ancientcannonsetup", "dwarf-draw-bridge-s" })
                Assert.Equal("Craaghelm", c.DlcOf("building:" + id));
            Assert.True(c.Building("dwarf-drawbridge-s") == null && c.Building("dwarf-ancient-cannon") == null, "the bare slot of a wrapped one isn't a kind");
            Assert.True(c.Buildings.All(b => Ids.IsValid(b.Id)), "ids are valid");
        }

        public static void MapsAreNotVariantsOrMenus()
        {
            var maps = GameScan.MapsOf(["Assets/_StartMenu.unity", "Assets/Nordfels.unity", "Assets/Nordfels Bow Micro.unity", "Assets/New_map01.unity", "Assets/Nordfelsen.unity"]);
            Assert.Equal("Nordfels:1 New_map01:3 Nordfelsen:4", string.Join(" ", maps.Select(m => $"{m.scene}:{m.level}")));
        }

        /// <summary>A game update can move, rename and add meshes: what a saved ref means never changes silently.</summary>
        public static void AnUpdateDoesNotSwapMeshes()
        {
            SceneryEntry E(string name, string hash, long id, string map) => new() { Name = name, Hash = hash, File = "f", PathId = id, Maps = new() { [map] = 1 } };
            SceneryCatalog Of(params SceneryEntry[] meshes) => SceneryCatalog.From(new GameScan
            {
                Maps = [new() { Scene = "Base" }, new() { Scene = "Dlc_1" }, new() { Scene = "Dlc_2" }], Meshes = [.. meshes],
                MapDlc = new() { ["Dlc_1"] = "D", ["Dlc_2"] = "D" },
            });
            var before = Of(E("Rock", "aa", 1, "Base"), E("Rock", "bb", 2, "Dlc_1"), E("Gear", "cc", 3, "Dlc_1"), E("Gear", "dd", 4, "Dlc_1"), E("Gear", "cc", 5, "Dlc_2"));
            Assert.Equal("mesh:Rock mesh:Rock@Dlc_1 mesh:Gear@Dlc_1 mesh:Gear@Dlc_1#dd", string.Join(" ", before.Meshes.Select(m => m.Ref)));
            Assert.True(before.Find("mesh:Gear@Dlc_2").Hash == "cc" && before.Find("mesh:Rock").Dlc == null, "found by either map");
            // Ids move, and the base game gets a Gear of its own.
            var after = Of(E("Gear", "ee", 1, "Base"), E("Gear", "dd", 2, "Dlc_1"), E("Rock", "bb", 3, "Dlc_1"), E("Rock", "aa", 4, "Base"), E("Gear", "cc", 9, "Dlc_1"));
            Assert.Equal("bb", after.Find("mesh:Rock@Dlc_1").Hash);
            Assert.Equal("aa", after.Find("mesh:Rock").Hash);
            Assert.Equal("dd", after.Find("mesh:Gear@Dlc_1#dd").Hash);
            Assert.Equal("D", after.DlcOf("mesh:Gear@Dlc_1#dd"));
            Assert.True(Of(E("Gear", "cc", 1, "Dlc_1")).Find("mesh:Gear@Dlc_1#dd") == null, "a mesh that's gone isn't replaced by its namesake");
        }

        public static void ScanIsCachedPerGameBuild()
        {
            string file = Path.Combine(Path.GetTempPath(), "palacemod-scan-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var s = new GameScan { Key = "k1", Unity = "u", Maps = [new() { Scene = "Base" }] };
                s.Save(file);
                s.Save(file);
                Assert.True(GameScan.Load(file, "k1")?.Maps[0].Scene == "Base", "same build");
                Assert.True(GameScan.Load(file, "k2") == null, "another build");
                File.WriteAllText(file, "{\"key\":\"k1\",");
                Assert.True(GameScan.Load(file, "k1") == null, "a damaged file");
            }
            finally { File.Delete(file); }
        }

        public static void ReadsSyntheticMesh()
        {
            var bytes = SyntheticFile(out long pathId);
            using var r = new AssetFileReader(new MemoryStream(bytes));
            Assert.Equal("6000.3.18f1", r.UnityVersion);
            Assert.Equal(22, r.Format);
            var m = r.ReadMesh(pathId);
            Assert.Equal("Tri", m.Name);
            Assert.Equal(3, m.VertexCount);
            Assert.Equal(1, m.SubMeshes.Count);
            Assert.Equal(3u, m.SubMeshes[0].IndexCount);
            Assert.True(!m.Index32 && m.IndexBuffer.Length == 6, "16-bit indices");
            var s = m.Streams();
            Assert.Equal(1, s.Length);
            Assert.Equal(12, s[0].stride);
            Assert.Equal(36, m.VertexData.Length);
            Assert.True(Throws(() => r.ReadMesh(99)), "unknown object");
        }

        public static void RefusesOtherFormats()
        {
            var bytes = SyntheticFile(out _);
            bytes[8 + 3] = 21;   // format 21 (big-endian u32 at offset 8)
            Assert.True(Throws(() => new AssetFileReader(new MemoryStream(bytes))), "format 21 refused");
        }

        public static void ReadsInstalledMaterials()
        {
            var c = Catalog();
            if (c == null) return;
            int n = 0;
            foreach (var g in c.Meshes.SelectMany(m => m.MaterialRefs.Zip(m.Materials, (r, name) => (r, name))).Where(x => x.name != null).GroupBy(x => x.r.File))
            {
                using var f = new AssetFileReader(Path.Combine(GameData(), g.Key));
                foreach (var (id, name) in g.Select(x => (x.r.PathId, x.name)).Distinct())
                {
                    var m = f.ReadMaterial(id);
                    Assert.Equal(name, m.Name);
                    Assert.True(m.ShaderFile != null && m.ShaderId != 0 && m.Colors.ContainsKey("_BaseColor") && m.Floats.Count > 0, $"{name}: {m.Colors.Count} colours, {m.Floats.Count} values");
                    n++;
                }
            }
            Console.WriteLine($"        read {n} materials");
        }

        public static void MapColoursByName()
        {
            var c = Catalog();
            if (c == null) return;
            Assert.Equal("Neuland(Tutorial)", c.SchemeMap("Neuland"));
            Assert.Equal("Neuland", c.ColorsValue("Neuland(Tutorial)"));
            Assert.Equal("Craaghelm_map02", c.ColorsValue("Craaghelm_map02"));
            Assert.Equal("Frostsee", c.SchemeMap("Frostsee"));
            Assert.True(c.SchemeMap("Nowhere") == null && c.SchemeMap(null) == null, "unknown map");
            var rock = c.Find("mesh:Rock A");
            Assert.Equal(rock.Home, c.DonorOf("mesh:Rock A"));
            Assert.Equal("Totend", c.DonorOf("mesh:Rock A@Totend"));
            Assert.True(c.DonorOf("mesh:Nothing") == null, "unknown mesh");
        }

        public static void ReadsSyntheticColorscheme()
        {
            var obj = new Writer();
            obj.I32(0); obj.I64(0); obj.B(1); obj.Align(); obj.I32(5); obj.I64(9);   // m_GameObject, m_Enabled, m_Script
            obj.Str("Test Map");
            int n = 0;
            foreach (var f in RawColorscheme.Fields)
            {
                if (RawColorscheme.Skipped.TryGetValue(f, out int skip)) { for (; skip > 0; skip -= 4) obj.I32(1); continue; }
                obj.F32(n++ / 100f); obj.F32(0.5f); obj.F32(0.25f); obj.F32(1f);
            }
            var bytes = Wrap(obj.ToArray(), 114, 11);
            using (var r = new AssetFileReader(new MemoryStream(bytes)))
            {
                var s = r.ReadColorscheme(11, "Test Map");
                Assert.Equal("Test Map", s.Name);
                Assert.Equal(RawColorscheme.Fields.Length - RawColorscheme.Skipped.Count, s.Colors.Count);
                Assert.True(s.Colors["sunsetLightColor"][0] == 0f && s.Colors["globalShadowColor"][0] == 0.02f && s.Colors["Group3Color"][3] == 1f, "colour values in order");
                Assert.True(Throws(() => r.ReadColorscheme(11, "Other")), "name checked");
            }
            // One colour short: the layout no longer matches the object's size.
            var shortObj = obj.ToArray();
            Array.Resize(ref shortObj, shortObj.Length - 16);
            using (var r = new AssetFileReader(new MemoryStream(Wrap(shortObj, 114, 11))))
                Assert.True(Throws(() => r.ReadColorscheme(11, "Test Map")), "size checked");
            using (var r = new AssetFileReader(new MemoryStream(SyntheticFile(out long mesh))))
                Assert.True(Throws(() => r.ReadColorscheme(mesh, "Tri")), "a mesh isn't a scheme");
        }

        public static void ReadsInstalledColorschemes()
        {
            string data = GameData();
            var c = Catalog();
            if (c == null) return;
            foreach (var kv in c.Colorschemes)
            {
                using var r = new AssetFileReader(Path.Combine(data, kv.Value.File));
                var s = r.ReadColorscheme(kv.Value.PathId, kv.Value.Name);
                var rock = s.Colors["rockLightColor"];
                Assert.Equal(3, s.Overrides.Count);
                if (s.Switches.Values.Any(v => v)) Console.WriteLine($"        {kv.Key}: {string.Join(", ", s.Switches.Where(x => x.Value).Select(x => x.Key))}");
                Assert.True(s.Overrides.Values.All(o => o["width"][0] is >= 0f and < 20f && o["yaw"][0] is >= 0f and <= 360f && o["sharpness"][0] is >= 0f and <= 10f), $"{kv.Key}: override values");
                Assert.True(rock[3] > 0f && rock.Take(3).Any(v => v > 0f), $"{kv.Key}: rock colour");
            }
            Console.WriteLine($"        read {c.Colorschemes.Count} colour schemes from {data}");
        }

        /// <summary>A DLC map's scheme names the map's own materials; a base map's is its colours alone.</summary>
        public static void LooksOfInstalledMaps()
        {
            string data = GameData();
            var c = Catalog();
            if (c == null) return;
            foreach (var (scene, scheme) in c.Colorschemes)
            {
                if (!c.MapDlc.ContainsKey(scene)) { Assert.True(scheme.Look == null, $"{scene}: a base map has no look"); continue; }
                Assert.True(scheme.Look != null, $"{scene}: no look");
                foreach (string role in new[] { MapLook.Ground, MapLook.Low, MapLook.Rock, MapLook.Earth, MapLook.Road, MapLook.Sand }) Assert.True(scheme.Look.ContainsKey(role), $"{scene}: no {role}");
                Console.WriteLine($"        {scene}: " + string.Join(", ", scheme.Look.Select(kv =>
                {
                    using var r = new AssetFileReader(Path.Combine(data, kv.Value.File));
                    var m = r.ReadMaterial(kv.Value.PathId);
                    Assert.True(m.Colors.ContainsKey("_BaseColor") && m.Floats.ContainsKey("_LightContribution"), $"{scene}: {kv.Key} isn't a toon material");
                    return $"{kv.Key}={m.Name}";
                })));
            }
        }

        public static void LookOfAnUnknownMap()
        {
            MapLook.Drawn D(int id, string name, double ground = 0, double obstacle = 0, double other = 0, bool shared = false) =>
                new() { At = new AssetRef { File = "f", PathId = id }, Name = name, Ground = ground, Obstacle = obstacle, Other = other, Shared = shared };
            var look = MapLook.Of("NewDlc_map01", [D(1, "Floor", 50, 5), D(2, "Plaza", 10), D(3, "Wall", 0, 40), D(4, "Lava pool", 80), D(5, "Gem", 0, 3)]);
            Assert.Equal(1L, look[MapLook.Ground].PathId);
            Assert.Equal(2L, look[MapLook.Low].PathId);
            Assert.Equal(3L, look[MapLook.Rock].PathId);
            Assert.Equal(4L, look[MapLook.Water].PathId);
            Assert.Equal(3L, look[MapLook.Earth].PathId);
            Assert.True(!look.ContainsKey(MapLook.Tree), "trees keep the scheme's colours");
            // A map drawn with the shared materials is its scheme.
            Assert.True(MapLook.Of("NewDlc_map02", [D(1, "Ground", 50, shared: true), D(2, "Mountain", 0, 40, shared: true)]) == null, "shared materials");
            // A known map whose materials an update renamed falls back to the guess.
            look = MapLook.Of("Craaghelm_map02", [D(1, "Renamed", 50), D(2, "Fungal_Stalagmite", 0, 40), D(3, "Moss", 0, 60)]);
            Assert.Equal(1L, look[MapLook.Ground].PathId);
            Assert.Equal(3L, look[MapLook.Rock].PathId);
        }

        private static string GameData() =>
            Environment.GetEnvironmentVariable("PALACEMOD_GAME_DATA")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library/Application Support/Steam/steamapps/common/Thronefall/Thronefall.app/Contents/Resources/Data");

        private static bool Throws(Action a)
        {
            try { a(); return false; }
            catch (InvalidDataException) { return true; }
        }

        /// <summary>A minimal serialized file (format 22, little-endian metadata) holding one triangle Mesh.</summary>
        private static byte[] SyntheticFile(out long pathId)
        {
            pathId = 7;
            var obj = new Writer();
            obj.Str("Tri");
            obj.I32(1);   // one submesh
            obj.U32(0); obj.U32(3); obj.I32(0); obj.U32(0); obj.U32(0); obj.U32(3);
            for (int i = 0; i < 6; i++) obj.F32(0.5f);
            obj.I32(0); obj.I32(0); obj.I32(0); obj.I32(0);   // blend shapes: vertices, shapes, channels, fullWeights
            obj.I32(0); obj.I32(0); obj.U32(0); obj.I32(0); obj.I32(0);   // bind poses, bone hashes, root, AABBs, weights
            obj.B(0); obj.B(1); obj.B(1); obj.B(1); obj.Align();
            obj.I32(0);   // 16-bit
            obj.Bytes([0, 0, 1, 0, 2, 0]); obj.Align();
            obj.U32(3);
            obj.I32(1); obj.B(0); obj.B(0); obj.B(0); obj.B(3);   // position: stream 0, offset 0, float32, 3
            var verts = new List<byte>();
            foreach (var f in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) verts.AddRange(BitConverter.GetBytes(f));
            obj.Bytes(verts.ToArray()); obj.Align();
            return Wrap(obj.ToArray(), 43, pathId);
        }

        /// <summary>A serialized file holding one object of a class.</summary>
        private static byte[] Wrap(byte[] objBytes, int classId, long pathId)
        {
            var meta = new Writer();
            meta.CStr("6000.3.18f1");
            meta.I32(2);          // platform
            meta.B(0);            // no type trees
            meta.I32(1);          // one type
            meta.I32(classId); meta.B(0); meta.I16(-1);
            if (classId == 114) meta.Raw(new byte[16]);   // script id
            meta.Raw(new byte[16]);
            meta.I32(1);          // one object
            // Object entries align to 4 relative to the file start; the header is 48 bytes, so align meta itself.
            meta.Align();
            meta.I64(pathId); meta.I64(0); meta.U32((uint)objBytes.Length); meta.I32(0);
            var metaBytes = meta.ToArray();

            long dataOffset = (48 + metaBytes.Length + 15) / 16 * 16;
            var file = new Writer();
            file.BE(0); file.BE(0); file.BE(22); file.BE(0);
            file.B(0); file.Raw(new byte[3]);
            file.BE((uint)metaBytes.Length);
            file.BE64(dataOffset + objBytes.Length); file.BE64(dataOffset); file.BE64(0);
            file.Raw(metaBytes);
            while (file.Length < dataOffset) file.B(0);
            file.Raw(objBytes);
            return file.ToArray();
        }

        private sealed class Writer
        {
            private readonly MemoryStream s = new();
            public long Length => s.Length;
            public void Raw(byte[] b) => s.Write(b, 0, b.Length);
            public void B(byte b) => s.WriteByte(b);
            public void I16(short v) => Raw(BitConverter.GetBytes(v));
            public void I32(int v) => Raw(BitConverter.GetBytes(v));
            public void U32(uint v) => Raw(BitConverter.GetBytes(v));
            public void I64(long v) => Raw(BitConverter.GetBytes(v));
            public void F32(float v) => Raw(BitConverter.GetBytes(v));
            public void BE(uint v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); Raw(b); }
            public void BE64(long v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); Raw(b); }
            public void Align() { while (s.Length % 4 != 0) s.WriteByte(0); }
            public void Bytes(byte[] b) { I32(b.Length); Raw(b); }
            public void Str(string v) { Bytes(Encoding.UTF8.GetBytes(v)); Align(); }
            public void CStr(string v) { Raw(Encoding.UTF8.GetBytes(v)); B(0); }
            public byte[] ToArray() => s.ToArray();
        }
    }
}
