// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Viewer.Core.Media.Helper;

/// <summary>Windows would not start the helper with reduced rights: which step, and what the system said. Nothing was started.</summary>
public sealed class HelperRefusedException(string step, int code)
    : InvalidOperationException($"{step}: {new Win32Exception(code).Message} ({code})");

/// <summary>
/// How the media helper is started on Windows: with less than the person's own rights, because it reads data from sites the person does not control.
/// <list type="bullet">
/// <item>Low integrity: it cannot write to, or take control of, anything of normal integrity.</item>
/// <item>A restricted token: no group but Everyone, Users, Authenticated Users and this logon, and no privilege but passing through folders.</item>
/// <item>Write restricted: a write is allowed only where the access list also names <see cref="SharedFrame.HelperIdentifier"/> or the logon, so the places any
/// low-integrity program may write to are closed to it too. Its own folder and the surfaces' shared memory name it. Everyone is named in the
/// restriction as well, because Windows' cryptography library does not load without it (the helper needs it for its token and for https); so a
/// thing of low integrity that lets Everyone write stays open to it.</item>
/// </list>
/// Reading is not restricted: it reads what the person can read. Nothing here ever falls back to a start with normal rights.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class HelperSandbox
{
    private const string Identifier = SharedFrame.HelperIdentifier;

    private const string LowIntegrity = "S-1-16-4096", Everyone = "S-1-1-0";

    /// <summary>The started process, not yet running: <see cref="Resume"/> lets it run.</summary>
    public sealed record Started(SafeProcessHandle Process, IntPtr Thread, int ProcessId, FileStream Input, FileStream Output)
    {
        public void Resume()
        {
            ResumeThread(Thread);
            CloseHandle(Thread);
        }
    }

    /// <summary>Makes <paramref name="folder"/> the one place the helper may write: it names the helper and is of low integrity.</summary>
    public static void PrepareFolder(string folder)
    {
        try
        {
            var directory = Directory.CreateDirectory(folder);
            var security = directory.GetAccessControl();
            // setting the label needs the right to take ownership, which its maker does not have everywhere (a drive other than the system's)
            using var identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Identifier), FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(security);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new HelperRefusedException("its folder could not be prepared", e.HResult & 0xFFFF);
        }
        using var label = Descriptor("S:(ML;OICI;NW;;;LW)");
        Check(GetSecurityDescriptorSacl(label.Pointer, out _, out var sacl, out _), "its folder's integrity label");
        int code = SetNamedSecurityInfoW(folder, 1 /* file */, 0x10 /* label */, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, sacl);
        if (code != 0) throw new HelperRefusedException("its folder's integrity label", code);
    }

    public static Started Start(string program, IReadOnlyList<string> arguments, string folder)
    {
        PrepareFolder(folder);
        using var token = ReducedToken();
        SafeFileHandle? childIn = null, childOut = null, nothing = null, ourIn = null, ourOut = null;
        nint attributes = 0, list = 0, environment = 0;
        try
        {
            var inherit = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
            Check(CreatePipe(out childIn, out ourIn, ref inherit, 0), "its input");
            Check(CreatePipe(out ourOut, out childOut, ref inherit, 0), "its output");
            Check(SetHandleInformation(ourIn, 1, 0) && SetHandleInformation(ourOut, 1, 0), "its pipes");
            // what it writes to its error output goes nowhere: the viewer's own may be a file, which would be a write outside the helper's folder
            nothing = CreateFileW("NUL", 0x40000000 /* write */, 3, ref inherit, 3 /* existing */, 0, IntPtr.Zero);
            Check(!nothing.IsInvalid, "its error output");

            // only these three handles pass to it, not whatever else of the viewer's may be inheritable
            nint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size), "its handle list");
            list = Marshal.AllocHGlobal(IntPtr.Size * 3);
            Marshal.WriteIntPtr(list, 0, childIn.DangerousGetHandle());
            Marshal.WriteIntPtr(list, IntPtr.Size, childOut.DangerousGetHandle());
            Marshal.WriteIntPtr(list, IntPtr.Size * 2, nothing.DangerousGetHandle());
            Check(UpdateProcThreadAttribute(attributes, 0, 0x00020002 /* handle list */, list, IntPtr.Size * 3, IntPtr.Zero, IntPtr.Zero), "its handle list");

            var startup = new StartupInfoEx
            {
                Info = { Size = Marshal.SizeOf<StartupInfoEx>(), Flags = 0x100 /* the handles below */, Input = childIn.DangerousGetHandle(), Output = childOut.DangerousGetHandle(), Error = nothing.DangerousGetHandle() },
                Attributes = attributes,
            };
            environment = Environment(folder);
            var line = new StringBuilder(Quote(program));
            foreach (var argument in arguments) line.Append(' ').Append(Quote(argument));
            const uint Suspended = 0x4, Detached = 0x8, UnicodeEnvironment = 0x400, ExtendedStartup = 0x80000;
            Check(CreateProcessAsUserW(token, program, line, IntPtr.Zero, IntPtr.Zero, true, Suspended | Detached | UnicodeEnvironment | ExtendedStartup,
                environment, folder, ref startup, out var made), "Windows did not start it with reduced rights");
            var started = new Started(new SafeProcessHandle(made.Process, true), made.Thread, made.ProcessId,
                new FileStream(ourIn, FileAccess.Write, 1), new FileStream(ourOut, FileAccess.Read, 4096));
            (ourIn, ourOut) = (null, null);
            return started;
        }
        finally
        {
            childIn?.Dispose();
            childOut?.Dispose();
            nothing?.Dispose();
            ourIn?.Dispose();
            ourOut?.Dispose();
            if (attributes != 0)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            Marshal.FreeHGlobal(list);
            Marshal.FreeHGlobal(environment);
        }
    }

    // the viewer's environment, with the helper's folder as its place for temporary files and the runtime's diagnostic channel off
    private static nint Environment(string folder)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables()) all[(string)entry.Key] = (string?)entry.Value ?? "";
        all["TEMP"] = all["TMP"] = folder;
        all["DOTNET_EnableDiagnostics"] = "0";
        return Marshal.StringToHGlobalUni(string.Concat(all.Select(p => p.Key + "=" + p.Value + "\0")) + "\0");
    }

    // as the C runtime reads a command line: quoted, a quote and the backslashes before one escaped
    internal static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static SafeAccessTokenHandle ReducedToken()
    {
        // duplicate, assign, query, set the default access list and the session
        Check(OpenProcessToken(GetCurrentProcess(), 0x2 | 0x1 | 0x8 | 0x80 | 0x100, out var own), "the viewer's token");
        var held = new List<nint>();
        using (own)
        {
            GetTokenInformation(own, 2 /* groups */, 0, 0, out int size);
            using var groups = new Memory(size);
            Check(GetTokenInformation(own, 2, groups.Pointer, size, out _), "the viewer's groups");
            int count = Marshal.ReadInt32(groups.Pointer);
            var disabled = new List<SidAndAttributes>();
            SecurityIdentifier? logon = null;
            for (int i = 0; i < count; i++)
            {
                var group = Marshal.PtrToStructure<SidAndAttributes>(groups.Pointer + IntPtr.Size + i * Marshal.SizeOf<SidAndAttributes>());
                if ((group.Attributes & 0x20) != 0) continue;   // the integrity label: set below
                var sid = new SecurityIdentifier(group.Sid);
                if ((group.Attributes & 0xC0000000) == 0xC0000000) logon = sid;
                else if (sid.Value is not ("S-1-1-0" or "S-1-5-32-545" or "S-1-5-11")) disabled.Add(new SidAndAttributes { Sid = group.Sid });
            }
            if (logon is null) throw new HelperRefusedException("the viewer's token names no logon", 1312);
            try
            {
                SidAndAttributes[] restricting = [new() { Sid = Sid(Identifier, held) }, new() { Sid = Sid(logon.Value, held) }, new() { Sid = Sid(Everyone, held) }];
                Check(CreateRestrictedToken(own, 0x1 /* no privileges */ | 0x8 /* write restricted */, disabled.Count, [.. disabled], 0, IntPtr.Zero,
                    restricting.Length, restricting, out var reduced), "a restricted token");

                var label = new SidAndAttributes { Sid = Sid(LowIntegrity, held), Attributes = 0x20 };
                Check(SetTokenInformation(reduced, 25 /* integrity */, ref label, Marshal.SizeOf<SidAndAttributes>() + GetLengthSid(label.Sid)), "low integrity");
                // what it makes itself (its threads, events and the like) it may use
                using var identity = WindowsIdentity.GetCurrent();
                using var defaults = Descriptor($"D:(A;;GA;;;{identity.User!.Value})(A;;GA;;;SY)(A;;GA;;;{Identifier})(A;;GA;;;{logon.Value})");
                Check(GetSecurityDescriptorDacl(defaults.Pointer, out _, out var dacl, out _), "its default access list");
                Check(SetTokenInformation(reduced, 6 /* default access list */, ref dacl, IntPtr.Size), "its default access list");
                return reduced;
            }
            finally
            {
                foreach (var sid in held) LocalFree(sid);
            }
        }
    }

    private static nint Sid(string text, List<nint> held)
    {
        Check(ConvertStringSidToSidW(text, out var sid), "an identifier");
        held.Add(sid);
        return sid;
    }

    private static void Check(bool worked, string step)
    {
        if (!worked) throw new HelperRefusedException(step, Marshal.GetLastWin32Error());
    }

    private sealed class Memory(int size) : IDisposable
    {
        public nint Pointer { get; } = Marshal.AllocHGlobal(size);
        public void Dispose() => Marshal.FreeHGlobal(Pointer);
    }

    private sealed class LocalMemory(nint pointer) : IDisposable
    {
        public nint Pointer { get; } = pointer;
        public void Dispose() => LocalFree(Pointer);
    }

    private static LocalMemory Descriptor(string text)
    {
        Check(ConvertStringSecurityDescriptorToSecurityDescriptorW(text, 1, out var descriptor, IntPtr.Zero), "an access list");
        return new LocalMemory(descriptor);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SidAndAttributes { public nint Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short Show, Reserved2Size;
        public nint Reserved2, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Info; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public nint Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes attributes, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(SafeFileHandle handle, int mask, int flags);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateFileW(string name, uint access, int share, ref SecurityAttributes attributes, int disposition, int flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int what, nint into, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int what, ref SidAndAttributes value, int size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int what, ref nint value, int size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, int flags, int disabledCount, SidAndAttributes[] disabled, int privilegeCount, nint privileges, int restrictingCount, SidAndAttributes[] restricting, out SafeAccessTokenHandle made);
    [DllImport("advapi32.dll")] private static extern int GetLengthSid(nint sid);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSidW(string text, out nint sid);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint size);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetSecurityDescriptorDacl(nint descriptor, out bool present, out nint acl, out bool defaulted);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetSecurityDescriptorSacl(nint descriptor, out bool present, out nint acl, out bool defaulted);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int SetNamedSecurityInfoW(string name, int type, int information, nint owner, nint group, nint dacl, nint sacl);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetKernelObjectSecurity(SafeHandle handle, int information, nint descriptor);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string application, StringBuilder line, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInformation made);
}
