// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.World;

/// <summary>
/// Which particle textures have failed. A texture that cannot be had or cannot be uploaded is given up, as the official viewer marks one as missing and stops
/// asking for it (lltexturefetch.cpp:1822-1838, llviewertexture.cpp:1950-1964), and it is reported once. What is drawn in its place is the host's business.
/// </summary>
public sealed class ParticleTextureAttempts
{
    private readonly HashSet<Guid> _failed = new();

    /// <summary>Told once for each texture given up, with why.</summary>
    public Action<Guid, string>? Failed { get; set; }

    /// <summary>Textures given up.</summary>
    public int Failures => _failed.Count;

    public bool GaveUp(Guid id) => _failed.Contains(id);

    /// <summary>Runs <paramref name="upload"/> and returns what it made. Null, or a throw, gives the texture up; a texture already given up is not tried.</summary>
    public T? Upload<T>(Guid id, Func<T?> upload) where T : class
    {
        if (_failed.Contains(id)) return null;
        T? made = null;
        string why = "no picture could be made of it";
        try { made = upload(); }
        catch (Exception e) { why = e.GetType().Name; }
        if (made is null) GiveUp(id, why);
        return made;
    }

    public void GiveUp(Guid id, string why)
    {
        if (_failed.Add(id)) Failed?.Invoke(id, why);
    }
}
