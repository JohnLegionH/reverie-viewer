// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// A stopped run stops its whole process tree (tools\job-guard.ps1, used by the entry scripts), and no script under tools\ takes
/// a claim in the lane log. The scripts and the job object are Windows facilities, so the process tests return at once elsewhere.
/// </summary>
public class StoppedRunTests : IDisposable
{
    private readonly string _dir = TestTemp.NewFolder("stopped-run");
    private readonly List<int> _pids = new();

    public void Dispose()
    {
        // a test never leaves a process behind, whatever it found: the processes it recorded are ended
        foreach (int pid in _pids)
            try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); } catch (ArgumentException) { } catch (InvalidOperationException) { }
        try { TestTemp.Delete(_dir); } catch (IOException) { }
    }

    private static string WindowsPowerShell => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string Tool(string name) => Path.Combine(TestPaths.RepoRoot, "tools", name);

    // The stand-in for the viewer: starts a helper of its own (a grandchild of godot.ps1) and records both process ids, then waits.
    private string WriteProgram()
    {
        string path = Path.Combine(_dir, "program.ps1");
        File.WriteAllText(path, string.Join("\n",
            "param([string]$PidFile)",
            "$psi = New-Object System.Diagnostics.ProcessStartInfo",
            "$psi.FileName = (Get-Command powershell.exe).Source",
            "$psi.Arguments = '-NoProfile -Command Start-Sleep -Seconds 600'",
            "$psi.UseShellExecute = $false",
            "$helper = [System.Diagnostics.Process]::Start($psi)",
            "Set-Content -LiteralPath $PidFile -Value \"$PID $($helper.Id)\"",
            "Start-Sleep -Seconds 600"));
        return path;
    }

    private Task<string>? _output;

    private Process StartGodotScript(string program, string pidFile, int timeoutSeconds, IReadOnlyDictionary<string, string?>? environment = null, params string[] extraArguments)
    {
        var psi = new ProcessStartInfo(WindowsPowerShell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Tool("godot.ps1"), "-Exe", WindowsPowerShell,
                     "-AppDataDir", Path.Combine(_dir, "appdata"), "-DiagDir", Path.Combine(_dir, "diag"), "-TimeoutSeconds", timeoutSeconds.ToString(),
                     "-ArgLine", $"-NoProfile -ExecutionPolicy Bypass -File \"{program}\" \"{pidFile}\"" }.Concat(extraArguments))
            psi.ArgumentList.Add(a);
        // these tests are about stopping a run, not about claims: the claim guard is off for the script they start
        psi.Environment.Remove("NV_CLAIM_CHECK_SCRIPT");
        foreach (var (k, v) in environment ?? new Dictionary<string, string?>())
            if (v is null) psi.Environment.Remove(k); else psi.Environment[k] = v;
        var p = Process.Start(psi)!;
        _output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        _pids.Add(p.Id);
        return p;
    }

    // A stand-in for dotnet-dump: it records that it was asked for a dump and writes none (the run logs "no dump" for it).
    private string WriteDumpTool(string markerFile)
    {
        string path = Path.Combine(_dir, "dump-tool.cmd");
        File.WriteAllText(path, $"@echo asked> \"{markerFile}\"\r\n@exit /b 0\r\n");
        return path;
    }

    private int[] WaitForProgramPids(string pidFile)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until)
        {
            if (File.Exists(pidFile))
            {
                try
                {
                    var ids = File.ReadAllText(pidFile).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                    if (ids.Length == 2) { _pids.AddRange(ids); return ids; }
                }
                catch (IOException) { }
                catch (FormatException) { }
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("the stand-in program never recorded its process ids");
    }

    private static bool Running(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static bool AllGone(IEnumerable<int> pids, TimeSpan within)
    {
        var until = DateTime.UtcNow + within;
        while (DateTime.UtcNow < until)
        {
            if (!pids.Any(Running)) return true;
            Thread.Sleep(100);
        }
        return !pids.Any(Running);
    }

    [Fact]
    public void Stopping_only_the_script_ends_the_program_and_its_helper_too()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        using var script = StartGodotScript(WriteProgram(), pidFile, timeoutSeconds: 600);
        int[] program = WaitForProgramPids(pidFile);
        Assert.All(program, pid => Assert.True(Running(pid)));

        script.Kill(entireProcessTree: false);   // the one process named, as a stop of a wrapper does

        Assert.True(AllGone(program, TimeSpan.FromSeconds(60)), "the program or its helper was still running 60 s after the script was stopped");
    }

    [Fact]
    public void A_run_that_overruns_its_timeout_is_ended_with_everything_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        using var script = StartGodotScript(WriteProgram(), pidFile, timeoutSeconds: 6);
        int[] program = WaitForProgramPids(pidFile);

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "godot.ps1 did not end after its timeout");
        Assert.Equal(124, script.ExitCode);
        Assert.True(AllGone(program, TimeSpan.FromSeconds(60)), "the program or its helper was still running after the timeout");
    }

    [Fact]
    public void A_run_that_is_expected_to_end_by_timeout_takes_no_dump()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        string marker = Path.Combine(_dir, "dump-asked.txt");
        using var script = StartGodotScript(WriteProgram(), pidFile, timeoutSeconds: 6, null, "-DotnetDump", WriteDumpTool(marker), "-ExpectTimeout");

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "godot.ps1 did not end after its timeout");
        Assert.Equal(124, script.ExitCode);
        int[] program = WaitForProgramPids(pidFile);
        Assert.True(AllGone(program, TimeSpan.FromSeconds(60)), "the program or its helper was still running after the timeout");
        Assert.Contains("expected to end by timeout", _output!.Result);
        Assert.False(File.Exists(marker), "a dump was asked for although the run was expected to end by timeout");
    }

    [Fact]
    public void A_run_that_times_out_unexpectedly_still_takes_the_dump()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        string marker = Path.Combine(_dir, "dump-asked.txt");
        using var script = StartGodotScript(WriteProgram(), pidFile, timeoutSeconds: 6, null, "-DotnetDump", WriteDumpTool(marker));
        int[] program = WaitForProgramPids(pidFile);

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "godot.ps1 did not end after its timeout");
        Assert.Equal(124, script.ExitCode);
        Assert.True(AllGone(program, TimeSpan.FromSeconds(60)), "the program or its helper was still running after the timeout");
        Assert.True(File.Exists(marker), "no dump was asked for although the timeout was unexpected");
    }

    [Fact]
    public void The_automation_check_that_ends_by_timeout_says_so_to_godot_ps1()
    {
        // off_by_default starts the viewer without --automation and lets the run time out, so its start asks for no dump
        string text = File.ReadAllText(Tool("automation.ps1"));
        var start = Regex.Match(text, @"\$v = Start-Viewer ""[^""]*"" \d+[^\r\n]*\r?\n\s*Start-Sleep -Seconds 9");
        Assert.True(start.Success, "the off_by_default start was not found in automation.ps1");
        Assert.Contains("-ExpectTimeout", start.Value);
    }

    [Fact]
    public void Without_the_guard_stopping_only_the_script_leaves_the_program_running()
    {
        // the negative control: it proves the first test can fail, so its pass means the guard did the work
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        using var script = StartGodotScript(WriteProgram(), pidFile, timeoutSeconds: 600, new Dictionary<string, string?> { ["NV_NO_JOB_GUARD"] = "1" });
        int[] program = WaitForProgramPids(pidFile);

        script.Kill(entireProcessTree: false);

        Assert.False(AllGone(program, TimeSpan.FromSeconds(5)), "the program ended with the script although the guard was off");
    }

    // A stand-in for a live check: it loads the claim guard, as every script that starts a viewer does, and starts a program
    // through a middle process. With "orphan" the middle process ends at once, so no parent link leads to the program.
    private string WriteLiveScript(bool orphan, string then)
    {
        string path = Path.Combine(_dir, "live-stand-in.ps1");
        string middle = Path.Combine(_dir, "middle.ps1");
        File.WriteAllText(middle, string.Join("\n",
            "param([string]$PidFile)",
            "$psi = New-Object System.Diagnostics.ProcessStartInfo",
            "$psi.FileName = (Get-Command powershell.exe).Source",
            "$psi.Arguments = '-NoProfile -Command Start-Sleep -Seconds 600'",
            "$psi.UseShellExecute = $false",
            "$program = [System.Diagnostics.Process]::Start($psi)",
            "Set-Content -LiteralPath $PidFile -Value \"$PID $($program.Id)\"",
            orphan ? "exit 0" : "Start-Sleep -Seconds 600"));
        File.WriteAllText(path, string.Join("\n",
            "param([string]$PidFile)",
            $". '{Tool("claim-guard.ps1")}'",
            "$psi = New-Object System.Diagnostics.ProcessStartInfo",
            "$psi.FileName = (Get-Command powershell.exe).Source",
            $"$psi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File \"{middle}\" \"' + $PidFile + '\"'",
            "$psi.UseShellExecute = $false",
            "$middle = [System.Diagnostics.Process]::Start($psi)",
            then));
        return path;
    }

    private Process StartLiveScript(string script, string pidFile, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var psi = new ProcessStartInfo(WindowsPowerShell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, pidFile }) psi.ArgumentList.Add(a);
        psi.Environment.Remove("NV_NO_JOB_GUARD");
        foreach (var (k, v) in environment ?? new Dictionary<string, string?>()) psi.Environment[k] = v;
        var p = Process.Start(psi)!;
        _output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        _pids.Add(p.Id);
        return p;
    }

    [Fact]
    public void Stopping_only_a_live_check_ends_everything_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        using var script = StartLiveScript(WriteLiveScript(orphan: false, "Start-Sleep -Seconds 600"), pidFile);
        int[] program = WaitForProgramPids(pidFile);

        script.Kill(entireProcessTree: false);

        Assert.True(AllGone(program, TimeSpan.FromSeconds(60)), "a process the live check started was still running 60 s after the check was stopped");
    }

    [Fact]
    public void The_stop_path_ends_a_process_whose_parent_has_ended_and_confirms_it_before_the_script_goes_on()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "pids.txt");
        // after the stop the script itself looks whether the program still runs: what it sees is what is true before any claim is released
        string then = string.Join("\n",
            "$middle.WaitForExit()",
            "$ids = (Get-Content -LiteralPath $PidFile) -split ' '",
            "$confirmed = Stop-StartedProcesses",
            "$left = [bool](Get-Process -Id ([int]$ids[1]) -ErrorAction SilentlyContinue)",
            "Write-Output \"confirmed=$confirmed running=$left\"");
        using var script = StartLiveScript(WriteLiveScript(orphan: true, then), pidFile);
        WaitForProgramPids(pidFile);

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "the script did not end");
        Assert.True(_output!.Wait(TimeSpan.FromSeconds(30)), "something the script started still holds its output open");
        Assert.Contains("confirmed=True running=False", _output.Result);
    }

    // A program the stop cannot end: it takes the right to end it away from itself, for this user too, leaving only the rights to
    // look at it and wait for it. A handle opened afterwards cannot end it. It ends by itself when the end file appears.
    private string WriteUnendableProgram(string pidFile, string endFile)
    {
        string path = Path.Combine(_dir, "unendable.ps1");
        File.WriteAllText(path, string.Join("\n",
            "Add-Type -TypeDefinition @\"",
            "using System; using System.Runtime.InteropServices; using System.Security.AccessControl;",
            "public static class NvUnendable {",
            "  [DllImport(\"kernel32.dll\")] static extern IntPtr GetCurrentProcess();",
            "  [DllImport(\"advapi32.dll\", SetLastError = true)] static extern bool SetKernelObjectSecurity(IntPtr h, int info, byte[] descriptor);",
            "  public static bool Apply() { var d = new RawSecurityDescriptor(\"D:(A;;0x00121400;;;WD)\"); var b = new byte[d.BinaryLength]; d.GetBinaryForm(b, 0); return SetKernelObjectSecurity(GetCurrentProcess(), 4, b); }",
            "}",
            "\"@",
            "if (-not [NvUnendable]::Apply()) { exit 1 }",
            $"Set-Content -LiteralPath '{pidFile}' -Value \"$PID\"",
            "$until = (Get-Date).AddSeconds(180)",   // never outlives a failed test by long
            $"while (-not (Test-Path -LiteralPath '{endFile}') -and (Get-Date) -lt $until) {{ Start-Sleep -Milliseconds 100 }}"));
        return path;
    }

    // The whole stop check against a process that survives the stop. The run script is started by a stand-in for the claim
    // wrapper, which releases (writes the marker) when the script ends, as the real wrapper does.
    [Fact]
    public void A_process_the_stop_cannot_end_is_reported_and_the_claim_is_kept_while_it_runs()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pidFile = Path.Combine(_dir, "unendable-pid.txt"), endFile = Path.Combine(_dir, "end-it.txt"), released = Path.Combine(_dir, "claim-released.txt");
        string said = Path.Combine(_dir, "run-said.txt");
        string program = WriteUnendableProgram(pidFile, endFile);
        string run = Path.Combine(_dir, "run-script.ps1");
        File.WriteAllText(run, string.Join("\n",
            $". '{Tool("claim-guard.ps1")}'",
            "$psi = New-Object System.Diagnostics.ProcessStartInfo",
            "$psi.FileName = (Get-Command powershell.exe).Source",
            $"$psi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File \"{program}\"'",
            "$psi.UseShellExecute = $false",
            "$null = [System.Diagnostics.Process]::Start($psi)",
            $"while (-not (Test-Path -LiteralPath '{pidFile}')) {{ Start-Sleep -Milliseconds 100 }}",
            "$confirmed = Stop-StartedProcesses -Seconds 3",
            "[Console]::Out.WriteLine(\"confirmed=$confirmed\")",
            "if (-not $confirmed) { exit 6 }"));
        string wrapper = Path.Combine(_dir, "claim-wrapper.ps1");
        File.WriteAllText(wrapper, string.Join("\n",
            "param([string]$PidFile)",
            "$env:NV_CLAIM_CHECK_SCRIPT = $null",
            $"& powershell.exe -NoProfile -ExecutionPolicy Bypass -File '{run}' *>&1 | ForEach-Object {{ Add-Content -LiteralPath '{said}' -Value \"$_\" }}",
            $"Set-Content -LiteralPath '{released}' -Value \"exit $LASTEXITCODE\""));
        using var claim = StartLiveScript(wrapper, Path.Combine(_dir, "unused.txt"));
        try
        {
            string Said() { try { return File.Exists(said) ? File.ReadAllText(said) : ""; } catch (IOException) { return ""; } }
            var until = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < until && !Said().Contains("STOP NOT CONFIRMED") && !File.Exists(released)) Thread.Sleep(100);
            Assert.Contains("STOP NOT CONFIRMED", Said());
            _pids.Add(int.Parse(File.ReadAllText(pidFile).Trim()));
            // a fixed window: the claim must stay kept while the survivor runs
            Thread.Sleep(TimeSpan.FromSeconds(5));
            Assert.False(File.Exists(released), "the claim was released while a process the run started was still running");
            Assert.True(Running(_pids[^1]), "the planted process ended: the stop could end it after all");

            File.WriteAllText(endFile, "end");
            Assert.True(claim.WaitForExit(TimeSpan.FromSeconds(60)), "the run did not end after the survivor had ended");
            Assert.Equal("exit 6", File.ReadAllText(released).Trim());
            Assert.Contains("confirmed=False", Said());
        }
        finally { File.WriteAllText(endFile, "end"); }
    }

    [Theory]
    [InlineData("render.ps1")]
    [InlineData("stock-smoke.ps1")]
    [InlineData("live-check.ps1")]
    public void The_shared_run_scripts_stop_and_confirm_what_they_started(string name)
    {
        Assert.Matches(@"Stop-StartedProcesses\b", File.ReadAllText(Tool(name)));
    }

    [Fact]
    public void The_live_driver_confirms_that_the_viewer_it_stopped_is_gone()
    {
        string driver = File.ReadAllText(Tool("live-driver.ps1"));
        Assert.Matches(@"Confirm-ProcessesEnded\b", driver[driver.IndexOf("function Stop-LiveViewer", StringComparison.Ordinal)..]);
    }

    // The guard is loaded inside a function by the live driver, so anything it writes to the pipeline would join that function's
    // result: a start that failed would then return two values, which PowerShell takes as true.
    [Fact]
    public void A_refused_join_is_said_without_changing_what_the_calling_function_returns()
    {
        if (!OperatingSystem.IsWindows()) return;
        string path = Path.Combine(_dir, "refused-join.ps1");
        File.WriteAllText(path, string.Join("\n",
            "param([string]$PidFile)",
            "Add-Type -TypeDefinition 'public static class NvJobGuard { public static string Join() { return \"stand-in refusal\"; } }'",
            $"function Start-Thing {{ . '{Tool("job-guard.ps1")}'; return $false }}",
            "$result = @(Start-Thing)",
            "Write-Output \"values=$($result.Count) taken-as=$([bool](Start-Thing))\""));
        using var script = StartLiveScript(path, Path.Combine(_dir, "unused.txt"));

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "the script did not end");
        Assert.True(_output!.Wait(TimeSpan.FromSeconds(30)), "the script's output did not end");
        Assert.Contains("stand-in refusal", _output.Result);
        Assert.Contains("values=1 taken-as=False", _output.Result);
    }

    // Stand-ins for what an earlier run left behind: a lane lock that records releases, a server control script that records
    // what it is asked, and a user database of the kind a stand-alone test server keeps (SQLite, read through Windows' own library).
    private sealed record Leftovers(string Records, string LaneLock, string Releases, string Server, string Calls, string UserDb);

    private Leftovers NewLeftovers(string serverStatusExit = "1")
    {
        string records = Path.Combine(_dir, "records");
        string releases = Path.Combine(_dir, "releases.txt"), calls = Path.Combine(_dir, "calls.txt");
        string laneLock = Path.Combine(_dir, "lane-lock.sh");
        File.WriteAllText(laneLock, string.Join("\n", "#!/usr/bin/env bash",
            "case \"$1\" in", "  status) echo 'ACTIVE   avatar     lane=example since then  token=token-of-the-server  note: up  res=example-server' ;;", "  release) printf '%s\\n' \"$2\" >> \"$(dirname \"$0\")/releases.txt\" ;;", "esac", ""));
        string server = Path.Combine(_dir, "server.ps1");
        File.WriteAllText(server, string.Join("\n",
            "param([string]$Action, [string]$Control, [string]$Lane, [string]$LogFolder)",
            $"Add-Content -LiteralPath '{calls}' -Value $Action",
            $"if ($Action -eq 'status') {{ exit {serverStatusExit} }}", "exit 0"));
        return new Leftovers(records, laneLock, releases, server, calls, Path.Combine(_dir, "users.db"));
    }

    // Runs PowerShell lines with the run clean-up loaded, and returns what they wrote.
    private string RunCleanupLines(Leftovers l, params string[] lines)
    {
        string path = Path.Combine(_dir, "lines-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        File.WriteAllText(path, string.Join("\n", new[] { "$ErrorActionPreference = 'Stop'", $". '{Tool("run-cleanup.ps1")}'" }.Concat(lines)));
        var r = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path], TimeSpan.FromMinutes(2),
            new Dictionary<string, string?> { ["NV_RUN_RECORDS"] = l.Records, ["NV_LANE_LOCK"] = l.LaneLock, ["CLAIM_TOKEN"] = null, ["NV_CLAIM_WRAPPER"] = null, ["NV_RUN_SETTLE_SECONDS"] = "1" });
        Assert.True(r.ExitCode == 0, r.Output);
        return r.Output;
    }

    // A record as a run writes it, then rewritten to belong to the given owner and claim wrapper (an id no process has: dead).
    private void WriteRecord(Leftovers l, string kind, int ownerPid, int wrapperPid, string? sandbox, params string[] extra)
    {
        var lines = new List<string>
        {
            $"$r = New-RunRecord -Kind '{kind}' -Accounts 'alpha', 'beta' -Sandbox '{sandbox ?? Path.Combine(_dir, "sandbox-of-" + kind)}'",
            "$r.State.claims = @('token-of-the-run')",
            $"$r.State.owner = Get-RunProcessStamp {ownerPid}",
            $"$r.State.wrappers = @(Get-RunProcessStamp {wrapperPid})",
        };
        lines.AddRange(extra);
        lines.Add("Save-RunRecord $r");
        RunCleanupLines(l, lines.ToArray());
    }

    private const int NoSuchProcess = 999999999;

    private static string Lines(string path) => File.Exists(path) ? File.ReadAllText(path).Replace("\r", "").Trim() : "";

    private Process StartSleeper(string marker)
    {
        var psi = new ProcessStartInfo(WindowsPowerShell) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-Command", $"Start-Sleep -Seconds 600 # {marker}" }) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        _pids.Add(p.Id);
        return p;
    }

    [Fact]
    public void The_next_start_ends_what_a_dead_run_left_running_and_releases_its_claims()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        string sandbox = Path.Combine(_dir, "sandbox-dead");
        using var left = StartSleeper(sandbox);
        using var other = StartSleeper(Path.Combine(_dir, "sandbox-of-another-run"));
        WriteRecord(l, "live-check", NoSuchProcess, NoSuchProcess, sandbox);

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'live-check'");

        Assert.True(AllGone([left.Id], TimeSpan.FromSeconds(30)), "the process the dead run left was still running");
        Assert.True(Running(other.Id), "a process that is not the dead run's was ended");
        Assert.Equal("token-of-the-run", Lines(l.Releases));
        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'live-check'");
        Assert.Equal("token-of-the-run", Lines(l.Releases));   // a record is cleaned up once: nothing is released again
    }

    [Theory]
    [InlineData("the run is still going", true, false, "live-check")]
    [InlineData("its claim wrapper is still going", false, true, "live-check")]
    [InlineData("it was another kind of run", false, false, "stock-smoke")]
    public void The_next_start_releases_no_claim_that_is_not_its_own_dead_runs(string why, bool ownerAlive, bool wrapperAlive, string cleaningKind)
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        using var alive = StartSleeper("stand-in for a process that is still running");
        WriteRecord(l, "live-check", ownerAlive ? alive.Id : NoSuchProcess, wrapperAlive ? alive.Id : NoSuchProcess, null);

        RunCleanupLines(l, $"Invoke-RunCleanup -Kind '{cleaningKind}'");

        Assert.True(Lines(l.Releases) == "", why + ": a claim was released");
        Assert.True(Running(alive.Id), why + ": a running process was ended");
    }

    [Fact]
    public void The_claim_on_a_downed_server_is_released_even_while_the_dead_runs_wrapper_is_still_ending()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        using var wrapper = StartSleeper("stand-in for a claim wrapper that is still releasing");
        WriteRecord(l, "stock-smoke", NoSuchProcess, wrapper.Id, null,
            $"$r.State.server = @{{ script = '{l.Server}'; control = 'control'; lane = 'example'; claims = @('token-of-the-server'); userDb = '' }}");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'stock-smoke'");

        Assert.Equal("token-of-the-server", Lines(l.Releases));
    }

    [Fact]
    public void A_dead_run_with_no_claim_wrapper_on_record_has_no_claim_released_for_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        WriteRecord(l, "live-check", NoSuchProcess, NoSuchProcess, null, "$r.State.wrappers = @()");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'live-check'");

        Assert.Equal("", Lines(l.Releases));
    }

    [Fact]
    public void A_process_under_the_dead_runs_old_id_that_does_not_name_its_folder_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        using var someoneElses = StartSleeper("a child of whoever has the process id now");
        // the record's owner has this test's process id and another start time: the id was given to another process since
        WriteRecord(l, "live-check", NoSuchProcess, NoSuchProcess, null, $"$r.State.owner = @{{ pid = {Environment.ProcessId}; start = '1' }}");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'live-check'");

        Assert.True(Running(someoneElses.Id), "a process that is not the dead run's was ended");
    }

    [Theory]
    [InlineData("3", "the status could not be read")]
    [InlineData("0", "it is up and cannot be shown to be the dead run's")]
    public void A_server_not_shown_to_be_down_keeps_its_marks_and_claim_and_is_looked_at_again(string statusExit, string why)
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers(serverStatusExit: statusExit);
        WriteRecord(l, "stock-smoke", NoSuchProcess, NoSuchProcess, null,
            $"$r.State.server = @{{ script = '{l.Server}'; control = 'control'; lane = 'example'; claims = @('a-claim-not-held-now'); userDb = '' }}");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'stock-smoke'");
        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'stock-smoke'");

        Assert.DoesNotContain("a-claim-not-held-now", Lines(l.Releases));
        Assert.True(Lines(l.Calls).Split((char)10).Count(c => c == "status") == 2, why + ": the record was closed");
        Assert.DoesNotContain("stop", Lines(l.Calls));
    }

    [Theory]
    [InlineData("live-check", true)]
    [InlineData("live-driver", true)]
    [InlineData("stock-smoke", false)]
    public void After_a_dead_live_run_the_next_start_waits_for_the_region_to_drop_its_account(string kind, bool waits)
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        WriteRecord(l, kind, NoSuchProcess, NoSuchProcess, null);

        string output = RunCleanupLines(l, $"Invoke-RunCleanup -Kind '{kind}'");

        Assert.Equal(waits, output.Contains("waiting 1 s for the region to drop the dead viewer's account"));
    }

    [Fact]
    public void A_run_that_finished_cleanly_leaves_nothing_for_the_next_start()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        WriteRecord(l, "live-driver", NoSuchProcess, NoSuchProcess, null);
        RunCleanupLines(l, "$f = @(Get-ChildItem -LiteralPath $env:NV_RUN_RECORDS -Filter 'live-driver-*.json')[0].FullName",
            "Complete-RunRecord @{ Path = $f; State = (Get-Content -Raw -LiteralPath $f | ConvertFrom-Json) }");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'live-driver'");

        Assert.Equal("", Lines(l.Releases));
    }

    [Fact]
    public void The_next_start_clears_the_online_marks_the_dead_run_made_on_the_server_it_started()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers();
        // one mark from before the run, one made during it: only the second is the run's
        RunCleanupLines(l, $"New-Item -ItemType File -Path '{l.UserDb}' | Out-Null",
            $"[void](Invoke-RunSql '{l.UserDb}' \"CREATE TABLE GridUser (UserID TEXT, Online TEXT, Login TEXT)\")",
            $"[void](Invoke-RunSql '{l.UserDb}' \"INSERT INTO GridUser VALUES ('before','True','1000'), ('during','True','4000000000')\")");
        WriteRecord(l, "stock-smoke", NoSuchProcess, NoSuchProcess, null,
            $"$r.State.server = @{{ script = '{l.Server}'; control = 'control'; lane = 'example'; claims = @('token-of-the-server'); userDb = '{l.UserDb}' }}");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'stock-smoke'");

        string count = RunCleanupLines(l, $"Write-Output ('before=' + (Invoke-RunSql '{l.UserDb}' \"UPDATE GridUser SET Online=Online WHERE UserID='before' AND Online='True'\"))",
            $"Write-Output ('during=' + (Invoke-RunSql '{l.UserDb}' \"UPDATE GridUser SET Online=Online WHERE UserID='during' AND Online='false'\"))");
        Assert.Contains("before=1", count);
        Assert.Contains("during=1", count);
        Assert.Equal("status", Lines(l.Calls));   // the server was down: no stop is sent
        Assert.Equal(new[] { "token-of-the-run", "token-of-the-server" }, Lines(l.Releases).Split('\n').Order().ToArray());
    }

    [Fact]
    public void A_server_the_dead_run_started_that_is_still_up_is_stopped_through_its_stop_script()
    {
        if (!OperatingSystem.IsWindows()) return;
        var l = NewLeftovers(serverStatusExit: "0");
        WriteRecord(l, "stock-smoke", NoSuchProcess, NoSuchProcess, null,
            $"$r.State.server = @{{ script = '{l.Server}'; control = 'control'; lane = 'example'; claims = @('token-of-the-server'); userDb = '' }}");

        RunCleanupLines(l, "Invoke-RunCleanup -Kind 'stock-smoke'");

        Assert.Equal(new[] { "status", "stop", "status" }, Lines(l.Calls).Split('\n'));
    }

    [Theory]
    [InlineData("stock-smoke.ps1")]
    [InlineData("live-check.ps1")]
    [InlineData("live-driver.ps1")]
    public void The_scripts_that_log_in_clean_up_after_their_dead_earlier_runs_first(string name)
    {
        string text = File.ReadAllText(Tool(name));
        Assert.Matches(@"(?m)^\s*Invoke-RunCleanup\b", text);
        Assert.Matches(@"\bNew-RunRecord\b", text);
        Assert.Matches(@"\bComplete-RunRecord\b", text);
    }

    [Fact]
    public void No_script_under_tools_leaves_a_helper_that_outlives_its_run()
    {
        Assert.False(File.Exists(Tool("stop-keeper.ps1")), "the stop keeper is back");
        var outliving = Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "tools"), "*.ps1")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"(?i)stop-?keeper|Win32_Process\s+-MethodName\s+Create|CLAIM_HOLD_FILES"))
            .Select(Path.GetFileName).ToList();
        Assert.Empty(outliving);
    }

    [Fact]
    public void No_script_under_tools_takes_a_claim()
    {
        // a claim belongs to whoever starts the whole run; a script it starts must not take one of its own
        var scripts = Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "tools"), "*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sh", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(scripts);
        // Only tools\claim-guard.ps1 runs the claim check script, and only to check a claim the caller holds (read only); no script takes,
        // renews or releases one.
        var claiming = scripts.Where(f => Regex.IsMatch(File.ReadAllText(f), @"NV_CLAIM_CHECK_SCRIPT", RegexOptions.IgnoreCase))
            .Select(Path.GetFileName).Where(n => !string.Equals(n, "claim-guard.ps1", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Empty(claiming);
        string guard = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "tools", "claim-guard.ps1"));
        Assert.DoesNotMatch(@"(?i)""\$NV_CLAIM_CHECK_UNIX""\s+(acquire|release|renew|force-release)", guard);
        Assert.Contains("check \"$CLAIM_TOKEN\"", guard);
    }
}
