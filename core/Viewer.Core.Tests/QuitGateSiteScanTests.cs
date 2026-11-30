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
        Assert.Matches(@"Gate\.Run\(\(\) => Callable\.From\(\w+\)\.CallDeferred\(\)\)", File.ReadAllText(calls));
        var exit = Method("Main.cs", "", "public override void _ExitTree()");
        int close = exit.IndexOf("EngineCalls.Close(", StringComparison.Ordinal), teardown = exit.IndexOf("Unpresent();", StringComparison.Ordinal);
        Assert.True(close >= 0 && close < teardown, "_ExitTree must close the gate before Unpresent");
        // the textures' wait comes out of the same quit limit
        Assert.Matches(@"_textures\.Quit = _quitWait", Host("Main.cs"));
    }
}
