// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using System.Text.Json;
using Viewer.Core.Avatars;

namespace Viewer.Core.Building;

/// <summary>
/// Reads glTF 2.0 models (.glb, and .gltf with its buffers and images embedded or beside it) for upload, following the glTF 2.0
/// specification (Khronos): the default scene's node tree with each node's transform, triangle lists, strips and fans (one face per material),
/// base-colour and PBR material values, and the images. A skin with its joints and weights is a rigged mesh, read only when the avatar skeleton is
/// given (else the file is refused), as <see cref="GltfSkinMatrices"/> describes.
/// Positions go from glTF's axes (y up) to the viewer's (z up); v is flipped, because glTF's UV origin is the image's top left.
/// </summary>
public static class GltfReader
{
    private const uint Magic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    public static ImportedModel Read(byte[] file, Func<string, byte[]?> sibling, Viewer.Core.Avatars.AvatarRig? rig = null)
    {
        byte[]? glbBin = null;
        ReadOnlySpan<byte> json;
        if (file.Length >= 12 && BitConverter.ToUInt32(file, 0) == Magic)
        {
            if (BitConverter.ToUInt32(file, 4) != 2)
                return ImportedModel.Refused(ModelRefusals.Unreadable, "glTF version");
            int at = 12;
            json = default;
            while (at + 8 <= file.Length)
            {
                int len = BitConverter.ToInt32(file, at);
                uint type = BitConverter.ToUInt32(file, at + 4);
                if (len < 0 || at + 8 + len > file.Length)
                    return ImportedModel.Refused(ModelRefusals.Unreadable, "chunk");
                if (type == ChunkJson) json = file.AsSpan(at + 8, len);
                else if (type == ChunkBin && glbBin is null) glbBin = file[(at + 8)..(at + 8 + len)];
                at += 8 + len;
            }
            if (json.IsEmpty)
                return ImportedModel.Refused(ModelRefusals.Unreadable, "no JSON");
        }
        else
            json = file;
        ModelMeasure.Json(json);
        using var doc = JsonDocument.Parse(json.ToArray());
        var reader = new Reader(doc.RootElement, glbBin, sibling, rig);
        try
        {
            return reader.Run() with { SkinsReached = reader.SkinsReached };
        }
        catch (Exception e) when (e is not OutOfMemoryException and not ModelFileTooLargeException && reader.SkinsReached > 0)
        {
            return ImportedModel.Refused(ModelRefusals.Unreadable, e.GetType().Name) with { SkinsReached = reader.SkinsReached };
        }
    }

    /// <summary>A glTF position or normal in the viewer's axes: glTF's y up becomes z up, its z (towards the viewer) becomes -y.</summary>
    public static Vector3 ToViewer(Vector3 g) => new(g.X, -g.Z, g.Y);

    /// <summary>The most nodes one file's scene may lead to, counted each time they are reached.</summary>
    private const int MaxVisitedNodes = 100_000;

    /// <summary>The most joints a skin may list (the avatar skeleton has a few hundred names), and the most nodes a joint's chain is followed.</summary>
    private const int MaxSkinJoints = 1024, MaxChain = 256;

    private sealed class Reader(JsonElement root, byte[]? glbBin, Func<string, byte[]?> sibling, AvatarRig? rig)
    {
        private readonly Dictionary<int, byte[]> _buffers = [];
        private readonly ModelWork _work = new();
        private readonly Dictionary<string, JsonElement[]?> _arrays = [];
        private readonly Dictionary<(int, int), float[]> _floats = [];
        private readonly Dictionary<int, int[]> _ints = [];
        private readonly Dictionary<int, GltfSkin> _skins = [];
        private readonly Dictionary<int, byte[]> _imageViews = [];
        private readonly Dictionary<int, NodeInfo> _nodes = [];
        private readonly Dictionary<int, MeshInfo> _meshInfos = [];
        private readonly Dictionary<int, AccessorInfo> _accessorInfos = [];
        private readonly List<(string, string?)> _warnings = [];
        private int[]? _parents;
        private bool? _turned;
        private int _visited;

        public int SkinsReached { get; private set; }
        private readonly List<ModelMesh> _meshes = [];
        private string? _refusal, _detail;

        public ImportedModel Run()
        {
            if (rig is null && root.TryGetProperty("skins", out var skins) && skins.GetArrayLength() > 0)
                return ImportedModel.Refused(ModelRefusals.Rigged);
            var images = ReadImages();
            if (_refusal is not null) return ImportedModel.Refused(_refusal, _detail);
            var materials = ReadMaterials(images);
            IEnumerable<int> top;
            if (Arr("scenes") is { Length: > 0 } scenes)
            {
                int s = root.TryGetProperty("scene", out var si) ? si.GetInt32() : 0;
                top = scenes[Math.Clamp(s, 0, scenes.Length - 1)].TryGetProperty("nodes", out var n) ? n.EnumerateArray().Select(e => e.GetInt32()).ToArray() : [];
            }
            else
            {
                // no scene: every node that is nobody's child
                var nodes = Arr("nodes");
                int count = nodes?.Length ?? 0;
                var children = new HashSet<int>();
                for (int i = 0; i < count; i++)
                    if (nodes![i].TryGetProperty("children", out var c)) foreach (var k in c.EnumerateArray()) children.Add(k.GetInt32());
                top = Enumerable.Range(0, count).Where(i => !children.Contains(i)).ToArray();
            }
            foreach (int n in top)
            {
                Visit(n, Matrix4x4.Identity, 0);
                if (_refusal is not null) return ImportedModel.Refused(_refusal, _detail);
            }
            return new ImportedModel(_meshes, materials, images) { Warnings = _warnings };
        }

        /// <summary>A top-level array's elements, listed once: indexing a JSON array walks it.</summary>
        private JsonElement[]? Arr(string name)
        {
            if (_arrays.TryGetValue(name, out var list)) return list;
            list = root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : null;
            _work.Spend(list?.Length ?? 0);
            return _arrays[name] = list;
        }

        private void Visit(int index, Matrix4x4 parent, int depth)
        {
            var nodes = Arr("nodes");
            if (nodes is null || index < 0 || index >= nodes.Length || depth > 64)
                return;
            if (++_visited > MaxVisitedNodes) { _refusal = ModelRefusals.TooLarge; return; }
            var node = Node(index);
            var world = node.Local * parent;
            int skin = -1;
            if (node.Skin is { } sk)
            {
                if (rig is null) { _refusal = ModelRefusals.Rigged; return; }
                skin = sk;
                if (skin < 0) { _refusal = ModelRefusals.SkinInvalid; _detail = "skin"; return; }
            }
            if (node.Mesh is { } mi)
            {
                var mesh = ReadMesh(mi, world, node.Name, skin);
                if (_refusal is not null) return;
                if (mesh is not null) _meshes.Add(mesh);
            }
            foreach (int c in node.Children)
            {
                _work.Spend(1);   // an entry that leads nowhere costs a step too
                Visit(c, world, depth + 1);
                if (_refusal is not null) return;
            }
        }

        // what a node, a mesh and an accessor say is read once: finding a property walks the object, and each may be used many times
        private sealed record NodeInfo(Matrix4x4 Local, string Name, int? Mesh, int? Skin, int[] Children);

        private sealed record Primitive(int Mode, int? Position, int? Normal, int? Uv, (int Joints, int Weights)[] Sets, bool Skinned, int? Indices, int Material);

        /// <summary>The most joint and weight sets (four influences each) a vertex is read with.</summary>
        private const int MaxInfluenceSets = 16;

        private sealed record MeshInfo(string Name, Primitive[] Primitives);

        private sealed record AccessorInfo(int Count, int ComponentType, int Width, bool Normalized, byte[] Data, int Offset, int Length, int Stride);

        private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetInt32() : null;

        private static string Name(JsonElement e) => e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";

        private NodeInfo Node(int index)
        {
            if (_nodes.TryGetValue(index, out var done)) return done;
            var node = Arr("nodes")![index];
            int[] children = node.TryGetProperty("children", out var ch) ? ch.EnumerateArray().Select(c => c.GetInt32()).ToArray() : [];
            _work.Spend(children.Length + 1);
            return _nodes[index] = new NodeInfo(LocalMatrix(node), Name(node), Int(node, "mesh"), Int(node, "skin"), children);
        }

        private MeshInfo Mesh(int index)
        {
            if (_meshInfos.TryGetValue(index, out var done)) return done;
            var mesh = Arr("meshes")![index];
            var primitives = new List<Primitive>();
            foreach (var p in mesh.GetProperty("primitives").EnumerateArray())
            {
                _work.Spend(1);
                int mode = Int(p, "mode") ?? 4;
                if (!IsTriangles(mode)) { primitives.Add(new(mode, null, null, null, [], false, null, -1)); continue; }
                var a = p.GetProperty("attributes");
                var sets = new List<(int, int)>();
                while (sets.Count < MaxInfluenceSets && Int(a, $"JOINTS_{sets.Count}") is { } j && Int(a, $"WEIGHTS_{sets.Count}") is { } w)
                    sets.Add((j, w));
                primitives.Add(new(mode, Int(a, "POSITION"), Int(a, "NORMAL"), Int(a, "TEXCOORD_0"), [.. sets],
                    Int(a, "JOINTS_0") is not null || Int(a, "WEIGHTS_0") is not null, Int(p, "indices"), Int(p, "material") ?? -1));
            }
            return _meshInfos[index] = new MeshInfo(Name(mesh), [.. primitives]);
        }

        private static Matrix4x4 LocalMatrix(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var m) && m.GetArrayLength() == 16)
            {
                return Matrix(m.EnumerateArray().Select(e => e.GetSingle()).ToArray());
            }
            var t = node.TryGetProperty("translation", out var te) ? Vec3(te) : Vector3.Zero;
            var r = node.TryGetProperty("rotation", out var re) && re.GetArrayLength() == 4
                ? new Quaternion(re[0].GetSingle(), re[1].GetSingle(), re[2].GetSingle(), re[3].GetSingle()) : Quaternion.Identity;
            var s = node.TryGetProperty("scale", out var se) ? Vec3(se) : Vector3.One;
            return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(r)) * Matrix4x4.CreateTranslation(t);
        }

        private static Vector3 Vec3(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

        private ModelMesh? ReadMesh(int index, Matrix4x4 world, string nodeName, int skinIndex)
        {
            var meshes = Arr("meshes");
            if (meshes is null || index < 0 || index >= meshes.Length)
                return null;
            var mesh = Mesh(index);
            // the node's name first: several nodes may show one mesh, and each becomes its own prim
            string name = nodeName.Length > 0 ? nodeName : mesh.Name.Length > 0 ? mesh.Name : $"mesh{index}";
            var byMaterial = new Dictionary<int, (List<float> P, List<float> N, List<float> U, List<int> I, List<(int, float)[]> W)>();
            var order = new List<int>();
            GltfSkin? skin = null;
            if (skinIndex >= 0)
            {
                skin = ReadSkin(skinIndex);
                if (skin is null) return null;
            }
            var turn = skin is not null && _turned == true ? GltfSkinMatrices.Quarter : Matrix4x4.Identity;
            Matrix4x4.Invert(world, out var inv);
            var normalMatrix = Matrix4x4.Transpose(inv);
            bool flip = world.GetDeterminant() < 0;
            if (mesh.Primitives.Any(p => !IsTriangles(p.Mode)))
                _warnings.Add((ModelWarnings.PartsLeftOut, name));
            foreach (var prim in mesh.Primitives)
            {
                _work.Spend(1);
                if (!IsTriangles(prim.Mode))
                    continue;   // points and lines carry no surface a prim can show
                if (rig is null && prim.Skinned) { _refusal = ModelRefusals.Rigged; return null; }
                if (prim.Position is not { } pa)
                    continue;
                var pos = Floats(pa, 3);
                if (pos is null) return null;
                int nv = pos.Length / 3;
                var nrm = prim.Normal is { } na ? Floats(na, 3) : null;
                var uv = prim.Uv is { } ua ? Floats(ua, 2) : null;
                if (_refusal is not null) return null;
                int[] idx = prim.Indices is { } ia ? Ints(ia) ?? [] : Enumerable.Range(0, nv).ToArray();
                if (_refusal is not null) return null;
                if (prim.Mode != 4)
                {
                    _work.Spend(idx.Length * 3L);
                    idx = Unstripped(idx, prim.Mode);
                }
                int material = prim.Material;
                if (!byMaterial.TryGetValue(material, out var acc))
                {
                    acc = ([], [], [], [], []);
                    byMaterial[material] = acc;
                    order.Add(material);
                }
                int baseVertex = acc.P.Count / 3;
                _work.Spend((long)nv + idx.Length);
                var sets = new List<(float[] Joints, float[] Weights)>();
                foreach (var (joints, weights) in skin is null ? [] : prim.Sets)
                {
                    var j = Joints(joints);
                    var w = Floats(weights, 4);
                    if (_refusal is not null) return null;
                    if (j!.Length < nv * 4L || w!.Length < nv * 4L) { _refusal = ModelRefusals.SkinInvalid; _detail = name; return null; }
                    _work.Spend(nv);
                    sets.Add((j, w));
                }
                for (int v = 0; v < nv; v++)
                {
                    var p = Vector3.Transform(ToViewer(Vector3.Transform(new Vector3(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]), world)), turn);
                    acc.P.Add(p.X); acc.P.Add(p.Y); acc.P.Add(p.Z);
                    var n = nrm is { } nn && nn.Length >= (v + 1) * 3 ? Vector3.TransformNormal(new Vector3(nn[v * 3], nn[v * 3 + 1], nn[v * 3 + 2]), normalMatrix) : Vector3.Zero;
                    n = n.LengthSquared() > 0 ? Vector3.Normalize(Vector3.TransformNormal(ToViewer(n), turn)) : Vector3.Zero;
                    acc.N.Add(n.X); acc.N.Add(n.Y); acc.N.Add(n.Z);
                    if (uv is { } uu && uu.Length >= (v + 1) * 2) { acc.U.Add(uu[v * 2]); acc.U.Add(1f - uu[v * 2 + 1]); }
                    else { acc.U.Add(0); acc.U.Add(0); }
                    if (skin is null) continue;
                    var influences = new List<(int, float)>(4);
                    foreach (var (joints, weights) in sets)
                        for (int k = 0; k < 4; k++)
                        {
                            float joint = joints[v * 4 + k], weight = weights[v * 4 + k];
                            if (!(weight > 0) || !float.IsFinite(weight)) continue;
                            if (joint >= skin.Names.Length) { _refusal = ModelRefusals.SkinInvalid; _detail = name; return null; }
                            int same = influences.FindIndex(i => i.Item1 == (int)joint);
                            if (same < 0) influences.Add(((int)joint, weight));
                            else influences[same] = ((int)joint, influences[same].Item2 + weight);
                        }
                    // the four strongest of all the sets; only their joints count as used
                    acc.W.Add(influences.Count > ModelWeights.PerVertex
                        ? influences.OrderByDescending(i => i.Item2).Take(ModelWeights.PerVertex).ToArray() : [.. influences]);
                }
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    if (idx[t] >= nv || idx[t + 1] >= nv || idx[t + 2] >= nv || idx[t] < 0 || idx[t + 1] < 0 || idx[t + 2] < 0)
                    { _refusal = ModelRefusals.Unreadable; _detail = "index"; return null; }
                    // a mirrored transform turns the winding round; it is put back so the faces still face out
                    acc.I.Add(baseVertex + idx[t]);
                    acc.I.Add(baseVertex + idx[flip ? t + 2 : t + 1]);
                    acc.I.Add(baseVertex + idx[flip ? t + 1 : t + 2]);
                }
            }
            var kept = order.Where(m => byMaterial[m].I.Count > 0).ToArray();
            ModelSkin? meshSkin = null;
            var faceWeights = new Dictionary<int, ModelWeights>();
            if (skin is not null && kept.Length > 0)
                meshSkin = Bind(skin, kept.Select(m => (m, byMaterial[m].P, byMaterial[m].W)).ToArray(), name, faceWeights);
            var faces = kept.Select(m =>
            {
                var a = byMaterial[m];
                var n = a.N.ToArray();
                if (n.All(x => x == 0)) n = FlatNormals(a.P, a.I);
                return new ModelFace(a.P.ToArray(), n, a.U.ToArray(), a.I.ToArray(), m) { Weights = faceWeights.GetValueOrDefault(m) };
            }).ToArray();
            return faces.Length == 0 ? null : new ModelMesh(name, faces) { Skin = meshSkin };
        }

        /// <summary>A triangle list (4), strip (5) or fan (6).</summary>
        private static bool IsTriangles(int mode) => mode is 4 or 5 or 6;

        /// <summary>A strip's or fan's triangles as a list, wound as glTF 2.0 says (3.7.2.1); one that uses a corner twice has no surface
        /// (strips are joined with them) and is left out.</summary>
        private static int[] Unstripped(int[] idx, int mode)
        {
            var list = new List<int>(Math.Max(0, idx.Length - 2) * 3);
            for (int i = 0; i + 2 < idx.Length; i++)
            {
                var (a, b, c) = mode == 5 ? (idx[i], idx[i + 1 + i % 2], idx[i + 2 - i % 2]) : (idx[i + 1], idx[i + 2], idx[0]);
                if (a == b || b == c || a == c) continue;
                list.Add(a); list.Add(b); list.Add(c);
            }
            return [.. list];
        }

        /// <summary>
        /// A mesh's own skin from the file's: the joints it keeps, each face's weights, and weights for the vertices that have none. As the official
        /// viewer: a joint the skeleton lacks is left out, and of more joints than a mesh may use only the weighted ones stay. A joint the skeleton
        /// lacks that does carry weight stays, so that the file is refused by its name (the .dae reader's rule). A vertex without a weight takes the
        /// weights of the nearest weighted one; a mesh with no weight at all keeps none and is refused.
        /// </summary>
        private ModelSkin Bind(GltfSkin skin, (int Material, List<float> P, List<(int, float)[]> W)[] faces, string name, Dictionary<int, ModelWeights> result)
        {
            int count = skin.Names.Length;
            var used = new bool[count];
            foreach (var f in faces)
                foreach (var list in f.W)
                    foreach (var (joint, _) in list)
                        used[joint] = true;
            _work.Spend(count);
            bool crowded = Enumerable.Range(0, count).Count(j => skin.Known[j] || used[j]) > ModelSkins.MaxJoints;
            var index = new int[count];
            var names = new List<string>();
            var inverse = new List<Matrix4x4>();
            for (int j = 0; j < count; j++)
                if (used[j] || (skin.Known[j] && !crowded))
                {
                    index[j] = names.Count;
                    names.Add(skin.Names[j]);
                    inverse.Add(skin.InverseBind[j]);
                }

            var places = new List<Vector3>();
            var weighted = new List<(int, float)[]>();
            var seen = new HashSet<Vector3>();
            foreach (var f in faces)
                for (int v = 0; v < f.W.Count; v++)
                    if (f.W[v].Length > 0 && seen.Add(Place(f.P, v)))
                    {
                        places.Add(Place(f.P, v));
                        weighted.Add(f.W[v]);
                    }
            if (places.Count == 0)
                return new ModelSkin(names, inverse, Matrix4x4.Identity);

            NearestWeighted? nearest = null;
            var found = new Dictionary<Vector3, int>();
            int unweighted = 0;
            foreach (var f in faces)
            {
                var lists = new (int, float)[f.W.Count][];
                for (int v = 0; v < f.W.Count; v++)
                {
                    var list = f.W[v];
                    if (list.Length == 0)
                    {
                        unweighted++;
                        var at = Place(f.P, v);
                        if (!found.TryGetValue(at, out int n))
                        {
                            nearest ??= new NearestWeighted(places.ToArray(), _work);
                            found[at] = n = nearest.Of(at);
                        }
                        list = weighted[n];
                    }
                    lists[v] = list.Select(i => (index[i.Item1], i.Item2)).ToArray();
                }
                result[f.Material] = ModelWeights.From(lists);
            }
            if (unweighted > 0)
                _warnings.Add((ModelWarnings.SkinUnweightedNearest, $"{name}: {unweighted}"));
            return new ModelSkin(names, inverse, Matrix4x4.Identity);
        }

        private static Vector3 Place(List<float> p, int v) => new(p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);

        /// <summary>Each node's parent: the first node that lists it.</summary>
        private int[] Parents()
        {
            if (_parents is not null) return _parents;
            var nodes = Arr("nodes") ?? [];
            _parents = Enumerable.Repeat(-1, nodes.Length).ToArray();
            for (int i = 0; i < nodes.Length; i++)
                foreach (int child in Node(i).Children)
                    if (child >= 0 && child < nodes.Length && _parents[child] < 0) _parents[child] = i;
            return _parents;
        }

        /// <summary>A skin, read once however many meshes use it; null with the refusal set.</summary>
        private GltfSkin? ReadSkin(int index)
        {
            if (_skins.TryGetValue(index, out var done)) return done;
            SkinsReached++;
            GltfSkin? Invalid(string what) { _refusal ??= ModelRefusals.SkinInvalid; _detail ??= what; return null; }
            var skins = Arr("skins");
            var nodes = Arr("nodes")!;
            if (skins is null || index >= skins.Length || !skins[index].TryGetProperty("joints", out var list) || list.ValueKind != JsonValueKind.Array)
                return Invalid("skin");
            int count = list.GetArrayLength();
            if (count == 0) return Invalid("joints");
            if (count > MaxSkinJoints)
            {
                _refusal = ModelRefusals.SkinTooManyJoints;
                _detail = $"{count} ({ModelSkins.MaxJoints})";
                return null;
            }
            var joints = list.EnumerateArray().Select(e => e.GetInt32()).ToArray();
            if (joints.Any(j => j < 0 || j >= nodes.Length)) return Invalid("joint node");
            var members = joints.ToHashSet();

            float[]? matrices = null;
            if (skins[index].TryGetProperty("inverseBindMatrices", out var ib))
            {
                var acc = Accessor(ib.GetInt32(), out int n, out int ctype, out int width, out _);
                if (acc is null) return null;
                if (n != count || ctype != 5126 || width != 16) return Invalid("inverseBindMatrices");
                matrices = Floats(ib.GetInt32(), 16);
                if (matrices is null) return null;
            }

            var parents = Parents();
            var names = new string[count];
            var targets = new int[count];
            var rest = new Matrix4x4[count];
            for (int i = 0; i < count; i++)
            {
                var node = Node(joints[i]);
                string name = node.Name;
                targets[i] = rig!.Find(name);
                names[i] = targets[i] >= 0 ? rig.NodeName(targets[i]) : name;
                // the joint's rest transform: its own and its parents', up to and with the first parent that is no joint
                var m = node.Local;
                int at = joints[i], steps = 0;
                while (members.Contains(at) && parents[at] >= 0)
                {
                    if (++steps > MaxChain) return Invalid("joint chain");
                    at = parents[at];
                    m *= Node(at).Local;
                }
                _work.Spend(steps + 1);
                rest[i] = m;
            }
            var given = matrices is null ? null : Enumerable.Range(0, count).Select(i => Matrix(matrices.AsSpan(i * 16, 16))).ToArray();
            // the first skin says whether the model stands turned
            _turned ??= GltfSkinMatrices.Turned(names, rest, given);
            var inverse = new Matrix4x4[count];
            for (int i = 0; i < count; i++)
                inverse[i] = GltfSkinMatrices.InverseBind(rig!, targets[i], rest[i], given?[i], _turned.Value);
            return _skins[index] = new GltfSkin(names, targets.Select(t => t >= 0).ToArray(), inverse);
        }

        // glTF stores column-major for column vectors; System.Numerics uses row vectors, so the same order reads as its rows
        private static Matrix4x4 Matrix(ReadOnlySpan<float> v) =>
            new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);

        /// <summary>A JOINTS_0 accessor's values; a component type glTF does not allow for joints gives none, as the official viewer reads it.</summary>
        private float[]? Joints(int index)
        {
            var acc = Accessor(index, out int count, out int ctype, out _, out _);
            if (acc is null) return null;
            if (ctype is 5121 or 5123) return Floats(index, 4, plain: true);
            _work.Spend(count * 4L);
            return new float[count * 4L];
        }

        /// <summary>Normals from the triangles when the file gives none: each vertex the sum of its triangles' faces, normalised.</summary>
        private static float[] FlatNormals(List<float> p, List<int> idx)
        {
            var n = new Vector3[p.Count / 3];
            for (int t = 0; t + 2 < idx.Count; t += 3)
            {
                Vector3 V(int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
                var f = Vector3.Cross(V(idx[t + 1]) - V(idx[t]), V(idx[t + 2]) - V(idx[t]));
                n[idx[t]] += f; n[idx[t + 1]] += f; n[idx[t + 2]] += f;
            }
            return n.SelectMany(v => v.LengthSquared() > 0 ? Normalize(Vector3.Normalize(v)) : [0f, 0f, 1f]).ToArray();
            static float[] Normalize(Vector3 v) => [v.X, v.Y, v.Z];
        }

        private byte[]? Buffer(int index)
        {
            if (_buffers.TryGetValue(index, out var b)) return b;
            var buffers = Arr("buffers");
            if (buffers is null || index < 0 || index >= buffers.Length) { _refusal = ModelRefusals.Unreadable; _detail = "buffer"; return null; }
            var buf = buffers[index];
            byte[]? data = glbBin;
            if (buf.TryGetProperty("uri", out var u))
            {
                var (bytes, problem) = Uri(u.GetString() ?? "");
                if (problem == TextureReasons.FileTooLarge) { _refusal = ModelRefusals.TooLarge; return null; }
                data = bytes;
            }
            if (data is null) { _refusal ??= ModelRefusals.MissingFile; _detail ??= u.ValueKind == JsonValueKind.String ? u.GetString() : "buffer"; return null; }
            _buffers[index] = data;
            return data;
        }

        /// <summary>The bytes a URI stands for: a data URI (base64 or percent-encoded), or a file in the model's folder.</summary>
        private (byte[]? Bytes, string? Problem) Uri(string uri)
        {
            if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = uri.IndexOf(',');
                if (comma < 0)
                    return (null, TextureReasons.Unreadable);
                _work.Spend((uri.Length - comma) / 16);
                return uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                    ? (Convert.FromBase64String(uri[(comma + 1)..]), null) : (PercentDecode(uri[(comma + 1)..]), null);
            }
            string name = System.Uri.UnescapeDataString(uri);
            if (ModelFiles.LeavesFolder(name)) return (null, TextureReasons.Outside);
            return ModelImport.ReadNamed(name, sibling);
        }

        private static byte[] PercentDecode(string text)
        {
            var source = Encoding.UTF8.GetBytes(text);
            var output = new byte[source.Length];
            int n = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] == '%' && i + 2 < source.Length && char.IsAsciiHexDigit((char)source[i + 1]) && char.IsAsciiHexDigit((char)source[i + 2]))
                {
                    output[n++] = (byte)(System.Uri.FromHex((char)source[i + 1]) * 16 + System.Uri.FromHex((char)source[i + 2]));
                    i += 2;
                }
                else
                    output[n++] = source[i];
            }
            return output[..n];
        }

        private (byte[] Data, int Offset, int Length, int Stride)? View(int index)
        {
            var views = Arr("bufferViews");
            if (views is null || index < 0 || index >= views.Length) { _refusal = ModelRefusals.Unreadable; _detail = "bufferView"; return null; }
            var v = views[index];
            var data = Buffer(v.GetProperty("buffer").GetInt32());
            if (data is null) return null;
            int off = v.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0, len = v.GetProperty("byteLength").GetInt32();
            if (off < 0 || len < 0 || (long)off + len > data.Length) { _refusal = ModelRefusals.Unreadable; _detail = "bufferView range"; return null; }
            return (data, off, len, v.TryGetProperty("byteStride", out var s) ? s.GetInt32() : 0);
        }

        private static int ComponentSize(int type) => type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => 0 };

        private static int Width(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 0 };

        /// <summary>An accessor's values as floats (normalised integers mapped to 0..1 or -1..1 unless <paramref name="plain"/>),
        /// <paramref name="want"/> per element; decoded once.</summary>
        private float[]? Floats(int index, int want, bool plain = false)
        {
            var acc = Accessor(index, out int count, out int ctype, out int width, out bool normalized);
            if (acc is not { } a) return null;
            if (width < want) { _refusal = ModelRefusals.Unreadable; _detail = "accessor type"; return null; }
            if (_floats.TryGetValue((index, plain ? -want : want), out var done)) return done;
            int cs = ComponentSize(ctype), stride = a.Stride > 0 ? a.Stride : cs * width;
            // the whole range is checked before anything is made: a count is only a number in the file
            if (count > 0 && a.Offset + (long)(count - 1) * stride + (long)want * cs > a.Data.Length) { _refusal = ModelRefusals.Unreadable; _detail = "accessor range"; return null; }
            _work.Spend((long)count * want);
            normalized &= !plain;
            var output = new float[count * want];
            for (int i = 0; i < count; i++)
                for (int c = 0; c < want; c++)
                {
                    int at = a.Offset + i * stride + c * cs;
                    output[i * want + c] = ctype switch
                    {
                        5126 => BitConverter.ToSingle(a.Data, at),
                        5121 => normalized ? a.Data[at] / 255f : a.Data[at],
                        5120 => normalized ? Math.Max((sbyte)a.Data[at] / 127f, -1f) : (sbyte)a.Data[at],
                        5123 => normalized ? BitConverter.ToUInt16(a.Data, at) / 65535f : BitConverter.ToUInt16(a.Data, at),
                        5122 => normalized ? Math.Max(BitConverter.ToInt16(a.Data, at) / 32767f, -1f) : BitConverter.ToInt16(a.Data, at),
                        _ => BitConverter.ToUInt32(a.Data, at),
                    };
                }
            return _floats[(index, plain ? -want : want)] = output;
        }

        private int[]? Ints(int index)
        {
            var acc = Accessor(index, out int count, out int ctype, out _, out _);
            if (acc is not { } a) return null;
            if (_ints.TryGetValue(index, out var done)) return done;
            int cs = ComponentSize(ctype), stride = a.Stride > 0 ? a.Stride : cs;
            if (count > 0 && a.Offset + (long)(count - 1) * stride + cs > a.Data.Length) { _refusal = ModelRefusals.Unreadable; _detail = "index range"; return null; }
            _work.Spend(count);
            var output = new int[count];
            for (int i = 0; i < count; i++)
            {
                int at = a.Offset + i * stride;
                long v = ctype switch { 5121 => a.Data[at], 5123 => BitConverter.ToUInt16(a.Data, at), 5125 => BitConverter.ToUInt32(a.Data, at), _ => -1 };
                if (v < 0 || v > int.MaxValue) { _refusal = ModelRefusals.Unreadable; _detail = "index type"; return null; }
                output[i] = (int)v;
            }
            return _ints[index] = output;
        }

        private (byte[] Data, int Offset, int Length, int Stride)? Accessor(int index, out int count, out int ctype, out int width, out bool normalized)
        {
            count = 0; ctype = 0; width = 0; normalized = false;
            if (!_accessorInfos.TryGetValue(index, out var info))
            {
                var accs = Arr("accessors");
                if (accs is null || index < 0 || index >= accs.Length) { _refusal = ModelRefusals.Unreadable; _detail = "accessor"; return null; }
                var a = accs[index];
                int n = a.GetProperty("count").GetInt32(), type = a.GetProperty("componentType").GetInt32();
                int w = Width(a.GetProperty("type").GetString() ?? "");
                bool norm = a.TryGetProperty("normalized", out var nz) && nz.GetBoolean();
                if (n < 0 || w == 0 || ComponentSize(type) == 0 || a.TryGetProperty("sparse", out _)) { _refusal = ModelRefusals.Unreadable; _detail = "accessor kind"; return null; }
                if (Int(a, "bufferView") is not { } bv) { _refusal = ModelRefusals.Unreadable; _detail = "accessor without data"; return null; }
                var view = View(bv);
                if (view is not { } v) return null;
                int off = Int(a, "byteOffset") ?? 0;
                if (off < 0 || off > v.Length || v.Stride < 0) { _refusal = ModelRefusals.Unreadable; _detail = "accessor offset"; return null; }
                _accessorInfos[index] = info = new AccessorInfo(n, type, w, norm, v.Data, v.Offset + off, v.Length - off, v.Stride);
            }
            (count, ctype, width, normalized) = (info.Count, info.ComponentType, info.Width, info.Normalized);
            return (info.Data, info.Offset, info.Length, info.Stride);
        }

        private List<ModelImage> ReadImages()
        {
            var list = new List<ModelImage>();
            if (Arr("images") is not { } images) return list;
            int i = 0;
            foreach (var img in images)
            {
                string name = img.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s : $"image{i}";
                byte[]? bytes = null;
                string? problem = TextureReasons.Damaged;
                if (img.TryGetProperty("bufferView", out var bv))
                {
                    if (View(bv.GetInt32()) is { } v)
                    {
                        // images over one view share its bytes
                        int at = bv.GetInt32();
                        if (!_imageViews.TryGetValue(at, out var cut))
                        {
                            _work.Spend(v.Length / 16);
                            _imageViews[at] = cut = v.Data[v.Offset..(v.Offset + v.Length)];
                        }
                        (bytes, problem) = (cut, null);
                    }
                }
                else if (img.TryGetProperty("uri", out var u))
                {
                    string uri = u.GetString() ?? "";
                    (bytes, problem) = Uri(uri);
                    if (!uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && name == $"image{i}")
                        name = Path.GetFileNameWithoutExtension(System.Uri.UnescapeDataString(uri));
                }
                _refusal = null; _detail = null;   // a missing image leaves its faces untextured; it does not stop the model
                list.Add(new ModelImage(name, bytes ?? []) { Problem = problem });
                i++;
            }
            return list;
        }

        private List<ModelMaterial> ReadMaterials(List<ModelImage> images)
        {
            var list = new List<ModelMaterial>();
            if (Arr("materials") is not { } mats) return list;
            int i = 0;
            foreach (var m in mats)
            {
                string name = m.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s : $"material{i}";
                var color = Vector4.One; int baseImage = -1, mrImage = -1, normalImage = -1, emissiveImage = -1;
                float metallic = 1, roughness = 1;
                string? baseProblem = null, baseName = null;
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (pbr.TryGetProperty("baseColorFactor", out var f) && f.GetArrayLength() == 4)
                        color = new Vector4(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
                    baseImage = TextureImage(pbr, "baseColorTexture");
                    if (baseImage < 0 || baseImage >= images.Count)
                        (baseImage, baseProblem, baseName) = WhyNoImage(pbr, "baseColorTexture", images, name);
                    mrImage = TextureImage(pbr, "metallicRoughnessTexture");
                    if (pbr.TryGetProperty("metallicFactor", out var mf)) metallic = mf.GetSingle();
                    if (pbr.TryGetProperty("roughnessFactor", out var rf)) roughness = rf.GetSingle();
                }
                normalImage = TextureImage(m, "normalTexture");
                emissiveImage = TextureImage(m, "emissiveTexture");
                var emissive = m.TryGetProperty("emissiveFactor", out var ef) ? Vec3(ef) : Vector3.Zero;
                string alphaMode = m.TryGetProperty("alphaMode", out var am) ? am.GetString() ?? "OPAQUE" : "OPAQUE";
                float cutoff = m.TryGetProperty("alphaCutoff", out var ac) ? ac.GetSingle() : 0.5f;
                bool doubleSided = m.TryGetProperty("doubleSided", out var ds) && ds.GetBoolean();
                list.Add(new ModelMaterial(name, color, baseImage, doubleSided, metallic, roughness, mrImage, normalImage, emissiveImage, emissive, alphaMode, cutoff)
                    { BaseColorProblem = baseProblem, BaseColorName = baseName });
                i++;
            }
            return list;
        }

        /// <summary>Why a texture a material names gives no image, and what to call it: the image an extension names (its format is then
        /// one the viewer does not read), else the material.</summary>
        private (int Image, string? Problem, string? Name) WhyNoImage(JsonElement owner, string property, List<ModelImage> images, string material)
        {
            if (!owner.TryGetProperty(property, out var t))
                return (-1, null, null);
            var textures = Arr("textures");
            int index = t.TryGetProperty("index", out var ti) ? ti.GetInt32() : -1;
            if (textures is null || index < 0 || index >= textures.Length)
                return (-1, TextureReasons.BadReference, material);
            var texture = textures[index];
            if (!texture.TryGetProperty("source", out _) && texture.TryGetProperty("extensions", out var ext) && ext.ValueKind == JsonValueKind.Object)
                foreach (var e in ext.EnumerateObject())
                    if (e.Value.ValueKind == JsonValueKind.Object && e.Value.TryGetProperty("source", out var s) && s.GetInt32() is var at && at >= 0 && at < images.Count)
                        return (at, TextureReasons.Extension, images[at].Name);
            return (-1, TextureReasons.BadReference, material);
        }

        private int TextureImage(JsonElement owner, string property)
        {
            if (!owner.TryGetProperty(property, out var t) || !t.TryGetProperty("index", out var ti)) return -1;
            var textures = Arr("textures");
            int index = ti.GetInt32();
            if (textures is null || index < 0 || index >= textures.Length) return -1;
            return textures[index].TryGetProperty("source", out var src) ? src.GetInt32() : -1;
        }
    }
}
