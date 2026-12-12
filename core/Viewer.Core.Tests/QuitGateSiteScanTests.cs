// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The panels' background work (the texture preview, a playing gesture, the image and model uploads) hands its result to the
/// main thread through <c>EngineCalls.Post</c>, which goes through the quit gate: a call into the engine from another thread
/// while the engine shuts down ends the process. The Godot host cannot run without the engine, so these read its source: in each
/// method, the work that runs off the main thread (a Task.Run, a batch's Changed handler) names no deferred call of its own.
/// </summary>
public class QuitGateSiteScanTests
{
    private static string Host(string file) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", file));

    /// <summary>The text from the first <paramref name="open"/> at or after <paramref name="from"/> to its matching close.</summary>
    private static string Block(string text, int from, char open, char close)
    {
        int start = text.IndexOf(open, from), depth = 0;
        Assert.True(start >= 0, "no block found");
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == open) depth++;
            else if (text[i] == close && --depth == 0) return text[start..(i + 1)];
        }
        throw new InvalidOperationException("unbalanced block");
    }

    private static string Method(string file, string type, string signature)
    {
        var text = Host(file);
        int at = type.Length == 0 ? 0 : text.IndexOf("class " + type, StringComparison.Ordinal);
        Assert.True(at >= 0, type + " not found in " + file);
        int method = text.IndexOf(signature, at, StringComparison.Ordinal);
        Assert.True(method >= 0, signature + " not found in " + file);
        return Block(text, method, '{', '}');
    }

    private static List<string> OffThread(string body)
    {
        var parts = new List<string>();
        foreach (Match m in Regex.Matches(body, @"\bTask\.Run\("))
            parts.Add(Block(body, m.Index, '(', ')'));
        foreach (Match m in Regex.Matches(body, @"\.Changed \+= [^\r\n]*"))
            parts.Add(m.Value);
        return parts;
    }

    [Theory]
    [InlineData("Main.TexturePreview.cs", "", "private void ShowTexturePreview(", 1)]
    [InlineData("Main.Gestures.cs", "", "private void PlayGesture(", 1)]
    [InlineData("BuildPanels.cs", "TextureUploadPanel", "private void AskPrice()", 1)]
    [InlineData("BuildPanels.cs", "TextureUploadPanel", "private void OnUpload()", 2)]
    [InlineData("ModelPanels.cs", "ModelUploadPanel", "private void AskFees()", 2)]
    [InlineData("ModelPanels.cs", "ModelUploadPanel", "private void OnUpload()", 1)]
    public void Background_work_reaches_the_engine_only_through_the_quit_gate(string file, string type, string method, int posts)
    {
        var parts = OffThread(Method(file, type, method));
        Assert.NotEmpty(parts);
        Assert.All(parts, p => Assert.DoesNotMatch(@"\bCallable\b|\bCallDeferred\b", p));
        Assert.Equal(posts, parts.Sum(p => Regex.Matches(p, @"\bEngineCalls\.Post\(").Count));
    }

    /// <summary>A finished upload fetches its new item on the upload's thread, and the inventory's Changed event runs there too,
    /// down to the gestures' handler: so that handler posts through the gate as the panels do.</summary>
    [Fact]
    public void The_inventory_handler_an_upload_reaches_posts_through_the_quit_gate()
    {
        var body = Method("Main.Gestures.cs", "", "private void OnGestureInventoryChanged()");
        Assert.DoesNotMatch(@"\bCallable\b|\bCallDeferred\b", body);
        Assert.Matches(@"\bEngineCalls\.Post\(", body);
    }

    [Fact]
    public void The_host_posts_through_the_gate_and_closes_it_before_the_presentation_is_torn_down()
    {
        var calls = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "EngineCalls.cs");
        Assert.True(File.Exists(calls), "EngineCalls.cs is missing");
        Assert.Matches(@"Gate\.Run\(\(\) => Callable\.From\(Gate\.Guard\(\w+\)\)\.CallDeferred\(\)\)", File.ReadAllText(calls));
        Assert.Matches(@"public static bool Post\(", File.ReadAllText(calls));
        var exit = Method("Main.cs", "", "public override void _ExitTree()");
        int close = exit.IndexOf("EngineCalls.Close(", StringComparison.Ordinal), teardown = exit.IndexOf("Unpresent();", StringComparison.Ordinal);
        Assert.True(close >= 0 && close < teardown, "_ExitTree must close the gate before Unpresent");
        // the textures' wait comes out of the same quit limit
        Assert.Matches(@"_textures\.Quit = _quitWait", Host("Main.cs"));
    }

    /// <summary>Every thread-pool block (a Task.Run, a ContinueWith) in these files: no deferred call of its own, and the posts it makes.</summary>
    private static List<string> PoolBlocks(string file)
    {
        var text = Host(file);
        var parts = new List<string>();
        foreach (Match m in Regex.Matches(text, @"\bTask\.Run\(|\.ContinueWith\("))
            parts.Add(Block(text, m.Index, '(', ')'));
        return parts;
    }

    [Theory]
    [InlineData("Main.Gestures.cs", 5)]       // active gestures at login, a playing gesture, window load, save, activation load
    [InlineData("Main.Hypergrid.cs", 1)]      // landmark
    [InlineData("Main.NewItems.cs", 1)]       // a new item
    [InlineData("NotecardPanels.cs", 3)]      // two opens and a save
    [InlineData("ScriptEditorPanels.cs", 4)]  // fetch, running state and two saves
    public void Work_on_a_pool_thread_posts_only_through_EngineCalls(string file, int posts)
    {
        var blocks = PoolBlocks(file);
        Assert.NotEmpty(blocks);
        Assert.All(blocks, b => Assert.DoesNotMatch(@"\bCallable\b|\bCallDeferred\b", b));
        Assert.Equal(posts, blocks.Sum(b => Regex.Matches(b, @"\bEngineCalls\.Post\(").Count));
    }

    /// <summary>The quit cancels the gesture token, and the cancelled fetch still completes: its continuation must see that and not post.</summary>
    [Fact]
    public void The_gesture_continuations_do_not_post_once_their_token_is_cancelled()
    {
        var continuations = PoolBlocks("Main.Gestures.cs").Where(b => b.StartsWith("(t =>", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, continuations.Count);
        Assert.All(continuations, b => Assert.Matches(@"\.IsCancellationRequested", b));
    }

    [Fact]
    public void The_login_status_and_the_branding_post_through_EngineCalls()
    {
        var status = Regex.Match(Host("LoginScreen.cs"), @"StatusChanged \+= [^\r\n]*").Value;
        var branding = Regex.Match(Host("Main.Chrome.cs"), @"BrandingChanged \+= [^\r\n]*").Value;
        foreach (var line in new[] { status, branding })
        {
            Assert.NotEmpty(line);
            Assert.DoesNotMatch(@"\bCallable\b|\bCallDeferred\b", line);
            Assert.Matches(@"\bEngineCalls\.Post\(", line);
        }
    }

    /// <summary>A refused post (the gate is closed) ends the dialog as cancelled, so a login waiting for it ends and does not hang.</summary>
    [Fact]
    public void A_login_dialog_whose_post_is_refused_ends_as_cancelled()
    {
        var body = Method("LoginDialogView.cs", "LoginDialogHost", "public Task<LoginDialogResult> AskAsync(");
        Assert.DoesNotMatch(@"\bCallDeferred\b", body);
        Assert.Equal(2, Regex.Matches(body, @"if \(!EngineCalls\.Post\(").Count);
        Assert.Equal(3, Regex.Matches(body, @"TrySetCanceled\(\)").Count);   // a refused ask, the cancel itself, a refused cancel
    }

    /// <summary>A post queued before the quit runs after the panel was freed; the preview checks the node is still valid
    /// before it makes an Image and a texture.</summary>
    [Fact]
    public void The_texture_preview_checks_its_panel_is_valid_before_making_its_image()
    {
        var body = Method("Main.TexturePreview.cs", "", "private void ShowTexturePreview(");
        int check = body.IndexOf("GodotObject.IsInstanceValid(_texturePreview)", StringComparison.Ordinal);
        int image = body.IndexOf("Image.CreateFromData(", StringComparison.Ordinal);
        Assert.True(check >= 0 && image > check, "IsInstanceValid(_texturePreview) must come before Image.CreateFromData");
    }

    // Raw deferred calls the host makes on its own, each on the main thread. Anything else would be a call into the engine from a
    // pool thread with no gate: a background result goes through EngineCalls.Post. Entry: file, text on the line, how many lines,
    // and why the caller is on the main thread.
    private static readonly (string File, string Line, int Count, string Why)[] MainThreadDeferred =
    [
        ("AddonPanels.cs", "edit.CallDeferred(Control.MethodName.GrabFocus)", 1, "a text field's UI handler"),
        ("ChromeBars.cs", "Callable.From(CloseCompletionWhenLeft).CallDeferred()", 1, "the Input node's FocusExited signal"),
        ("ChromeBars.cs", "Callable.From(Refit).CallDeferred()", 2, "the Input node's Resized signal, and a UI handler"),
        ("ChromeBars.cs", "Callable.From(Rethemed).CallDeferred()", 1, "the Input node's ThemeChanged signal"),
        ("ChromeBars.cs", "Callable.From(PlaceCompletion).CallDeferred()", 2, "text-field UI handlers"),
        ("ColourPickerWindow.cs", "Callable.From(CloseIfSourceGone).CallDeferred()", 1, "the floater manager's closed event, raised by a UI action"),
        ("HoverHeightWindow.cs", "}).CallDeferred();", 1, "a window's UI handler"),
        ("InventoryPanels.cs", "Callable.From(OnRename).CallDeferred()", 1, "a tree-row UI handler"),
        ("LoginScreen.cs", "Callable.From(() => OS.ShellOpen(page.ToString())).CallDeferred()", 1, "resumes after an await with no ConfigureAwait(false), on the main-thread context"),
        ("LoginScreen.cs", "}).CallDeferred();", 2, "resume after an await with no ConfigureAwait(false), on the main-thread context"),
        ("Main.Chrome.cs", "Callable.From(() => _shell?.ShowNotice(text)).CallDeferred()", 1, "resumes after an await with no ConfigureAwait(false), on the main-thread context"),
        ("Main.cs", "Callable.From(() => Disclosures.FirstRunAccepted(settings)).CallDeferred()", 1, "resumes after an await with no ConfigureAwait(false), on the main-thread context"),
        ("Main.cs", "Callable.From(RequestClose).CallDeferred()", 1, "the same await"),
        ("Main.Gestures.cs", "Callable.From(ShowGesturesPlaying).CallDeferred()", 1, "PlayGesture, before its Task.Run: called from the Gestures window's UI"),
        ("Main.Music.cs", "}).CallDeferred();", 1, "PopupQuestion, called from UI handlers"),
        ("NotificationPanels.cs", "def?.CallDeferred(Control.MethodName.GrabFocus)", 1, "a notification panel's UI handler"),
        ("PreferencesPanels.cs", "CallDeferred(MethodName.UpdateNavigation)", 1, "a UI handler"),
        ("PreferencesPanels.cs", "?.CallDeferred(Control.MethodName.GrabFocus)", 1, "a UI handler"),
        ("ShellRoot.cs", "Callable.From(_menuRefresh.MenuClosed).CallDeferred()", 1, "the menu bar's close event, on the main thread"),
        ("Reverie/TopBar.cs", "Callable.From(Relayout).CallDeferred()", 3, "the location field's event, a menu rebuild and the node's own notification, all on the main thread"),
        ("Reverie/TopBar.cs", "Callable.From(() => Rearranged?.Invoke()).CallDeferred()", 1, "the layout pass, on the main thread"),
    ];

    /// <summary>No raw deferred call from a pool thread anywhere in the host: every one outside EngineCalls is on the list above.</summary>
    [Fact]
    public void No_raw_deferred_call_in_the_host_is_reachable_from_a_pool_thread()
    {
        var root = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot");
        var unlisted = new List<string>();
        var seen = new Dictionary<(string, string), int>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal) || rel == "EngineCalls.cs")
                continue;
            var lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("CallDeferred", StringComparison.Ordinal))
                    continue;
                var entry = MainThreadDeferred.FirstOrDefault(e => e.File == rel && (e.Line.StartsWith("}", StringComparison.Ordinal) ? lines[i].Trim() == e.Line : lines[i].Contains(e.Line, StringComparison.Ordinal)));   // a bare closing line must be the whole line, so a call that merely ends the same way is not let through
                if (entry.File is null) { unlisted.Add(rel + ":" + (i + 1) + " " + lines[i].Trim()); continue; }
                seen[(entry.File, entry.Line)] = seen.GetValueOrDefault((entry.File, entry.Line)) + 1;
            }
        }
        Assert.True(unlisted.Count == 0, "raw deferred calls not on the main-thread list:\n" + string.Join("\n", unlisted));
        foreach (var e in MainThreadDeferred)
            Assert.True(seen.GetValueOrDefault((e.File, e.Line)) == e.Count, e.File + ": '" + e.Line + "' expected " + e.Count + " (stale list entry)");
    }

    /// <summary>The add-on and RLV vetoes run on the thread that submits an action, which can be a pool thread (the gesture player, the
    /// script queue). Their notices go to the main thread's queue; the frame posts them.</summary>
    [Fact]
    public void The_veto_handlers_queue_their_notices_for_the_main_thread()
    {
        foreach (var (file, anchor) in new[] { ("Main.Rlv.cs", "gate.Refused += code =>"), ("Main.Addons.cs", "host.Refused += (name, reason) =>") })
        {
            var text = Host(file);
            int at = text.IndexOf(anchor, StringComparison.Ordinal);
            Assert.True(at >= 0, anchor + " not found");
            int brace = text.IndexOf('{', at);
            Assert.Matches(@"_vetoNotices\.Post\(", text[at..brace]);   // the lambda's body is what the queue runs
            var handler = Block(text, at, '{', '}');
            Assert.Equal(1, Regex.Matches(handler, @"Model\.Post\(").Count);
            Assert.Matches(@"_vetoNotices\.Drain\(\)", Host("Main.Addons.cs"));
        }
    }
}
