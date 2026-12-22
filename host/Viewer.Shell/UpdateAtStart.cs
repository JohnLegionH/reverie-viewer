// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>A release newer than the running build, as the start-up check found it.</summary>
/// <param name="Version">The release's version numbers.</param>
/// <param name="Page">The release's page, always an https page of this project on github.com.</param>
/// <param name="Security">The release notes carry <see cref="UpdateAtStart.SecurityMarker"/>.</param>
/// <param name="VideoPack">The release notes carry <see cref="UpdateAtStart.VideoPackMarker"/>.</param>
public sealed record UpdateFound(string Version, Uri Page, bool Security, bool VideoPack);

/// <summary>
/// The opt-in check for a newer release when Reverie starts. The person is asked once, with No as the default; only after a Yes does
/// a start make the request Check for updates makes, at most once a day once a request has been answered (one that got no answer is made again at the next start).
/// Nothing is downloaded or installed, and a request that
/// fails says nothing. The release notes mark what the notice says with whole lines (see BUILDING.md, "Release notes").
/// </summary>
public static class UpdateAtStart
{
    /// <summary>The page the notice opens when the answer names no page of the project.</summary>
    public const string ReleasePage = "https://github.com/JohnLegionH/reverie-viewer/releases/latest";

    private const string ProjectPages = "/JohnLegionH/reverie-viewer/";

    /// <summary>A whole line of the release notes that marks the release as a security update.</summary>
    public const string SecurityMarker = "Security-Update: yes";

    /// <summary>A whole line of the release notes that says the release also updates the video pack.</summary>
    public const string VideoPackMarker = "Video-Pack-Update: yes";

    /// <summary>When the last answered request was made (UTC), kept in the settings file.</summary>
    public const string LastCheckKey = "check_updates_last";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>Whether the question is still to be asked: no answer is stored.</summary>
    public static bool QuestionDue(SettingsService settings) => !settings.Contains(Settings.CheckForUpdatesAtStart.Key);

    /// <summary>Keeps the answer, a No as well as a Yes.</summary>
    public static void Answer(SettingsService settings, bool yes) => settings.Store(Settings.CheckForUpdatesAtStart, yes);

    /// <summary>The question asked once: No is the button Enter presses.</summary>
    public static LoginDialog Question(StringTable s) =>
        new(LoginDialogKind.UpdateQuestion, s.Get("update.ask.title"), s.Get("update.ask.body"), [], "", null, null, null, s.Get("button.yes"), s.Get("button.no"))
        {
            DefaultIsCancel = true,
        };

    /// <summary>The notice as a dialog on the login screen: the first button asks to open the release's page.</summary>
    public static LoginDialog NoticeDialog(StringTable s, UpdateFound found) =>
        new(LoginDialogKind.UpdateNotice, s.Get("update.notice.title"), NoticeBody(s, found), [], "", null, null, null, s.Get("update.open"), s.Get("button.close"));

    /// <summary>The same notice among the notifications, for a result that arrives in the world. It stays until answered; its first
    /// button runs <paramref name="open"/>, which asks before the page opens.</summary>
    public static Notifications.Notification Notice(StringTable s, UpdateFound found, Action open) => new()
    {
        Kind = Notifications.NotificationKind.Offer,
        Title = Notifications.NoticeText.Of("update.notice.title"),
        Body = Notifications.NoticeText.Raw(NoticeBody(s, found)),
        Buttons = [new Notifications.NoticeButton(Notifications.NoticeText.Of("update.open"), 0), new Notifications.NoticeButton(Notifications.NoticeText.Of("button.close"), 1)],
        UniqueKey = "UpdateAvailable",
        Responder = a => { if (a.Button == 0) open(); },
    };

    /// <summary>The notice's words: the version, and a sentence for each marker the release carries.</summary>
    public static string NoticeBody(StringTable s, UpdateFound found)
    {
        string body = s.Get("update.notice.body", found.Version);
        if (found.Security)
            body += " " + s.Get("update.notice.security");
        if (found.VideoPack)
            body += " " + s.Get("update.notice.videopack");
        return body;
    }

    /// <summary>
    /// The start's check: null when the person has not said yes, when a request was answered less than a day ago, when the release is
    /// not newer, and on any failure. The time is stored only for a request whose answer could be read, so after a failure the next
    /// start asks again. <paramref name="write"/> runs that store where the settings may be written (default: where the answer arrives).
    /// Call this where the settings may be read; only the request is awaited.
    /// </summary>
    public static Task<UpdateFound?> RunAsync(SettingsService settings, Func<string, Task<(int Status, string? Body)>> get, string currentVersion, DateTimeOffset now,
        Action<Action>? write = null)
    {
        if (!settings.Get(Settings.CheckForUpdatesAtStart))
            return Task.FromResult<UpdateFound?>(null);
        // a stored time in the future (a clock set back since) does not hold the checks off
        if (DateTimeOffset.TryParse(settings.GetText(LastCheckKey), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var last)
            && now >= last && now - last < Interval)
            return Task.FromResult<UpdateFound?>(null);
        string stamp = now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Action store = () => settings.SetText(LastCheckKey, stamp);
        return AskAsync(get, currentVersion, () => { if (write is null) store(); else write(store); });
    }

    private static async Task<UpdateFound?> AskAsync(Func<string, Task<(int Status, string? Body)>> get, string currentVersion, Action answered)
    {
        try
        {
            var (status, body) = await get(UpdateCheck.LatestReleaseApi).ConfigureAwait(false);
            var result = UpdateCheck.Interpret(status, body, currentVersion);
            if (result.Outcome == UpdateOutcome.CouldNotCheck)
                return null;
            answered();
            if (result.Outcome != UpdateOutcome.Available)
                return null;
            var lines = Lines(body!);
            return new(result.Version!, PageOf(result.Url), Marked(lines, SecurityMarker), Marked(lines, VideoPackMarker));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;   // the person did not ask just now, so an error is not theirs to read
        }
    }

    private static string[] Lines(string releaseJson) =>
        System.Text.Json.Nodes.JsonNode.Parse(releaseJson)?["body"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue(out string? notes)
            ? notes.Split('\n') : [];

    private static bool Marked(string[] lines, string marker) =>
        lines.Any(l => string.Equals(string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), marker, StringComparison.OrdinalIgnoreCase));

    private static Uri PageOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"
            && u.AbsolutePath.StartsWith(ProjectPages, StringComparison.OrdinalIgnoreCase)
            ? u : new Uri(ReleasePage);
}
