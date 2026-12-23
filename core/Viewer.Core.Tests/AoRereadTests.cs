// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Overrider;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// What plays while and after the sets are read again (after a change in the editor the folders written to are asked for
/// again, so the read is not done at once): only the set in use plays, everything that ends is stopped, and the timed
/// change keeps the saved order. The region is a list of what was asked for, told back to the engine as the grid does.
/// </summary>
public partial class AnimationOverriderTests
{
    private static readonly Guid Typing = Guid.Parse("c541c47f-e0c0-058b-ad1a-d6ae3a4584d9");

    private sealed class Region
    {
        public readonly World W = new();
        public readonly Dictionary<Guid, int> Playing = [];
        public Guid Motion = Stand;
        private int _sequence;
        private Dictionary<Guid, int> _told = [];

        public readonly HashSet<Guid> Ours = [];   // every animation of every set

        public void Start(Guid id) => Playing[id] = ++_sequence;

        public void Login(string? saved = null)
        {
            W.Engine = new AoEngine(W.Inventory, W.Agent, () => W.Now, () => W.Random) { SavedSetName = saved };
            W.Engine.SetUseAo(true);
            W.Engine.LoginComplete();
            Start(Motion);
            Settle();
            W.Engine.Tick();
            Settle();
        }

        /// <summary>The engine's requests reach the region and the region's list comes back, until nothing changes.</summary>
        public void Settle()
        {
            for (int round = 0; round < 8; round++)
            {
                foreach (var (id, start) in W.Take())
                {
                    if (!start) Playing.Remove(id);
                    else if (!Playing.ContainsKey(id)) Start(id);
                }
                if (Playing.Count == _told.Count && Playing.All(p => _told.TryGetValue(p.Key, out int s) && s == p.Value))
                    return;
                _told = new(Playing);
                W.Agent.Signalled.Clear();
                W.Agent.Signalled.UnionWith(Playing.Keys);
                W.Engine.SignalledChanged(Playing.Select(p => (p.Key, p.Value)).ToArray());
            }
        }

        public void Pass(double seconds)
        {
            W.Now += seconds;
            W.Engine.Tick();
            Settle();
        }

        public void Move(Guid motion)
        {
            Playing.Remove(Motion);
            Motion = motion;
            Start(motion);
            Settle();
        }

        public bool IsTyping => Playing.ContainsKey(Typing);

        public void Type(bool typing)
        {
            if (typing) Start(Typing);
            else Playing.Remove(Typing);
            Settle();
        }

        public readonly HashSet<Guid> TypingOnes = [];   // the sets' typing animations, which play beside a step

        public Guid[] On => Playing.Keys.Where(Ours.Contains).Where(g => !TypingOnes.Contains(g)).OrderBy(g => g).ToArray();
        public Guid[] TypingOn => Playing.Keys.Where(TypingOnes.Contains).ToArray();
    }

    private sealed class SetFixture
    {
        public string Name = "";
        public Guid Id;
        public readonly Dictionary<AoStateId, (Guid Folder, List<Guid> Links, List<Guid> Order)> States = [];
        public Guid Typing;
    }

    private static SetFixture MakeSet(Region r, Guid ao, string name, string options = "")
    {
        var set = new SetFixture { Name = name, Id = r.W.Inventory.Folder(ao, name + options) };
        foreach (var (state, folderName, count) in new[] { (AoStateId.Standing, "Standing:CT5.00:CY", 3), (AoStateId.Walking, "Walking:CT5.00:CY", 2) })
        {
            var folder = r.W.Inventory.Folder(set.Id, folderName);
            var links = new List<Guid>();
            var order = new List<Guid>();
            for (int i = 0; i < count; i++)
            {
                var asset = r.W.Inventory.Link(folder, $"{name} {state} {i}", out var link, i.ToString());
                links.Add(link);
                order.Add(asset);
                r.Ours.Add(asset);
            }
            set.States[state] = (folder, links, order);
        }
        set.Typing = r.W.Inventory.Link(r.W.Inventory.Folder(set.Id, "Typing"), $"{name} typing");
        r.Ours.Add(set.Typing);
        r.TypingOnes.Add(set.Typing);
        return set;
    }

    private static void Reorder(Region r, SetFixture set, AoStateId state, int a, int b)
    {
        var (folder, links, order) = set.States[state];
        (links[a], links[b]) = (links[b], links[a]);
        (order[a], order[b]) = (order[b], order[a]);
        for (int i = 0; i < links.Count; i++)
            r.W.Inventory.Describe(folder, links[i], i.ToString());
    }

    private static AoStateId StateOf(Guid motion) => motion == Walk ? AoStateId.Walking : AoStateId.Standing;

    [Fact]
    public void A_read_that_takes_a_while_plays_nothing_of_another_set_and_the_first_timed_change_follows_the_new_order()
    {
        var r = new Region();
        var ao = r.W.Inventory.AoFolder();
        var main = MakeSet(r, ao, "Main");
        var other = MakeSet(r, ao, "Other", ":**");
        r.Login();
        r.W.Engine.SelectSetByName("Main");
        r.Settle();
        Assert.Contains(Assert.Single(r.On), main.States[AoStateId.Standing].Order);

        Reorder(r, main, AoStateId.Standing, 1, 2);
        r.W.Inventory.Incomplete.Add(main.States[AoStateId.Standing].Folder);
        r.W.Engine.Reload();
        r.Settle();
        Assert.Empty(r.On.Intersect(other.States[AoStateId.Standing].Order));

        r.W.Inventory.Incomplete.Clear();
        r.Pass(5);
        var order = main.States[AoStateId.Standing].Order;
        var first = Assert.Single(r.On);
        Assert.Contains(first, order);
        r.Pass(5.1);
        Assert.Equal(order[(order.IndexOf(first) + 1) % order.Count], Assert.Single(r.On));
    }

    [Fact]
    public void The_set_in_use_is_not_played_while_part_of_it_is_unread()
    {
        var r = new Region();
        var main = MakeSet(r, r.W.Inventory.AoFolder(), "Main");
        r.Login();
        r.Pass(5);
        r.W.Inventory.Incomplete.Add(main.States[AoStateId.Walking].Folder);   // the stands are read, the walks are not
        r.W.Engine.Reload();
        r.Settle();
        r.Pass(5);
        Assert.Empty(r.On);

        r.W.Inventory.Incomplete.Clear();
        r.Pass(5);
        Assert.Contains(Assert.Single(r.On), main.States[AoStateId.Standing].Order);
    }

    [Fact]
    public void Walking_off_while_the_sets_are_read_is_followed_when_they_are_read()
    {
        var r = new Region();
        var main = MakeSet(r, r.W.Inventory.AoFolder(), "Main");
        r.Login();
        r.Pass(5);
        r.W.Inventory.Incomplete.Add(main.States[AoStateId.Standing].Folder);
        r.W.Engine.Reload();
        r.Settle();
        r.Move(Walk);
        r.W.Inventory.Incomplete.Clear();
        r.Pass(5);
        Assert.Contains(Assert.Single(r.On), main.States[AoStateId.Walking].Order);
    }

    [Fact]
    public void The_set_in_use_read_after_the_others_started_plays_although_another_set_is_still_unread()
    {
        var r = new Region();
        var ao = r.W.Inventory.AoFolder();
        var main = MakeSet(r, ao, "Main");
        var other = MakeSet(r, ao, "Other", ":**");
        r.Login();
        r.Pass(5);
        r.W.Engine.SelectSetByName("Main");
        r.Settle();
        r.W.Inventory.Incomplete.Add(main.States[AoStateId.Standing].Folder);
        r.W.Inventory.Incomplete.Add(other.States[AoStateId.Standing].Folder);
        r.W.Engine.Reload();
        r.Settle();
        r.W.Inventory.Incomplete.Remove(main.States[AoStateId.Standing].Folder);
        r.Pass(5);

        var order = main.States[AoStateId.Standing].Order;
        var first = Assert.Single(r.On);
        Assert.Contains(first, order);
        r.Pass(5.1);
        Assert.Equal(order[(order.IndexOf(first) + 1) % order.Count], Assert.Single(r.On));
    }

    [Fact]
    public void Changing_set_while_typing_stops_the_old_sets_typing_animation()
    {
        var r = new Region();
        var ao = r.W.Inventory.AoFolder();
        var main = MakeSet(r, ao, "Main", ":**");
        MakeSet(r, ao, "Other");
        r.Login();
        r.Pass(5);
        r.Type(true);
        Assert.Equal([main.Typing], r.TypingOn);
        r.W.Engine.SelectSetByName("Other");
        r.Settle();
        Assert.Empty(r.TypingOn);
        r.Type(false);
        Assert.Empty(r.TypingOn);
    }

    [Fact]
    public void Over_random_logins_ticks_state_and_set_changes_edits_and_re_reads_only_the_current_step_is_on_and_in_order()
    {
        for (int seed = 1; seed <= 400; seed++)
            RandomRun(seed);
    }

    private static void RandomRun(int seed)
    {
        var random = new Random(seed);
        var log = new List<string>();
        var r = new Region();
        var ao = r.W.Inventory.AoFolder();
        var sets = new[] { MakeSet(r, ao, "A"), MakeSet(r, ao, "B", ":**"), MakeSet(r, ao, "C") };
        var folders = sets.SelectMany(s => s.States.Values.Select(v => v.Folder).Append(s.Id)).ToArray();
        void SomeUnread()
        {
            foreach (var folder in folders)
                if (random.Next(4) == 0)
                    r.W.Inventory.Incomplete.Add(folder);
        }
        void Check(string what)
        {
            var current = r.W.Engine.CurrentSet;
            var on = r.On;
            string at = $"seed {seed}, after {what}; steps so far: {string.Join(", ", log)}";
            if (current is null)
            {
                Assert.True(on.Length == 0, $"{at}: no set in use, yet {on.Length} of a set's animations are on");
                return;
            }
            var fixture = sets.Single(s => s.Id == current.InventoryId);
            var order = fixture.States[StateOf(r.Motion)].Order;
            Assert.True(r.TypingOn.All(t => r.IsTyping && t == fixture.Typing), $"{at}: a typing animation is on that should have stopped");
            Assert.True(on.Length <= 1, $"{at}: {on.Length} animations are on at once");
            Assert.True(on.Length == 0 || order.Contains(on[0]), $"{at}: an animation that is not the current state's of the set in use is on");
            if (r.W.Engine.Loaded)
                Assert.True(on.Length == 1, $"{at}: the sets are read and nothing of the current step is on");
        }

        if (random.Next(2) == 0)
            SomeUnread();
        r.Login(random.Next(2) == 0 ? "C" : null);
        Check("login");
        for (int step = 0; step < 60; step++)
        {
            string what;
            switch (random.Next(10))
            {
                case 0:
                case 1:
                    what = "tick";
                    var before = r.On;
                    bool typing = r.IsTyping;   // the timed change waits while the avatar types
                    var set = r.W.Engine.CurrentSet?.InventoryId;
                    bool read = r.W.Engine.Loaded;
                    r.Pass(5.1);
                    if (read && !typing && r.W.Engine.CurrentSet?.InventoryId == set && before.Length == 1 && r.On.Length == 1)
                    {
                        var order = sets.Single(s => s.Id == set).States[StateOf(r.Motion)].Order;
                        var next = order[(order.IndexOf(before[0]) + 1) % order.Count];
                        Assert.True(next == r.On[0], $"seed {seed}, step {step}: the timed change did not go to the next step of the saved order; steps so far: {string.Join(", ", log)}");
                    }
                    break;
                case 2:
                    what = "walk or stand";
                    r.Move(r.Motion == Walk ? Stand : Walk);
                    break;
                case 3:
                    what = "set change";
                    if (r.W.Engine.Loaded)
                    {
                        what += " to " + sets[random.Next(3)].Name;
                        r.W.Engine.SelectSetByName(what[^1..]);
                        r.Settle();
                    }
                    break;
                case 4:
                    var edited = sets[random.Next(3)];
                    var state = random.Next(2) == 0 ? AoStateId.Standing : AoStateId.Walking;
                    what = $"reorder {edited.Name} {state} and re-read";
                    Reorder(r, edited, state, 0, 1);
                    if (random.Next(3) > 0)
                        r.W.Inventory.Incomplete.Add(edited.States[state].Folder);
                    r.W.Engine.Reload();
                    r.Settle();
                    break;
                case 5:
                    what = "re-read";
                    SomeUnread();
                    r.W.Engine.Reload();
                    r.Settle();
                    break;
                case 6:
                    what = "the grid answers";
                    r.W.Inventory.Incomplete.Clear();
                    r.Pass(5);
                    break;
                case 7:
                    what = "typing on or off";
                    r.Type(!r.IsTyping);
                    break;
                case 8:
                    what = "the grid answers one folder";
                    if (r.W.Inventory.Incomplete.Count > 0)
                        r.W.Inventory.Incomplete.Remove(folders.First(r.W.Inventory.Incomplete.Contains));
                    r.Pass(5);
                    break;
                default:
                    what = "a second";
                    r.Pass(1);
                    break;
            }
            log.Add(what);
            Check(what);
        }
    }
}
