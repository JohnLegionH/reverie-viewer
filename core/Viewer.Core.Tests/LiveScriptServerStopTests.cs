// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// The live check scripts that start the stock server through tools\stock-server.ps1 stop it only while it may still be their own
/// run's. A start that failed has been stopped by stock-server.ps1 itself; after that another run may start the server, and the
/// control script's stop ends it together with the claim it is held under. Each script runs here as a child process against a
/// stand-in control script that records what it is asked: no server, no login, no claim wrapper, and the viewer program is an empty
/// file. One class per script, so the scripts run in parallel; every test uses its own temp folder.
/// </summary>
public abstract class LiveScriptServerStopTests
{
    private readonly ITestOutputHelper _out;
    protected LiveScriptServerStopTests(ITestOutputHelper output) { _out = output; }

    protected abstract string ScriptName { get; }

    /// <summary>The script's own arguments beyond the sandbox, from the stand-in inputs.</summary>
    protected abstract IEnumerable<string> Arguments(Inputs i);

    protected sealed record Inputs(string Accounts, string Exe, string Control, string GridInfo, string Tag, string NoViewerName);

    private static readonly string[] ClearedSettings =
        ["NV_TEST_ACCOUNTS", "NV_STOCK_ACCOUNT_A", "NV_STOCK_ACCOUNT_B", "NV_STOCK_REGION", "NV_STOCK_GRID_INFO_URL", "NV_STOCK_SERVER_CONTROL",
         "NV_STOCK_LANE", "NV_CLAIM_WRAPPER", "NV_CLAIM_LANE", "NV_CLAIM_ORDER", "CLAIM_TOKEN", "CLAIM_AVATAR", "NV_CLAIM_CHECK_SCRIPT", "NV_CLAIM_KINDS",
         "NV_AVATAR_POOL", "NV_PROTECTED_ACCOUNTS", "NV_STOCK_USER_DB", "NV_STOCK_SERVER_CLAIM", "NV_NO_JOB_GUARD", "NV_AGENT_LIVE_CLAIMED",
         "NV_FRIEND_LIVE_CLAIMED", "NV_GRID_LIVE_CLAIMED", "NV_GRIDP_LIVE_CLAIMED", "NV_GRIDS_LIVE_CLAIMED", "NV_SOUND_LIVE_CLAIMED",
         "NV_SOUND_LIVE_INNER", "NV_GRID_INFO_URL", "NV_LIVE_START", "NV_LIVE_ACCOUNT"];

    /// <summary>Runs the script with a stand-in control script that ends its start and stop with the given codes.</summary>
    private (string Output, string[] Calls) Run(int startExit, int stopExit = 0)
    {
        string root = TestTemp.NewFolder("live-stop");
        string accounts = Path.Combine(root, "accounts.json");
        File.WriteAllText(accounts, "{}");
        string exe = Path.Combine(root, "Reverie.console.exe");
        File.WriteAllText(exe, "");
        string gridInfo = Path.Combine(root, "get_grid_info.xml");
        File.WriteAllText(gridInfo, "<gridinfo><login>http://login.example.org:9400/</login></gridinfo>");
        string calls = Path.Combine(root, "calls.txt");
        string control = Path.Combine(root, "control.sh");
        File.WriteAllText(control, string.Join("\n",
            "#!/usr/bin/env bash",
            "printf '%s\\n' \"$*\" >> \"$(dirname \"$0\")/calls.txt\"",
            "case \"$1\" in",
            $"  start) exit {startExit} ;;",
            "  status) exit 1 ;;",
            $"  stop) exit {stopExit} ;;",
            "  *) exit 0 ;;",
            "esac", ""));
        var inputs = new Inputs(accounts, exe, control, new Uri(gridInfo).AbsoluteUri, Guid.NewGuid().ToString("N")[..8],
            "nv-no-viewer-" + Guid.NewGuid().ToString("N") + "*.exe");
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(TestPaths.RepoRoot, "tools", ScriptName), "-Sandbox", Path.Combine(root, "evidence"), "-StartSeconds", "3" };
        args.AddRange(Arguments(inputs));
        var environment = ClearedSettings.ToDictionary(n => n, _ => (string?)null);
        environment["NV_STOCK_SETTINGS"] = Path.Combine(root, "no-such-settings.env");
        Prepare(inputs, environment);
        var r = ChildProcess.Run("powershell.exe", args, TimeSpan.FromMinutes(3), environment);
        _out.WriteLine($"exit {r.ExitCode}\n{r.Output}");
        string[] made = File.Exists(calls) ? File.ReadAllLines(calls) : [];
        _out.WriteLine("control calls: " + string.Join(", ", made));
        return (r.Output, made);
    }

    protected virtual void Prepare(Inputs i, Dictionary<string, string?> environment) { }

    // what the server's control script is asked to do to the server, status questions (read only) left out
    private static string[] Changes(string[] calls) => calls.Where(c => c != "status").ToArray();

    [Fact]
    public void A_failed_start_is_not_stopped_a_second_time()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Run(startExit: 5);
        // the one stop is stock-server.ps1's own
        Assert.Equal(new[] { "start viewer", "stop" }, Changes(r.Calls));
    }

    [Fact]
    public void A_refused_start_is_not_followed_by_a_stop()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Run(startExit: 1);
        Assert.Equal(new[] { "start viewer" }, Changes(r.Calls));
    }

    [Fact]
    public void A_failed_start_whose_own_stop_failed_is_stopped_once_more()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Run(startExit: 5, stopExit: 2);
        Assert.Equal(new[] { "start viewer", "stop", "stop" }, Changes(r.Calls));
    }

    [Fact]
    public void A_server_this_run_started_is_stopped_once_on_the_way_out()
    {
        if (!OperatingSystem.IsWindows()) return;
        var r = Run(startExit: 0);
        Assert.Equal(new[] { "start viewer", "stop" }, Changes(r.Calls));
    }
}

public sealed class AgentUpdateLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "agent-update-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) =>
        ["-Credentials", i.Accounts, "-Account", "alpha" + i.Tag, "-Region", "Example Region", "-GridInfoUrl", i.GridInfo,
         "-ServerControl", i.Control, "-Exe", i.Exe, "-ViewerProcessName", i.NoViewerName];
}

public sealed class FriendLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "friend-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) =>
        ["-Credentials", i.Accounts, "-AccountA", "alpha" + i.Tag, "-AccountB", "beta" + i.Tag, "-Region", "Example Region",
         "-GridInfoUrl", i.GridInfo, "-ServerControl", i.Control, "-Exe", i.Exe, "-ViewerProcessName", i.NoViewerName];
}

public sealed class GridManagerLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "grid-manager-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) =>
        ["-Credentials", i.Accounts, "-Account", "alpha" + i.Tag, "-GridInfoUrl", i.GridInfo, "-ServerControl", i.Control,
         "-Exe", i.Exe, "-ViewerProcessName", i.NoViewerName];
}

public sealed class GridPagesLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "gridp-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) =>
        ["-Variant", "full", "-Credentials", i.Accounts, "-Account", "alpha" + i.Tag, "-Region", "Example Region",
         "-GridInfoUrl", i.GridInfo, "-ServerControl", i.Control, "-Exe", i.Exe, "-ViewerProcessName", i.NoViewerName];
}

public sealed class GridsLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "grids-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) =>
        ["-Credentials", i.Accounts, "-Account", "alpha" + i.Tag, "-Region", "Example Region", "-GridInfoUrl", i.GridInfo,
         "-ServerControl", i.Control, "-Exe", i.Exe, "-ViewerProcessName", i.NoViewerName];
}

public sealed class SoundLiveServerStopTests(ITestOutputHelper output) : LiveScriptServerStopTests(output)
{
    protected override string ScriptName => "sound-live.ps1";
    protected override IEnumerable<string> Arguments(Inputs i) => ["-Stock", "-Exe", i.Exe];
    // the stock run reads its settings from the environment or the settings file, not from parameters
    protected override void Prepare(Inputs i, Dictionary<string, string?> environment)
    {
        environment["NV_TEST_ACCOUNTS"] = i.Accounts;
        environment["NV_STOCK_ACCOUNT_A"] = "alpha" + i.Tag;
        environment["NV_STOCK_REGION"] = "Example Region";
        environment["NV_STOCK_GRID_INFO_URL"] = i.GridInfo;
        environment["NV_STOCK_SERVER_CONTROL"] = i.Control;
    }
}
