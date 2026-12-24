using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/*
    A minimal reader for the game's own serialized asset files (sharedassetsN.assets, resources.assets), just enough to
    copy a Mesh's buffers out of the player's install: the file header and object table of serialized format 22 (Unity
    2022.3 to 6000.3), and the Mesh layout up to m_VertexData (the same in both). Thronefall's builds carry no type trees,
    so the layout is fixed here (from Unity's Mesh type tree) and every read is checked: the Unity version in the header must be
    the game's, the object must be a Mesh, and anything unexpected (blend
    shapes, compressed vertex data, type trees) is refused rather than guessed at. It also reads the maps'
    Colorscheme assets (ReadColorscheme), checked by name and exact size, and Materials. GameScan uses the object table,
    externals and primitives to walk whole scenes.

    Pure C# (no UnityEngine) so it's unit-testable; SceneryLibrary turns a RawMesh into a UnityEngine.Mesh.
*/
namespace PalaceMod.Builder.Library
{
    internal sealed class RawChannel
    {
        public int Stream, Offset, Format, Dimension;
    }

    internal sealed class RawSubMesh
    {
        public uint FirstByte, IndexCount, BaseVertex, FirstVertex, VertexCount;
        public int Topology;
        public float[] Center = new float[3], Extent = new float[3];
    }

    /// <summary>A Mesh's data as stored: its channels, the vertex streams back to back (each 16-byte aligned), the raw
    /// index buffer (16- or 32-bit) and the submeshes.</summary>
    internal sealed class RawMesh
    {
        public string Name;
        public int VertexCount;
        public bool Index32;
        public byte[] IndexBuffer, VertexData;
        public List<RawChannel> Channels = [];
        public List<RawSubMesh> SubMeshes = [];

        /// <summary>Half the size of the box around the submeshes.</summary>
        public float[] Extent
        {
            get
            {
                float[] low = [float.MaxValue, float.MaxValue, float.MaxValue], high = [float.MinValue, float.MinValue, float.MinValue];
                foreach (var s in SubMeshes)
                    for (int i = 0; i < 3; i++)
                    {
                        low[i] = Math.Min(low[i], s.Center[i] - s.Extent[i]);
                        high[i] = Math.Max(high[i], s.Center[i] + s.Extent[i]);
                    }
                return SubMeshes.Count == 0 ? new float[3] : [(high[0] - low[0]) / 2, (high[1] - low[1]) / 2, (high[2] - low[2]) / 2];
            }
        }

        /// <summary>Byte size of one component of a vertex format (UnityEngine.Rendering.VertexAttributeFormat order).</summary>
        public static int FormatSize(int format) => format switch
        {
            0 => 4,               // Float32
            1 => 2,               // Float16
            2 or 3 => 1,          // UNorm8, SNorm8
            4 or 5 => 2,          // UNorm16, SNorm16
            6 or 7 => 1,          // UInt8, SInt8
            8 or 9 => 2,          // UInt16, SInt16
            10 or 11 => 4,        // UInt32, SInt32
            _ => throw new InvalidDataException($"unknown vertex format {format}"),
        };

        public int StreamCount
        {
            get
            {
                int n = 0;
                foreach (var c in Channels) if (c.Dimension > 0) n = Math.Max(n, c.Stream + 1);
                return n;
            }
        }

        /// <summary>The stride of each stream and where it starts in VertexData.</summary>
        public (int offset, int stride)[] Streams()
        {
            var result = new (int, int)[StreamCount];
            int offset = 0;
            for (int s = 0; s < result.Length; s++)
            {
                int stride = 0;
                foreach (var c in Channels)
                    if (c.Stream == s && c.Dimension > 0) stride += c.Dimension * FormatSize(c.Format);
                result[s] = (offset, stride);
                offset += stride * VertexCount;
                offset = (offset + 15) & ~15;
            }
            return result;
        }
    }

    /// <summary>A map's Colorscheme as stored: colour field name → (r, g, b, a).</summary>
    internal sealed class RawColorscheme
    {
        public const string Particles = "particlesToAttachToPlayer";

        /// <summary>Fields that aren't Colors, with their size in bytes: a prefab reference, and the per-scheme shading
        /// overrides (a switch and a ColorschemeOverride-shaped block each), which only the DLC's maps switch on.</summary>
        public static readonly Dictionary<string, int> Skipped = new(StringComparer.Ordinal)
        {
            [Particles] = 12,
            ["needToOverrideAlly"] = 4, ["allyOverride"] = 132,
            ["needToOverrideAllyRanged"] = 4, ["allyRangedOverride"] = 132,
            ["needToOverride"] = 4, ["selfShadingSize..shadowOcclusion"] = 132,
        };

        /// <summary>Colorscheme's serialized fields in order (dayLightColor is readonly, so not serialized); all are
        /// Colors except the Skipped ones.</summary>
        public static readonly string[] Fields =
        [
            "sunsetLightColor", "nightLightColor", "globalShadowColor", "bonfireLightColor",
            "enemyLightColor", "enemyMidColor",
            "allyLightColor", "allyMidColor", "needToOverrideAlly", "allyOverride",
            "allyRangedLightColor", "allyRangedMidColor", "needToOverrideAllyRanged", "allyRangedOverride",
            "allyMeleeIndicatorColor", "allyRangedIndicatorColor",
            "playerLightColor", "playerMidColor", "playerCapeLightColor", "playerCapeMidColor", "playerCrownLightColor", "playerCrownMidColor",
            "horseLightColor", "horseMidColor",
            "buildingLightColor", "buildingMidColor", "needToOverride", "selfShadingSize..shadowOcclusion",
            "coinLightColor", "coinMidColor",
            "groundColor", "groundColorHigh", "groundColorLow", "earthLightColor", "earthMidColor", "sandColor",
            "treeLightColor", "treeMidColor", "rockLightColor", "rockMidColor", "waterLightColor", "waterSecondaryColor", "roadColor",
            "upgradeInteractorColor",
            Particles,
            "RangeIndicatorPreviewLightColor", "RangeIndicatorPreviewMidColor", "RangeIndicatorPreviewBaseColor",
            "RangeIndicatorBuiltLightColor", "RangeIndicatorBuiltMidColor",
            "Group1Color", "Group2Color", "Group3Color",
        ];

        /// <summary>Bytes a scheme's fields take in the file.</summary>
        public static int Size
        {
            get
            {
                int n = 0;
                foreach (var f in Fields) n += Skipped.TryGetValue(f, out int size) ? size : 16;
                return n;
            }
        }

        /// <summary>An override block's fields in order: a float (f), a switch or whole number (i), a colour (c). They
        /// are named the same in ColorschemeOverride and, for the building block, on Colorscheme itself.</summary>
        public static readonly (string Name, char Kind)[] OverrideFields =
        [
            ("selfShadingSize", 'f'), ("shadowEndgeSize", 'f'), ("localizedShading", 'f'),
            ("enableExtraCelLayer", 'i'), ("extraCelColorShaded", 'c'), ("extraCelselfShadingSize", 'f'), ("extraCelshadowEndgeSize", 'f'), ("extraCellocalizedShading", 'f'),
            ("enableOutline", 'i'), ("width", 'f'), ("colorShaded", 'c'), ("scale", 'f'), ("depthOffset", 'f'), ("cameraDistanceImpact", 'f'),
            ("lightColorContribution", 'f'), ("lightEdgeWidth", 'f'), ("overrideLightDirection", 'i'), ("pitch", 'i'), ("yaw", 'i'),
            ("mode", 'i'), ("modePower", 'f'), ("modeColor", 'c'), ("sharpness", 'f'), ("shadowOcclusion", 'i'),
        ];

        public string Name;
        public Dictionary<string, float[]> Colors = new(StringComparer.Ordinal);
        /// <summary>needToOverride...: whether the block after it applies.</summary>
        public Dictionary<string, bool> Switches = new(StringComparer.Ordinal);
        /// <summary>The override blocks, by their name in Fields.</summary>
        public Dictionary<string, Dictionary<string, float[]>> Overrides = new(StringComparer.Ordinal);
    }

    /// <summary>A Material as stored, without its textures.</summary>
    internal sealed class RawMaterial
    {
        public string Name, ShaderFile;
        public long ShaderId;
        public bool Instancing;
        public int Queue;
        public List<string> Keywords = [], DisabledPasses = [];
        public Dictionary<string, int> Ints = new(StringComparer.Ordinal);
        public Dictionary<string, float> Floats = new(StringComparer.Ordinal);
        public Dictionary<string, float[]> Colors = new(StringComparer.Ordinal);
    }

    internal sealed class AssetFileReader : IDisposable
    {
        public const int MeshClassId = 43;

        public string UnityVersion { get; private set; }
        public int Format { get; private set; }

        /// <summary>One object of the file: where its bytes are and what it is. For a MonoBehaviour, Script says which
        /// MonoScript its class is.</summary>
        internal struct Obj
        {
            public long PathId, Start;
            public int Size, ClassId, Script;
        }

        private readonly Stream stream;
        private byte[] buf;
        private int pos, limit;
        private bool bigEndian;
        private long dataOffset;
        private int whole;             // where the objects' data starts in buf when the whole file is in memory, else 0
        private readonly Dictionary<long, int> index = [];

        /// <summary>Every object, in file order.</summary>
        public Obj[] Objects { get; private set; } = [];
        /// <summary>The files this one refers to (file names only); a reference's file id 1 is the first.</summary>
        public List<string> Externals { get; } = [];
        /// <summary>The MonoScripts of the file's MonoBehaviours (Obj.Script indexes it).</summary>
        public List<(int file, long pathId)> Scripts { get; } = [];
        public string Name { get; }

        public AssetFileReader(string path) : this(File.OpenRead(path), Path.GetFileName(path)) => folder = Path.GetDirectoryName(path);

        private readonly string folder;

        public AssetFileReader(Stream stream, string name = null)
        {
            this.stream = stream;
            Name = name;
            ReadHeader();
        }

        public void Dispose() => stream.Dispose();

        public bool Has(long pathId) => index.ContainsKey(pathId);

        public int ClassOf(long pathId) => index.TryGetValue(pathId, out int i) ? Objects[i].ClassId : -1;

        /// <summary>Reads the whole file into a buffer (grown if it's too small), so every later object read is a
        /// lookup in it. For the maps' files, whose objects are read by the ten thousand.</summary>
        public void LoadAll(ref byte[] shared)
        {
            int length = checked((int)stream.Length);
            if (shared == null || shared.Length < length) shared = new byte[length];
            stream.Position = 0;
            Fill(shared, length);
            buf = shared;
            limit = length;
            whole = checked((int)dataOffset);
        }

        private void Fill(byte[] into, int count)
        {
            for (int n = 0; n < count;)
            {
                int got = stream.Read(into, n, count - n);
                if (got <= 0) throw new EndOfStreamException();
                n += got;
            }
        }

        private void ReadHeader()
        {
            buf = new byte[48];
            limit = (int)Math.Min(48, stream.Length);
            Fill(buf, limit);
            bigEndian = true;
            U32();                     // legacy metadata size
            U32();                     // legacy file size
            Format = (int)U32();
            U32();                     // legacy data offset
            if (Format < 22) throw new InvalidDataException($"serialized format {Format}, expected 22 or newer");
            bool littleMeta = U8() == 0;
            Move(3);
            uint metaSize = U32();
            I64();                     // file size
            dataOffset = I64();
            I64();                     // reserved
            bigEndian = !littleMeta;

            // The metadata starts at 48, which is aligned, so aligning within the buffer aligns within the file.
            if (metaSize > stream.Length - 48) throw new InvalidDataException("the file's header is cut short");
            buf = new byte[metaSize];
            limit = buf.Length;
            pos = 0;
            Fill(buf, limit);
            UnityVersion = CString();
            I32();                     // target platform
            if (U8() != 0) throw new InvalidDataException("the file has type trees; this reader only handles stripped builds");
            int typeCount = Count(19);
            var types = new (int classId, int script)[typeCount];
            for (int i = 0; i < typeCount; i++)
            {
                int classId = I32();
                U8();                  // isStrippedType
                short scriptIndex = I16();
                if (classId == MonoBehaviourClassId || scriptIndex >= 0) Move(16);   // script id
                Move(16);              // old type hash
                types[i] = (classId, scriptIndex);
            }
            var list = new Obj[Count(24)];
            for (int i = 0; i < list.Length; i++)
            {
                Align();
                var o = new Obj { PathId = I64(), Start = I64(), Size = checked((int)U32()) };
                int type = I32();
                (o.ClassId, o.Script) = type >= 0 && type < typeCount ? types[type] : (-1, -1);
                list[i] = o;
                index[o.PathId] = i;
            }
            Objects = list;
            if (pos >= limit) return;  // a cut-down file (tests)
            for (int n = Count(12); n > 0; n--)
            {
                int file = I32();
                Align();
                Scripts.Add((file, I64()));
            }
            for (int n = Count(22); n > 0; n--)
            {
                CString();
                Move(16 + 4);          // guid, type
                string path = CString();
                Externals.Add(path.Substring(path.LastIndexOfAny(['/', '\\']) + 1));
            }
        }

        /// <summary>Goes to an object's bytes: the reads that follow come from it, and end where it ends.</summary>
        internal void Open(in Obj o)
        {
            if (whole > 0)
            {
                pos = checked(whole + (int)o.Start);
                limit = pos + o.Size;
                if (limit > buf.Length) throw new InvalidDataException($"object {o.PathId} is outside the file");
                return;
            }
            if (dataOffset + o.Start + o.Size > stream.Length) throw new InvalidDataException($"object {o.PathId} is outside the file");
            if (buf.Length < o.Size) buf = new byte[o.Size];
            stream.Position = dataOffset + o.Start;
            Fill(buf, o.Size);
            pos = 0;
            limit = o.Size;
        }

        internal Obj Open(long pathId, int classId, string what)
        {
            if (!index.TryGetValue(pathId, out int i)) throw new InvalidDataException($"no object {pathId}");
            var o = Objects[i];
            if (o.ClassId != classId) throw new InvalidDataException($"object {pathId} is class {o.ClassId}, not a {what}");
            Open(o);
            return o;
        }

        /// <summary>The file a reference's file id means: this one (0) or an external.</summary>
        internal string FileOf(int fileId) => fileId == 0 ? Name : fileId > 0 && fileId <= Externals.Count ? Externals[fileId - 1] : null;

        /// <summary>Reads a Mesh object. Throws InvalidDataException if it isn't one or uses something this reader
        /// doesn't handle.</summary>
        public RawMesh ReadMesh(long pathId)
        {
            Open(pathId, MeshClassId, "Mesh");
            var m = new RawMesh { Name = AlignedString() };

            int subCount = Count(48);
            for (int i = 0; i < subCount; i++)
            {
                var s = new RawSubMesh { FirstByte = U32(), IndexCount = U32(), Topology = I32(), BaseVertex = U32(), FirstVertex = U32(), VertexCount = U32() };
                for (int k = 0; k < 3; k++) s.Center[k] = F32();
                for (int k = 0; k < 3; k++) s.Extent[k] = F32();
                m.SubMeshes.Add(s);
            }

            // m_Shapes: only meshes without blend shapes are supported.
            Skip(Count(40), 40);       // vertices
            if (Count(12) != 0) throw new InvalidDataException("the mesh has blend shapes");
            if (Count(16) != 0) throw new InvalidDataException("the mesh has blend shape channels");
            Skip(Count(4), 4);         // fullWeights
            Skip(Count(64), 64);       // m_BindPose
            Skip(Count(4), 4);         // m_BoneNameHashes
            U32();                     // m_RootBoneNameHash
            Skip(Count(24), 24);       // m_BonesAABB
            Skip(Count(4), 4);         // m_VariableBoneCountWeights
            int compression = U8();
            Move(3);                   // m_IsReadable, m_KeepVertices, m_KeepIndices
            Align();
            if (compression != 0) throw new InvalidDataException($"the mesh is compressed ({compression})");
            m.Index32 = I32() == 1;
            m.IndexBuffer = Bytes();
            Align();

            m.VertexCount = (int)U32();
            int channels = Count(4);
            for (int i = 0; i < channels; i++)
                m.Channels.Add(new RawChannel { Stream = U8(), Offset = U8(), Format = U8(), Dimension = U8() & 0xF });
            m.VertexData = Bytes();
            Align();
            if (m.VertexCount > 0 && m.VertexData.Length == 0) m.VertexData = StreamedVertices();
            var streams = m.Streams();
            int needed = streams.Length == 0 ? 0 : streams[^1].offset + streams[^1].stride * m.VertexCount;
            if (m.VertexData.Length < needed) throw new InvalidDataException($"vertex data is {m.VertexData.Length} bytes, the channels need {needed}");
            return m;
        }

        /// <summary>A mesh's vertex data when it's kept in the file's .resS file: where is said after the fields that
        /// follow the empty m_VertexData.</summary>
        private byte[] StreamedVertices()
        {
            // m_CompressedMesh: positions, UVs, normals, tangents (with a range), weights and two sign sets, colours
            // (with a range), bone indices and triangles.
            foreach (bool ranged in new[] { true, true, true, true, false, false, false, true, false, false })
            {
                Move(ranged ? 12 : 4);
                Skip(Count(1), 1);
                Align();
                U8();
                Align();
            }
            Move(4 + 24 + 4 + 4);      // m_UVInfo, m_LocalAABB, m_MeshUsageFlags, m_CookingOptions
            for (int i = 0; i < 2; i++) { Skip(Count(1), 1); Align(); }   // baked collision meshes
            Move(8);                   // m_MeshMetrics
            long offset = I64();
            int size = checked((int)U32());
            string path = AlignedString();
            if (size == 0 || folder == null || path.Length == 0) throw new InvalidDataException("the mesh has no vertex data");
            using var data = File.OpenRead(Path.Combine(folder, path.Substring(path.LastIndexOfAny(['/', '\\']) + 1)));
            if (offset < 0 || offset + size > data.Length) throw new InvalidDataException("the mesh's vertex data is outside its file");
            var bytes = new byte[size];
            data.Position = offset;
            for (int n = 0; n < size;)
            {
                int got = data.Read(bytes, n, size - n);
                if (got <= 0) throw new EndOfStreamException();
                n += got;
            }
            return bytes;
        }

        /// <summary>Reads a Colorscheme asset (a ScriptableObject, class 114): its name and every colour field. The
        /// layout is RawColorscheme.Fields; the object's size must match it exactly and its name must be
        /// expectedName (the catalog's), else InvalidDataException.</summary>
        public RawColorscheme ReadColorscheme(long pathId, string expectedName)
        {
            Open(pathId, MonoBehaviourClassId, "MonoBehaviour");
            SkipBehaviourHeader();
            var scheme = new RawColorscheme { Name = AlignedString() };
            if (scheme.Name != expectedName) throw new InvalidDataException($"object {pathId} is \"{scheme.Name}\", expected \"{expectedName}\"");
            long need = RawColorscheme.Size;
            if (limit - pos != need) throw new InvalidDataException($"the colour scheme has {limit - pos} bytes of fields; the layout needs {need}");
            foreach (var field in RawColorscheme.Fields)
            {
                if (RawColorscheme.Skipped.TryGetValue(field, out int skip))
                {
                    if (skip == 4) scheme.Switches[field] = I32() != 0;
                    else if (skip == 12) Move(skip);
                    else scheme.Overrides[field] = ReadOverride();
                    continue;
                }
                scheme.Colors[field] = [F32(), F32(), F32(), F32()];
            }
            return scheme;
        }

        public const int MonoBehaviourClassId = 114;

        /// <summary>A shading override block (ColorschemeOverride's fields in order; a map's own building block has the
        /// same ones): floats, switches and whole numbers as numbers, colours as four of them.</summary>
        private Dictionary<string, float[]> ReadOverride()
        {
            var block = new Dictionary<string, float[]>(StringComparer.Ordinal);
            foreach (var (name, kind) in RawColorscheme.OverrideFields)
                block[name] = kind switch { 'c' => [F32(), F32(), F32(), F32()], 'f' => [F32()], _ => [I32()] };
            return block;
        }

        /// <summary>A MonoBehaviour's m_GameObject, m_Enabled and m_Script; m_Name and its own fields follow.</summary>
        internal void SkipBehaviourHeader() => Move(12 + 4 + 12);

        /// <summary>An asset's own name (the first field of materials, meshes, scripts, ...).</summary>
        public string ReadName(long pathId)
        {
            if (!index.TryGetValue(pathId, out int i)) throw new InvalidDataException($"no object {pathId}");
            Open(Objects[i]);
            return AlignedString();
        }

        /// <summary>A Material's shader reference, keywords and values. Textures aren't followed: the maps' scenery is
        /// drawn with flat colours.</summary>
        public RawMaterial ReadMaterial(long pathId)
        {
            Open(pathId, MaterialClassId, "Material");
            var m = new RawMaterial { Name = AlignedString() };
            int file = I32();
            m.ShaderFile = FileOf(file);
            m.ShaderId = I64();
            for (int n = Count(4); n > 0; n--) m.Keywords.Add(AlignedString());
            for (int n = Count(4); n > 0; n--) AlignedString();   // invalid keywords
            U32();                     // m_LightmapFlags
            m.Instancing = U8() != 0;
            U8();                      // m_DoubleSidedGI
            Align();
            m.Queue = I32();
            for (int n = Count(8); n > 0; n--) { AlignedString(); AlignedString(); }   // tags
            for (int n = Count(4); n > 0; n--) m.DisabledPasses.Add(AlignedString());
            for (int n = Count(32); n > 0; n--) { AlignedString(); Move(12 + 16); }     // textures: reference, scale, offset
            for (int n = Count(8); n > 0; n--) { string k = AlignedString(); m.Ints[k] = I32(); }
            for (int n = Count(8); n > 0; n--) { string k = AlignedString(); m.Floats[k] = F32(); }
            for (int n = Count(20); n > 0; n--) { string k = AlignedString(); m.Colors[k] = [F32(), F32(), F32(), F32()]; }
            return m;
        }

        public const int MaterialClassId = 21;

        // ---- Primitives, over the bytes at hand (the header, the object table or one object) ---------------------

        internal bool AtEnd => pos >= limit;

        internal int Count(int elementSize)
        {
            int n = I32();
            if (n < 0 || (long)n * elementSize > limit - pos) throw new InvalidDataException($"bad array length {n}");
            return n;
        }

        private void Skip(int count, int size) => Move(checked(count * size));

        internal void Move(int bytes)
        {
            if (bytes > limit - pos) throw new InvalidDataException("the data ends early");
            pos += bytes;
        }

        private byte[] Bytes()
        {
            var b = new byte[Count(1)];
            Buffer.BlockCopy(buf, pos, b, 0, b.Length);
            pos += b.Length;
            return b;
        }

        internal string AlignedString()
        {
            int n = Count(1);
            var s = Encoding.UTF8.GetString(buf, pos, n);
            pos += n;
            Align();
            return s;
        }

        private string CString()
        {
            int from = pos;
            while (U8() != 0) { }
            return Encoding.UTF8.GetString(buf, from, pos - 1 - from);
        }

        /// <summary>Objects and the metadata start aligned, so aligning in the buffer is enough.</summary>
        internal void Align() => pos = Math.Min(limit, (pos + 3) & ~3);

        internal byte U8()
        {
            Need(1);
            return buf[pos++];
        }

        private void Need(int n)
        {
            if (limit - pos < n) throw new InvalidDataException("the data ends early");
        }

        internal uint U32()
        {
            Need(4);
            uint v = bigEndian
                ? (uint)(buf[pos] << 24 | buf[pos + 1] << 16 | buf[pos + 2] << 8 | buf[pos + 3])
                : (uint)(buf[pos] | buf[pos + 1] << 8 | buf[pos + 2] << 16 | buf[pos + 3] << 24);
            pos += 4;
            return v;
        }

        internal int I32() => (int)U32();

        private short I16()
        {
            Need(2);
            int v = bigEndian ? buf[pos] << 8 | buf[pos + 1] : buf[pos] | buf[pos + 1] << 8;
            pos += 2;
            return (short)v;
        }

        internal long I64()
        {
            ulong a = U32(), b = U32();
            return (long)(bigEndian ? a << 32 | b : b << 32 | a);
        }

        internal float F32() => BitConverter.Int32BitsToSingle(I32());
    }
}
