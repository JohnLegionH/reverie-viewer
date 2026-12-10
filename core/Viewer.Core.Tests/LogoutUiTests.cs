// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>After a logout the login screen shows with nothing of the world over it, as the official viewer's return to its login screen
/// hides its in-world menu bar and every visible window (llstartup.cpp, reset_login).</summary>
public class LogoutUiTests
{
    private const string Build = "build", Inventory = "inventory", Chat = "conversations", Guarded = "script";

    /// <summary>A shell as the viewer has it: the login screen's menus first, then the menus and windows made during a login.</summary>
    private static (ShellController Shell, WorldExit Exit, MenuHold LoginScreen, string[] LoginMenus) LoggedIn()
    {
        var shell = new ShellController(StringTable.English(), () => { });
        var exit = new WorldExit();
        var atLogin = exit.LoginMenus(Views(shell));
        var loginMenus = Describe(Views(shell));
        shell.Menus.AddMenu("communicate", "menu.communicate");
        shell.Menus.AddEntry("communicate", new MenuEntry("communicate.chat", "menu.communicate", "floater.chat"));
        BuildMenu.Install(shell.Menus, () => true);
        shell.Menus.AddEntry("me", new MenuEntry("me.appearance", "menu.build", "floater.appearance"));
        foreach (var id in new[] { Build, Inventory, Chat, Guarded })
            shell.Floaters.Register(new FloaterSpec(id, "menu.build", new UiSize(300, 300), new UiSize(100, 100)));
        shell.Floaters.SetCloseGuard(Guarded, () => false);   // an editor with unsaved text
        return (shell, exit, atLogin, loginMenus);
    }

    private static IReadOnlyList<TopMenuView> Views(ShellController shell) => TopBarMenuMap.Build(shell.Menus, shell.Commands);

    private static string[] Describe(IReadOnlyList<TopMenuView> views) =>
        views.SelectMany(m => m.Entries.Select(e => m.Id + "/" + e.Id).Prepend(m.Id)).ToArray();

    private static void OpenWindows(ShellController shell)
    {
        foreach (var id in new[] { Build, Inventory, Chat, Guarded })
            shell.Floaters.Open(id);
        shell.Floaters.SetMinimized(Inventory, true);
    }

    [Fact]
    public void Logging_out_with_windows_open_leaves_no_window_over_the_login_card()
    {
        var (shell, exit, _, _) = LoggedIn();
        OpenWindows(shell);
        exit.Leave(shell.Floaters);
        Assert.Empty(new[] { Build, Inventory, Chat, Guarded }.Where(shell.Floaters.IsOpen));
    }

    [Fact]
    public void Logging_out_puts_the_menu_bar_back_to_the_login_screens()
    {
        var (shell, exit, _, loginMenus) = LoggedIn();
        var held = exit.Leave(shell.Floaters);
        Assert.NotNull(held);
        Assert.Equal(loginMenus, Describe(held.Apply(Views(shell))));
    }

    [Fact]
    public void A_second_login_and_logout_hides_the_same_menus_again()
    {
        var (shell, exit, _, loginMenus) = LoggedIn();
        exit.Leave(shell.Floaters);
        // the next login: the hold taken from a bar that already has every menu must not become the login screen's
        exit.LoginMenus(Views(shell));
        OpenWindows(shell);
        var held = exit.Leave(shell.Floaters);
        Assert.NotNull(held);
        Assert.Equal(loginMenus, Describe(held.Apply(Views(shell))));
        Assert.False(shell.Floaters.IsOpen(Build));
    }

    [Fact]
    public void The_windows_open_again_on_the_next_login()
    {
        var (shell, exit, _, _) = LoggedIn();
        OpenWindows(shell);
        exit.Leave(shell.Floaters);
        Assert.True(shell.Floaters.Open(Build));
        Assert.True(shell.Floaters.IsOpen(Build));
        Assert.False(shell.Floaters.IsMinimized(Inventory));
    }

    /// <summary>The shell does this as the world's rows are hidden, which the frame does before it shows the login screen again.</summary>
    [Fact]
    public void The_shell_leaves_the_world_before_the_login_screen_shows()
    {
        string host = Path.Combine(RepoRoot(), "host", "Viewer.Godot");
        string shell = File.ReadAllText(Path.Combine(host, "ShellRoot.cs"));
        int rows = shell.IndexOf("public void ShowWorldRows(", StringComparison.Ordinal);
        string body = shell[rows..shell.IndexOf("private PanelContainer? _caption;", rows, StringComparison.Ordinal)];
        Assert.Contains("_worldExit.Leave(Shell.Floaters)", body);
        Assert.Contains("ClosePopupMenus();", body);
        Assert.Contains("_worldExit.LoginMenus(", shell);
        string main = File.ReadAllText(Path.Combine(host, "Main.cs"));
        int process = main.IndexOf("public override void _Process", StringComparison.Ordinal);
        int chrome = main.IndexOf("UpdateChrome();", process, StringComparison.Ordinal);
        Assert.True(chrome > 0 && chrome < main.IndexOf("Unpresent();", process, StringComparison.Ordinal), "the login screen shows before the windows are closed");
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Viewer.sln"))) dir = Path.GetDirectoryName(dir)!;
        return dir ?? throw new InvalidOperationException("repository root not found");
    }
}
