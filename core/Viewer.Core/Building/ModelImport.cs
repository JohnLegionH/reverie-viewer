// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.Building;

/// <summary>An image a model file carries: its encoded bytes (PNG or JPEG) as the file holds them.</summary>
public sealed record ModelImage(string Name, byte[] Encoded)
{
    /// <summary>Why the file's bytes could not be had (a <see cref="TextureReasons"/> key), or null.</summary>
    public string? Problem { get; init; }
}

/// <summary>A model's material: the base colour and its texture (an index into the model's images, -1 for none), and the PBR values a
/// glTF file gives (the other maps are -1 when absent or for a DAE file).</summary>
public sealed record ModelMaterial(string Name, Vector4 BaseColor, int BaseColorImage, bool DoubleSided = false,
    float Metallic = 1f, float Roughness = 1f, int MetallicRoughnessImage = -1, int NormalImage = -1, int EmissiveImage = -1,
    Vector3 Emissive = default, string AlphaMode = "OPAQUE", float AlphaCutoff = 0.5f)
{
    public static ModelMaterial Default { get; } = new("default", Vector4.One, -1);

    /// <summary>The material names a colour texture that leads to no image: why (a <see cref="TextureReasons"/> key), and the name to show.</summary>
    public string? BaseColorProblem { get; init; }
    public string? BaseColorName { get; init; }
}

/// <summary>One face of a mesh (one material): positions and normals in the viewer's axes (x forward, y left, z up, metres), UVs with v
/// going up as the viewer's textures do, triangle indices, and the material's index.</summary>
public sealed record ModelFace(float[] Positions, float[] Normals, float[] Uvs, int[] Indices, int Material)
{
    /// <summary>Each vertex's joint weights, for a face of a rigged mesh; null without a skin.</summary>
    public ModelWeights? Weights { get; init; }

    public int Vertices => Positions.Length / 3;
    public int Triangles => Indices.Length / 3;
}

/// <summary>One mesh of a model file, its node's whole transform already applied to its positions; it becomes one prim of the linkset.</summary>
public sealed record ModelMesh(string Name, IReadOnlyList<ModelFace> Faces)
{
    /// <summary>The skin of a rigged mesh, its matrices applying to the positions as the faces hold them; null when unrigged.</summary>
    public ModelSkin? Skin { get; init; }

    public int Triangles => Faces.Sum(f => f.Triangles);

    /// <summary>The smallest and largest corner of the mesh's positions.</summary>
    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var f in Faces)
            for (int i = 0; i + 2 < f.Positions.Length; i += 3)
            {
                var p = new Vector3(f.Positions[i], f.Positions[i + 1], f.Positions[i + 2]);
                min = Vector3.Min(min, p); max = Vector3.Max(max, p);
            }
        return Faces.Any(f => f.Positions.Length > 0) ? (min, max) : (Vector3.Zero, Vector3.Zero);
    }
}

/// <summary>A model file read for upload: its meshes, materials and images, or why it cannot be uploaded (a string-table key, with a detail).</summary>
public sealed record ImportedModel(IReadOnlyList<ModelMesh> Meshes, IReadOnlyList<ModelMaterial> Materials, IReadOnlyList<ModelImage> Images,
    string? Refusal = null, string? Detail = null)
{
    public bool Ok => Refusal is null;
    /// <summary>For a file refused for joints the avatar skeleton lacks: their names, over every mesh, as the file has them.</summary>
    public IReadOnlyList<string> UnknownJoints { get; init; } = [];
    /// <summary>What the user should know about a model that is read all the same: a string-table key (<see cref="ModelWarnings"/>) and a detail.</summary>
    public IReadOnlyList<(string Key, string? Detail)> Warnings { get; init; } = [];
    /// <summary>How many skins the reader started to read, whether or not the file was then refused (for measuring the damaged-file tests).</summary>
    internal int SkinsReached { get; init; }
    public int Triangles => Meshes.Sum(m => m.Triangles);

    public static ImportedModel Refused(string key, string? detail = null) => new([], [], [], key, detail is null ? null : ModelRigInfo.Cut(detail));
}

/// <summary>Why a model file cannot be uploaded (keys of the string table).</summary>
public static class ModelRefusals
{
    public const string Format = "model.refused.format", Unreadable = "model.refused.unreadable", Rigged = "model.refused.rigged",
        SkinUnknownJoints = "model.refused.skin_unknown_joints", SkinTooManyJoints = "model.refused.skin_too_many_joints",
        SkinUnweighted = "model.refused.skin_unweighted", SkinInvalid = "model.refused.skin_invalid",
        NoGeometry = "model.refused.no_geometry", TooManyFaces = "model.refused.too_many_faces", TooManyVertices = "model.refused.too_many_vertices",
        MissingFile = "model.refused.missing_file", TooLarge = "model.refused.too_large",
        NoPermission = "model.refused.no_permission";
}

/// <summary>What a model that is read all the same is warned about (keys of the string table).</summary>
public static class ModelWarnings
{
    public const string SkinUnweightedFirstJoint = "model.warn.skin_unweighted_first_joint", SkinUnweightedNearest = "model.warn.skin_unweighted_nearest",
        SkinWornLarge = "model.warn.skin_worn_large", SkinWornSmall = "model.warn.skin_worn_small", PartsLeftOut = "model.warn.parts_left_out";
}

/// <summary>Reads a model file by its extension: .glb and .gltf (glTF 2.0) or .dae (COLLADA 1.4).</summary>
public static class ModelImport
{
    /// <summary>The model files the upload offers.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".glb", ".gltf", ".dae"];

    /// <summary>The largest model file read.</summary>
    public const int MaxFileBytes = 256 * 1024 * 1024;

    /// <summary>The most faces (materials) one mesh may have: the most a prim's texture entry addresses for a mesh.</summary>
    public const int MaxFacesPerMesh = 8;

    /// <summary>The most vertices one face may have: its indices are written as 16-bit numbers.</summary>
    public const int MaxVerticesPerFace = 65535;

    public static bool IsSupportedFile(string path)
    {
        string name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        int dot = name.LastIndexOf('.');
        return dot > 0 && Extensions.Contains(name[dot..].ToLowerInvariant());
    }

    /// <summary>Reads a file a model names at a relative path in its folder, else the file of that name beside the model (where exported
    /// models often keep it); why not, when neither is there.</summary>
    internal static (byte[]? Bytes, string? Problem) ReadNamed(string path, Func<string, byte[]?> sibling)
    {
        try
        {
            string name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
            byte[]? bytes = ModelFiles.LeavesFolder(path) ? null : sibling(path);
            if (bytes is null && name != path && !ModelFiles.LeavesFolder(name))
                bytes = sibling(name);
            return bytes is null ? (null, TextureReasons.Missing) : (bytes, null);
        }
        catch (ModelFileTooLargeException) { return (null, TextureReasons.FileTooLarge); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, TextureReasons.Unreadable); }
        catch (ArgumentException) { return (null, TextureReasons.Missing); }   // a name no file can have
    }

    /// <summary>Reads <paramref name="bytes"/> as the file at <paramref name="path"/>; <paramref name="sibling"/> reads a file the model names
    /// beside it (a .gltf's buffers and images, a .dae's images), or null when there is none. A rigged model is read only when the avatar skeleton
    /// <paramref name="rig"/> is given; without it, it is refused as rigged.</summary>
    public static ImportedModel Read(string path, byte[] bytes, Func<string, byte[]?> sibling, Viewer.Core.Avatars.AvatarRig? rig = null)
    {
        if (!IsSupportedFile(path))
            return ImportedModel.Refused(ModelRefusals.Format);
        if (bytes.Length > MaxFileBytes)
            return ImportedModel.Refused(ModelRefusals.TooLarge);
        string ext = path[path.LastIndexOf('.')..].ToLowerInvariant();
        sibling = ModelFiles.Once(sibling);
        ImportedModel model;
        try
        {
            model = ext == ".dae" ? DaeReader.Read(bytes, sibling, rig) : GltfReader.Read(bytes, sibling, rig);
        }
        catch (ModelFileTooLargeException)
        {
            return ImportedModel.Refused(ModelRefusals.TooLarge);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return ImportedModel.Refused(ModelRefusals.Unreadable, e.GetType().Name);
        }
        return model.Ok ? Validate(model, rig) : model;
    }

    /// <summary>The limits every model meets, whatever file it came from. A rigged mesh needs the avatar skeleton: its joint names are checked
    /// against it and written as its own; without one a rigged mesh is refused.</summary>
    public static ImportedModel Validate(ImportedModel m, Viewer.Core.Avatars.AvatarRig? rig = null)
    {
        var meshes = m.Meshes.Where(x => x.Triangles > 0).ToArray();
        if (meshes.Length == 0)
            return ImportedModel.Refused(ModelRefusals.NoGeometry);
        foreach (var mesh in meshes)
        {
            if (mesh.Faces.Count > MaxFacesPerMesh)
                return ImportedModel.Refused(ModelRefusals.TooManyFaces, mesh.Name);
            if (mesh.Faces.Any(f => f.Vertices > MaxVerticesPerFace))
                return ImportedModel.Refused(ModelRefusals.TooManyVertices, mesh.Name);
            foreach (var f in mesh.Faces)
                if (!f.Positions.All(float.IsFinite) || !f.Uvs.All(float.IsFinite) || f.Indices.Any(i => i < 0 || i >= f.Vertices) || f.Indices.Length % 3 != 0)
                    return ImportedModel.Refused(ModelRefusals.Unreadable, mesh.Name);
            if (ModelSkins.Check(mesh, rig) is { } skin)
            {
                var refused = ImportedModel.Refused(skin.Key, skin.Detail);
                if (skin.Key != ModelRefusals.SkinUnknownJoints) return refused;
                var unknown = meshes.Where(x => x.Skin is not null).SelectMany(x => ModelSkins.Match(x.Skin!, rig!).Unknown);
                return refused with { UnknownJoints = unknown.Distinct(StringComparer.Ordinal).ToArray() };
            }
            if (mesh.Skin is not null && rig is null)
                return ImportedModel.Refused(ModelRefusals.SkinInvalid, mesh.Name);   // its joint names cannot be checked: never passed on
        }
        // a skin leaves with the skeleton's own joint names
        if (rig is null)
            return m with { Meshes = meshes };
        meshes = meshes.Select(x => x.Skin is { } s ? x with { Skin = ModelSkins.Match(s, rig).Skin } : x).ToArray();
        return m with { Meshes = meshes, Warnings = [.. m.Warnings, .. ModelSkins.Warnings(meshes, rig)] };
    }
}

/// <summary>A file the model names is over the size limit.</summary>
public sealed class ModelFileTooLargeException : Exception;

/// <summary>The files a model names, read from its own folder.</summary>
public static class ModelFiles
{
    /// <summary>A reader of files in <paramref name="folder"/> and its subfolders; null for a file that is not there.</summary>
    public static Func<string, byte[]?> Beside(string folder, long maxBytes = ModelImport.MaxFileBytes)
    {
        string root = Path.GetFullPath(folder);
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
        return name =>
        {
            if (LeavesFolder(name))
                return null;
            string file = Path.GetFullPath(Path.Combine(root, name));
            if (!file.StartsWith(root, StringComparison.Ordinal) || !File.Exists(file))
                return null;
            if (new FileInfo(file).Length > maxBytes)
                throw new ModelFileTooLargeException();
            return File.ReadAllBytes(file);
        };
    }

    /// <summary>The most bytes of files beside it one model is given, all told.</summary>
    private const long MaxBesideBytes = 4L * ModelImport.MaxFileBytes;

    /// <summary><paramref name="sibling"/> with each file read once however the model spells its name, and no more once it has been given
    /// <see cref="MaxBesideBytes"/>: a model may name one large file thousands of times.</summary>
    public static Func<string, byte[]?> Once(Func<string, byte[]?> sibling)
    {
        var read = new Dictionary<string, byte[]?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        long given = 0;
        return name =>
        {
            string key = string.Join('/', name.Split('/', '\\').Where(part => part is not ("" or ".")));
            if (read.TryGetValue(key, out var bytes)) return bytes;
            if (given >= MaxBesideBytes) throw new ModelFileTooLargeException();
            bytes = sibling(name);
            given += bytes?.Length ?? 0;
            return read[key] = bytes;
        };
    }

    /// <summary>Whether a path a model names could lead out of the model's folder: rooted, with a drive or a scheme, or with a ".." step.</summary>
    public static bool LeavesFolder(string name) =>
        name.Length == 0 || name[0] is '/' or '\\' || name.Contains(':') || name.Split('/', '\\').Contains("..");
}
