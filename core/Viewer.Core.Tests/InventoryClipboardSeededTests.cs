// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;
using Viewer.Shell.Inventory;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>Random cuts, copies, pastes, moves to the Trash, permanent deletes, refusals, late answers and logouts, with the
/// clipboard, the model and the paste and delete steps together against a grid in memory. After every step nothing outside the
/// Trash may be lost and no item doubled: what is gone was deleted while it was in the Trash. Each seed is its own objects.</summary>
public class InventoryClipboardSeededTests
{
    private const int Steps = 400;

    private sealed class Account
    {
        public readonly Guid Owner;
        public readonly PasteGrid Grid = new();
        public InventoryModel Model = null!;
        public readonly List<Guid> FirstItems = new(), FirstFolders = new();

        public Account(Guid owner)
        {
            Owner = owner;
            Grid.Folder(Root, Guid.Empty, "My Inventory", FolderKind.Root);
            Grid.Folder(Trash, Root, "Trash", FolderKind.Trash);
            Grid.Folder(Textures, Root, "Textures", FolderKind.Texture);
            Grid.Folder(Mine, Root, "Mine");
            Grid.Folder(MineSub, Mine, "Sub");
            Grid.Folder(Clothing, Root, "Other");
            var homes = new[] { Mine, MineSub, Clothing, Textures };
            for (int n = 1; n <= 8; n++)
                Grid.Item(I(n, homes[n % homes.Length], "item" + n));
            FirstItems.AddRange(Grid.Items.Keys);
            FirstFolders.AddRange(Grid.Folders.Keys);
            Login();
        }

        public void Login()
        {
            Asked.Clear();
            Model = new InventoryModel((folder, _) => Asked.Add(folder));
            Model.Apply(new InventorySkeletonReceived(Owner, Root, LibOwner, LibRoot, Grid.Folders.Values.ToList(),
                new[] { F(LibRoot, Guid.Empty, "Library", FolderKind.Root) }));
            Model.Apply(new InventoryChanged(Array.Empty<InventoryFolderData>(), Grid.Items.Values.ToList(), Array.Empty<Guid>(), Array.Empty<Guid>()));
        }

        public readonly List<Guid> Asked = new();

        /// <summary>Answers every folder the model has asked for.</summary>
        public void Answer()
        {
            for (int guard = 0; Asked.Count > 0 && guard < 1000; guard++)
            {
                var id = Asked[0];
                Asked.RemoveAt(0);
                Model.Apply(new InventoryFolderFetched(id, Grid.Folders.ContainsKey(id), 2, -1,
                    Grid.Folders.Values.Where(f => f.ParentId == id && f.Id != id).ToList(), Grid.Items.Values.Where(i => i.ParentId == id).ToList()));
            }
        }

        /// <summary>The model is brought to what the grid has, as reading every folder would.</summary>
        public void Read()
        {
            Model.Apply(new InventoryChanged(Grid.Folders.Values.ToList(), Grid.Items.Values.ToList(), Grid.Purged.ToList(), Grid.Purged.ToList()));
        }

        public void Check(string at)
        {
            foreach (var id in FirstItems)
                Assert.True(Grid.Items.ContainsKey(id) || Grid.Purged.Contains(id), at + ": an item is gone");
            foreach (var id in FirstFolders)
                Assert.True(Grid.Folders.ContainsKey(id) || Grid.Purged.Contains(id), at + ": a folder is gone");
            Assert.True(Grid.PurgedOutside.Count == 0, at + ": something outside the Trash was deleted");
            foreach (var origin in FirstItems)
                Assert.True(Grid.Origin.Count(o => o.Value == origin) == 1 + Grid.Copies.GetValueOrDefault(origin), at + ": an item is doubled");
            foreach (var folder in Grid.Folders.Keys)
            {
                var up = folder;
                for (int depth = 0; up != Root; depth++)
                {
                    Assert.True(depth < 64 && Grid.Folders.ContainsKey(up), at + ": a folder is out of reach");
                    up = Grid.Folders[up].ParentId;
                }
            }
            foreach (var item in Grid.Items.Values)
                Assert.True(Grid.Folders.ContainsKey(item.ParentId), at + ": an item is out of reach");
            foreach (var id in FirstItems)
                Assert.True(Model.Item(id) is not null || Grid.Purged.Contains(id), at + ": the viewer lost an item");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Nothing_is_lost_or_doubled(int seed)
    {
        var random = new Random(seed);
        var accounts = new[] { new Account(Owner), new Account(Guid.Parse("22222222-2222-3333-4444-555555555555")) };
        var account = accounts[0];
        var clipboard = new InventoryClipboard();
        int pasted = 0, refused = 0, late = 0, logouts = 0, emptied = 0, deleted = 0;
        var purge = new TrashPurge();
        var worn = new HashSet<Guid>();

        for (int step = 0; step < Steps; step++)
        {
            var grid = account.Grid;
            grid.Next = () =>
            {
                int roll = random.Next(10);
                if (roll == 0) { refused++; return "refuse"; }
                if (roll == 1) { late++; return "late"; }
                return "do";
            };
            // rows of the viewer's model, capped so that copies of copies do not grow without end
            var rows = account.Model.AllFolders().Where(f => f.Id != LibRoot).Select(f => f.Id).Concat(account.Model.AllItems().Select(i => i.Id)).OrderBy(x => x).ToList();
            Guid Row() => rows[random.Next(rows.Count)];
            List<Guid> Selection() => Enumerable.Range(0, random.Next(1, 4)).Select(_ => Row()).ToList();
            int roll = random.Next(130);
            string at = $"seed {seed} step {step} roll {roll}";
            if (roll < 20)
                clipboard.Cut(account.Model, Selection());
            else if (roll < 35 && rows.Count < 120)
                clipboard.Copy(account.Model, Selection());
            else if (roll < 85 && rows.Count < 200)
            {
                var intents = new List<InventoryPasteIntent>();
                ActionResult Submit(ActionIntent intent)
                {
                    intents.Add((InventoryPasteIntent)intent);
                    return new ActionResult(ActionStatus.Sent, 1, null);
                }
                var result = roll < 75 ? clipboard.Paste(account.Model, Row(), Submit) : clipboard.PasteLink(account.Model, Row(), Submit);
                if (result.Done)
                {
                    var p = Assert.Single(intents);
                    int before = grid.Asked.Count;
                    var finished = await new Viewer.Core.Protocol.PasteSequence(grid, _ => true, _ => Task.CompletedTask)
                        .RunAsync(p.Request, p.PasteKind, p.DestinationId, p.Entries, p.FolderNames);
                    // one paste asks for one copy of a thing: a second request after a silent grid doubles it when the first arrives late
                    var copies = grid.Asked.Skip(before).Where(a => a.StartsWith("copy ", StringComparison.Ordinal)).ToList();
                    Assert.True(copies.Count == copies.Distinct().Count(), at + ": an item is asked for twice, which doubles it");
                    if (random.Next(10) == 0)
                    {
                        clipboard.SessionEnded();   // logged out before the answer came
                        account.Login();
                        logouts++;
                    }
                    account.Model.ApplyPaste(finished);
                    clipboard.Finished(finished);
                    Assert.False(clipboard.IsPasting, at);
                    pasted++;
                }
            }
            else if (roll < 90)
                grid.Arrive();
            else if (roll >= 100 && roll < 115)
            {
                // moved to the Trash, as Move to Trash does
                var movable = grid.Items.Keys.Concat(grid.Folders.Keys.Where(k => grid.Folders[k].Kind == FolderKind.None)).OrderBy(x => x).ToList();
                if (movable.Count > 0)
                {
                    var id = movable[random.Next(movable.Count)];
                    if (grid.Items.TryGetValue(id, out var item))
                        grid.Items[id] = item with { ParentId = Trash };
                    else
                        grid.Folders[id] = grid.Folders[id] with { ParentId = Trash };
                    account.Read();
                }
            }
            else if (roll >= 115)
            {
                account.Read();
                var binned = account.Model.ChildItems(Trash).Select(i => i.Id).Concat(account.Model.ChildFolders(Trash).Select(f => f.Id)).OrderBy(x => x).ToList();
                Guid? one = roll < 122 ? null : binned.Count > 0 && roll < 127 ? binned[random.Next(binned.Count)] : Row();
                if (purge.Begin(account.Model, one, clipboard).Done)
                {
                    for (int n = 0; n < 40 && purge.Stage == TrashStage.Reading; n++)
                    {
                        account.Answer();
                        purge.Poll(account.Model, clipboard, worn);
                    }
                    InventoryPurgeIntent? asked = null;
                    var yes = purge.Confirm(account.Model, clipboard, worn, i => { asked = (InventoryPurgeIntent)i; return new ActionResult(ActionStatus.Sent, 1, null); });
                    if (yes.Done)
                    {
                        // another session takes something back out of the Trash before the delete runs
                        var back = grid.Items.Values.Where(i => i.ParentId == Trash).Select(i => i.Id).OrderBy(x => x).ToList();
                        if (back.Count > 0 && random.Next(4) == 0)
                        {
                            var id = back[random.Next(back.Count)];
                            grid.Items[id] = grid.Items[id] with { ParentId = Root };
                        }
                        var finished = await new Viewer.Core.Protocol.PurgeSequence(grid, _ => Task.CompletedTask)
                            .RunAsync(asked!.Request, asked.TrashFolderId, asked.Ids);
                        grid.Arrive();   // a late delete is still carried out in order, before anything asked after it
                        account.Model.ApplyPurge(finished);
                        account.Asked.Clear();
                        account.Answer();
                        clipboard.Forget(finished.GoneItems.Concat(finished.GoneFolders).ToList());
                        purge.Finished(finished);
                        if (finished.GoneItems.Count + finished.GoneFolders.Count > 0)
                        {
                            if (one is null) emptied++; else deleted++;
                        }
                    }
                    else
                        purge.Cancel();
                }
            }
            else if (roll < 93)
            {
                clipboard.SessionEnded();
                account = accounts[random.Next(accounts.Length)];
                account.Login();
                clipboard.Use(account.Model);
                logouts++;
            }
            account.Read();
            account.Check(at);
        }
        // the run has to have exercised what it is about
        Assert.True(pasted > 20 && refused > 0 && late > 0 && logouts > 0 && emptied > 0 && deleted > 0,
            $"seed {seed}: {pasted} pastes, {refused} refused, {late} late, {logouts} logouts, {emptied} emptied, {deleted} deleted");
    }
}
