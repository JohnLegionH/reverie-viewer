// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Shell;
using Viewer.Shell.Notifications;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The question before a quit in world, as the official viewer asks it: LLAppViewer::userQuit (indra/newview/llappviewer.cpp:4193-4207)
/// posts the ConfirmQuit notification (indra/newview/skins/default/xui/en/notifications.xml, name="ConfirmQuit": "Are you sure you want to
/// quit?", buttons "Quit" (the default) and "Don't Quit", the okcancelignore template with a "Don't show me this again" tick box). It is not
/// asked when the viewer is disconnected, has no window, or the progress screen is up (login, teleport). Ticking the box stores the answer
/// "do not ask" (the notification's "ignores" setting, kept in ignorable_dialogs.xml, llappviewer.cpp:1953-1954) and a quit then goes ahead
/// without it, as the default button (llnotifications.cpp:119-146). The Godot host cannot run in the suite, so its wiring is read as text.
/// </summary>
public class QuitConfirmationTests
{
    private static readonly StringTable Strings = StringTable.English();

    private static string Words(NoticeText t) => Strings.Get(t.Key!, t.Arg ?? "");
    private static string Host(params string[] path) => File.ReadAllText(Path.Combine([TestPaths.RepoRoot, "host", "Viewer.Godot", .. path]));

    private static string Method(string file, string signature)
    {
        string text = Host(file);
        int start = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " is missing from " + file);
        int open = text.IndexOf('{', start), depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0)
                return text.Substring(start, i - start + 1);
        }
        throw new InvalidOperationException("unbalanced braces after " + signature);
    }

    [Fact]
    public void The_question_has_the_official_words_buttons_and_defaults()
    {
        var n = Confirmations.Quit(() => { }, () => { });
        Assert.Equal(NotificationKind.Alert, n.Kind);
        Assert.True(n.Confirmation);
        Assert.Equal("Are you sure you want to quit?", Words(n.Body));
        Assert.Equal(["Quit", "Don't Quit"], n.Buttons.Select(b => Words(b.Label)).ToArray());
        Assert.Equal(Confirmations.Yes, n.DefaultButton);   // Quit is the default, as the template's default="true" index 0
        Assert.Equal(Confirmations.No, n.CancelButton);
        Assert.NotNull(n.UniqueKey);                         // <unique/>: asking twice shows one question
        Assert.True(n.SkipNextTime);                         // the tick box
        Assert.Equal("Don't show me this again", Strings.Get("alert.skip_next_time"));
    }

    [Fact]
    public void Only_Quit_quits_and_Dont_Quit_or_closing_keeps_the_session()
    {
        int quits = 0;
        var n = Confirmations.Quit(() => quits++, () => { });
        n.Responder!(new NotificationAnswer(Confirmations.No, ""));
        n.Responder!(new NotificationAnswer(-1, ""));
        Assert.Equal(0, quits);
        n.Responder!(new NotificationAnswer(Confirmations.Yes, ""));
        Assert.Equal(1, quits);
    }

    [Theory]
    [InlineData(true, 0, true, true)]     // ticked, Quit: do not ask again, and quit
    [InlineData(true, 1, true, false)]    // ticked, Don't Quit: the choice is stored at the answer whichever button (llnotifications.cpp:711-714)
    [InlineData(false, 0, false, true)]   // not ticked: nothing stored
    [InlineData(false, 1, false, false)]
    public void The_tick_box_stores_do_not_ask_at_the_answer(bool ticked, int button, bool stored, bool quit)
    {
        int stores = 0, quits = 0;
        var n = Confirmations.Quit(() => quits++, () => stores++);
        n.SkipChosen!(ticked);
        n.Responder!(new NotificationAnswer(button, ""));
        Assert.Equal(stored ? 1 : 0, stores);
        Assert.Equal(quit ? 1 : 0, quits);
    }

    [Fact]
    public void A_tick_that_was_taken_back_stores_nothing()
    {
        int stores = 0;
        var n = Confirmations.Quit(() => { }, () => stores++);
        n.SkipChosen!(true);
        n.SkipChosen!(false);
        n.Responder!(new NotificationAnswer(Confirmations.Yes, ""));
        Assert.Equal(0, stores);
    }

    [Fact]
    public void The_choice_is_kept_in_the_settings_and_the_question_is_on_by_default()
    {
        var settings = new SettingsService(null);
        Assert.Equal("confirm_quit", Settings.ConfirmQuit.Key);
        Assert.True(settings.Get(Settings.ConfirmQuit));   // a new knob keeps the earlier behaviour only where it was asked before: it is on, as the official default
        QuitQuestion.SkipNextTime(settings);
        Assert.False(settings.Get(Settings.ConfirmQuit));
    }

    [Theory]
    [InlineData(true, false, false, true, true)]    // in world: asked
    [InlineData(false, false, false, true, false)]  // login screen, no session: not asked (userQuit: gDisconnected, no window)
    [InlineData(true, true, false, true, false)]    // progress screen up (teleport): not asked (getProgressView()->getVisible())
    [InlineData(true, false, true, true, false)]    // a quit already under way: a second request quits at once
    [InlineData(true, false, false, false, false)]  // switched off: asks nothing
    public void The_question_is_due_only_in_world_with_no_progress_screen_and_the_setting_on(bool inWorld, bool progress, bool quitting, bool setting, bool due)
    {
        var settings = new SettingsService(null);
        settings.Set(Settings.ConfirmQuit, setting);
        Assert.Equal(due, QuitQuestion.Due(inWorld, progress, quitting, settings));
    }

    [Fact]
    public void The_setting_can_be_switched_back_on_in_Preferences()
    {
        var def = PreferenceCatalog.All.Single(p => p.Key == Settings.ConfirmQuit.Key);
        Assert.Equal(PrefPage.General, def.Page);
        Assert.Equal("Confirm before I quit", Strings.Get("prefs.s.confirm_quit"));   // the official notification's own preference text (ignoretext)
        Assert.Contains(PreferencePageLayout.For(PrefPage.General), s => s.Keys.Contains(Settings.ConfirmQuit.Key));
    }

    [Fact]
    public void The_menu_shortcut_and_close_button_ask_first_and_the_automation_quit_does_not()
    {
        string request = Method("Main.cs", "public void RequestClose()");
        Assert.Contains("QuitQuestion.Due(", request);
        Assert.Contains("Confirmations.Quit(", request);
        Assert.Contains("AskSaveThenClose", request);
        // the question comes before the Save Changes? questions: they are asked only after Quit (userQuit, then requestQuit)
        Assert.DoesNotContain("Logout.Request(", request);
        Assert.Contains("Logout.Request(CloseNow)", Method("Main.cs", "private void AskSaveThenClose()"));
        string auto = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Automation", "AutomationHost.cs"));
        Assert.Contains("_main!.RequestCloseUnasked()", auto);   // the development automation API is not a person at the window
    }

    [Fact]
    public void The_dialog_draws_the_tick_box_when_the_notification_has_one()
    {
        string view = Method("NotificationPanels.cs", "public static (PanelContainer Panel, Button? Default) Build(");
        Assert.Contains("n.SkipNextTime", view);
        Assert.Contains("alert.skip_next_time", view);
        Assert.Contains("n.SkipChosen", view);
    }
}
