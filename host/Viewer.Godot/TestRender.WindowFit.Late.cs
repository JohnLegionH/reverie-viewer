// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Shell;
using Viewer.Shell.Notifications;
using Viewer.Shell.Ui;

namespace Viewer.Godot;

public partial class TestRender
{
    // Each window whose details can come after it opens, opened while they are still on the way: at its first-open size and at a
    // taller size the viewer saved itself, with the details coming a frame on and well after the window was measured. However they
    // come, the window never gets lower and then higher again, and it ends up showing everything with no empty space under it.
    private async Task FitLateDetails(ShellRoot shell, FloaterManager floaters, FitPlaces places, string setup, List<string> problems)
    {
        static Guid G(int n) => new($"00000000-0000-4000-8000-{n:D12}");
        T Content<T>(string id, string node) where T : Node => (T)shell.Frames[id].FindChild(node, true, false);
        var items = Enumerable.Repeat(ExampleTaskItems(), 4).SelectMany(i => i).ToArray();
        var none = new ObjectContentsView(G(31), 1, null, false);
        var all = new ObjectContentsView(G(31), 1, items, false);
        const string Long = "An example of a description long enough to take several lines of the window, so that what arrives is higher than what was there while the window waited for it.";

        var contents = Content<ContentsPanel>(InteractFeature.ContentsId, "contents_panel");
        var buy = Content<BuyPanel>(InteractFeature.BuyId, "buy_panel");
        var inspect = Content<RowsPanel>(InteractFeature.InspectId, "inspect_rows");
        var land = Content<RowsPanel>(InteractFeature.LandId, "land_rows");
        var item = Content<ItemPropertiesPanel>(ItemPropertiesFeature.FloaterId, "item_properties_panel");
        var info = Content<ObjectInfoPanel>(NotificationFeature.ObjectId, "object_info_panel");
        var thing = new ObjectInfo(G(40), G(41), "Example chair", false, "Example Region/128/128/25");
        var offer = new BuyOffer(G(31), 1, "Example chair", 3, 50, true);
        string? owner = null;

        var cases = new (string Id, Action Waiting, Action Arrives)[]
        {
            (InteractFeature.ContentsId, () => contents.Show(none, false), () => contents.Show(all, true)),
            (InteractFeature.BuyId, () => buy.Show(offer, null, none), () => buy.Show(offer, null, all)),
            (InteractFeature.InspectId, () => inspect.Set(new[] { ("inspect.name", "inspect.loading") }, arriving: true),
                () => inspect.Set(new[] { ("inspect.name", "Example"), ("inspect.description", Long), ("inspect.owner", "Test User"), ("inspect.creator", "Test User") })),
            (InteractFeature.LandId, () => land.Set(new[] { ("land.name", "land.loading") }, arriving: true),
                () => land.Set(new[] { "name", "description", "owner", "area", "access_list", "ban_list", "group_only", "payment_required", "age_required", "pass_list", "pass_price", "pass_hours" }
                    .Select(k => ("land." + k, k == "description" ? Long : "Example value")).ToArray())),
            (ItemPropertiesFeature.FloaterId, () => { owner = null; ExampleItemProperties(shell, _ => owner, install: false); },
                () => { owner = "Example Person With A Name Long Enough To Wrap In The Window"; item.Refresh(); }),
            (NotificationFeature.ObjectId, () => info.Show(thing, null, _ => null), () => info.Show(thing, "Example Person With A Name Long Enough To Wrap In The Window")),
        };

        foreach (var (id, waiting, arrives) in cases)
            foreach (int? saved in new int?[] { null, 700 })
                foreach (int after in new[] { 1, 30 })
                {
                    string label = $"{setup} {id}#{(saved is null ? "first" : "saved")}-after{after}";
                    floaters.Close(id, force: true);
                    places.Remove(id);
                    waiting();
                    if (saved is { } tall)
                    {
                        var size = floaters.SpecOf(id)!.DefaultSize;
                        places.Set(id, new UiRect(40, 40, Math.Max(size.W, 360), Math.Min(tall, floaters.FitHeight)));
                    }
                    floaters.Open(id);
                    var frame = shell.Frames[id];
                    var heights = new List<float>();
                    for (int n = 0; n < after + 40; n++)
                    {
                        if (n == after)
                            arrives();
                        await Frames(1);
                        heights.Add(frame.Size.Y);
                    }
                    bool lowered = false;
                    for (int i = 1; i < heights.Count; i++)
                    {
                        lowered |= heights[i] < heights[i - 1] - 1;
                        if (lowered && heights[i] > heights[i - 1] + 1)
                        {
                            problems.Add($"{label}: the window got lower and then higher: {string.Join(" ", heights.Distinct().Select(h => (int)h))}");
                            break;
                        }
                    }
                    var hidden = FitHidden(frame);
                    if (hidden.X > 1 || hidden.Y > 1)
                        problems.Add($"{label}: {hidden.X:0} wide and {hidden.Y:0} high is hidden once everything has arrived (window {frame.Size.Y:0} high)");
                    float empty = FitEmptyBelow(frame);
                    if (empty > Math.Max(EmptyAllowed, frame.Size.Y * EmptyShare))
                        problems.Add($"{label}: {empty:0} of the {frame.Size.Y:0} high window is empty once everything has arrived");
                    floaters.Close(id, force: true);
                    places.Remove(id);
                    await Frames(1);
                }
    }
}
