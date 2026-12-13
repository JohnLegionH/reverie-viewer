// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Media;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The media limits count bytes and the allowed-sites size the way the region does: llmediaentry.cpp setStringFieldWithLimit
/// (the address, std::string length in bytes) and setWhiteList (each entry counts its length plus one for the terminator, at most 1024
/// in all and 64 entries).</summary>
public sealed class MediaLimitsTests
{
    private static readonly Guid Object = new("2f1c8e3a-7b94-4d60-a5e1-0c9d8b7a6f54");

    private static FaceMediaEntry With(Func<FaceMediaEntry, FaceMediaEntry> f) => f(PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" });

    [Fact]
    public void An_address_of_600_two_byte_letters_fits_in_characters_and_not_in_bytes()
    {
        string url = "http://a.example.org/" + new string('é', 600);
        Assert.True(url.Length <= PrimMediaEdit.MaxUrlLength);
        Assert.False(PrimMediaEdit.UrlFits(url));
        Assert.True(PrimMediaEdit.UrlFits("http://a.example.org/" + new string('x', 1000)));
        Assert.True(PrimMediaEdit.UrlFits("http://a.example.org/" + new string('x', PrimMediaEdit.MaxUrlLength - 21)));
        Assert.False(PrimMediaEdit.UrlFits("http://a.example.org/" + new string('x', PrimMediaEdit.MaxUrlLength - 20)));
    }

    [Fact]
    public void The_intent_refuses_a_home_or_current_address_that_is_too_long_in_bytes()
    {
        string url = "http://a.example.org/" + new string('é', 600);
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [With(e => e with { HomeUrl = url })], [0]).Validate(), i => i.Code == "edit.media_url_too_long");
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [With(e => e with { CurrentUrl = url })], [0]).Validate(), i => i.Code == "edit.media_url_too_long");
    }

    [Fact]
    public void Each_allowed_site_counts_its_length_plus_one()
    {
        // 64 sites of 16 letters: 1,024 letters (which the old count let through) and 1,088 as the region counts them
        var sites = Enumerable.Range(0, 64).Select(n => $"s{n:D2}.example.org/x".PadRight(16, 'x')[..16]).ToList();
        Assert.Equal(64 * 17, PrimMediaEdit.SitesSize(sites));
        Assert.False(PrimMediaEdit.SitesFit(sites));
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [With(e => e with { Whitelist = sites })], [0]).Validate(), i => i.Code == "edit.media_too_many_sites");
        // 60 sites of 16 letters: 1,020 as counted, which fits
        Assert.True(PrimMediaEdit.SitesFit(sites.Take(60).ToList()));
        Assert.DoesNotContain(new SetObjectMediaIntent(Object, 5, [With(e => e with { Whitelist = sites.Take(60).ToList() })], [0]).Validate(), i => i.Code == "edit.media_too_many_sites");
    }

    [Fact]
    public void The_allowed_sites_count_bytes_not_characters()
    {
        var sites = Enumerable.Range(0, 6).Select(n => new string((char)('é'), 100)).ToList();   // 600 characters, 1,206 bytes as counted
        Assert.True(sites.Sum(s => s.Length) <= PrimMediaEdit.MaxSiteChars);
        Assert.False(PrimMediaEdit.SitesFit(sites));
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [With(e => e with { Whitelist = sites })], [0]).Validate(), i => i.Code == "edit.media_too_many_sites");
    }

    [Fact]
    public void A_site_is_checked_as_it_is_added()
    {
        var have = Enumerable.Range(0, 5).Select(n => new string('a', 200 + n)).ToList();   // 1,015 as counted
        Assert.Equal(SiteAdd.Ok, PrimMediaEdit.CheckSite(have.Take(4).ToList(), have[4]));
        Assert.Equal(SiteAdd.TooBig, PrimMediaEdit.CheckSite(have, "example.org/abcdefgh"));   // 1,015 + 21
        Assert.Equal(SiteAdd.Ok, PrimMediaEdit.CheckSite(have, "ex.org/a"));                  // 1,015 + 9 = 1,024, the most
        Assert.Equal(SiteAdd.Same, PrimMediaEdit.CheckSite(have, have[0]));
        Assert.Equal(SiteAdd.Empty, PrimMediaEdit.CheckSite(have, "  "));
        Assert.Equal(SiteAdd.TooMany, PrimMediaEdit.CheckSite(Enumerable.Range(0, 64).Select(n => $"s{n}").ToList(), "another"));
        Assert.Equal(SiteAdd.TooBig, PrimMediaEdit.CheckSite([], new string('é', 600)));
    }
}
