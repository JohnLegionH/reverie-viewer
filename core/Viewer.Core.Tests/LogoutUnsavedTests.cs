// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text;
using Viewer.Core.Assets;
using Viewer.Core.Inventory;
using Viewer.Shell;
using Viewer.Shell.Inventory;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A logout with unsaved editor text asks first, as the official viewer's quit does: each editor's canClose shows
/// "Save Changes?" (llpreviewscript.cpp, llpreviewnotecard.cpp), the quit waits until the windows have closed
/// (llappviewer.cpp idleShutdown), and Cancel calls it off (abortQuit).</summary>
public class LogoutUnsavedTests
{
    private const string First = "script.1", Second = "script.2", Other = "inventory";

    /// <summary>An editor window as the viewer's script window behaves: the real model, the question, and the save's answer.</summary>
    private sealed class Editor
    {
        private readonly FloaterManager _floaters;
        private readonly string _id;
        public readonly ScriptEditing Model;
        public bool Asking;
        public readonly List<string> Saved = new();

        public Editor(FloaterManager floaters, string id)
        {
            _floaters = floaters;
            _id = id;
            var agent = Guid.NewGuid();
            var access = new ScriptAccess(Guid.NewGuid(), Guid.NewGuid(), agent,
                new NotecardPermissions(agent, agent, 0x7fffffff, 0x7fffffff, 0, 0, 0), false, Guid.Empty, 0);
            Model = new ScriptEditing(access, "Test script");
            Model.TextFetched(AssetFetchResult.Ok(Encoding.UTF8.GetBytes("old")));
            floaters.Register(new FloaterSpec(id, "script.title", new UiSize(300, 300), new UiSize(100, 100)));
            floaters.SetCloseGuard(id, () =>
            {
                if (Model.MayClose())
                    return true;
                Asking = true;
                return false;
            });
            floaters.SetUnsavedCheck(id, () => !Model.MayClose());
            floaters.Open(id);
        }

        public void Answer(ScriptCloseAnswer answer)
        {
            Asking = false;
            switch (Model.CloseAnswered(answer))
            {
                case ScriptCloseStep.Close: _floaters.Close(_id, force: true); break;
                case ScriptCloseStep.Stay: _floaters.CallOffClose(_id); break;
            }
        }

        public void SaveAnswers(ScriptSaveStatus status)
        {
            bool asked = Model.CloseAsked;
            Model.SaveFinished(status == ScriptSaveStatus.Saved
                ? new ScriptSaveResult(status, true, Guid.NewGuid(), [])
                : ScriptSaveResult.Of(status, "no_answer"));
            if (status == ScriptSaveStatus.Saved)
            {
                Saved.Add(Model.Text);
                if (Model.CloseAfterSave)
                    _floaters.Close(_id, force: true);
            }
            else if (asked)
                _floaters.CallOffClose(_id);
        }
    }

    private static (ShellController Shell, List<string> Logouts) Shell()
    {
        var shell = new ShellController(StringTable.English(), () => { });
        shell.Floaters.Register(new FloaterSpec(Other, "script.title", new UiSize(300, 300), new UiSize(100, 100)));
        shell.Floaters.Open(Other);
        return (shell, new List<string>());
    }

    private static string[] Windows(ShellController shell) =>
        shell.Floaters.OpenFloaters.Select(f => f.Id + " " + f.Rect + " " + shell.Floaters.IsMinimized(f.Id)).ToArray();

    [Fact]
    public void Logging_out_with_unsaved_text_asks_before_anything_closes()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.True(editor.Asking);
        Assert.Empty(logouts);
        Assert.True(shell.Floaters.IsOpen(First));
    }

    /// <summary>The official viewer closes every window in the same pass that posts the questions (LLFloaterView::closeAllChildren,
    /// indra/llui/llfloater.cpp:2833-2860, called from LLAppViewer::requestQuit, llappviewer.cpp:4169): the windows with nothing
    /// unsaved are gone while the questions show, minimized ones included (LLFloater::closeFloater unminimizes first, llfloater.cpp:717).</summary>
    [Fact]
    public void The_other_windows_close_as_the_question_shows()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        var clean = new Editor(shell.Floaters, Second);
        editor.Model.Text = "new";
        shell.Floaters.SetMinimized(Other, true);
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.True(editor.Asking);
        Assert.False(clean.Asking);
        Assert.False(shell.Floaters.IsOpen(Other));
        Assert.False(shell.Floaters.IsOpen(Second));
        Assert.Equal([First], shell.Floaters.OpenFloaters.Select(f => f.Id).ToArray());
        Assert.Empty(logouts);
    }

    /// <summary>A window with a close question of its own but no unsaved check (the Appearance window) is not asked about at logout
    /// or quit: the official viewer's wearable editor is a side panel, not a floater with canClose, and closing it reverts its edits
    /// (LLPanelEditWearable::onClose, indra/newview/llpaneleditwearable.cpp:884-888). Such a window closes past its guard.</summary>
    [Fact]
    public void A_window_that_only_asks_when_closed_by_hand_closes_without_asking()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        bool guardAsked = false;
        shell.Floaters.Register(new FloaterSpec("appearance", "script.title", new UiSize(300, 300), new UiSize(100, 100)));
        shell.Floaters.SetCloseGuard("appearance", () => { guardAsked = true; return false; });
        shell.Floaters.Open("appearance");
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.False(guardAsked);
        Assert.False(shell.Floaters.IsOpen("appearance"));
        Assert.True(editor.Asking);
    }

    /// <summary>A second close request while the question waits asks nothing new and does not run the first (the official editors post
    /// their question once, mSaveDialogShown, llpreviewscript.cpp:900-905), and the answer then runs the latest request once.</summary>
    [Fact]
    public void A_second_request_while_the_question_waits_runs_once_after_the_answer()
    {
        var (shell, _) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        var ran = new List<string>();
        shell.Logout.Request(() => ran.Add("first"));
        shell.Logout.Request(() => ran.Add("second"));
        Assert.Empty(ran);
        Assert.True(shell.Logout.Pending);
        editor.Answer(ScriptCloseAnswer.DontSave);
        Assert.Equal(["second"], ran);
    }

    [Fact]
    public void A_minimized_editor_is_brought_back_to_ask()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Floaters.SetMinimized(First, true);
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.False(shell.Floaters.IsMinimized(First));
        Assert.Equal(First, shell.Floaters.FocusedId);
    }

    [Fact]
    public void Keeping_the_editor_calls_the_logout_off_and_closed_windows_stay_closed()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        var asking = Windows(shell);   // the other window is gone by now; the editor stays
        editor.Answer(ScriptCloseAnswer.Cancel);
        Assert.Empty(logouts);
        Assert.Equal(asking, Windows(shell));
        Assert.False(shell.Floaters.IsOpen(Other));   // Cancel does not bring back what was closed (LLAppViewer::abortQuit, llappviewer.cpp:4230-4235)
        Assert.True(shell.Floaters.IsOpen(First));
        Assert.Equal("new", editor.Model.Text);
        // a later close by hand is only a close: the logout is not remembered
        shell.Floaters.Close(First);
        editor.Answer(ScriptCloseAnswer.DontSave);
        Assert.Empty(logouts);
    }

    [Fact]
    public void Saving_logs_out_once_the_save_has_finished()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        editor.Answer(ScriptCloseAnswer.Save);
        Assert.Empty(logouts);
        Assert.True(shell.Logout.Pending);
        editor.SaveAnswers(ScriptSaveStatus.Saved);
        Assert.Equal(["new"], editor.Saved);
        Assert.Equal(["out"], logouts);
        Assert.False(shell.Logout.Pending);
    }

    [Fact]
    public void A_save_that_fails_does_not_log_out_and_keeps_the_text()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        editor.Answer(ScriptCloseAnswer.Save);
        editor.SaveAnswers(ScriptSaveStatus.Failed);
        Assert.Empty(logouts);
        Assert.True(shell.Floaters.IsOpen(First));
        Assert.True(editor.Model.IsDirty);
        Assert.False(shell.Logout.Pending);
        // the window closed later by hand is only a close
        shell.Floaters.Close(First);
        editor.Answer(ScriptCloseAnswer.DontSave);
        Assert.Empty(logouts);
    }

    [Fact]
    public void A_save_already_on_its_way_is_waited_for_and_text_typed_since_stays_unsaved()
    {
        var (shell, _) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "sent";
        Assert.NotNull(editor.Model.BeginSave());
        editor.Model.Text = "typed after";
        Assert.Equal(ScriptCloseStep.WaitForSave, editor.Model.CloseAnswered(ScriptCloseAnswer.Save));
        editor.Model.SaveFinished(new ScriptSaveResult(ScriptSaveStatus.Saved, true, Guid.NewGuid(), []));
        Assert.True(editor.Model.IsDirty);
        Assert.False(editor.Model.CloseAfterSave);
    }

    [Fact]
    public void Discarding_logs_out()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.Empty(logouts);
        editor.Answer(ScriptCloseAnswer.DontSave);
        Assert.Equal(["out"], logouts);
    }

    [Fact]
    public void Logging_out_with_nothing_unsaved_asks_nothing()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.False(editor.Asking);
        Assert.Equal(["out"], logouts);
        Assert.True(shell.Floaters.IsOpen(Other));   // nothing to ask: no window is closed here
        Assert.True(shell.Floaters.IsOpen(First));
    }

    [Fact]
    public void Two_unsaved_editors_both_ask_and_the_logout_waits_for_both()
    {
        var (shell, logouts) = Shell();
        var a = new Editor(shell.Floaters, First);
        var b = new Editor(shell.Floaters, Second);
        a.Model.Text = "one";
        b.Model.Text = "two";
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.True(a.Asking && b.Asking);
        b.Answer(ScriptCloseAnswer.DontSave);
        Assert.Empty(logouts);
        a.Answer(ScriptCloseAnswer.DontSave);
        Assert.Equal(["out"], logouts);
    }

    [Fact]
    public void Keeping_the_second_of_two_calls_the_logout_off_and_the_first_stays_answered()
    {
        var (shell, logouts) = Shell();
        var a = new Editor(shell.Floaters, First);
        var b = new Editor(shell.Floaters, Second);
        a.Model.Text = "one";
        b.Model.Text = "two";
        shell.Logout.Request(() => logouts.Add("out"));
        b.Answer(ScriptCloseAnswer.DontSave);
        a.Answer(ScriptCloseAnswer.Cancel);
        Assert.Empty(logouts);
        Assert.False(shell.Floaters.IsOpen(Second));
        Assert.True(shell.Floaters.IsOpen(First));
        Assert.False(shell.Logout.Pending);
    }

    [Fact]
    public void A_window_opened_with_unsaved_text_while_the_question_waits_is_asked_about_too()
    {
        var (shell, logouts) = Shell();
        var a = new Editor(shell.Floaters, First);
        a.Model.Text = "one";
        shell.Logout.Request(() => logouts.Add("out"));
        var b = new Editor(shell.Floaters, Second);   // opened after the pass that closed the others
        b.Model.Text = "typed later";
        a.Answer(ScriptCloseAnswer.DontSave);
        Assert.Empty(logouts);
        Assert.True(b.Asking);
        b.Answer(ScriptCloseAnswer.DontSave);
        Assert.Equal(["out"], logouts);
    }

    [Fact]
    public void A_drop_while_the_question_waits_forgets_the_logout()
    {
        var (shell, logouts) = Shell();
        var editor = new Editor(shell.Floaters, First);
        editor.Model.Text = "new";
        shell.Logout.Request(() => logouts.Add("out"));
        Assert.True(shell.Logout.Pending);
        new WorldExit().Leave(shell.Floaters);
        Assert.False(shell.Logout.Pending);
        Assert.Empty(logouts);
    }

    /// <summary>The host cannot run in the suite: both of the viewer's logouts go through the question, and both editors
    /// say what is unsaved and when the person keeps it.</summary>
    [Fact]
    public void The_viewers_logouts_and_editors_use_the_question()
    {
        string host = Path.Combine(RepoRoot(), "host", "Viewer.Godot");
        Assert.Contains("Logout.Request(", File.ReadAllText(Path.Combine(host, "Main.Chrome.cs")));
        Assert.Contains("AskThenLogOut(() => _ = RelogHomeAsync(s))", File.ReadAllText(Path.Combine(host, "Main.Hypergrid.cs")));
        foreach (string name in new[] { "ScriptEditorPanels.cs", "NotecardPanels.cs" })
        {
            string source = File.ReadAllText(Path.Combine(host, name));
            Assert.Contains("SetUnsavedCheck(id,", source);
            Assert.Contains("CallOffClose(id)", source);
        }
        // a save the question asked for that fails, or cannot start, calls the logout off; one already on its way is not sent twice
        string script = File.ReadAllText(Path.Combine(host, "ScriptEditorPanels.cs"));
        Assert.Contains("case ScriptCloseStep.Stay:", script);
        Assert.Contains("case ScriptCloseStep.WaitForSave:", script);
        string notecard = File.ReadAllText(Path.Combine(host, "NotecardPanels.cs"));
        Assert.Contains("else if (_closeAfterSave)", notecard);
        Assert.Contains("_session is not { Saving: true } && !Save()", notecard);
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Viewer.sln"))) dir = Path.GetDirectoryName(dir)!;
        return dir ?? throw new InvalidOperationException("repository root not found");
    }
}
