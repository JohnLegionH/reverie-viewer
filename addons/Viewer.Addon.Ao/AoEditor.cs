// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Addons;
using Viewer.Overrider;

namespace Viewer.Addon.Ao;

/// <summary>
/// The overrider's set editor, on the two tabs of its window: one state's animations on the first; the sets, importing and
/// reading again on the second. Building a set needs no notecard and no naming rules. Animations or a folder dropped on the
/// editor open a review list where each animation shows the state its name suggests (or Unsorted), in a list the user can
/// change, with Skip; nothing is written until Add. Animations dragged onto a state's row are linked there directly. A state's
/// animations are listed: clicking one plays it on the user's own avatar in this viewer only, and Remove moves its link to the
/// Trash. Sets are made, copied, renamed and removed (to the Trash, after a confirm). Everything is written in the layout the
/// Firestorm viewer reads (<see cref="AoLibrary"/>), inside #Firestorm/#AO only.
/// </summary>
public sealed partial class AoAddon
{
    private const string Unsorted = "Unsorted", Skip = "Skip";

    private static readonly AoStateId[] States = Enum.GetValues<AoStateId>();
    private static readonly AoSet StateNames = new(Guid.Empty);

    private AddonLabel? _setLabel, _editorStatus;
    private AddonButtonRow? _standRow;
    private AddonTabs? _tabs;
    private int _tab;
    private AddonTextField? _newName;
    private AddonButtonRow? _newRow;
    private AddonButton? _make;
    private AddonChoice? _editSet;
    private Prompt _prompt;
    private bool _askingName => _prompt != Prompt.None;
    private Guid _awaiting;          // a set just made or copied that the inventory has not shown yet
    private double _awaitUntil, _nextLook;

    /// <summary>What the name prompt is asking for.</summary>
    private enum Prompt { None, New, Copy, Rename }
    private string? _laidOut;
    private AddonButtonRow? _setRow;
    private AddonDropZone? _drop;
    private AddonChoice? _show;
    private AddonDockItem? _dockItem;

    /// <summary>The dock button's menu: the sets, the one in use checked, then "Edit sets..." (the spec's set picker).</summary>
    private IReadOnlyList<AddonDockMenuEntry> DockMenu()
    {
        var current = _engine?.CurrentSet?.Name;
        var entries = _names.Select(n => new AddonDockMenuEntry(n, Checked: n == current)).ToList();
        if (entries.Count > 0)
            entries.Add(new AddonDockMenuEntry("", Separator: true));
        entries.Add(new AddonDockMenuEntry("Edit sets..."));
        return entries;
    }
    private IReadOnlyList<AoReviewRow>? _review;
    private Guid _confirmRemove;
    private AoStateId _shown = AoStateId.Standing;
    private Guid _chosen;            // the step of the state shown that Move up and Move down act on
    private AddonButton? _up, _down;
    private AddonButtonRow? _orderRow;
    private AddonToggle? _cycle, _random, _defaultSet, _sitOverride, _mouselookStand;
    private AddonTextField? _cycleTime;
    private string? _timeShown;      // what the time field was last filled for, so typing in it is not overwritten
    private Guid _previewing;

    /// <summary>What was typed, asked or being reviewed belongs to the login that ended: the next one, maybe another account, sees none of it.</summary>
    private void ForgetLogin()
    {
        _prompt = Prompt.None;
        _review = null;
        _confirmRemove = _awaiting = _editing = _chosen = _previewing = Guid.Empty;
        _timeShown = null;
        _laidOut = null;
        if (_newName is not null) _newName.Value = "";
        if (_cycleTime is not null) _cycleTime.Value = "";
        Status("");
    }

    private static string StateName(AoStateId id) => StateNames.GetState(id).Name;

    /// <summary>The window's set editing controls and the dock button; called from <see cref="Start"/>.</summary>
    private void StartEditor(IAddonContext context)
    {
        _setLabel = new AddonLabel("set_label");
        // the sets, to pick the one being edited; a set just made, copied or renamed is picked here
        _editSet = new AddonChoice("edit_set") { Text = "Set to edit:" };
        _editSet.Chosen += index =>
        {
            var sets = Library()?.SetFolders() ?? [];
            if (index >= 0 && index < sets.Count)
                _editing = sets[index].Id;
            Layout();
        };
        var newSet = new AddonButton("set_new") { Text = "New set" };
        var copy = new AddonButton("set_copy") { Text = "Copy" };
        var rename = new AddonButton("set_rename") { Text = "Rename" };
        var remove = new AddonButton("set_remove") { Text = "Remove set" };
        // New set, Copy and Rename ask for the name in a small prompt at the top of the editor, with the keyboard in its field:
        // Enter or the first button does it, Esc or Cancel closes the prompt
        _newName = new AddonTextField("new_set_name") { Text = "Name of the new set:" };
        _make = new AddonButton("new_set_make") { Text = "Make set" };
        var cancelNew = new AddonButton("new_set_cancel") { Text = "Cancel" };
        _make.Pressed += Confirm;
        _newName.Submitted += Confirm;
        cancelNew.Pressed += CancelPrompt;
        _newName.Cancelled += CancelPrompt;
        _newRow = new AddonButtonRow("new_set_row", _make, cancelNew);
        newSet.Pressed += () => Ask(Prompt.New, "");
        copy.Pressed += () => Ask(Prompt.Copy, "");
        rename.Pressed += () => Ask(Prompt.Rename, EditedSetName() ?? "");
        remove.Pressed += () => { _confirmRemove = EditedSet() ?? Guid.Empty; Layout(); };
        _setRow = new AddonButtonRow("set_row", newSet, copy, rename, remove);
        _drop = new AddonDropZone("drop") { Text = "Drop animations or a folder from your inventory here to add them to this set." };
        _drop.Dropped += Dropped;
        _show = new AddonChoice("show") { Text = "State:" };
        _show.Chosen += index =>
        {
            if (index < 0 || index >= States.Length)
                return;
            _shown = States[index];
            _context?.SetSetting(StateKey, _shown.ToString());
            Layout();
        };
        _editorStatus = new AddonLabel("editor_status");

        _up = new AddonButton("move_up") { Text = "Move up" };
        _down = new AddonButton("move_down") { Text = "Move down" };
        _up.Pressed += () => Move(-1);
        _down.Pressed += () => Move(1);
        _orderRow = new AddonButtonRow("order_row", _up, _down);
        _cycle = new AddonToggle("cycle") { Text = "Cycle" };
        _cycle.Toggled += on => SaveStateOptions(o => o with { Cycle = on });
        _random = new AddonToggle("random") { Text = "Random order" };
        _random.Toggled += on => SaveStateOptions(o => o with { Random = on });
        _cycleTime = new AddonTextField("cycle_time") { Text = "Cycle time in seconds:" };
        _cycleTime.Submitted += SaveCycleTime;
        _cycleTime.Left += SaveCycleTime;
        _cycleTime.Cancelled += () => { _timeShown = null; Layout(); };
        _defaultSet = new AddonToggle("default_set") { Text = "Default set" };
        _defaultSet.Toggled += on => SaveOptions(async (lib, set) => await lib.SetDefaultSetAsync(set, on));
        _sitOverride = new AddonToggle("sit_override") { Text = "Override sits" };
        _sitOverride.Toggled += on => SaveOptions(async (lib, set) =>
            await lib.SetSetOptionsAsync(set, on, lib.SetOptions(set).Smart, lib.SetOptions(set).MouselookStandDisable));
        _mouselookStand = new AddonToggle("mouselook_stand") { Text = "Disable stands in mouselook" };
        _mouselookStand.Toggled += on => SaveOptions(async (lib, set) =>
            await lib.SetSetOptionsAsync(set, lib.SetOptions(set).SitOverride, lib.SetOptions(set).Smart, on));

        // the dock button (interface 0.5): a click turns the AO on or off; its menu lists the sets, the one in use checked, then
        // "Edit sets...", which opens this editor
        _dockItem = context.AddDockItem("ao", "AO", AddonDockKind.ToggleWithMenu, "person-standing", "Animation Overrider", DockMenu());
        if (_dockItem is not null)
        {
            _dockItem.SetOn(UseOn(context.GetSetting(UseKey)));   // the same reading as the engine and the window: nothing saved is on
            _dockItem.Clicked += () => Use(!_dockItem.On);
            _dockItem.MenuChosen += index =>
            {
                if (index < _names.Length)
                    Select(_names[index]);
                else
                    _window?.Open();
            };
        }
        context.Tick += LookForAwaited;
        Layout();
    }

    /// <summary>Opens the name prompt for one of the three changes, with the keyboard in its field.</summary>
    private void Ask(Prompt prompt, string start)
    {
        if (_newName is null || _make is null)
            return;
        _prompt = prompt;
        (_newName.Text, _make.Text) = prompt switch
        {
            Prompt.Copy => ("Name of the copy:", "Make copy"),
            Prompt.Rename => ("New name of the set:", "Rename"),
            _ => ("Name of the new set:", "Make set"),
        };
        _newName.Value = start;
        Status("Type the name, then press Enter or " + _make.Text + ". Esc cancels.");
        Layout();
        _newName.Focus();
    }

    private void CancelPrompt()
    {
        if (_prompt == Prompt.None)
            return;
        _prompt = Prompt.None;
        Status("Nothing was changed.");
        Layout();
    }

    /// <summary>Enter or the prompt's first button: makes, copies or renames the set, and the editor then works on that set.</summary>
    private void Confirm()
    {
        string name = _newName?.Value.Trim() ?? "";
        if (_prompt == Prompt.None)
            return;
        if (name.Length == 0)
        {
            Status("Type a name first.");
            return;
        }
        var prompt = _prompt;
        _prompt = Prompt.None;
        const string Refused = NameRefused;
        switch (prompt)
        {
            case Prompt.New:
                Write(async lib => Picked(await lib.NewSetAsync(name)) ? $"Set \"{name}\" made." : $"No set was made: \"{name}\" is taken or has a colon. " + Refused);
                break;
            case Prompt.Copy:
                Write(async lib =>
                {
                    if (EditedSet() is not { } set)
                        return "Make a set first.";
                    if (!lib.IsWholeSetKnown(set))
                        return "No copy was made: your inventory is still loading that set. Try again in a moment.";
                    bool short_ = false;
                    if (!Picked(await lib.DuplicateSetAsync(set, name, () => short_ = true)))
                        return "No copy was made. " + Refused;
                    return short_ ? $"\"{name}\" was made, but not all of the set could be copied into it." : $"Set copied as \"{name}\".";
                });
                break;
            case Prompt.Rename:
                Rename(name);
                break;
        }
    }

    /// <summary>Makes a set just made the one being edited; true when there is one. The inventory may show it only after the grid has
    /// answered, so the editor looks for it again for a while (<see cref="LookForAwaited"/>).</summary>
    private bool Picked(Guid made)
    {
        if (made == Guid.Empty)
            return false;
        _editing = made;
        _awaiting = made;
        double now = _context?.Now ?? 0;
        _awaitUntil = now + 30;
        _nextLook = now + 1;
        return true;
    }

    /// <summary>Each frame while a new set is awaited: once the inventory shows it, the sets are read again and it is listed and picked.</summary>
    private void LookForAwaited()
    {
        if (_awaiting == Guid.Empty || _context is not { } context || context.Now < _nextLook)
            return;
        _nextLook = context.Now + 1;
        if ((Library()?.SetFolders() ?? []).Any(s => s.Id == _awaiting))
        {
            _awaiting = Guid.Empty;
            Reload();
            Layout();
        }
        else if (context.Now > _awaitUntil)
        {
            _awaiting = Guid.Empty;
            Status("The new set has not shown in your inventory yet. Press \"Read my sets again\" on the Sets tab to look again.");
        }
    }

    private string? EditedSetName() =>
        EditedSet() is { } e ? (Library()?.SetFolders() ?? []).Where(s => s.Id == e).Select(s => s.Name.Name).FirstOrDefault() : null;

    private AoLibrary? Library() =>
        _context?.Inventory is { } inventory && _context.InventoryWriter is { } writer ? new AoLibrary(new Inventory(inventory), new Writer(writer)) : null;

    /// <summary>The set the editor works on: the set chosen in the overrider's window, else the first.</summary>
    private Guid? EditedSet()
    {
        var sets = Library()?.SetFolders() ?? [];
        if (_editing != Guid.Empty && sets.Any(s => s.Id == _editing))
            return _editing;   // the set picked last, kept by its folder (a rename keeps it)
        if (_engine?.CurrentSet is { } current)
            return current.InventoryId;
        return sets is [var first, ..] ? first.Id : null;
    }

    private const string NameRefused = "Choose a name no other set has, without a colon, and no more than 63 characters with the set's options.";

    private void Rename(string name)
    {
        Write(async lib =>
        {
            bool inUse = EditedSet() is { } edited && _engine?.CurrentSet?.InventoryId == edited;
            if (EditedSet() is not { } set || !await lib.RenameSetAsync(set, name))
                return NameRefused;
            // only the set in use is remembered by its name
            if (inUse)
            {
                _context?.SetSetting(SetKey, name);
                if (_engine is { } engine)
                    engine.SavedSetName = name;
            }
            return "Set renamed.";
        });
    }

    // ---------------- the options and the order ----------------

    private void SaveStateOptions(Func<AoStateOptions, AoStateOptions> change)
    {
        var state = _shown;
        Write(async lib =>
        {
            if (EditedSet() is not { } set)
                return "Make a set first.";
            var wanted = change(lib.StateOptions(set, state));
            return await lib.SetStateOptionsAsync(set, state, wanted.Cycle, wanted.Random, wanted.CycleTime)
                ? $"{StateName(state)} saved." : "That could not be saved.";
        }, readAgain: false);
    }

    private void SaveCycleTime()
    {
        string typed = (_cycleTime?.Value ?? "").Trim().Replace(',', '.');
        if (!float.TryParse(typed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float seconds)
            || !(seconds >= 0 && seconds <= 999))
        {
            Status("Type a number of seconds from 0 to 999. 0 means no timed change.");
            _timeShown = null;   // the field goes back to the time that is saved
            Layout();
            return;
        }
        // leaving a field nobody typed in, or leaving it after Enter, writes nothing
        if (Library() is { } library && EditedSet() is { } edited
            && Math.Abs(library.StateOptions(edited, _shown).CycleTime - seconds) < 0.005f)
            return;
        _timeShown = null;
        SaveStateOptions(o => o with { CycleTime = seconds });
    }

    private void SaveOptions(Func<AoLibrary, Guid, Task<bool>> change) =>
        Write(async lib => EditedSet() is not { } set ? "Make a set first." : await change(lib, set) ? "Set options saved." : "That could not be saved.", readAgain: false);

    private void Move(int delta)
    {
        var entry = _chosen;
        var state = _shown;
        Write(async lib => EditedSet() is { } set && FolderHolding(lib, set, state, entry) is { } folder && await lib.MoveAsync(folder, entry, delta)
            ? "Order saved." : "That could not be moved.", readAgain: false);
    }

    private Guid? FolderHolding(AoLibrary lib, Guid set, AoStateId state, Guid entry)
    {
        foreach (var folder in _context?.Inventory?.Folders(set) ?? [])
        {
            if (StateByName(AoFolderName.Parse(folder.Name).Name) == state && lib.Entries(folder.Id).Any(e => e.Id == entry))
                return folder.Id;
        }
        return null;
    }

    /// <summary>Runs a change to the inventory, then has the engine read the sets and shows the result. The change finishes where
    /// it started (the viewer's main thread), so the window is drawn again from there. <paramref name="readAgain"/> false keeps what
    /// the viewer holds of the folders: a change of options or order is already in it.</summary>
    private void Write(Func<AoLibrary, Task<string>> change, bool readAgain = true)
    {
        if (Library() is not { } lib)
        {
            Status("Log in to change your animation sets.");
            return;
        }
        // hold on to the set the change is made on: while the engine reads the sets again after a change it has no current
        // set, and the editor would fall back to the first one listed
        if (EditedSet() is { } on)
            _editing = on;
        _ = Run();

        async Task Run()
        {
            string said;
            try { said = await change(lib); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { said = "That change did not go through: " + ex.Message; }
            Status(said);
            if (readAgain)
                Reload();
            else
            {
                _engine?.Reload();
                Show();
            }
            Layout();
        }
    }

    private void Status(string text)
    {
        if (_editorStatus is not null)
            _editorStatus.Text = text;
    }

    // ---------------- dropping ----------------

    private void Dropped(IReadOnlyList<AddonDropped> dropped)
    {
        if (_context?.Inventory is not { } inventory)
            return;
        // a folder holding a notecard may be a ZHAO-II set: its card is read and, when it is one, the set is imported in one step
        var withCards = new List<(AddonDropped Folder, Guid Card)>();
        foreach (var d in dropped.Where(d => d.IsFolder))
        {
            if (!inventory.IsComplete(d.Id))
                inventory.Fetch(d.Id);
            if (inventory.Items(d.Id).FirstOrDefault(i => i.IsNotecard) is { Id: var card } && card != Guid.Empty)
                withCards.Add((d, card));
        }
        if (withCards.Count == 0)
        {
            Review(inventory, dropped);
            return;
        }
        _ = ImportCards(inventory, dropped, withCards);
    }

    /// <summary>Imports each dropped folder whose card reads as a ZHAO-II card as a new set named after the folder (AO-2's import: the
    /// card's animations found in the folder are linked, those missing are listed, never guessed); what is left goes to the review list.</summary>
    private async Task ImportCards(IAddonInventory inventory, IReadOnlyList<AddonDropped> dropped, List<(AddonDropped Folder, Guid Card)> withCards)
    {
        var imported = new HashSet<Guid>();
        var said = new List<string>();
        foreach (var (folder, card) in withCards)
        {
            string? text;
            try { text = await inventory.ReadNotecardTextAsync(card); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { text = null; }
            if (text is null || ZhaoNotecard.Parse(text).Lines.Count == 0 || Library() is not { } lib)
                continue;
            AoImportResult result;
            try { result = await lib.ImportAsync(folder.Id, folder.Name, text); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { said.Add("That import did not go through: " + ex.Message); continue; }
            if (result.SetFolder == Guid.Empty)
                continue;
            imported.Add(folder.Id);
            string line = $"Set \"{folder.Name}\" made from its notecard: {result.Linked} animations linked.";
            if (result.Missing.Count > 0)
                line += " Named in the card but not in the folder: " + string.Join(", ", result.Missing) + ".";
            said.Add(line);
        }
        var rest = dropped.Where(d => !imported.Contains(d.Id)).ToArray();
        if (rest.Length > 0)
            Review(inventory, rest);
        if (said.Count > 0)
            Status(string.Join(" ", said) + (_review is null ? "" : " " + (_editorStatus?.Text ?? "")));
        Reload();
        Layout();
    }

    /// <summary>Dropped animations and folders without a card go to the review list.</summary>
    private void Review(IAddonInventory inventory, IReadOnlyList<AddonDropped> dropped)
    {
        var animations = new List<(Guid Id, string Name)>();
        foreach (var d in dropped)
        {
            if (d.IsFolder)
                Collect(inventory, d.Id, animations, depth: 0);
            else
                animations.Add((d.Id, d.Name));
        }
        if (animations.Count == 0)
        {
            Status("No animations in what was dropped.");
            return;
        }
        _review = AoLibrary.Review(animations);
        Status("Check where each animation goes, then press Add. Nothing is changed before that.");
        Layout();
    }

    /// <summary>The animations in a folder and the folders inside it (a link counts as the animation it points to).</summary>
    private static void Collect(IAddonInventory inventory, Guid folder, List<(Guid, string)> into, int depth)
    {
        if (!inventory.IsComplete(folder))
            inventory.Fetch(folder);
        foreach (var item in inventory.Items(folder).Where(i => i.IsAnimation))
            into.Add((item.IsLink ? item.LinkedId : item.Id, item.Name));
        if (depth < 4)
            foreach (var sub in inventory.Folders(folder))
                Collect(inventory, sub.Id, into, depth + 1);
    }

    private void DroppedOnState(AoStateId state, IReadOnlyList<AddonDropped> dropped)
    {
        var items = new List<Guid>();
        if (_context?.Inventory is { } inventory)
        {
            foreach (var d in dropped)
            {
                if (!d.IsFolder)
                    items.Add(d.Id);
                else
                {
                    var found = new List<(Guid Id, string Name)>();
                    Collect(inventory, d.Id, found, depth: 0);
                    items.AddRange(found.Select(f => f.Id));
                }
            }
        }
        Write(async lib => EditedSet() is { } set ? $"{await lib.AddToStateAsync(set, state, items)} added to {StateName(state)}." : "Make a set first.");
    }

    private void AddReviewed()
    {
        var rows = _review;
        _review = null;
        if (rows is null)
            return;
        Write(async lib => EditedSet() is { } set ? $"{await lib.ApplyReviewAsync(set, rows)} animations added." : "Make a set first.");
        Layout();
    }

    // ---------------- the list of a state's animations ----------------

    private static AoStateId? StateByName(string name) => StateNames.GetStateByName(name)?.Num;

    /// <summary>The edited set's animations by state, in play order: one row for a link, a group or a track (the last two listed by
    /// their first animation).</summary>
    private Dictionary<AoStateId, List<(AoEntry Entry, AddonItem Item)>> StateLinks()
    {
        var found = new Dictionary<AoStateId, List<(AoEntry, AddonItem)>>();
        if (_context?.Inventory is not { } inventory || Library() is not { } lib || EditedSet() is not { } set)
            return found;
        foreach (var folder in inventory.Folders(set))
        {
            if (StateByName(AoFolderName.Parse(folder.Name).Name) is not { } state)
                continue;
            if (!found.TryGetValue(state, out var list))
                found[state] = list = [];
            var items = inventory.Items(folder.Id).Concat(inventory.Folders(folder.Id).SelectMany(f => inventory.Items(f.Id))).ToDictionary(i => i.Id);
            list.AddRange(lib.Entries(folder.Id).Select(e => (e, items[e.FirstLink])));
        }
        return found;
    }

    private void Preview(Guid asset)
    {
        if (_context is not { } context || asset == Guid.Empty)
            return;
        if (_previewing == asset)
        {
            _previewing = Guid.Empty;
            context.StopLocally();
            return;
        }
        _previewing = asset;
        context.PlayLocally(asset);
    }

    // ---------------- drawing ----------------

    /// <summary>Puts the window's controls in order for what it shows now: the switch and the set list above the two tabs.</summary>
    private void Layout()
    {
        if (_window is null || _use is null || _sets is null || _status is null || _standRow is null || _reload is null
            || _setLabel is null || _setRow is null || _drop is null || _show is null || _editorStatus is null)
            return;
        Guid? edited = EditedSet();
        var setFolders = Library()?.SetFolders() ?? [];
        string? setName = edited is { } e ? setFolders.Where(s => s.Id == e).Select(s => s.Name.Name).FirstOrDefault() : null;
        _setLabel.Text = setName is null ? "Make a set first: press New set on the Sets tab." : $"Editing the set \"{setName}\".";

        // the first tab: the state picked, its animations in order, and previous and next
        var links = StateLinks();
        string[] states = [.. States.Select(s => $"{StateName(s)}: {(links.TryGetValue(s, out var l) ? l.Count : 0)}")];
        if (!_show.Items.SequenceEqual(states))
            _show.Items = states;
        if (_show.Selected != Array.IndexOf(States, _shown))
            _show.Selected = Array.IndexOf(States, _shown);
        AoStateId state = _shown;
        var anims = links.TryGetValue(state, out var found) ? found : [];
        var zone = new AddonDropZone($"state_{state}") { Text = $"{StateName(state)}: {anims.Count} — drop animations here" };
        zone.Dropped += d => DroppedOnState(state, d);
        var rows = new List<AddonControl>();
        for (int i = 0; i < anims.Count; i++)
        {
            var (entry, item) = anims[i];
            var play = new AddonButton($"anim_{i}_play") { Text = (entry.Id == _chosen ? "• ▶ " : "▶ ") + item.Name };
            var drop = new AddonButton($"anim_{i}_remove") { Text = "Remove" };
            play.Pressed += () =>
            {
                _chosen = entry.Id;
                Preview(item.AssetId != Guid.Empty ? item.AssetId : _context?.Inventory?.AssetOf(item.Id) ?? Guid.Empty);
                Layout();
            };
            drop.Pressed += () => Write(async lib => await lib.RemoveFromStateAsync(item.Id) ? "Moved to the Trash." : "That could not be removed.");
            rows.Add(new AddonButtonRow($"anim_{i}", play, drop));
        }
        ShowOptions(edited, state, anims.Select(a => a.Entry).ToList());
        AddonControl[] animationsPage = [_setLabel, _show, zone, new AddonList($"anims_{state}", [.. rows]), _orderRow!, new AddonRow("options_row", _cycle!, _random!), _cycleTime!, _standRow];

        // the second tab: the sets, importing and reading again
        var setsPage = new List<AddonControl>();
        if (_editSet is not null)
        {
            string[] names = setFolders.Select(s => s.Name.Name).ToArray();
            if (!_editSet.Items.SequenceEqual(names))
                _editSet.Items = names;
            int at = edited is { } id ? setFolders.ToList().FindIndex(s => s.Id == id) : -1;
            if (_editSet.Selected != at)
                _editSet.Selected = at;
            setsPage.Add(_editSet);
        }
        setsPage.Add(_setRow);
        setsPage.AddRange([_defaultSet!, _sitOverride!, _mouselookStand!]);
        if (_askingName && _newName is not null && _newRow is not null)
            setsPage.AddRange([_newName, _newRow]);
        if (_confirmRemove != Guid.Empty)
        {
            var yes = new AddonButton("confirm_yes") { Text = "Move it to the Trash" };
            var no = new AddonButton("confirm_no") { Text = "Keep it" };
            Guid target = _confirmRemove;
            // the question names the set it removes, whichever set is being edited by now
            string? doomed = setFolders.Where(s => s.Id == target).Select(s => s.Name.Name).FirstOrDefault();
            yes.Pressed += () => { _confirmRemove = Guid.Empty; Write(async lib => await lib.RemoveSetAsync(target, confirmed: true) ? "Set moved to the Trash." : "That set could not be removed."); };
            no.Pressed += () => { _confirmRemove = Guid.Empty; Layout(); };
            setsPage.Add(new AddonLabel("confirm_text") { Text = $"Remove \"{doomed}\"? Its folder goes to the Trash; nothing is purged." });
            setsPage.Add(new AddonButtonRow("confirm_row", yes, no));
        }
        setsPage.Add(_drop);
        if (_review is { } review)
        {
            string[] choices = [.. States.Select(StateName), Unsorted, Skip];
            var listed = new List<AddonControl> { new AddonLabel("review_note") { Text = "Where each animation goes:" } };
            for (int i = 0; i < review.Count; i++)
            {
                var row = review[i];
                var choice = new AddonChoice($"review_{i}") { Text = row.Name, Items = choices, Selected = row.Choice.Skip ? choices.Length - 1 : row.Choice.State is { } s ? Array.IndexOf(choices, StateName(s)) : choices.Length - 2 };
                choice.Chosen += index => row.Choice = index == choices.Length - 1 ? AoTarget.Skipped : index == choices.Length - 2 ? AoTarget.Unsorted : AoTarget.To(States[index]);
                listed.Add(choice);
            }
            var add = new AddonButton("review_add") { Text = "Add" };
            var cancel = new AddonButton("review_cancel") { Text = "Cancel" };
            add.Pressed += AddReviewed;
            cancel.Pressed += () => { _review = null; Status("Nothing was added."); Layout(); };
            setsPage.Add(new AddonList("review", [.. listed]));
            setsPage.Add(new AddonButtonRow("review_row", add, cancel));
        }
        setsPage.Add(_reload);

        var tabs = new AddonTabs("tabs", new AddonTabPage("animations", "Animations", animationsPage), new AddonTabPage("sets", "Sets", setsPage))
        {
            Selected = _tab,
        };
        tabs.Chosen += PickTab;
        AddonControl[] controls = [_use, _sets, _status, _editorStatus, tabs];   // the result of a change is said above the tabs, where it is seen from both
        // redrawn only when what it shows has changed: a redraw replaces every control, so a click or a name being typed would be lost
        string laidOut = string.Join("\n", Flat(controls).Select(Describe));
        if (laidOut == _laidOut)
            return;
        _laidOut = laidOut;
        _tabs = tabs;
        _window.SetControls(controls);
    }

    /// <summary>Puts the switches, the time and the move buttons at what the folders say for the set and state shown.</summary>
    private void ShowOptions(Guid? edited, AoStateId state, List<AoEntry> entries)
    {
        var lib = Library();
        bool any = lib is not null && edited is not null;
        var options = any ? lib!.StateOptions(edited!.Value, state) : default;
        var own = any ? lib!.SetOptions(edited!.Value) : default;
        Set(_cycle!, options.Cycle);
        Set(_random!, options.Random);
        Set(_defaultSet!, own.Default);
        Set(_sitOverride!, own.SitOverride);
        Set(_mouselookStand!, own.MouselookStandDisable);
        string time = options.CycleTime.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        string shown = $"{edited}/{state}/{time}";
        if (shown != _timeShown)
        {
            _timeShown = shown;
            _cycleTime!.Value = time;
        }
        if (_cycleTime!.Enabled != any)
            _cycleTime.Enabled = any;
        var steps = entries.Where(e => !e.IsTrack).ToList();
        int at = steps.FindIndex(e => e.Id == _chosen);
        _up!.Enabled = at > 0;
        _down!.Enabled = at >= 0 && at < steps.Count - 1;

        void Set(AddonToggle toggle, bool on)
        {
            if (toggle.On != on)
                toggle.On = on;
            if (toggle.Enabled != any)
                toggle.Enabled = any;
        }
    }

    private void PickTab(int index)
    {
        _tab = index;
        _context?.SetSetting(TabKey, index == 1 ? "sets" : "animations");
    }

    /// <summary>Every control of the window, those on the tabs and in lists too, top down.</summary>
    private static IEnumerable<AddonControl> Flat(IEnumerable<AddonControl> controls)
    {
        foreach (var c in controls)
        {
            yield return c;
            IEnumerable<AddonControl> inside = c switch { AddonTabs t => t.Pages.SelectMany(p => p.Controls), AddonList l => l.Controls, AddonRow w => w.Controls, _ => [] };
            foreach (var x in Flat(inside))
                yield return x;
        }
    }

    /// <summary>What a control shows, for telling whether the window's content changed (a label's or a button's own text changes in place).
    /// The switch, the set list above the tabs and the tab shown change in place too.</summary>
    private static string Describe(AddonControl c) => c switch
    {
        AddonTextField or AddonTabs or AddonList or AddonRow => c.Id,
        AddonToggle => c.Id,
        AddonChoice { Id: "sets" } => c.Id,
        AddonChoice choice => $"{c.Id}={c.Text}[{string.Join(",", choice.Items)}]@{choice.Selected}",
        AddonButtonRow { Id: "stand_row" or "order_row" } => c.Id,
        AddonButtonRow row => c.Id + "(" + string.Join(",", row.Buttons.Select(b => b.Id + "=" + b.Text)) + ")",
        AddonLabel { Id: "status" or "editor_status" or "set_label" } => c.Id,
        AddonButton { Id: "reload" } => c.Id,
        _ => c.Id + "=" + c.Text,
    };

    /// <summary>The add-on's inventory writer as the set editor needs it.</summary>
    private sealed class Writer(IAddonInventoryWriter writer) : IAoInventoryWriter
    {
        public Task<Guid> CreateFolderAsync(Guid parent, string name) => writer.CreateFolderAsync(parent, name);
        public Task<bool> LinkAsync(Guid folder, Guid target, string description) => writer.LinkAsync(folder, target, description);
        public Task<bool> RenameFolderAsync(Guid folder, string name) => writer.RenameFolderAsync(folder, name);
        public Task<bool> MoveToTrashAsync(Guid id, bool isFolder) => writer.MoveToTrashAsync(id, isFolder);
        public Task<bool> SetDescriptionAsync(Guid item, string description) => writer.SetDescriptionAsync(item, description);
    }
}
