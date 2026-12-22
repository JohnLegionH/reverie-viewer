// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Threading;
using Godot;
using Viewer.Core.Net;
using Viewer.Shell;
using Viewer.Shell.Notifications;

namespace Viewer.Godot;

/// <summary>
/// The start of the shipping path: the first-run disclosure, then the one question about checking for new versions, then the check
/// itself when the answer is Yes, and its notice (<see cref="UpdateAtStart"/>). A frame costs one test of a field.
/// </summary>
public partial class Main
{
    private UpdateFound? _updateFound;

    private async System.Threading.Tasks.Task AskAtStart(StringTable strings, SettingsService settings)
    {
        if (Disclosures.FirstRunDue(settings) && !await ShowFirstRunDisclosure(strings, settings))
            return;
        if (UpdateAtStart.QuestionDue(settings))
        {
            if (_loginScreen is not { } screen)
                return;
            var answer = await screen.Dialogs.AskAsync(UpdateAtStart.Question(strings), CancellationToken.None);
            if (ReferenceEquals(answer, LoginDialogResult.Cancelled))
                return;   // another dialog took its place unanswered: asked again at the next start, and nothing is requested
            EngineCalls.Post(() =>
            {
                UpdateAtStart.Answer(settings, answer.Confirmed);
                _ = CheckForUpdatesAtStart(settings);
            });
        }
        else
            EngineCalls.Post(() => _ = CheckForUpdatesAtStart(settings));
    }

    private async System.Threading.Tasks.Task CheckForUpdatesAtStart(SettingsService settings)
    {
        var found = await UpdateAtStart.RunAsync(settings, UpdateCheck.HttpGet(new OutboundPolicy(new OutboundOptions()), Log),
            Viewer.Core.Identity.ViewerIdentity.Current.Version, DateTimeOffset.UtcNow,
            write => EngineCalls.Post(write)).ConfigureAwait(false);
        if (found is not null)
            EngineCalls.Post(() => _updateFound = found);
    }

    /// <summary>Says the newer release once: in the world among the notifications, else as a dialog on the login screen once no other
    /// dialog is up and no login is under way. Until one of those holds, it waits.</summary>
    private void ShowUpdateNotice()
    {
        if (_updateFound is not { } found || _strings is not { } strings)
            return;
        if (_chromeInWorld && _notes is { } notes)
        {
            _updateFound = null;
            notes.Model.Post(UpdateAtStart.Notice(strings, found,
                () => notes.Model.Post(Confirmations.OpenLink(found.Page, () => OS.ShellOpen(found.Page.ToString())))));
        }
        else if (_loginScreen is { } screen && screen.IsVisibleInTree() && screen.Dialogs.Current is null && Model is { Busy: false } model && model.Session is not { IsEnded: false })
        {
            _updateFound = null;
            _ = ShowUpdateDialog(screen, strings, found);
        }
    }

    private static async System.Threading.Tasks.Task ShowUpdateDialog(LoginScreen screen, StringTable strings, UpdateFound found)
    {
        var answer = await screen.Dialogs.AskAsync(UpdateAtStart.NoticeDialog(strings, found), CancellationToken.None);
        if (answer.Confirmed)
            EngineCalls.Post(() => screen.OpenPage(found.Page));
    }
}
