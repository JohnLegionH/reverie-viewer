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
        psi.Environment.Remove("CLAIM_HOLD_FILES");   // a test's keeper must not hold the claim the suite runs under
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

    // A stand-in for a run that has logged a viewer in and started a server: an automation port of this test's own that records
    // what it is asked, a token file as a viewer writes it, and a server stop script that records that it was called.
    private sealed class StandInViewer : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Asked = new();
        public int Port { get; }

        public StandInViewer()
        {
            _listener.Start();
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            new Thread(Serve) { IsBackground = true }.Start();
        }

        private void Serve()
        {
            try
            {
                while (true)
                {
                    using var client = _listener.AcceptTcpClient();
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var buffer = new byte[4096];
                    string request = "";
                    try
                    {
                        while (!request.EndsWith('}'))
                        {
                            int n = stream.Read(buffer, 0, buffer.Length);
                            if (n == 0) break;
                            request += System.Text.Encoding.UTF8.GetString(buffer, 0, n);
                        }
                    }
                    catch (IOException) { }
                    if (request.Length == 0) continue;
                    string command = request.Split(' ')[1];
                    Asked.Enqueue(command + " " + request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
                    var reply = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                    stream.Write(reply, 0, reply.Length);
                    if (command == "/v1/quit") { client.Close(); _listener.Stop(); return; }
                }
            }
            catch (System.Net.Sockets.SocketException) { }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => _listener.Stop();
    }

    private (string Script, string Folder, string Stops) WriteLoggedInRun(StandInViewer viewer, string then)
    {
        string folder = Path.Combine(_dir, "evidence-" + Guid.NewGuid().ToString("N"));
        string local = Path.Combine(folder, "localappdata");
        Directory.CreateDirectory(Path.Combine(local, "ReverieViewer", "Automation"));
        File.WriteAllText(Path.Combine(local, "ReverieViewer", "Automation", "automation-1.json"), $"{{\"port\":{viewer.Port},\"token\":\"stand-in-token\"}}");
        string stops = Path.Combine(folder, "server-stops.txt");
        string stopScript = Path.Combine(folder, "server-stand-in.ps1");
        File.WriteAllText(stopScript, string.Join("\n",
            "param([string]$Action, [string]$Control, [string]$Lane, [string]$LogFolder)",
            $"Add-Content -LiteralPath '{stops}' -Value \"$Action $Control $Lane\""));
        string path = Path.Combine(folder, "logged-in-run.ps1");
        File.WriteAllText(path, string.Join("\n",
            "param([string]$PidFile)",
            "$ErrorActionPreference = 'Stop'",
            $". '{Tool("job-guard.ps1")}'",
            "$account = 'stand-in-' + [IO.Path]::GetFileName($PidFile)",
            "Wait-StopKeeper -Accounts $account",
            $"Start-StopKeeper -Folder '{folder}' -Accounts $account",
            $"Add-StopKeeperViewer '{local}'",
            $"Set-StopKeeperServer -Script '{stopScript}' -Control 'control-stand-in' -Lane 'lane-stand-in'",
            "Set-Content -LiteralPath $PidFile -Value 'logged-in'",
            then));
        return (path, folder, stops);
    }

    private static bool WaitFor(Func<bool> done, int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) Thread.Sleep(100);
        return done();
    }

    [Fact]
    public void A_run_stopped_part_way_has_its_viewer_logged_out_and_its_server_stopped()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string ready = Path.Combine(_dir, "ready-stopped.txt");
        var run = WriteLoggedInRun(viewer, "Start-Sleep -Seconds 600");
        using var script = StartLiveScript(run.Script, ready);
        Assert.True(WaitFor(() => File.Exists(ready) || script.HasExited, 90), "the run did not get as far as its login");
        Assert.True(File.Exists(ready), "the run ended before it was logged in");

        script.Kill(entireProcessTree: false);

        Assert.True(WaitFor(() => viewer.Asked.Count >= 2 && File.Exists(run.Stops), 90), $"asked of the viewer: [{string.Join("; ", viewer.Asked)}]; server stop called: {File.Exists(run.Stops)}");
        Assert.Equal(new[] { "/v1/session {\"action\":\"logout\"}", "/v1/quit {}" }, viewer.Asked.ToArray());
        Assert.True(WaitFor(() => ReadShared(run.Stops).Trim() == "stop control-stand-in lane-stand-in", 30));
        string log = Path.Combine(run.Folder, "stop-keeper.log");
        Assert.True(WaitFor(() => ReadShared(log).Contains("clean-up finished"), 60));
        Assert.DoesNotContain("stand-in-token", ReadShared(log));
    }

    [Fact]
    public void The_next_run_for_an_account_waits_until_the_stopped_runs_clean_up_is_over()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string ready = Path.Combine(_dir, "ready-next.txt");
        var run = WriteLoggedInRun(viewer, "Start-Sleep -Seconds 600");
        using var script = StartLiveScript(run.Script, ready);
        Assert.True(WaitFor(() => File.Exists(ready) || script.HasExited, 90), "the run did not get as far as its login");
        Assert.True(File.Exists(ready), "the run ended before it was logged in");
        string next = Path.Combine(_dir, "next-run.ps1");
        File.WriteAllText(next, string.Join("\n",
            "param([string]$PidFile)",
            $". '{Tool("job-guard.ps1")}'",
            "Wait-StopKeeper -Accounts 'stand-in-ready-next.txt'",
            $"[Console]::Out.WriteLine(\"stopped-before-next=$(Test-Path -LiteralPath '{run.Stops}')\")"));

        script.Kill(entireProcessTree: false);
        using var second = StartLiveScript(next, Path.Combine(_dir, "unused.txt"));

        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(120)), "the next run did not get past its wait");
        Assert.True(_output!.Wait(TimeSpan.FromSeconds(30)), "the next run's output did not end");
        Assert.Contains("stopped-before-next=True", _output.Result);
    }

    [Fact]
    public void A_run_that_finished_its_own_logouts_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string ready = Path.Combine(_dir, "ready-finished.txt");
        var run = WriteLoggedInRun(viewer, "Complete-StopKeeper");
        using var script = StartLiveScript(run.Script, ready);
        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "the run did not end");
        Assert.True(File.Exists(ready), "the run ended before it was logged in");

        // a fixed window: it proves that nothing is asked or stopped
        Thread.Sleep(TimeSpan.FromSeconds(5));
        Assert.Empty(viewer.Asked);
        Assert.False(File.Exists(run.Stops));
    }

    // The live driver loads the guard again inside a function each time it starts a viewer: that must not make the script forget
    // the keeper it already has, or its second login would wait for its own keeper.
    [Fact]
    public void A_second_login_after_the_guard_is_loaded_again_does_not_wait_for_the_runs_own_keeper()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string ready = Path.Combine(_dir, "ready-again.txt");
        var run = WriteLoggedInRun(viewer, string.Join("\n",
            "Complete-StopKeeper",
            $"function Start-Again {{ . '{Tool("job-guard.ps1")}'; Wait-StopKeeper -Accounts $account -Seconds 5 }}",
            "Start-Again",
            "[Console]::Out.WriteLine('second login reached')"));
        using var script = StartLiveScript(run.Script, ready);

        Assert.True(script.WaitForExit(TimeSpan.FromSeconds(90)), "the run did not end");
        Assert.True(_output!.Wait(TimeSpan.FromSeconds(30)), "the run's output did not end");
        Assert.Contains("second login reached", _output.Result);
    }

    // A run stopped while the server's start is still going: the keeper waits for that start, and stops the server only when the
    // start was not refused (a refused start means the server is someone else's).
    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void A_server_start_still_going_decides_whether_the_stopped_runs_server_is_shut_down(int startExit, bool stopped)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string ready = Path.Combine(_dir, "ready-start-" + startExit + ".txt");
        var run = WriteLoggedInRun(viewer, string.Join("\n",
            $"$start = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-Command', '\"Start-Sleep -Seconds 8; exit {startExit}\"'",
            "$stand = Get-ChildItem -LiteralPath (Split-Path -Parent $PSCommandPath) -Filter 'server-stand-in.ps1'",
            "Set-StopKeeperServer -Script $stand.FullName -Control 'control-stand-in' -Lane 'lane-stand-in' -StartProcessId $start.Id",
            "Set-Content -LiteralPath \"$PidFile.starting\" -Value 'starting'",
            "Start-Sleep -Seconds 600"));
        using var script = StartLiveScript(run.Script, ready);
        Assert.True(WaitFor(() => File.Exists(ready + ".starting") || script.HasExited, 90), "the run did not get as far as the server start");

        script.Kill(entireProcessTree: false);

        string log = Path.Combine(run.Folder, "stop-keeper.log");
        bool finished = WaitFor(() => ReadShared(log).Contains("clean-up finished"), 90);
        Assert.True(finished, "the clean-up did not finish; its log: " + ReadShared(log));
        Assert.Equal(stopped, File.Exists(run.Stops));
    }

    private static string ReadShared(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    // The keeper's process id, from the file it writes when it is ready.
    private static int KeeperPid(string folder)
    {
        string ready = Assert.Single(Directory.GetFiles(folder, "stop-keeper-*.json.ready"));
        int pid = 0;
        Assert.True(WaitFor(() => int.TryParse(ReadShared(ready).Trim(), out pid), 30), "the keeper wrote no process id");
        return pid;
    }

    private Process StartLoggedInRun((string Script, string Folder, string Stops) run, string tag, IReadOnlyDictionary<string, string?>? environment = null)
    {
        string ready = Path.Combine(_dir, "ready-" + tag + ".txt");
        var script = StartLiveScript(run.Script, ready, environment);
        Assert.True(WaitFor(() => File.Exists(ready) || script.HasExited, 90), "the run did not get as far as its login");
        Assert.True(File.Exists(ready), "the run ended before it was logged in");
        return script;
    }

    private static void WriteServerStandIn(string folder, params string[] lines) =>
        File.WriteAllText(Path.Combine(folder, "server-stand-in.ps1"),
            string.Join("\n", new[] { "param([string]$Action, [string]$Control, [string]$Lane, [string]$LogFolder)" }.Concat(lines)));

    // Another program may be reading the log (a person, a virus scanner, a test): that must not cut the clean-up short.
    [Fact]
    public void A_reader_holding_the_keepers_log_does_not_cut_the_clean_up_short()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        var run = WriteLoggedInRun(viewer, "Start-Sleep -Seconds 600");
        using var script = StartLoggedInRun(run, "held-log");
        string log = Path.Combine(run.Folder, "stop-keeper.log");
        File.WriteAllText(log, "");
        using (new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.Read))   // lets nobody else write
        {
            script.Kill(entireProcessTree: false);
            Assert.True(WaitFor(() => File.Exists(run.Stops), 60), "the server was not stopped while the log was held");
        }
        Assert.True(WaitFor(() => ReadShared(log).Contains("clean-up finished"), 60), "the held lines never reached the log: " + ReadShared(log));
        Assert.Contains("logging out what it started", ReadShared(log));
    }

    // The server stop script can write to its error output; that is a message, not a failure of the clean-up.
    [Fact]
    public void A_server_stop_that_writes_to_its_error_output_is_still_waited_for()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        var run = WriteLoggedInRun(viewer, "Start-Sleep -Seconds 600");
        WriteServerStandIn(run.Folder,
            "[Console]::Error.WriteLine('stand-in warning')",
            "Start-Sleep -Seconds 1",
            $"Add-Content -LiteralPath '{run.Stops}' -Value \"$Action $Control $Lane\"");
        using var script = StartLoggedInRun(run, "stderr");

        script.Kill(entireProcessTree: false);

        string log = Path.Combine(run.Folder, "stop-keeper.log");
        Assert.True(WaitFor(() => ReadShared(log).Contains("clean-up finished") || ReadShared(log).Contains("clean-up failed"), 90), "the clean-up said nothing at its end");
        Assert.Contains("server stop exit 0", ReadShared(log));
        Assert.True(File.Exists(run.Stops), "the server stop did not run to its end");
    }

    // The keeper ends once the run it serves has ended: by itself, stopped, or stopped together with what had started it.
    // While the run still runs, it stays.
    [Theory]
    [InlineData("finished")]
    [InlineData("script-stopped")]
    [InlineData("starter-and-script-stopped")]
    [InlineData("starter-stopped")]
    public void The_keeper_ends_when_its_run_has_ended(string how)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string release = Path.Combine(_dir, "release.txt");
        var run = WriteLoggedInRun(viewer, string.Join("\n",
            "$until = (Get-Date).AddSeconds(150)",
            $"while (-not (Test-Path -LiteralPath '{release}') -and (Get-Date) -lt $until) {{ Start-Sleep -Milliseconds 100 }}",
            "Complete-StopKeeper"));
        string ready = Path.Combine(_dir, "ready-life.txt"), scriptPid = Path.Combine(_dir, "script-pid.txt");
        string starter = Path.Combine(_dir, "starter.ps1");
        File.WriteAllText(starter, string.Join("\n",
            "param([string]$PidFile)",
            $"$child = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', '\"{run.Script}\"', '\"{ready}\"'",
            $"Set-Content -LiteralPath '{scriptPid}' -Value \"$($child.Id)\"",
            "$child.WaitForExit()"));
        using var parent = StartLiveScript(starter, Path.Combine(_dir, "unused.txt"));
        Assert.True(WaitFor(() => File.Exists(ready) || parent.HasExited, 90), "the run did not get as far as its login");
        int keeper = KeeperPid(run.Folder);
        _pids.Add(keeper);
        int child = int.Parse(ReadShared(scriptPid).Trim());
        _pids.Add(child);
        using var runScript = Process.GetProcessById(child);
        _ = runScript.Handle;
        Assert.True(Running(keeper));

        if (how == "finished") File.WriteAllText(release, "go");
        if (how is "starter-and-script-stopped" or "starter-stopped") parent.Kill(entireProcessTree: false);
        if (how is "starter-and-script-stopped" or "script-stopped") runScript.Kill(entireProcessTree: false);
        if (how == "starter-stopped")
        {
            // a fixed window: the run is still going, so its keeper stays
            Thread.Sleep(TimeSpan.FromSeconds(3));
            Assert.True(Running(keeper), "the keeper ended while its run was still going");
            File.WriteAllText(release, "go");
        }

        Assert.True(runScript.WaitForExit(TimeSpan.FromSeconds(90)), "the run did not end");
        Assert.True(AllGone(new[] { keeper }, TimeSpan.FromSeconds(90)), "the keeper was still running 90 s after its run had ended");
    }

    // A clean-up step that never returns must not keep the keeper, or what it started, alive.
    [Fact]
    public void A_clean_up_that_hangs_ends_with_the_keeper_at_its_time_limit()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        var run = WriteLoggedInRun(viewer, "Start-Sleep -Seconds 600");
        string hung = Path.Combine(run.Folder, "hung-pid.txt");
        WriteServerStandIn(run.Folder, $"Set-Content -LiteralPath '{hung}' -Value \"$PID\"", "Start-Sleep -Seconds 150");
        using var script = StartLoggedInRun(run, "hung", new Dictionary<string, string?> { ["NV_STOP_KEEPER_LIMIT_SECONDS"] = "30" });
        int keeper = KeeperPid(run.Folder);
        _pids.Add(keeper);

        script.Kill(entireProcessTree: false);

        Assert.True(WaitFor(() => ReadShared(hung).Trim().Length > 0, 60), "the server stop was never started");
        int child = int.Parse(ReadShared(hung).Trim());
        _pids.Add(child);
        Assert.True(AllGone(new[] { keeper, child }, TimeSpan.FromSeconds(60)), "the keeper or the step it started was still running past the time limit");
        Assert.Contains("time limit", ReadShared(Path.Combine(run.Folder, "stop-keeper.log")));
    }

    // The run can end after a refused start has ended and before it has said so to the keeper. The start's own output still says it.
    [Theory]
    [InlineData("[stock-server] REFUSED: the control script started nothing; not stopping it", false)]
    [InlineData("[stock-server] READY: login address http://login.example.org/", true)]
    public void A_server_start_that_had_already_ended_is_read_from_its_output(string said, bool stopped)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var viewer = new StandInViewer();
        string output = Path.Combine(_dir, "server-start.out");
        File.WriteAllText(output, said + "\r\n");
        var run = WriteLoggedInRun(viewer, string.Join("\n",
            "$start = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-Command', 'exit 0'",
            "$start.WaitForExit()",
            "$stand = Join-Path (Split-Path -Parent $PSCommandPath) 'server-stand-in.ps1'",
            $"Set-StopKeeperServer -Script $stand -Control 'control-stand-in' -Lane 'lane-stand-in' -StartProcessId $start.Id -StartOutput '{output}'",
            "Set-Content -LiteralPath \"$PidFile.starting\" -Value 'starting'",
            "Start-Sleep -Seconds 600"));
        using var script = StartLoggedInRun(run, "ended-start");
        Assert.True(WaitFor(() => File.Exists(Path.Combine(_dir, "ready-ended-start.txt.starting")) || script.HasExited, 90), "the run did not get as far as the server start");

        script.Kill(entireProcessTree: false);

        string log = Path.Combine(run.Folder, "stop-keeper.log");
        Assert.True(WaitFor(() => ReadShared(log).Contains("clean-up finished"), 90), "the clean-up did not finish; its log: " + ReadShared(log));
        Assert.Equal(stopped, File.Exists(run.Stops));
    }

    [Theory]
    [InlineData("stock-smoke.ps1")]
    [InlineData("live-check.ps1")]
    [InlineData("live-driver.ps1")]
    public void The_scripts_that_log_in_hand_their_logins_to_the_stop_keeper(string name)
    {
        string text = File.ReadAllText(Tool(name));
        Assert.Matches(@"(?m)^\s*Wait-StopKeeper\b", text);
        Assert.Matches(@"(?m)^\s*Start-StopKeeper\b", text);
        Assert.Matches(@"(?m)^\s*Add-StopKeeperViewer\b", text);
        Assert.Matches(@"\bComplete-StopKeeper\b", text);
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
