// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// One surface's newest picture in memory both processes see: a header and the pixels (RGBA, rows top down). The writer makes the
/// sequence number odd while it draws, so a reader never takes half a picture. The viewer makes it and the helper opens it by name.
/// On Windows it is a named mapping that goes with its last handle; on Linux a file in shared memory that its maker deletes.
/// </summary>
public sealed unsafe class SharedFrame : IDisposable
{
    private const int Magic = 0x464d5652, Header = 32, SequenceAt = 16, NumberAt = 24;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly string? _file;
    private byte* _start;
    private long _seen;

    public int Width { get; }
    public int Height { get; }
    public string Name { get; }

    /// <summary>The writer's number of the picture last read.</summary>
    public long FrameNumber { get; private set; }

    private SharedFrame(MemoryMappedFile map, string name, string? file, int width, int height)
    {
        (_map, Name, _file, Width, Height) = (map, name, file, width, height);
        _view = map.CreateViewAccessor();
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _start);
    }

    private static long Bytes(int width, int height) => Header + (long)width * height * 4;

    public static SharedFrame Create(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, HelperWire.MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, HelperWire.MaxSide);
        string name = $"reverie-media-{Environment.ProcessId}-{Guid.NewGuid():N}";
        MemoryMappedFile map;
        string? file = null;
        if (OperatingSystem.IsWindows())
        {
            map = MemoryMappedFile.CreateNew(name, Bytes(width, height));
            try { Share(map.SafeMemoryMappedFileHandle); }   // the helper has fewer rights than the viewer
            catch
            {
                map.Dispose();
                throw;
            }
        }
        else
        {
            file = name = Path.Combine(Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath(), name);
            map = MemoryMappedFile.CreateFromFile(file, FileMode.CreateNew, null, Bytes(width, height));
        }
        var frame = new SharedFrame(map, name, file, width, height);
        frame._view.Write(0, Magic);
        frame._view.Write(4, HelperWire.Version);
        frame._view.Write(8, width);
        frame._view.Write(12, height);
        return frame;
    }

    /// <summary>An identifier of the viewer's own that no account or group has: what the helper's token is restricted to on Windows.</summary>
    internal const string HelperIdentifier = "S-1-5-21-2718281828-3141592653-1618033988-1001";

    // the helper has fewer rights than the viewer: the surface's memory names it and is of low integrity, or the helper could not draw into it
    [SupportedOSPlatform("windows")]
    private static void Share(SafeHandle handle)
    {
        using var identity = WindowsIdentity.GetCurrent();
        nint descriptor = 0;
        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:(A;;GA;;;{identity.User!.Value})(A;;GA;;;SY)(A;;GRGW;;;{HelperIdentifier})S:(ML;;NW;;;LW)", 1, out descriptor, 0)
                || !SetKernelObjectSecurity(handle, 0x4 /* access list */ | 0x10 /* label */, descriptor))
                throw new IOException($"the surface's access list could not be set ({Marshal.GetLastWin32Error()})");
        }
        finally { LocalFree(descriptor); }
    }

    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetKernelObjectSecurity(SafeHandle handle, int information, nint descriptor);

    public static SharedFrame Open(string name)
    {
        var map = OperatingSystem.IsWindows() ? MemoryMappedFile.OpenExisting(name) : MemoryMappedFile.CreateFromFile(name, FileMode.Open);
        int width, height;
        using (var head = map.CreateViewAccessor(0, Header))
        {
            (width, height) = (head.ReadInt32(8), head.ReadInt32(12));
            if (head.ReadInt32(0) != Magic || head.ReadInt32(4) != HelperWire.Version || width is < 1 or > HelperWire.MaxSide || height is < 1 or > HelperWire.MaxSide)
            {
                map.Dispose();
                throw new InvalidDataException("not a media surface of this version");
            }
        }
        return new SharedFrame(map, name, null, width, height);
    }

    private Span<byte> Pixels => new(_start + _view.PointerOffset + Header, Width * Height * 4);

    public void Write(ReadOnlySpan<byte> rgba, long frame)
    {
        long sequence = _view.ReadInt64(SequenceAt);
        _view.Write(SequenceAt, sequence | 1);
        Thread.MemoryBarrier();
        rgba[..(Width * Height * 4)].CopyTo(Pixels);
        _view.Write(NumberAt, frame);
        Thread.MemoryBarrier();
        _view.Write(SequenceAt, (sequence | 1) + 1);
    }

    /// <summary>Copies the picture when a new, whole one is there.</summary>
    public bool TryRead(Span<byte> into)
    {
        long before = _view.ReadInt64(SequenceAt);
        if ((before & 1) != 0 || before == _seen) return false;
        Thread.MemoryBarrier();
        Pixels.CopyTo(into);
        long number = _view.ReadInt64(NumberAt);
        Thread.MemoryBarrier();
        if (_view.ReadInt64(SequenceAt) != before) return false;
        (_seen, FrameNumber) = (before, number);
        return true;
    }

    /// <summary>Leaves the surface as a writer stopped part way would.</summary>
    internal void TearForTest() => _view.Write(SequenceAt, _view.ReadInt64(SequenceAt) | 1);

    public void Dispose()
    {
        if (_start == null) return;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _start = null;
        _view.Dispose();
        _map.Dispose();
        if (_file is not null)
        {
            try { File.Delete(_file); }   // only the one file this object made
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
