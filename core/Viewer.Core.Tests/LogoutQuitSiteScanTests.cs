// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Quit, the window's close button and the quit shortcut ask "Save Changes?" before unsaved editor text is lost, as the official
/// viewer does (LLViewerWindow::handleCloseRequest, indra/newview/llviewerwindow.cpp:1469-1487, and the File > Quit command both go to
/// LLAppViewer::userQuit, llappviewer.cpp:4193-4207, then requestQuit, which closes every window: each editor's canClose posts the
/// question, llpreviewscript.cpp:892-908). The Godot host cannot run in the suite, so these read its source text; the live run on the
/// stock server is the behaviour proof.
/// </summary>
public class LogoutQuitSiteScanTests
{
    private static string Host(string file) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", file));

    /// <summary>The text of one method, from its signature to its closing brace.</summary>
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
    public void Quitting_asks_before_the_session_is_touched()
    {
        string request = Method("Main.cs", "public void RequestClose()");
        Assert.DoesNotContain("Logout.Request(", request);   // the quit question comes first (QuitConfirmationTests); the Save Changes? questions follow it
        string ask = Method("Main.cs", "private void AskSaveThenClose()");
        Assert.Contains("Logout.Request(CloseNow)", ask);
        string now = Method("Main.cs", "private void CloseNow()");
        foreach (string step in new[] { "_reconnect?.Forget()", "_close.Request()", "GetTree().Quit(", "_itemProperties?.Commit()", "LetGoOfSelections()", "SavePlaces()" })
        {
            Assert.DoesNotContain(step, request);   // nothing of the quit runs before the answers
            Assert.Contains(step, now);
        }
    }

    [Fact]
    public void The_quit_watchdog_starts_when_the_tree_is_left_and_not_while_a_question_waits()
    {
        Assert.DoesNotContain("_quitWatchdog", Method("Main.cs", "public void RequestClose()"));
        string exit = Method("Main.cs", "public override void _ExitTree()");
        Assert.Contains("_quitWatchdog.Arm()", exit);
        // the one call that leaves the tree for a quit is behind the answers
        Assert.Matches(@"GetTree\(\)\.Quit\(0\)", Method("Main.cs", "private void QuitWhenReady()"));
    }

    [Fact]
    public void The_menu_the_shortcut_the_close_button_and_the_automation_quit_all_reach_the_question()
    {
        string main = Host("Main.cs");
        Assert.Matches(@"new ShellController\(strings, RequestClose,", main);   // Me > Quit and Ctrl+Q run the shell's app.quit command
        Assert.Matches(@"what == NotificationWMCloseRequest && _close is not null\)[^\n]*\n\s*RequestClose\(\)", main);   // the window's close button
        Assert.Contains("_main!.RequestCloseUnasked()", File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Automation", "AutomationHost.cs")));
    }

    /// <summary>The gesture editor counts as unsaved work and asks, as the official gesture editor does
    /// (LLPreviewGesture::canClose, indra/newview/llpreviewgesture.cpp:228-246, handleSaveChangesDialog 269-294).</summary>
    [Fact]
    public void The_gesture_editor_asks_when_it_has_unsaved_changes()
    {
        string install = Method("Main.Gestures.cs", "private GesturePanel Gestures()");
        Assert.Contains("SetCloseGuard(GesturePanel.FloaterId,", install);
        Assert.Contains("SetUnsavedCheck(GesturePanel.FloaterId,", install);
        Assert.Contains("CallOffClose(GesturePanel.FloaterId)", install);
        string panel = Host("GesturePanels.cs");
        Assert.Contains("public bool MayClose()", panel);
        Assert.Contains("public void Answer(int option)", panel);
        Assert.Contains("script.unsaved", panel);
        // a save that fails (or cannot start) while the question waits calls the logout or quit off, as for the notecard and the script
        Assert.Contains("public void SaveFailed()", panel);
        string save = Method("Main.Gestures.cs", "private void SaveGesture(GestureDocument doc)");
        Assert.Equal(3, Regex.Matches(save, @"\bSaveFailed\(\)").Count);   // no session, too many steps, the grid's refusal
        Assert.Contains("ClearPendingSave()", Method("Main.Gestures.cs", "private void DetachGestures()"));   // the session ended under a save
        // Save is not sent twice: the guard comes before the flag is set and before the save is sent
        string save0 = Regex.Match(panel, @"case 0:.*?case 1:", RegexOptions.Singleline).Value;
        int guard = save0.IndexOf("if (_closeAfterSave)", StringComparison.Ordinal);
        int set = save0.IndexOf("_closeAfterSave = true", StringComparison.Ordinal);
        int send = save0.IndexOf("SaveRequested(_doc)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < set && set < send, "the second Save must be refused before the first is marked and sent");
        // Don't Save and Cancel on a save in flight clear the flag, so a late result neither closes the window nor closes it twice
        string rest = panel.Substring(panel.IndexOf("case 1:", StringComparison.Ordinal), 600);
        Assert.Matches(@"case 1:[^}]*_closeAfterSave = false;[^}]*Closing\?\.Invoke\(\)", rest);
        Assert.Matches(@"default:\s*_closeAfterSave = false;\s*Kept\?\.Invoke\(\)", rest);
    }

    /// <summary>The Appearance window is not asked about at logout or quit: the official wearable editor is a side panel and not a
    /// floater with canClose, and closing it reverts the edits (LLPanelEditWearable::onClose, llpaneleditwearable.cpp:884-888).</summary>
    [Fact]
    public void The_appearance_window_is_not_unsaved_work_and_reverts_when_closed_past_its_question()
    {
        string source = Host("AppearancePanels.cs");
        Assert.DoesNotContain("SetUnsavedCheck(", source);
        Assert.Matches(@"Floaters\.Closed \+= id => \{ if \(id == FloaterId\) panel\.DroppedByClose\(\); \};", Regex.Replace(source, @"\s+", " "));
        // the panel's own question and its pending actions go with the window, and a save on its way is left to finish
        string dropped = Method("AppearancePanels.cs", "public void DroppedByClose()");
        Assert.Contains("SaveState: EditSaveState.Saving", dropped);
        int saving = dropped.IndexOf("SaveState: EditSaveState.Saving", StringComparison.Ordinal);
        // the question and the pending actions are cleared whether or not a save is in flight; only the discard waits for it
        Assert.True(dropped.IndexOf("UnsavedPrompt.Visible = false", StringComparison.Ordinal) < saving);
        Assert.True(dropped.IndexOf("_afterDecision = _afterCancel = _afterSave = null", StringComparison.Ordinal) < saving);
        Assert.True(dropped.IndexOf("DiscardAndClose()", StringComparison.Ordinal) > saving);
    }
}
