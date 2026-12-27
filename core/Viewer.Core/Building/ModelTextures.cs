// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;

namespace Viewer.Core.Building;

/// <summary>Why a texture of a model does not upload (keys of the string table).</summary>
public static class TextureReasons
{
    public const string Off = "model.texture.off", Missing = "model.texture.missing", Outside = "model.texture.outside",
        FileTooLarge = "model.texture.file_too_large", OverTotal = "model.texture.over_total", Unreadable = "model.texture.unreadable", TooBig = "model.texture.too_big",
        Damaged = "model.texture.damaged", BadReference = "model.texture.bad_reference", Extension = "model.texture.extension",
        NormalMap = "model.texture.normal", MetallicRoughnessMap = "model.texture.metallic", GlowMap = "model.texture.glow",
        NotColour = "model.texture.not_colour";
}

/// <summary>One texture that does not upload: its name and why (a <see cref="TextureReasons"/> key).</summary>
public sealed record TextureRefusal(string Name, string Reason);

/// <summary>What an upload does with a model's textures: the images that upload, the ones that do not and why, the materials in use that
/// have no colour texture (they upload in their plain colour), and whether any face has no material at all.</summary>
public sealed record TextureReport(IReadOnlyList<int> Uploading, IReadOnlyList<TextureRefusal> NotUploading,
    IReadOnlyList<string> PlainMaterials, bool FacesWithoutMaterial)
{
    public static TextureReport Empty { get; } = new([], [], [], false);
}

public static class ModelTextures
{
    /// <summary>The report for a model. <paramref name="decode"/> reads what the core's PNG reader does not (JPEG, WebP); the upload is
    /// planned with the same two readers, so a texture listed as uploading is one the upload can encode.</summary>
    public static TextureReport Check(ImportedModel model, bool include, Func<byte[], (int Width, int Height, byte[] Rgba)?>? decode) =>
        CheckWith(model, include, new ModelPictures(decode));

    /// <summary>As above, with the pictures opened through <paramref name="pictures"/>, which opens each only once.</summary>
    public static TextureReport CheckWith(ImportedModel model, bool include, ModelPictures pictures)
    {
        var uploading = new List<int>();
        var refused = new List<TextureRefusal>();
        var plain = new List<string>();
        var seen = new HashSet<int>();   // images a material's colour texture has been judged by
        var named = new HashSet<int>();   // images named only by a texture that cannot be used (another material may still use them)
        var problems = new List<(ModelMaterial Material, string Reason)>();
        bool noMaterial = false;
        foreach (int m in model.Meshes.SelectMany(x => x.Faces).Where(f => f.Triangles > 0).Select(f => f.Material).Distinct())
        {
            if (m < 0 || m >= model.Materials.Count) { noMaterial = true; continue; }
            var mat = model.Materials[m];
            int i = mat.BaseColorImage;
            if (mat.BaseColorProblem is { } problem)
            {
                problems.Add((mat, include ? problem : TextureReasons.Off));
                if (i >= 0) named.Add(i);
            }
            else if (i < 0 || i >= model.Images.Count)
                plain.Add(mat.Name);
            else if (seen.Add(i))
            {
                if ((include ? pictures.Problem(model.Images[i]) : TextureReasons.Off) is { } reason)
                    refused.Add(new TextureRefusal(model.Images[i].Name, reason));
                else
                    uploading.Add(i);
            }
        }
        foreach (var (mat, reason) in problems)
        {
            // an image that uploads for another material is not called one that does not: the line names the material instead
            var line = new TextureRefusal(uploading.Contains(mat.BaseColorImage) ? mat.Name : mat.BaseColorName ?? mat.Name, reason);
            if (!refused.Contains(line)) refused.Add(line);
        }
        for (int i = 0; i < model.Images.Count; i++)
        {
            if (seen.Contains(i) || named.Contains(i)) continue;
            string reason = model.Materials.Any(m => m.NormalImage == i) ? TextureReasons.NormalMap
                : model.Materials.Any(m => m.MetallicRoughnessImage == i) ? TextureReasons.MetallicRoughnessMap
                : model.Materials.Any(m => m.EmissiveImage == i) ? TextureReasons.GlowMap : TextureReasons.NotColour;
            refused.Add(new TextureRefusal(model.Images[i].Name, reason));
        }
        // names come from the file, with no length limit of their own
        return new TextureReport(uploading, refused.Select(r => r with { Name = ModelRigInfo.Cut(r.Name) }).ToArray(),
            plain.Select(n => ModelRigInfo.Cut(n)).ToArray(), noMaterial);
    }
}
