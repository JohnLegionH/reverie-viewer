// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.Threading.Tasks;

namespace Viewer.Godot;

/// <summary>Which step of taking a request file failed.</summary>
internal enum TakeStep { None, Read, Move }

/// <summary>What <see cref="ServeRequestTaker.TakeAsync"/> found: the request's lines, or the step that failed and why.</summary>
internal sealed record TakeResult(string[]? Lines, TakeStep FailedStep, Exception? Error, int Attempts)
{
    public bool Taken => Lines is not null;
}

/// <summary>
/// Reads a case's request file and moves it aside (to "&lt;request&gt;.taken") for the batch worker of the render harness (TestRender.Serve.cs).
/// The launcher renames the request into place and the worker sees it at once, so another process (a virus scanner, an indexer) can
/// still have the file open at that moment; Windows then refuses the read or the move with a sharing violation. That is
/// transient, so it is retried a few times with a short backoff; a request that still cannot be taken is reported to the caller
/// (which fails that one case) instead of ending the worker. Any other exception is not caught here.
/// </summary>
internal static class ServeRequestTaker
{
    /// <summary>The waits between attempts, in milliseconds; they add up to about two seconds.</summary>
    internal static readonly int[] BackoffMs = { 20, 40, 80, 160, 320, 640, 740 };

    /// <summary>True for the Windows "file in use" errors: ERROR_SHARING_VIOLATION (32) and ERROR_LOCK_VIOLATION (33).</summary>
    internal static bool IsSharingError(Exception e) => e is IOException io && ((io.HResult & 0xFFFF) is 32 or 33);

    /// <param name="request">The request file.</param>
    /// <param name="pause">Waits the given milliseconds (the worker passes an engine timer; tests pass a recorder).</param>
    internal static async Task<TakeResult> TakeAsync(string request, Func<int, Task> pause)
    {
        int attempts = 0;
        string[]? lines = null;
        TakeStep step = TakeStep.Read;
        Exception? last = null;
        for (int i = 0; ; i++)
        {
            attempts++;
            try
            {
                lines ??= File.ReadAllLines(request);
                step = TakeStep.Move;
                File.Move(request, request + ".taken", true);
                return new TakeResult(lines, TakeStep.None, null, attempts);
            }
            catch (Exception e) when (IsSharingError(e))
            {
                last = e;
                if (i >= BackoffMs.Length) return new TakeResult(null, step, last, attempts);
                await pause(BackoffMs[i]);
            }
        }
    }

    /// <summary>The exit code a case gets in its done file when the worker could not take its request: not a result of the viewer.</summary>
    internal const int HarnessErrorExit = 97;

    /// <summary>The case's tag as the launcher names its request file: "&lt;tag&gt;.request".</summary>
    internal static string TagOf(string request) => Path.GetFileName(request)[..^".request".Length];

    /// <summary>
    /// Fails one case whose request could not be taken, and leaves the worker serving: writes "&lt;tag&gt;.harness-error" (the step, the
    /// number of attempts and the exception) and then "&lt;tag&gt;.done" with <see cref="HarnessErrorExit"/>, each written beside and renamed
    /// into place. The request is moved to "&lt;request&gt;.failed" if that works; the return value is false when it stayed where it was,
    /// so the loop must not pick it up again.
    /// </summary>
    internal static bool FailCase(string folder, string request, TakeResult failed)
    {
        string tag = TagOf(request);
        string text = $"step={failed.FailedStep.ToString().ToLowerInvariant()}\nattempts={failed.Attempts}\nexception={failed.Error?.GetType().Name}: {failed.Error?.Message}\n";
        string error = Path.Combine(folder, tag + ".harness-error");
        File.WriteAllText(error + ".tmp", text);
        File.Move(error + ".tmp", error, true);
        bool moved = true;
        try { File.Move(request, request + ".failed", true); }
        catch (IOException) { moved = false; }
        string done = Path.Combine(folder, tag + ".done");
        File.WriteAllText(done + ".tmp", HarnessErrorExit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.Move(done + ".tmp", done, true);
        return moved;
    }
}
