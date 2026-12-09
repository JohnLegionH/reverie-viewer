// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Viewer.Shell;

/// <summary>A camera view: where the camera stands and what it looks at, both from the avatar, x forward, and the scale that multiplies the
/// camera's offset (the official preset files keep the same three: CameraOffsetRearView, FocusOffsetRearView and CameraOffsetScale).</summary>
public sealed record CameraPreset(string Name, Vector3 Offset, Vector3 Focus, float Scale = 1f);

/// <summary>
/// The camera views: the official viewer's front, side and rear (the values of its camera settings files) and the ones a person saves
/// under a name.
/// </summary>
public sealed class CameraPresets
{
    public static readonly CameraPreset Rear = new("rear", new Vector3(-3f, 0f, 0.75f), new Vector3(1f, 0f, 1f));
    public static readonly CameraPreset Front = new("front", new Vector3(2.2f, 0f, 0f), Vector3.Zero);
    public static readonly CameraPreset Side = new("side", new Vector3(-1f, 0.7f, 0.5f), new Vector3(1.5f, 0.7f, 1f));
    public static IReadOnlyList<CameraPreset> BuiltIn { get; } = [Front, Side, Rear];
    public const int NameLimit = 63;

    private readonly List<CameraPreset> _saved = [];

    /// <summary>The saved views, in the order of their names.</summary>
    public IReadOnlyList<CameraPreset> Saved => _saved;

    /// <summary>Saves a view under a name, replacing the one of that name. False for no name, a built-in view's name, or a view that
    /// is not one (no distance from the avatar, or a number that is not finite). A view saved without a scale has the scale 1.</summary>
    public bool Save(string name, Vector3 offset, Vector3 focus, float scale = 1f)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name.Length > NameLimit || BuiltIn.Any(b => Same(b.Name, name)))
            return false;
        if (!Finite(offset) || !Finite(focus) || !float.IsFinite(scale) || offset.Length() < 0.01f)
            return false;
        _saved.RemoveAll(p => Same(p.Name, name));
        _saved.Add(new CameraPreset(name, offset, focus, scale));
        _saved.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    public bool Remove(string name) => _saved.RemoveAll(p => Same(p.Name, name)) > 0;

    public CameraPreset? Find(string name) => _saved.FirstOrDefault(p => Same(p.Name, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private sealed record Kept(string? Name, float[]? Offset, float[]? Focus, float? Scale = null);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,   // a scale of 1 is left out, so the file is as it was
    };

    public string ToText() =>
        JsonSerializer.Serialize(_saved.Select(p => new Kept(p.Name, [p.Offset.X, p.Offset.Y, p.Offset.Z], [p.Focus.X, p.Focus.Y, p.Focus.Z], p.Scale == 1f ? null : p.Scale)), Options);

    /// <summary>The saved views in <paramref name="text"/>; none when it cannot be read.</summary>
    public static CameraPresets FromText(string? text)
    {
        var list = new CameraPresets();
        if (string.IsNullOrWhiteSpace(text))
            return list;
        try
        {
            foreach (var k in JsonSerializer.Deserialize<List<Kept>>(text, Options) ?? [])
                if (k is { Name: { } name, Offset: [var x, var y, var z], Focus: [var a, var b, var c] })
                    list.Save(name, new Vector3(x, y, z), new Vector3(a, b, c), k.Scale ?? 1f);
        }
        catch (JsonException) { }
        return list;
    }
}

/// <summary>
/// The three official camera settings as they are kept in the settings file: CameraOffsetRearView, FocusOffsetRearView and CameraOffsetScale
/// (llpresetsmanager.cpp getControlNames lists them among the controls a camera preset stores). Picking a preset writes its values here; the
/// camera window's numbers and the Preferences distance write them too.
/// </summary>
public static class CameraViewSettings
{
    private static readonly Setting<double>[] Keys =
    [
        Settings.CameraOffsetX, Settings.CameraOffsetY, Settings.CameraOffsetZ,
        Settings.FocusOffsetX, Settings.FocusOffsetY, Settings.FocusOffsetZ, Settings.CameraOffsetScale,
    ];

    /// <summary>Whether any of the three is kept in the file.</summary>
    public static bool AnyStored(SettingsService s) => Keys.Any(k => s.Contains(k.Key));

    /// <summary>The view a new session starts with: the kept offsets when either offset is in the file, else the picked view's own; the scale is the
    /// kept one when there is one, else the picked view's. Before these settings existed only the picked view's name was kept, and the view
    /// of such a file stays whatever is set since (the Preferences distance alone does not turn it into the rear view).</summary>
    public static CameraPreset StartView(SettingsService s, CameraPreset picked)
    {
        var kept = Read(s);
        bool offsets = Keys.Take(6).Any(k => s.Contains(k.Key));
        float scale = s.Contains(Settings.CameraOffsetScale.Key) ? kept.Scale : picked.Scale;
        return offsets ? kept : picked with { Scale = scale };
    }

    public static bool IsKey(string key) => Keys.Any(k => k.Key == key);

    /// <summary>The camera offset, the focus offset and the scale now in the settings (the official defaults for any not kept).</summary>
    public static CameraPreset Read(SettingsService s) => new("",
        new Vector3((float)s.Get(Settings.CameraOffsetX), (float)s.Get(Settings.CameraOffsetY), (float)s.Get(Settings.CameraOffsetZ)),
        new Vector3((float)s.Get(Settings.FocusOffsetX), (float)s.Get(Settings.FocusOffsetY), (float)s.Get(Settings.FocusOffsetZ)),
        (float)s.Get(Settings.CameraOffsetScale));

    /// <summary>Keeps a view's three values as the settings.</summary>
    public static void Write(SettingsService s, CameraPreset view)
    {
        s.Store(Settings.CameraOffsetX, view.Offset.X);
        s.Store(Settings.CameraOffsetY, view.Offset.Y);
        s.Store(Settings.CameraOffsetZ, view.Offset.Z);
        s.Store(Settings.FocusOffsetX, view.Focus.X);
        s.Store(Settings.FocusOffsetY, view.Focus.Y);
        s.Store(Settings.FocusOffsetZ, view.Focus.Z);
        s.Store(Settings.CameraOffsetScale, view.Scale);
    }
}
