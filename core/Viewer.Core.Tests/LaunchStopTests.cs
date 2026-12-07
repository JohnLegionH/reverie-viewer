// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using NvTools;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The scripts that force-stop what they launched (tools\own-processes.ps1 and the Stop-Tree function of the live checks) stop only
/// processes named in that launch's record (tools\OwnedProcesses.cs), alive with the recorded creation time. They never follow parent
/// ids, which Windows reuses. Each test runs one script's real stop function against harmless stand-ins: a root process with a child
/// that is not recorded, a recorded process that is not the root's child, and an unrecorded bystander.
/// </summary>
public sealed class LaunchStopTests
{
    private static string Tools => Path.Combine(TestPaths.RepoRoot, "tools");
    private static string Ping => Path.Combine(Environment.SystemDirectory, "PING.EXE");

    [Fact]
    public void Own_processes_stops_only_the_recorded_processes() => Check("own-processes.ps1", "Stop-OwnedTree");

    [Fact]
    public void Friend_live_stops_only_the_recorded_processes() => Check("friend-live.ps1", "Stop-Tree");

    [Fact]
    public void Grid_manager_live_stops_only_the_recorded_processes() => Check("grid-manager-live.ps1", "Stop-Tree");

    [Fact]
    public void Gridp_live_stops_only_the_recorded_processes() => Check("gridp-live.ps1", "Stop-Tree");

    [Fact]
    public void Grids_live_stops_only_the_recorded_processes() => Check("grids-live.ps1", "Stop-Tree");

    [Fact]
    public void Stock_smoke_stops_only_the_recorded_processes() => Check("stock-smoke.ps1", "Stop-Tree");

    [Fact]
    public void A_root_recorded_with_another_creation_time_stops_nothing()
    {
        using var world = new Stand();
        // the root's id now belongs to a process the record does not describe: nothing in the record is acted on
        Assert.True(OwnedProcesses.Append(world.Record, world.Root.Id, 1, "stale root"));
        world.Add(world.Member);
        world.Run("own-processes.ps1", "Stop-OwnedTree", world.Record);
        Assert.False(world.Root.HasExited, "the root was stopped");
        Assert.False(world.Member.HasExited, "a recorded process was stopped under an unverified root");
        Assert.False(world.Child.HasExited, "the unrecorded child was stopped");
    }

    [Fact]
    public void A_recorded_member_whose_id_now_belongs_to_another_process_is_not_stopped()
    {
        using var world = new Stand();
        world.Add(world.Root);
        Assert.True(OwnedProcesses.Append(world.Record, world.Bystander.Id, OwnedProcesses.CreationOfHandle(world.Bystander.Handle) + 1, "reused id"));
        Assert.Equal(new[] { world.Root.Id }, OwnedProcesses.StopTargets(world.Record, world.Root.Id, 0).Select(r => r.Pid).ToArray());
        world.Run("own-processes.ps1", "Stop-OwnedTree", world.Record);
        Assert.True(world.Root.WaitForExit(10000), "the recorded root still runs");
        Assert.False(world.Bystander.HasExited, "a process the record does not describe was stopped");
    }

    [Fact]
    public void A_record_that_does_not_name_the_root_stops_nothing()
    {
        using var world = new Stand();
        world.Add(world.Member);
        world.Run("own-processes.ps1", "Stop-OwnedTree", world.Record);
        Assert.False(world.Root.HasExited, "the unrecorded root was stopped");
        Assert.False(world.Member.HasExited, "a member was stopped without its root being recorded");
    }

    [Fact]
    public void The_members_of_a_root_that_has_ended_are_still_stopped()
    {
        using var world = new Stand();
        world.Add(world.Root);
        world.Add(world.Member);
        world.Root.Kill();
        Assert.True(world.Root.WaitForExit(10000));
        world.Run("own-processes.ps1", "Stop-OwnedTree", world.Record);
        Assert.True(world.Member.WaitForExit(10000), "a recorded process of an ended root still runs");
        Assert.False(world.Child.HasExited, "an unrecorded child was stopped");
    }

    [Fact]
    public void A_recorded_process_older_than_the_root_and_the_caller_are_left_out()
    {
        using var world = new Stand();
        world.Add(world.Older);
        world.Add(world.Root);
        world.Add(world.Member);
        Assert.DoesNotContain(world.Older.Id, OwnedProcesses.StopTargets(world.Record, world.Root.Id, 0).Select(r => r.Pid));
        Assert.Equal(new[] { world.Root.Id }, OwnedProcesses.StopTargets(world.Record, world.Root.Id, world.Member.Id).Select(r => r.Pid).ToArray());
    }

    [Fact]
    public void A_process_started_through_the_helper_is_recorded_and_can_be_stopped()
    {
        string dir = TestTemp.NewFolder("launch-start"), harness = Path.Combine(dir, "start.ps1");
        string Q(string s) => "'" + s.Replace("'", "''") + "'";
        // the record folder is given as a path only PowerShell understands: the record's name must still be a real file path
        File.WriteAllText(harness,
            "$ErrorActionPreference = 'Stop'\r\n" +
            ". " + Q(Path.Combine(Tools, "own-processes.ps1")) + "\r\n" +
            "[void](New-PSDrive -Name nvlaunch -PSProvider FileSystem -Root " + Q(dir) + ")\r\n" +
            "$before = $env:NV_LAUNCH_RECORD\r\n" +
            "$p = Start-OwnedProcess 'nvlaunch:\\records' { Start-Process -FilePath " + Q(Ping) + " -ArgumentList '-n','60','127.0.0.1' -PassThru -WindowStyle Hidden }\r\n" +
            "try {\r\n" +
            "    Write-Output ('restored=' + ($env:NV_LAUNCH_RECORD -eq $before))\r\n" +
            "    Write-Output ('stopped=' + (Stop-OwnedTree $p.Id))\r\n" +
            "    Write-Output ('exited=' + $p.WaitForExit(10000))\r\n" +
            "} finally { if (-not $p.HasExited) { $p.Kill() } }\r\n");
        try
        {
            var (code, output) = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", harness], TimeSpan.FromMinutes(1));
            Assert.True(code == 0 && output.Contains("restored=True") && output.Contains("stopped=True") && output.Contains("exited=True"), output);
        }
        finally { TestTemp.Delete(dir); }
    }

    [Fact]
    public void The_launcher_says_when_a_timed_out_run_was_not_stopped()
    {
        string godot = File.ReadAllText(Path.Combine(Tools, "godot.ps1"));
        Assert.Contains("if ($p.HasExited) { \"GODOT: killed after", godot);
        Assert.Contains("GODOT: NOT killed", godot);
    }

    private static void Check(string script, string function)
    {
        using var world = new Stand();

        // nothing recorded for this root: nothing is stopped
        world.Run(script, function, record: null);
        Assert.False(world.Root.HasExited, "an unrecorded root was stopped");
        Assert.False(world.Child.HasExited, "an unrecorded child was stopped");
        Assert.False(world.Member.HasExited, "an unrecorded process was stopped");

        world.Add(world.Root);
        world.Add(world.Member);
        world.Run(script, function, world.Record);
        Assert.True(world.Root.WaitForExit(10000), "the recorded root still runs");
        Assert.True(world.Member.WaitForExit(10000), "a recorded process still runs");
        Assert.False(world.Child.HasExited, "a child that no record names was stopped through its parent id");
        Assert.False(world.Bystander.HasExited, "another program of the same name was stopped");

        if (script != "own-processes.ps1")
        {
            string text = File.ReadAllText(Path.Combine(Tools, script));
            Assert.Contains(". (Join-Path $PSScriptRoot \"own-processes.ps1\")", text);   // the helper that holds the rule
            Assert.Contains("Start-OwnedProcess", text);                                  // its launches are recorded
        }
    }

    private sealed class Stand : IDisposable
    {
        private readonly string _dir = TestTemp.NewFolder("launch-stop");
        public Process Older { get; }
        public Process Root { get; }
        public Process Child { get; }
        public Process Member { get; }
        public Process Bystander { get; }
        public string Record => Path.Combine(_dir, "record.tsv");

        public Stand()
        {
            string childFile = Path.Combine(_dir, "child.txt"), rootScript = Path.Combine(_dir, "root.ps1");
            File.WriteAllText(rootScript,
                "$c = Start-Process -FilePath '" + Ping + "' -ArgumentList '-n','120','127.0.0.1' -PassThru -WindowStyle Hidden\r\n" +
                "Set-Content -LiteralPath '" + childFile + ".part' -Value $c.Id\r\n" +
                "Rename-Item -LiteralPath '" + childFile + ".part' -NewName 'child.txt'\r\n" +
                "Start-Sleep -Seconds 120\r\n");
            Older = Start(Ping, "-n 120 127.0.0.1");
            Root = Start("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + rootScript + "\"");
            var clock = Stopwatch.StartNew();
            while (!File.Exists(childFile))
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60) && !Root.HasExited, "the root stand-in started no child");
                Thread.Sleep(50);
            }
            Child = Process.GetProcessById(int.Parse(File.ReadAllText(childFile).Trim()));
            _ = Child.Handle;
            Member = Start(Ping, "-n 120 127.0.0.1");
            Bystander = Start(Ping, "-n 120 127.0.0.1");
        }

        private static Process Start(string file, string arguments)
        {
            var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true })!;
            _ = p.Handle;
            return p;
        }

        public void Add(Process p) => Assert.True(OwnedProcesses.Append(Record, p.Id, OwnedProcesses.CreationOfHandle(p.Handle), "test"));

        /// <summary>Runs the script's own stop function (taken from its source) on the root's id, with <paramref name="record"/> as that launch's record.</summary>
        public void Run(string script, string function, string? record)
        {
            string harness = Path.Combine(_dir, "harness.ps1");
            string Q(string s) => "'" + s.Replace("'", "''") + "'";
            string body =
                "$ErrorActionPreference = 'Stop'\r\n" +
                ". " + Q(Path.Combine(Tools, "own-processes.ps1")) + "\r\n" +
                (script == "own-processes.ps1" ? "" :
                    "$ast = [System.Management.Automation.Language.Parser]::ParseFile(" + Q(Path.Combine(Tools, script)) + ", [ref]$null, [ref]$null)\r\n" +
                    "$f = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq '" + function + "' }, $true)\r\n" +
                    "Invoke-Expression $f.Extent.Text\r\n") +
                "$global:NvLaunchRecords = @{}\r\n" +
                (record is null ? "" : "$global:NvLaunchRecords[[int]" + Root.Id + "] = " + Q(record) + "\r\n") +
                "[void](" + function + " " + Root.Id + ")\r\n" +
                "Write-Output 'harness done'\r\n";
            File.WriteAllText(harness, body);
            var (code, output) = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", harness], TimeSpan.FromMinutes(1));
            Assert.True(code == 0 && output.Contains("harness done"), "the harness failed: " + output);
        }

        public void Dispose()
        {
            foreach (var p in new[] { Older, Root, Child, Member, Bystander })
            {
                if (p is null) continue;
                try { if (!p.HasExited) p.Kill(); p.WaitForExit(10000); } catch (InvalidOperationException) { }
                p.Dispose();
            }
            try { TestTemp.Delete(_dir); } catch (IOException) { }
        }
    }
}
