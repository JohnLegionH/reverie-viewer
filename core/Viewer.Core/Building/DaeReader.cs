// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;
using Viewer.Core.Avatars;

namespace Viewer.Core.Building;

/// <summary>
/// Reads COLLADA 1.4 models (.dae) for upload, following the COLLADA 1.4.1 specification (Khronos): the visual scene's nodes with their
/// transforms (matrix, translate, rotate, scale), each instanced geometry's triangles, tristrips, trifans, polylists and polygons (one face per material
/// symbol; lines and linestrips carry no surface and are left out with a warning), and the effects' diffuse colour or texture image. The asset's unit scales positions; its up axis turns Y_UP and X_UP models to
/// the viewer's z up, as the official viewer's importer does. External entities and DTDs are not read.
/// <para>A geometry with a controller's skin is a rigged mesh, read only when the avatar skeleton is given (else the file is refused). As the
/// official viewer does (lldaeloader.cpp, LLDAELoader::processDomModel; behaviour only, no code copied), it is worn where the file's bind shape
/// and inverse bind matrices put the file's own positions: no node transform, unit or up axis changes them. The unit and up axis still turn and
/// scale the positions the object is sized from, so the bind shape first takes them back. Joint position overrides are not read (the official
/// viewer sends them only on request).</para>
/// </summary>
public static class DaeReader
{
    /// <summary>The most nodes one file's scene may lead to, instances counted each time: nodes that instance each other double at every step.</summary>
    private const int MaxVisitedNodes = 1_000_000;

    public static ImportedModel Read(byte[] file, Func<string, byte[]?> sibling, AvatarRig? rig = null)
    {
        ModelMeasure.Xml(file);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ModelImport.MaxFileBytes };
        XDocument doc;
        using (var stream = new MemoryStream(file))
        using (var xr = XmlReader.Create(stream, settings))
            doc = XDocument.Load(xr);
        var root = doc.Root!;
        XNamespace ns = root.Name.Namespace;
        XName N(string local) => ns + local;
        var shared = new Shared();

        if (rig is null && (root.Descendants(N("instance_controller")).Any() || root.Descendants(N("skin")).Any()))
            return ImportedModel.Refused(ModelRefusals.Rigged);

        // the asset's unit and up axis
        var asset = root.Element(N("asset"));
        float unit = float.TryParse((string?)asset?.Element(N("unit"))?.Attribute("meter"), NumberStyles.Float, CultureInfo.InvariantCulture, out var u) && u > 0 ? u : 1f;
        string up = ((string?)asset?.Element(N("up_axis")) ?? "Y_UP").Trim();
        var axis = up switch
        {
            "Z_UP" => Matrix4x4.Identity,
            "X_UP" => Matrix4x4.CreateRotationY(MathF.PI / 2),
            _ => Matrix4x4.CreateRotationX(MathF.PI / 2),   // y up to z up: (x, y, z) -> (x, -z, y)
        };
        var rootTransform = Matrix4x4.CreateScale(unit) * axis;

        var byId = root.Descendants().Where(e => e.Attribute("id") is not null).GroupBy(e => (string)e.Attribute("id")!).ToDictionary(g => g.Key, g => g.First());
        XElement? Ref(string? url) => url is { Length: > 1 } && url[0] == '#' && byId.TryGetValue(url[1..], out var e) ? e : null;

        // images and materials
        var images = new List<ModelImage>();
        var imageIndex = new Dictionary<XElement, int>();
        int ImageOf(XElement image)
        {
            if (imageIndex.TryGetValue(image, out var i)) return i;
            string path = ((string?)image.Descendants(N("init_from")).FirstOrDefault() ?? "").Trim();
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) path = path[7..];
            path = Uri.UnescapeDataString(path).Replace('\\', '/');
            string name = path[(path.LastIndexOf('/') + 1)..];
            var (bytes, problem) = ModelImport.ReadNamed(path, sibling);
            i = images.Count;
            images.Add(new ModelImage(Path.GetFileNameWithoutExtension(name), bytes ?? []) { Problem = problem });
            imageIndex[image] = i;
            return i;
        }
        var materials = new List<ModelMaterial>();
        var materialIndex = new Dictionary<string, int>();
        int MaterialOf(string? url)
        {
            if (url is null) return -1;
            if (materialIndex.TryGetValue(url, out var i)) return i;
            var mat = Ref(url);
            var effect = Ref((string?)mat?.Element(N("instance_effect"))?.Attribute("url"));
            var color = Vector4.One; int image = -1; string? missing = null;
            var diffuse = effect?.Descendants(N("diffuse")).FirstOrDefault();
            if (diffuse?.Element(N("color")) is { } c && Floats(c.Value, 16) is { Length: >= 3 } cv)
                color = new Vector4(cv[0], cv[1], cv[2], cv.Length > 3 ? cv[3] : 1f);
            if (diffuse?.Element(N("texture")) is { } tex)
            {
                // texture -> sampler2D newparam -> surface newparam -> image (COLLADA 1.4.1 profile_COMMON), or the image's id directly
                string sid = (string?)tex.Attribute("texture") ?? "";
                var newparams = effect!.Descendants(N("newparam")).ToDictionary(p => (string?)p.Attribute("sid") ?? "", p => p);
                string? surface = newparams.TryGetValue(sid, out var sp) ? ((string?)sp.Descendants(N("source")).FirstOrDefault())?.Trim() : null;
                string? imageId = surface is not null && newparams.TryGetValue(surface, out var sf) ? ((string?)sf.Descendants(N("init_from")).FirstOrDefault())?.Trim() : sid;
                if (imageId is not null && byId.TryGetValue(imageId, out var img) && img.Name == N("image"))
                {
                    image = ImageOf(img);
                    color = Vector4.One;   // a textured diffuse is drawn with the texture alone
                }
                else
                    missing = TextureReasons.BadReference;
            }
            i = materials.Count;
            string materialName = (string?)mat?.Attribute("name") ?? (string?)mat?.Attribute("id") ?? $"material{i}";
            materials.Add(new ModelMaterial(materialName, color, image) { BaseColorProblem = missing, BaseColorName = missing is null ? null : materialName });
            materialIndex[url] = i;
            return i;
        }

        var meshes = new List<ModelMesh>();
        var warnings = new List<(string Key, string? Detail)>();
        var scene = Ref((string?)root.Element(N("scene"))?.Element(N("instance_visual_scene"))?.Attribute("url"))
            ?? root.Element(N("library_visual_scenes"))?.Element(N("visual_scene"));
        if (scene is null)
            return ImportedModel.Refused(ModelRefusals.NoGeometry);

        // the skinned geometries: the first skin of each
        var skins = new Dictionary<XElement, XElement>();
        foreach (var skin in root.Elements(N("library_controllers")).Elements(N("controller")).Elements(N("skin")))
            if (Ref((string?)skin.Attribute("source")) is { } source)
                skins.TryAdd(source, skin);
        var rigged = new HashSet<XElement>();   // the skins already made into a mesh
        var joints = rig is null ? null : new JointNames(root, ns, rig);
        string? badSkin = null;   // the name of a mesh whose skin cannot be read

        void Instance(XElement node, XElement instance, XElement? geometry, XElement? skin, Matrix4x4 world)
        {
            if (geometry is null) return;
            shared.Scan(geometry);
            if (geometry.Element(N("mesh")) is not { } mesh) return;
            if (skin is not null && !rigged.Add(skin)) return;   // a skin is one mesh however often it is instanced
            shared.Work.Spend(1);
            string name = (string?)node.Attribute("name") ?? (string?)geometry.Attribute("name") ?? $"mesh{meshes.Count}";
            if (!shared.Bindings.TryGetValue(instance, out var bind))
                shared.Bindings[instance] = bind = instance.Descendants(N("instance_material")).ToDictionary(m => (string?)m.Attribute("symbol") ?? "", m => (string?)m.Attribute("target"));
            int Material(string? sym) => MaterialOf(sym is not null && bind.TryGetValue(sym, out var t) ? t : null);
            if (mesh.Elements().Any(e => e.Name.LocalName is "lines" or "linestrips"))
                warnings.Add((ModelWarnings.PartsLeftOut, name));
            if (skin is null)
            {
                var faces = ReadMesh(mesh, world, Material, null, ns, Ref, shared);
                if (faces.Count > 0)
                    meshes.Add(new ModelMesh(name, faces));
                return;
            }
            shared.SkinsReached++;
            if (ReadSkin(skin, ns, Ref, joints!, shared) is not { } read)
            {
                badSkin ??= name;
                return;
            }
            // the node's transform does not apply; the unit and up axis size the object, and the bind shape takes them back
            var skinned = ReadMesh(mesh, rootTransform, Material, read.Weights, ns, Ref, shared);
            if (!Matrix4x4.Invert(rootTransform, out var back))
                badSkin ??= name;
            else if (skinned.Count > 0)
                meshes.Add(new ModelMesh(name, skinned) { Skin = read.Skin with { BindShape = back * read.Skin.BindShape, Plain = back * world } });
        }

        int visited = 0;
        void Visit(XElement node, Matrix4x4 parent, int depth)
        {
            if (depth > 64) return;
            if (++visited > MaxVisitedNodes) throw new InvalidDataException("too many nodes");
            if (!shared.Locals.TryGetValue(node, out var local))
                shared.Locals[node] = local = Local(node, ns);
            shared.Scan(node);
            var world = local * parent;
            foreach (var ig in node.Elements(N("instance_geometry")))
            {
                var geometry = Ref((string?)ig.Attribute("url"));
                if (geometry is not null)
                    Instance(node, ig, geometry, skins.GetValueOrDefault(geometry), world);
            }
            foreach (var ic in node.Elements(N("instance_controller")))
            {
                var controller = Ref((string?)ic.Attribute("url"));
                if (controller is not null) shared.Scan(controller);
                var skin = controller?.Element(N("skin"));
                var geometry = Ref((string?)skin?.Attribute("source"));
                if (geometry is not null) shared.Scan(geometry);
                if (skin is null || geometry?.Element(N("mesh")) is null)   // no controller, a morph, or a skin of no mesh
                    badSkin ??= (string?)node.Attribute("name") ?? "";
                else
                    Instance(node, ic, geometry, skin, world);
            }
            foreach (var child in node.Elements(N("node"))) Visit(child, world, depth + 1);
            foreach (var inst in node.Elements(N("instance_node")))
                if (Ref((string?)inst.Attribute("url")) is { } target) Visit(target, world, depth + 1);
        }
        try
        {
            foreach (var node in scene.Elements(N("node"))) Visit(node, rootTransform, 0);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not ModelFileTooLargeException && shared.SkinsReached > 0)
        {
            return ImportedModel.Refused(ModelRefusals.Unreadable, e.GetType().Name) with { SkinsReached = shared.SkinsReached };
        }
        // the file's other images are read too, so that the upload window can name every one it does not send
        foreach (var image in root.Elements(N("library_images")).Elements(N("image")))
            ImageOf(image);
        if (badSkin is not null)
            return ImportedModel.Refused(ModelRefusals.SkinInvalid, badSkin) with { SkinsReached = shared.SkinsReached };
        return new ImportedModel(meshes, materials, images) { SkinsReached = shared.SkinsReached, Warnings = warnings };
    }

    /// <summary>What the file's meshes and skins share, each parsed once, and the work the file has caused.</summary>
    private sealed class Shared
    {
        public readonly ModelWork Work = new();
        public readonly Dictionary<XElement, float[]> Floats = [];
        public readonly Dictionary<XElement, int[]> Ints = [];
        public readonly Dictionary<XElement, string[]> Words = [];
        public readonly Dictionary<XElement, Matrix4x4> Locals = [];
        public readonly Dictionary<XElement, Dictionary<string, string?>> Bindings = [];
        public readonly Dictionary<XElement, int> Children = [];
        public readonly Dictionary<string, Source?> Sources = [];
        public int SkinsReached;

        /// <summary>Spends a walk through an element's children: looking for one by name passes them all, each time the element is used.</summary>
        public void Scan(XElement e)
        {
            if (!Children.TryGetValue(e, out int n)) Children[e] = n = e.Elements().Count();
            Work.Spend(1 + n);
        }

        public float[] FloatsOf(XElement e)
        {
            if (Floats.TryGetValue(e, out var v)) return v;
            string text = e.Value;
            Work.Spend(Count(text));   // counted before anything is made of it
            v = ParseFloats(text);
            return Floats[e] = v;
        }

        public int[] IntsOf(XElement? e)
        {
            if (e is null) return [];
            if (Ints.TryGetValue(e, out var v)) return v;
            string text = e.Value;
            Work.Spend(Count(text));
            v = ParseInts(text);
            return Ints[e] = v;
        }

        public string[] WordsOf(XElement e)
        {
            if (Words.TryGetValue(e, out var v)) return v;
            string text = e.Value;
            Work.Spend(Count(text));
            v = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return Words[e] = v;
        }
    }

    /// <summary>The next word of <paramref name="text"/> from <paramref name="at"/>, without making a string of it.</summary>
    private static bool Next(string text, ref int at, out ReadOnlySpan<char> word)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        int from = at;
        while (at < text.Length && !char.IsWhiteSpace(text[at])) at++;
        word = text.AsSpan(from, at - from);
        return word.Length > 0;
    }

    private static int Count(string text)
    {
        int at = 0, n = 0;
        while (Next(text, ref at, out _)) n++;
        return n;
    }

    private static float[] ParseFloats(string text)
    {
        var values = new float[Count(text)];
        for (int i = 0, at = 0; Next(text, ref at, out var word); i++)
            values[i] = float.Parse(word, NumberStyles.Float, CultureInfo.InvariantCulture);
        return values;
    }

    private static int[] ParseInts(string text)
    {
        var values = new int[Count(text)];
        for (int i = 0, at = 0; Next(text, ref at, out var word); i++)
            values[i] = int.Parse(word, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return values;
    }

    /// <summary>A short list of numbers (a colour, a matrix): none when it holds more than <paramref name="most"/>.</summary>
    private static float[] Floats(string text, int most) => Count(text) > most ? [] : ParseFloats(text);

    /// <summary>A node's own transform: its elements applied in document order (COLLADA's column-vector matrices, read here as row vectors).</summary>
    private static Matrix4x4 Local(XElement node, XNamespace ns)
    {
        var m = Matrix4x4.Identity;
        foreach (var e in node.Elements())
        {
            Matrix4x4? step = e.Name.LocalName switch
            {
                "matrix" when Floats(e.Value, 16) is { Length: 16 } v => Matrix4x4.Transpose(new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15])),
                "translate" when Floats(e.Value, 16) is { Length: 3 } v => Matrix4x4.CreateTranslation(v[0], v[1], v[2]),
                "scale" when Floats(e.Value, 16) is { Length: 3 } v => Matrix4x4.CreateScale(v[0], v[1], v[2]),
                "rotate" when Floats(e.Value, 16) is { Length: 4 } v && new Vector3(v[0], v[1], v[2]).LengthSquared() > 0 =>
                    Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(new Vector3(v[0], v[1], v[2])), v[3] * MathF.PI / 180f),
                _ => null,
            };
            // the later element applies first to the vertex (it is innermost), so with row vectors it goes on the left
            if (step is { } s) m = s * m;
        }
        return m;
    }

    /// <summary>A source's values as its accessor reads them: element <c>index</c> starts at the accessor's offset plus that many strides.</summary>
    private sealed class Source(float[] data, int offset, int stride)
    {
        public float At(int index, int component)
        {
            long at = offset + (long)index * stride + component;
            return index >= 0 && at >= 0 && at < data.Length ? data[at] : 0f;
        }
    }

    /// <summary>A source's accessor offset and stride; <paramref name="stride"/> when it states none.</summary>
    private static (int Offset, int Stride) Accessor(XElement source, XNamespace ns, int stride)
    {
        var accessor = source.Element(ns + "technique_common")?.Element(ns + "accessor");
        return ((int?)accessor?.Attribute("offset") ?? 0, Math.Max(1, (int?)accessor?.Attribute("stride") ?? stride));
    }

    /// <summary>Which joint a skin's joint entry means. A file lists joints by sid or by node id, and names them either way: the entry itself,
    /// or else the name or sid of the node it leads to, whichever the skeleton knows.</summary>
    private sealed class JointNames(XElement root, XNamespace ns, AvatarRig rig)
    {
        private readonly ILookup<string, XElement> _byId = Index(root, ns, "id");
        private readonly ILookup<string, XElement> _bySid = Index(root, ns, "sid");

        private static ILookup<string, XElement> Index(XElement root, XNamespace ns, string attribute) =>
            root.Descendants(ns + "node").Where(e => e.Attribute(attribute) is not null).ToLookup(e => (string)e.Attribute(attribute)!);

        public string Name(string entry, bool idRef)
        {
            if (rig.Find(entry) >= 0) return entry;
            var node = idRef ? _byId[entry].FirstOrDefault() : _bySid[entry].FirstOrDefault() ?? _byId[entry].FirstOrDefault();
            string? name = (string?)node?.Attribute("name"), sid = (string?)node?.Attribute("sid");
            if (name is not null && rig.Find(name) >= 0) return name;
            if (sid is not null && rig.Find(sid) >= 0) return sid;
            return idRef ? name ?? entry : entry;
        }
    }

    /// <summary>A skin's joints, matrices and each position's weights; null when its parts are missing or do not fit each other. COLLADA writes
    /// column-vector matrices row by row, so each is transposed here.</summary>
    private static (ModelSkin Skin, IReadOnlyList<(int, float)>[] Weights)? ReadSkin(XElement skin, XNamespace ns, Func<string?, XElement?> reference, JointNames names, Shared shared)
    {
        XName N(string local) => ns + local;
        XElement? Input(XElement? of, string semantic) => of?.Elements(N("input")).FirstOrDefault(i => (string?)i.Attribute("semantic") == semantic);
        // every look for a child by name passes all of them, each time a skin uses the element: many skins may share one
        XElement? Scanned(XElement? e)
        {
            if (e is not null) shared.Scan(e);
            return e;
        }
        XElement? SourceOf(XElement? input) => Scanned(reference((string?)input?.Attribute("source")));
        Scanned(skin);

        var bindShape = Matrix4x4.Identity;
        if (skin.Element(N("bind_shape_matrix")) is { } shape)
        {
            if (Floats(shape.Value, 16) is not { Length: 16 } s) return null;
            bindShape = Transposed(s, 0);
        }

        var jointsElement = Scanned(skin.Element(N("joints")));
        var jointSource = SourceOf(Input(jointsElement, "JOINT"));
        bool idRef = jointSource?.Element(N("Name_array")) is null;
        var array = jointSource?.Element(N(idRef ? "IDREF_array" : "Name_array"));
        var matrixSource = SourceOf(Input(jointsElement, "INV_BIND_MATRIX"));
        var matrices = matrixSource?.Element(N("float_array"));
        if (array is null || matrices is null) return null;
        var entries = shared.WordsOf(array);
        var values = shared.FloatsOf(matrices);
        var (matrixAt, matrixStride) = Accessor(matrixSource!, ns, 16);
        // one matrix for each joint, the last one whole, and no values past the last stride
        if (entries.Length == 0 || matrixAt < 0 || matrixStride < 16 || matrixAt + (entries.Length - 1L) * matrixStride + 16 > values.Length
            || values.Length > matrixAt + (long)entries.Length * matrixStride) return null;
        shared.Work.Spend(entries.Length * 16L);
        var inverse = new Matrix4x4[entries.Length];
        for (int i = 0; i < inverse.Length; i++)
            inverse[i] = Transposed(values, matrixAt + i * matrixStride);

        var lists = Scanned(skin.Element(N("vertex_weights")));
        var jointInput = Input(lists, "JOINT");
        var weightInput = Input(lists, "WEIGHT");
        var weightSource = SourceOf(weightInput);
        var weightArray = weightSource?.Element(N("float_array"));
        if (lists is null || jointInput is null || weightInput is null || weightArray is null) return null;
        int jointAt = (int?)jointInput.Attribute("offset") ?? 0, weightAt = (int?)weightInput.Attribute("offset") ?? 0;
        long width = lists.Elements(N("input")).Max(i => (long)((int?)i.Attribute("offset") ?? 0)) + 1;
        if (jointAt < 0 || weightAt < 0 || width > 16) return null;
        var weights = shared.FloatsOf(weightArray);
        var (weightFrom, weightStride) = Accessor(weightSource!, ns, 1);
        if (weightFrom < 0) return null;
        var counts = shared.IntsOf(lists.Element(N("vcount")));
        var v = shared.IntsOf(lists.Element(N("v")));
        // the counts must use the list exactly
        long total = 0;
        foreach (int c in counts)
        {
            if (c < 0) return null;
            total += c;
        }
        if (total > v.Length || total * width != v.Length) return null;
        shared.Work.Spend(total + counts.Length);   // many skins may share one list
        var perPosition = new IReadOnlyList<(int, float)>[counts.Length];
        long at = 0;
        for (int p = 0; p < counts.Length; p++)
        {
            var list = new List<(int, float)>(counts[p]);
            for (int k = 0; k < counts[p]; k++, at += width)
            {
                int joint = v[at + jointAt], weight = v[at + weightAt];
                // -1 binds to the bind shape, which is no joint; it is left out as the official viewer leaves it
                long valueAt = weightFrom + (long)weight * weightStride;
                if (joint < -1 || joint >= entries.Length || weight < 0 || valueAt >= weights.Length) return null;
                float value = weights[valueAt];
                if (joint >= 0 && value > 0 && float.IsFinite(value))
                    list.Add((joint, value));
            }
            // cut here, once per position: every vertex made from it sorts its list again (ModelWeights.From)
            perPosition[p] = list.Count > ModelWeights.PerVertex ? list.OrderByDescending(i => i.Item2).Take(ModelWeights.PerVertex).ToArray() : list;
        }
        // each name is looked up for every skin that lists it, and a short entry may stand for a node with a huge one
        var jointNames = entries.Select(e =>
        {
            string name = names.Name(e, idRef);
            shared.Work.Spend(e.Length + name.Length);
            return name;
        }).ToArray();
        return (new ModelSkin(jointNames, inverse, bindShape), perPosition);
    }

    private static Matrix4x4 Transposed(float[] v, int at) => new(
        v[at], v[at + 4], v[at + 8], v[at + 12], v[at + 1], v[at + 5], v[at + 9], v[at + 13],
        v[at + 2], v[at + 6], v[at + 10], v[at + 14], v[at + 3], v[at + 7], v[at + 11], v[at + 15]);

    /// <summary>A mesh's faces with the positions put through <paramref name="world"/>. With <paramref name="weights"/> (one list per position of
    /// the file) every vertex takes its position's weights.</summary>
    private static List<ModelFace> ReadMesh(XElement mesh, Matrix4x4 world, Func<string?, int> material, IReadOnlyList<(int, float)>[]? weights,
        XNamespace ns, Func<string?, XElement?> reference, Shared shared)
    {
        XName N(string local) => ns + local;
        Source? SourceOf(string? url)
        {
            if (url is null) return null;
            if (!shared.Sources.TryGetValue(url, out var source)) shared.Sources[url] = source = Parse(url);
            return source;
        }
        Source? Parse(string url)
        {
            var s = reference(url);
            if (s is null) return null;
            if (s.Name == N("vertices"))
                s = reference((string?)s.Elements(N("input")).FirstOrDefault(i => (string?)i.Attribute("semantic") == "POSITION")?.Attribute("source"));
            var arr = s?.Element(N("float_array"));
            if (arr is null) return null;
            var (offset, stride) = Accessor(s!, ns, 3);
            return new Source(shared.FloatsOf(arr), offset, stride);
        }
        Matrix4x4.Invert(world, out var inv);
        var normalMatrix = Matrix4x4.Transpose(inv);
        bool flip = world.GetDeterminant() < 0;
        var groups = new Dictionary<int, (List<float> P, List<float> Nm, List<float> U, List<int> I, Dictionary<(Source, int, Source?, int, Source?, int), int> Seen, List<int> From)>();
        var order = new List<int>();
        shared.Scan(mesh);
        foreach (var prim in mesh.Elements().Where(e => e.Name.LocalName is "triangles" or "tristrips" or "trifans" or "polylist" or "polygons"))
        {
            shared.Scan(prim);
            var inputs = prim.Elements(N("input")).Select(i => (Semantic: (string?)i.Attribute("semantic") ?? "", Source: (string?)i.Attribute("source"),
                Offset: (int?)i.Attribute("offset") ?? 0, Set: (int?)i.Attribute("set") ?? 0)).ToArray();
            if (inputs.Length == 0) continue;
            int width = inputs.Max(i => i.Offset) + 1;
            var vertex = inputs.FirstOrDefault(i => i.Semantic == "VERTEX");
            if (vertex.Source is null) continue;
            var positions = SourceOf(vertex.Source);
            var normalInput = inputs.FirstOrDefault(i => i.Semantic == "NORMAL");
            var normals = normalInput.Source is null ? null : SourceOf(normalInput.Source);
            var uvInput = inputs.Where(i => i.Semantic == "TEXCOORD").OrderBy(i => i.Set).FirstOrDefault();
            var uvs = uvInput.Source is null ? null : SourceOf(uvInput.Source);
            if (positions is null) continue;
            // the polygons as lists of index tuples
            var polygons = new List<int[]>();
            if (prim.Name.LocalName == "polygons")
                polygons.AddRange(prim.Elements(N("p")).Select(shared.IntsOf));
            else if (prim.Name.LocalName is "tristrips" or "trifans")
            {
                if (width <= 0 || width > 64) continue;
                // each <p> is one strip or fan, unrolled into triangles wound as the strip or fan is (COLLADA 1.4.1; glTF's rule is the same)
                bool fan = prim.Name.LocalName == "trifans";
                foreach (var element in prim.Elements(N("p")))
                {
                    var p = shared.IntsOf(element);
                    int corners = p.Length / width;
                    shared.Work.Spend(1 + 3L * p.Length);   // counted before the triangles are made
                    for (int i = 0; i + 2 < corners; i++)
                    {
                        var (a, b, c) = fan ? (i + 1, i + 2, 0) : (i, i + 1 + i % 2, i + 2 - i % 2);
                        // a repeated position joins one run of a strip to the next and has no surface
                        int pa = p[a * width + vertex.Offset], pb = p[b * width + vertex.Offset], pc = p[c * width + vertex.Offset];
                        if (pa == pb || pb == pc || pa == pc) continue;
                        var triangle = new int[3 * width];
                        Array.Copy(p, a * width, triangle, 0, width);
                        Array.Copy(p, b * width, triangle, width, width);
                        Array.Copy(p, c * width, triangle, 2 * width, width);
                        polygons.Add(triangle);
                    }
                }
            }
            else
            {
                var p = shared.IntsOf(prim.Element(N("p")));
                if (width <= 0 || width > 64) continue;
                int[] counts = prim.Name.LocalName == "polylist" ? shared.IntsOf(prim.Element(N("vcount"))) : Enumerable.Repeat(3, p.Length / (3 * width)).ToArray();
                shared.Work.Spend((long)p.Length + counts.Length);
                int at = 0;
                foreach (int c in counts)
                {
                    if (at + c * width > p.Length) break;
                    if (c < 0) break;
                    polygons.Add(p[at..(at + c * width)]);
                    at += c * width;
                }
            }
            int mat = material((string?)prim.Attribute("material"));
            if (!groups.TryGetValue(mat, out var g))
            {
                g = ([], [], [], [], [], []);
                groups[mat] = g;
                order.Add(mat);
            }
            int Vertex(int[] poly, int corner)
            {
                int pi = poly[corner * width + vertex.Offset];
                int ni = normalInput.Source is null ? -1 : poly[corner * width + normalInput.Offset];
                int ti = uvInput.Source is null ? -1 : poly[corner * width + uvInput.Offset];
                // one vertex only for the same elements of the same sources: blocks may number their own normals and texture coordinates
                var key = (positions, pi, normals, ni, uvs, ti);
                if (g.Seen.TryGetValue(key, out var existing)) return existing;
                var pos = (Vector3.Transform(new Vector3(positions.At(pi, 0), positions.At(pi, 1), positions.At(pi, 2)), world));
                g.P.Add(pos.X); g.P.Add(pos.Y); g.P.Add(pos.Z);
                var n = normals is not null && ni >= 0 ? Vector3.TransformNormal(new Vector3(normals.At(ni, 0), normals.At(ni, 1), normals.At(ni, 2)), normalMatrix) : Vector3.UnitZ;
                n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitZ;
                g.Nm.Add(n.X); g.Nm.Add(n.Y); g.Nm.Add(n.Z);
                g.U.Add(uvs is not null && ti >= 0 ? uvs.At(ti, 0) : 0f); g.U.Add(uvs is not null && ti >= 0 ? uvs.At(ti, 1) : 0f);
                int index = g.P.Count / 3 - 1;
                g.Seen[key] = index;
                g.From.Add(pi);
                return index;
            }
            foreach (var poly in polygons)
            {
                shared.Work.Spend(1 + poly.Length);
                int corners = poly.Length / width;
                if (poly.Any(i => i < 0)) continue;
                // a polygon is fanned from its first corner
                for (int k = 1; k + 1 < corners; k++)
                {
                    int a = Vertex(poly, 0), b = Vertex(poly, k), c = Vertex(poly, k + 1);
                    g.I.Add(a); g.I.Add(flip ? c : b); g.I.Add(flip ? b : c);
                }
            }
        }
        return order.Select(m =>
        {
            var g = groups[m];
            return new ModelFace(g.P.ToArray(), g.Nm.ToArray(), g.U.ToArray(), g.I.ToArray(), m)
            {
                Weights = weights is null ? null : ModelWeights.From(g.From.Select(p => p >= 0 && p < weights.Length ? weights[p] : []).ToList()),
            };
        }).Where(f => f.Triangles > 0).ToList();
    }
}
