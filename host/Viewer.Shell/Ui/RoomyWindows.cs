// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The windows that are meant to open with room to spare, each with the reason. Every other window the person has not
/// sized opens just high enough for what it holds.</summary>
public static class RoomyWindows
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["inventory"] = "a list: the inventory tree",
        ["people"] = "lists of people and groups",
        ["places"] = "lists of places and history",
        ["outfits"] = "a list of outfits",
        ["appearance"] = "lists of what is worn",
        ["gestures"] = "a list of gestures",
        ["gesture"] = "an editor with a list of steps",
        ["notifications"] = "a list of notices",
        ["nearby_chat"] = "a chat history",
        ["conversations"] = "a chat history",
        ["notecard"] = "a text editor",
        ["script"] = "a text editor",
        ["licences"] = "a long document to read",
        ["world_map"] = "a map",
        ["minimap"] = "a map",
        ["snapshot"] = "a picture preview",
        ["upload_image"] = "a picture preview, empty until a file is chosen",
        ["texture_preview"] = "a picture",
        ["upload_model"] = "a model preview",
        ["upload_bulk"] = "a list of files",
        ["upload_bulk_models"] = "a list of files",
        ["edit_take_folder"] = "a folder list",
        ["edit_item_picker"] = "a list of items",
        ["script_queue"] = "a list of results that fills as it runs",
        ["addon.rlv.restrictions"] = "a list of restrictions",
        ["addon.ao.main"] = "tabs of animation lists that take the room their page has left",
    };

    /// <summary>Why a window is meant to have room; null for one that is not. A numbered window ("notecard.2") is its kind.</summary>
    public static string? ReasonFor(string id)
    {
        if (Reasons.TryGetValue(id, out var reason))
            return reason;
        int dot = id.IndexOf('.');
        return dot > 0 ? Reasons.GetValueOrDefault(id[..dot]) : null;
    }
}
