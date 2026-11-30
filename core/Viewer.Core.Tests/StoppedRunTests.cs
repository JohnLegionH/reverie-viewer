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
        // a folder that held a junction: the link is removed and the call still reports it was refused; the end of the test
        // process removes what is left (TestTemp.DeleteAllRecorded)
        try { TestTemp.Delete(_dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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

    // The one thing done before a start (tools\run-cleanup.ps1): the stock test server's online marks are reset. Stand-ins: a lane
    // lock that records what it is asked and shows one held claim, a server control script, and user files of the kind a stand-alone
    // test server keeps (SQLite, read through Windows' own library).
    private sealed record Marks(string Root, string LaneLock, string Verbs, string Control, string UserDb, string AccountsDb);

    private const string HeldLine = "ACTIVE   avatar     lane=example since then  token=token-held  note: up  res=example-server";

    private Marks NewMarks(string statusLine = "[example] DOWN (no server process)", int statusExit = 1, string claimLine = HeldLine)
    {
        string root = Path.Combine(_dir, "marks");
        Directory.CreateDirectory(root);
        string laneLock = Path.Combine(root, "lane-lock.sh");
        File.WriteAllText(laneLock, string.Join("\n", "#!/usr/bin/env bash",
            "printf '%s\\n' \"$*\" >> \"$(dirname \"$0\")/verbs.txt\"",
            $"[ \"$1\" = status ] && echo '{claimLine}'",
            "exit 0", ""));
        string control = Path.Combine(root, "control.sh");
        string install = Path.Combine(root, "install"), bin = Path.Combine(install, "bin");
        Directory.CreateDirectory(bin);
        WriteControl(control, ControlSettings(install), statusLine, statusExit);
        var m = new Marks(root, laneLock, Path.Combine(root, "verbs.txt"), control, Path.Combine(bin, "griduser.db"), Path.Combine(bin, "userprofiles.db"));
        Sql(m.AccountsDb,
            "CREATE TABLE UserAccounts (PrincipalID TEXT, FirstName TEXT, LastName TEXT)",
            "INSERT INTO UserAccounts VALUES ('id-1','Alpha','One'), ('id-2','Beta','One'), ('id-3','Gamma','One')");
        Sql(m.UserDb,
            "CREATE TABLE GridUser (UserID TEXT, Online TEXT)",
            "INSERT INTO GridUser VALUES ('id-1','True'), ('id-2','True'), ('id-3','True')");
        return m;
    }

    // A Windows path the way a Unix shell writes it, with the drive letter as the first folder.
    private static string ShellPath(string path) => "/" + char.ToLowerInvariant(path[0]) + path[2..].Replace('\\', '/');

    // The lines of a control script the reset reads: the server's install folder, in the shell's form and in Windows' form (each
    // with the environment variable that overrides it), and the line that claims the server.
    private static string[] ControlSettings(string install) => new[]
    {
        $"ROOT=${{EXAMPLE_ROOT:-{ShellPath(install)}}}",
        $"WROOT=${{EXAMPLE_ROOT_W:-{install.Replace('\\', '/')}}}",
        ExampleClaimLine,
    };

    // never run by these tests: the script is only ever asked for its status
    private const string ExampleClaimLine = "[ \"$1\" = start ] && tok=$(bash \"$LOCK\" acquire avatar \"$2\" 240 \"up\" --resource example-server --wait 10)";

    private static void WriteControl(string path, string[] settings, string statusLine = "[example] DOWN (no server process)", int statusExit = 1) =>
        File.WriteAllText(path, string.Join("\n", new[] { "#!/usr/bin/env bash" }.Concat(settings).Concat(new[]
        {
            "printf 'control %s\\n' \"$*\" >> \"$(dirname \"$0\")/verbs.txt\"",
            $"echo '{statusLine}'", $"exit {statusExit}", "",
        })));

    private static string PsText(string s) => "'" + s.Replace("'", "''") + "'";

    private string PowerShellLines(params string[] lines)
    {
        string path = Path.Combine(_dir, "lines-" + Guid.NewGuid().ToString("N")[..8] + ".ps1");
        File.WriteAllText(path, string.Join("\n", new[] { "$ErrorActionPreference = 'Stop'" }.Concat(lines)));
        var r = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path], TimeSpan.FromMinutes(2),
            new Dictionary<string, string?> { ["NV_LOGIN_RETRY_SECONDS"] = "1" });
        Assert.True(r.ExitCode == 0, r.Output);
        return r.Output;
    }

    private const string SqliteType = "Add-Type -TypeDefinition @\"\nusing System; using System.Runtime.InteropServices; using System.Text;\npublic static class NvTestSql {\n" +
        "  [DllImport(\"winsqlite3.dll\")] static extern int sqlite3_open_v2(byte[] f, out IntPtr db, int flags, IntPtr vfs);\n" +
        "  [DllImport(\"winsqlite3.dll\")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr c, IntPtr a, IntPtr e);\n" +
        "  [DllImport(\"winsqlite3.dll\")] static extern int sqlite3_changes(IntPtr db);\n" +
        "  [DllImport(\"winsqlite3.dll\")] static extern int sqlite3_close(IntPtr db);\n" +
        "  public static int Run(string file, string sql) { IntPtr db; if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + \"\\0\"), out db, 6, IntPtr.Zero) != 0) throw new Exception(\"open\");\n" +
        "    try { if (sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + \"\\0\"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) throw new Exception(\"sql\"); return sqlite3_changes(db); } finally { sqlite3_close(db); } } }\n\"@";

    // Makes (when needed) and changes a SQLite file through Windows' own library.
    private void Sql(string database, params string[] statements) =>
        PowerShellLines(new[] { SqliteType }.Concat(statements.Select(s => $"[void][NvTestSql]::Run({PsText(database)}, {PsText(s)})")).ToArray());

    // Which rows of the user file are marked online, by user id.
    private string OnlineIds(Marks m)
    {
        string output = PowerShellLines(SqliteType,
            $"foreach ($id in 'id-1','id-2','id-3') {{ if ([NvTestSql]::Run({PsText(m.UserDb)}, \"UPDATE GridUser SET Online=Online WHERE UserID='$id' AND lower(Online)='true'\") -eq 1) {{ Write-Output $id }} }}");
        return string.Join(" ", output.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith("id-")));
    }

    private (int Exit, string Output) RunReset(Marks m, string? claimToken = "token-held", string accounts = "alphaone,betaone", string? database = null,
        string serverClaim = "example-server", string? rootSetting = null, string? windowsRootSetting = null)
    {
        var r = ChildProcess.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Tool("run-cleanup.ps1"),
                "-Database", database ?? m.UserDb, "-Accounts", accounts, "-Control", m.Control, "-ServerClaim", serverClaim], TimeSpan.FromMinutes(2),
            new Dictionary<string, string?> { ["NV_LANE_LOCK"] = m.LaneLock, ["CLAIM_TOKEN"] = claimToken, ["NV_CLAIM_WRAPPER"] = null,
                ["EXAMPLE_ROOT"] = rootSetting, ["EXAMPLE_ROOT_W"] = windowsRootSetting });
        return (r.ExitCode, r.Output);
    }

    private static string Lines(string path) => File.Exists(path) ? File.ReadAllText(path).Replace("\r", "").Trim() : "";

    private static Dictionary<string, string> Contents(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public void Holding_the_server_claim_with_the_server_down_resets_only_the_runs_accounts_and_writes_only_the_user_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        var before = Contents(m.Root);

        var r = RunReset(m);

        Assert.Equal(0, r.Exit);
        Assert.Contains("reset 2 online mark(s)", r.Output);
        Assert.Equal("id-3", OnlineIds(m));
        var after = Contents(m.Root);
        // the only files that differ: the user file, and the stand-ins' own record of what they were asked
        var changed = after.Keys.Union(before.Keys).Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k)).Order().ToArray();
        Assert.Equal(new[] { Path.Combine("install", "bin", "griduser.db"), "verbs.txt" }, changed);
        // the lane lock is only read, and the server is only asked for its status
        Assert.Equal("status\ncontrol status", Lines(m.Verbs));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a-token-that-holds-nothing")]
    public void Without_holding_the_server_claim_nothing_is_reset_and_it_says_so(string? token)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();

        var r = RunReset(m, token);

        Assert.Equal(0, r.Exit);
        Assert.Contains("the stock server claim is not held", r.Output);
        Assert.Equal("id-1 id-2 id-3", OnlineIds(m));
        Assert.DoesNotContain("release", Lines(m.Verbs));
    }

    [Theory]
    [InlineData("[example] UP simulator pid 1", 0, "the server is up")]
    [InlineData("[example] DOWN (no server process)", 3, "the server status is not clear")]
    [InlineData("something went wrong", 1, "the server status is not clear")]
    public void A_server_not_confirmed_down_has_no_mark_reset_and_it_says_so(string line, int exit, string said)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks(line, exit);

        var r = RunReset(m);

        Assert.Equal(0, r.Exit);
        Assert.Contains(said, r.Output);
        Assert.Equal("id-1 id-2 id-3", OnlineIds(m));
        Assert.Equal("status\ncontrol status", Lines(m.Verbs));
    }

    [Theory]
    [InlineData("ACTIVE   avatar     lane=example since then  token=token-held  note: up  res=another-server")]
    [InlineData("EXPIRED  avatar     lane=example since then  token=token-held  note: up  res=example-server")]
    [InlineData("ACTIVE   build      lane=example since then  token=token-held  note: up  res=example-server")]
    public void A_claim_of_this_command_that_is_not_a_held_one_on_the_server_resets_nothing(string claimLine)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks(claimLine: claimLine);

        var r = RunReset(m);

        Assert.Contains("the stock server claim is not held", r.Output);
        Assert.Equal("id-1 id-2 id-3", OnlineIds(m));
    }

    [Fact]
    public void An_account_name_that_is_not_a_plain_name_resets_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();

        var r = RunReset(m, accounts: "alphaone,x')OR(1=1)--");

        Assert.Contains("no plain account names given", r.Output);
        Assert.Equal("id-1 id-2 id-3", OnlineIds(m));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_user_file_that_is_not_there_or_not_a_full_path_is_not_made(bool relative)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string missing = relative ? "nv-no-such-users.db" : Path.Combine(m.Root, "no-such-users.db");
        var before = Contents(m.Root);

        var r = RunReset(m, database: missing);

        Assert.Contains("no user file at the path given", r.Output);
        Assert.Equal(before, Contents(m.Root));   // nothing was made, and nothing was even asked
    }

    // A refusal changes no file but the stand-ins' own record, says why, and leaves every mark as it was.
    private void AssertRefused(Marks m, string why, Func<(int Exit, string Output)> run)
    {
        var before = Contents(m.Root);
        var r = run();
        Assert.Equal(0, r.Exit);
        Assert.Contains(why, r.Output);
        Assert.Contains("online marks left as they are", r.Output);
        var after = Contents(m.Root);
        Assert.Empty(after.Keys.Union(before.Keys).Where(k => k != "verbs.txt" && before.GetValueOrDefault(k) != after.GetValueOrDefault(k)));
    }

    // a copy of the two user files in another folder: a user file that works, but is not in the server's install folder
    private static string CopyUserFiles(Marks m, string folder)
    {
        Directory.CreateDirectory(folder);
        File.Copy(m.UserDb, Path.Combine(folder, "griduser.db"));
        File.Copy(m.AccountsDb, Path.Combine(folder, "userprofiles.db"));
        return Path.Combine(folder, "griduser.db");
    }

    [Theory]
    [InlineData("elsewhere")]
    [InlineData("install-other")]                  // a folder whose name only begins like the install folder's
    [InlineData("install/bin/../../elsewhere")]    // a path that begins inside the folder and leaves it
    public void A_user_file_outside_the_control_scripts_folder_is_not_touched(string folder)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string outside = CopyUserFiles(m, Path.GetFullPath(Path.Combine(m.Root, folder)));
        string asked = Path.Combine(m.Root, folder.Replace('/', '\\'), "griduser.db");
        Assert.True(File.Exists(outside));

        AssertRefused(m, "the user file is not inside the server's install folder", () => RunReset(m, database: asked));
    }

    [Fact]
    public void A_user_file_reached_through_a_link_inside_the_folder_is_not_touched()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string outside = Path.GetDirectoryName(CopyUserFiles(m, Path.Combine(m.Root, "elsewhere")))!;
        string link = Path.Combine(m.Root, "install", "linked");
        PowerShellLines($"[void](New-Item -ItemType Junction -Path {PsText(link)} -Target {PsText(outside)})");

        AssertRefused(m, "the user file is reached through a link", () => RunReset(m, database: Path.Combine(link, "griduser.db")));
    }

    [Theory]
    [InlineData("no folder line")]
    [InlineData("no Windows folder line")]
    [InlineData("two folder lines")]
    [InlineData("a folder worked out by the script")]
    public void A_control_script_whose_folder_cannot_be_read_resets_nothing(string what)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string[] s = ControlSettings(Path.Combine(m.Root, "install"));
        string[] settings = what switch
        {
            "no folder line" => new[] { s[1], s[2] },
            "no Windows folder line" => new[] { s[0], s[2] },
            "two folder lines" => new[] { s[0], s[0], s[1], s[2] },
            _ => new[] { "ROOT=${EXAMPLE_ROOT:-$HOME/server}", s[1], s[2] },
        };
        WriteControl(m.Control, settings);

        AssertRefused(m, "the server's install folder cannot be read from the control script", () => RunReset(m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Folder_settings_that_name_two_different_folders_reset_nothing(bool onlyTheFirstIsSet)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string other = Path.Combine(m.Root, "other-install");
        string userFile = onlyTheFirstIsSet ? CopyUserFiles(m, Path.Combine(other, "bin")) : m.UserDb;

        AssertRefused(m, "the control script's two folder settings name different folders", () => RunReset(m, database: userFile,
            rootSetting: onlyTheFirstIsSet ? ShellPath(other) : null, windowsRootSetting: onlyTheFirstIsSet ? null : other));
    }

    [Theory]
    [InlineData("another-server")]
    [InlineData("Example-Server")]
    public void A_claim_name_that_is_not_the_control_scripts_resets_nothing(string name)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks(claimLine: HeldLine.Replace("res=example-server", "res=" + name));   // held, under the wrong name

        AssertRefused(m, "the claim name is not the one the control script takes", () => RunReset(m, serverClaim: name));
    }

    [Theory]
    [InlineData("no claim line")]
    [InlineData("two claim lines")]
    [InlineData("a claim name worked out by the script")]
    [InlineData("a claim line that is only a comment")]
    public void A_control_script_whose_claim_name_cannot_be_read_resets_nothing(string what)
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string[] s = ControlSettings(Path.Combine(m.Root, "install"));
        string[] claim = what switch
        {
            "no claim line" => Array.Empty<string>(),
            "two claim lines" => new[] { s[2], s[2].Replace("example-server", "another-server") },
            "a claim name worked out by the script" => new[] { s[2].Replace("example-server", "$NAME") },
            _ => new[] { "# " + s[2] },
        };
        WriteControl(m.Control, new[] { s[0], s[1] }.Concat(claim).ToArray());

        AssertRefused(m, "the claim name cannot be read from the control script", () => RunReset(m));
    }

    [Fact]
    public void A_user_file_in_the_folder_the_control_scripts_own_settings_name_is_reset()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = NewMarks();
        string other = Path.Combine(m.Root, "other-install");
        string userFile = CopyUserFiles(m, Path.Combine(other, "bin"));

        // both settings given, as the control script itself would read them; the user file is the one in that folder
        var r = RunReset(m with { UserDb = userFile }, rootSetting: ShellPath(other), windowsRootSetting: other);

        Assert.Equal(0, r.Exit);
        Assert.Contains("reset 2 online mark(s)", r.Output);
        Assert.Equal("id-3", OnlineIds(m with { UserDb = userFile }));
        Assert.Equal("id-1 id-2 id-3", OnlineIds(m));   // the folder the script's defaults name is not the server's now
    }

    [Fact]
    public void What_is_done_before_a_start_cannot_release_a_claim_end_a_process_or_write_a_file()
    {
        string text = File.ReadAllText(Tool("run-cleanup.ps1"));
        string code = string.Join("\n", text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
        Assert.DoesNotMatch(@"(?i)\brelease\b|force-release|\bacquire\b|\brenew\b|claim\.sh", code);
        Assert.DoesNotMatch(@"(?i)Stop-Process|\.Kill\(|taskkill|\bkill\b|Stop-Service|Invoke-CimMethod|Terminate|Start-Process|-Action\b|\bstop\b|\bshutdown\b", code);
        // no file calls of the runtime's own, no short names of the commands above, no text run as code, no redirect to a file
        Assert.DoesNotMatch(@"(?i)\[(System\.)?IO\.(File|Directory|FileStream)\]|Invoke-Expression|\bScriptBlock\]::Create", code);
        Assert.DoesNotMatch(@">(?!&1)", code);
        Assert.Single(Regex.Matches(code, @"(?i)\bUPDATE\b"));
        Assert.DoesNotMatch(@"(?i)\b(INSERT|DELETE|DROP|CREATE TABLE|ALTER|REPLACE INTO|PRAGMA|VACUUM)\b", code);
        Assert.Contains("2 | 0x40, IntPtr.Zero", code);   // the user file is opened to read and write, never to be made
        Assert.Contains("?mode=ro' AS accounts", code);   // the accounts file only to be read
    }

    // Everything the script can call, read from its parse tree: a command, a method or a redirect into a file that is not listed
    // here fails, whatever it is named. So nothing that changes a file, a claim or a process can be added unnoticed.
    [Fact]
    public void What_is_done_before_a_start_calls_only_what_is_listed()
    {
        if (!OperatingSystem.IsWindows()) return;
        string output = PowerShellLines(
            $"$ast = [System.Management.Automation.Language.Parser]::ParseFile({PsText(Tool("run-cleanup.ps1"))}, [ref]$null, [ref]$null)",
            "foreach ($n in $ast.FindAll({ $true }, $true)) {",
            "    if ($n -is [System.Management.Automation.Language.CommandAst]) { $name = $n.GetCommandName(); if (-not $name) { $name = $n.CommandElements[0].Extent.Text }; Write-Output \"found command $name\" }",
            "    if ($n -is [System.Management.Automation.Language.InvokeMemberExpressionAst]) { Write-Output \"found method $($n.Member.Extent.Text)\" }",
            "    if ($n -is [System.Management.Automation.Language.FileRedirectionAst]) { Write-Output \"found redirect $($n.Extent.Text)\" }",
            "}");
        var found = output.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith("found ")).Select(x => x[6..]).Distinct().ToArray();
        var allowed = new[]
        {
            "command Get-Command", "command ForEach-Object", "command Join-Path", "command Where-Object", "command Select-Object", "command Test-Path",
            "command Split-Path", "command Add-Type", "command Write-Output", "command $bash",
            "command Get-UnixPath", "command Invoke-ReadingScript", "command Test-HoldsServerClaim", "command Get-ServerState", "command Reset-Marks", "command Invoke-MarkReset",
            "method ToLower", "method Split", "method Replace", "method IsPathRooted", "method Run",
            // the check that the user file and claim name are the control script's: all of these only read
            "command Get-Content", "command Get-Item", "command Get-ControlSetting", "command ConvertTo-FolderPath", "command Get-OwnerProblem",
            "method GetEnvironmentVariable", "method GetFullPath", "method TrimEnd", "method StartsWith",
        };
        Assert.Contains("command $bash", found);
        Assert.Empty(found.Except(allowed));
    }

    [Theory]
    [InlineData("stock-smoke.ps1")]
    [InlineData("live-check.ps1")]
    [InlineData("live-driver.ps1")]
    public void The_scripts_that_log_in_keep_no_run_record_and_clean_up_no_other_run(string name)
    {
        Assert.DoesNotMatch(@"Invoke-RunCleanup|RunRecord|RunClaims|NV_RUN_RECORDS", File.ReadAllText(Tool(name)));
    }

    [Theory]
    [InlineData("live-check.ps1")]
    [InlineData("live-driver.ps1")]
    public void A_live_login_goes_through_the_retry_and_opens_no_database(string name)
    {
        string text = File.ReadAllText(Tool(name));
        Assert.Matches(@"Invoke-LoginWithRetry\b", text);
        Assert.DoesNotMatch(@"(?i)sqlite|run-cleanup|\.db\b", text + File.ReadAllText(Tool("login-retry.ps1")));
    }

    // The login retry, with stand-ins for the login call and the viewer's session state.
    private string RunLoginRetry(string firstState, string secondState) =>
        PowerShellLines($". '{Tool("login-retry.ps1")}'",
            "$script:logins = 0; $script:clock = [System.Diagnostics.Stopwatch]::StartNew(); $script:at = @()",
            "$reply = Invoke-LoginWithRetry -Seconds 5 -Login { $script:logins++; $script:at += $script:clock.Elapsed.TotalSeconds; \"reply-$($script:logins)\" } `",
            $"    -State {{ if ($script:logins -eq 1) {{ {firstState} }} else {{ {secondState} }} }}",
            "$gap = if ($script:at.Count -gt 1) { $script:at[1] - $script:at[0] } else { 0 }",
            "Write-Output \"logins=$($script:logins) reply=$reply waited=$($gap -ge 1)\"");

    private const string Refused = "@{ busy = $false; has_session = $false; stage = 'Idle'; ended = $false; status = 'You appear to be already logged in.' }";
    private const string InWorld = "@{ busy = $false; has_session = $true; stage = 'InWorld'; ended = $false; status = '' }";
    private const string OtherFailure = "@{ busy = $false; has_session = $false; stage = 'Idle'; ended = $false; status = 'The password is wrong.' }";

    [Fact]
    public void A_login_refused_because_the_account_is_still_online_is_tried_once_more_after_the_wait()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Contains("logins=2 reply=reply-2 waited=True", RunLoginRetry(Refused, InWorld));
    }

    [Fact]
    public void A_login_refused_twice_is_not_tried_a_third_time()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Contains("logins=2 reply=reply-2", RunLoginRetry(Refused, Refused));
    }

    [Theory]
    [InlineData(InWorld)]
    [InlineData(OtherFailure)]
    public void Any_other_login_answer_is_not_tried_again(string state)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Contains("logins=1 reply=reply-1", RunLoginRetry(state, InWorld));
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
