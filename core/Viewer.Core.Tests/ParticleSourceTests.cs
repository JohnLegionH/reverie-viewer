// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;
using LibreMetaverse;
using LibreMetaverse.Packets;
using Viewer.Core.Diagnostics;
using Viewer.Core.Net;
using Viewer.Core.Protocol;
using Viewer.Core.Replay;
using Viewer.Core.Session;
using Viewer.Core.World;
using Xunit;
using static Viewer.Core.Tests.ParticleBlockTests;

namespace Viewer.Core.Tests;

/// <summary>
/// An object's particle system as a record the session keeps: set from a full or compressed update, replaced when it changes, cleared when
/// an update names none (or an invalid one), and gone with the object; raised as an event on every update that carries a block. Nothing reads it yet.
/// </summary>
public class ParticleSourceTests
{
    private static readonly Guid FullA = Guid.Parse("4a8d2e61-7c05-4f93-b1e8-0a6d3f92c5b7");
    private static readonly Guid FullB = Guid.Parse("91c3b7e0-2d48-4a5f-8e16-b7a09c4d3f82");
    private static readonly Guid Owner2 = Guid.Parse("27e9d4b6-0a3c-4815-9f7e-d1c6a583b0e4");
    private static readonly Guid Image = Guid.Parse("b3e84d17-52a0-4c96-8f1b-7a2d9e603c45");

    // ---------------- through the adapter ----------------

    private static (LmvTransport T, Simulator Sim, List<ParticleSourceChanged> Raised) Adapter()
    {
        var t = new LmvTransport(new OutboundPolicy(new OutboundOptions()), new CoreLog(new ListSink(), "test"));
        var sim = new Simulator(t.Client, new IPEndPoint(IPAddress.Parse("192.0.2.10"), 9000), 256000UL << 32 | 256000UL, 256, 256);
        var raised = new List<ParticleSourceChanged>();
        t.Event += e => { if (e is ParticleSourceChanged r) lock (raised) raised.Add(r); };
        return (t, sim, raised);
    }

    private static PacketReceivedEventArgs FullUpdate(Simulator sim, uint local, Guid id, Guid owner, byte[] ps, uint parent = 0, byte pcode = (byte)PCode.Prim) =>
        new(new ObjectUpdatePacket
        {
            ObjectData = [new ObjectUpdatePacket.ObjectDataBlock { ID = local, FullID = new UUID(id), OwnerID = new UUID(owner), ParentID = parent, PCode = pcode, PSBlock = ps }],
        }, sim);

    private static PacketReceivedEventArgs CompressedUpdate(Simulator sim, byte[] data) =>
        new(new ObjectUpdateCompressedPacket { ObjectData = [new ObjectUpdateCompressedPacket.ObjectDataBlock { Data = data }] }, sim);

    [Fact]
    public void A_full_update_with_a_system_raises_it_with_the_owner_on_every_update_that_carries_one()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, []));                          // none, never had one: nothing
            Assert.Empty(raised);
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            var first = Assert.Single(raised);
            Assert.Equal(9u, first.LocalId);
            Assert.Equal(FullA, first.FullId);
            Assert.Equal(OwnerOfObject, first.OwnerId);
            Assert.Equal(0x08, first.System!.Pattern);
            Assert.Equal(12.5f, first.System.MaxAge);

            // An identical update is raised again: the official viewer unpacks the block of every update, and a source that died of age is made again
            // by it (llviewerobject.cpp:6414-6417, 6427-6441), so the simulation has to hear of it.
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            Assert.Equal(2, raised.Count);
            Assert.Equal(first.System, raised[1].System);

            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full with { Count = 40 }, FullPart)));   // changed
            Assert.Equal(3, raised.Count);
            Assert.Equal((byte)40, raised[2].System!.BurstPartCount);
        }
    }

    private sealed class OneObjectScene : IParticleScene
    {
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame)
        {
            frame = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
            return true;
        }

        public bool TryGetObjectPosition(Guid id, out Vector3 position) { position = default; return false; }
    }

    [Fact]
    public void An_identical_update_makes_a_source_again_that_died_of_age()
    {
        // The whole path: the transport raises each update, the world keeps a new record for it, and the simulator, given the world's records, makes the
        // source again (the official unpack drops a dead source from its object and builds a new one from the same block).
        var (t, sim, raised) = Adapter();
        using (t)
        {
            var world = NewWorld();
            var sources = new Viewer.Core.World.ParticleSimulator(new SeededParticleRandom(7));
            var scene = new OneObjectScene();
            var camera = new ParticleCamera(new Vector3(0, 0, 3), 1000f);

            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            var r = Assert.Single(raised);
            world.ApplyParticleSource(Here, r.LocalId, r.FullId, r.OwnerId, r.System);
            sources.SyncSources(world.ParticleSources());
            sources.StepSources(0.25f, camera, scene);
            Assert.Equal(1, sources.SourceCount);
            sources.StepSources(13f, camera, scene);   // past the system's max age of 12.5 s: the source is dead and taken out of the list
            Assert.Equal(0, sources.SourceCount);
            sources.SyncSources(world.ParticleSources());   // nothing new has arrived: it stays dead
            Assert.Equal(0, sources.SourceCount);

            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));   // the same block again
            Assert.Equal(2, raised.Count);
            world.ApplyParticleSource(Here, raised[1].LocalId, raised[1].FullId, raised[1].OwnerId, raised[1].System);
            sources.SyncSources(world.ParticleSources());
            Assert.Equal(1, sources.SourceCount);
            Assert.Equal(0f, Assert.Single(sources.Sources).LastUpdateTime);   // a new clock
        }
    }

    [Fact]
    public void A_full_update_without_a_block_stops_the_system_it_had()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, Guid.Empty, []));   // the next update carries none: the official unpack finds a null block and deletes the source
            Assert.Equal(2, raised.Count);
            Assert.Null(raised[1].System);
            Assert.Equal(9u, raised[1].LocalId);
            Assert.Equal(FullA, raised[1].FullId);
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, Guid.Empty, []));   // and a second one says nothing more
            Assert.Equal(2, raised.Count);
        }
    }

    [Fact]
    public void An_invalid_or_zero_crc_block_stops_the_system_it_had()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full with { Crc = 0 }, FullPart)));
            Assert.Null(raised[^1].System);
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Sized(Full, FullPart, sysSize: 70)));
            Assert.Null(raised[^1].System);
            Assert.Equal(4, raised.Count);
        }
    }

    [Fact]
    public void A_change_of_owner_alone_is_raised()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, Owner2, Legacy86(Full, FullPart)));
            Assert.Equal(2, raised.Count);
            Assert.Equal(Owner2, raised[1].OwnerId);
            Assert.Equal(raised[0].System, raised[1].System);
        }
    }

    [Fact]
    public void Objects_in_one_update_and_in_two_regions_keep_their_own_systems()
    {
        var (t, sim, raised) = Adapter();
        var other = new Simulator(t.Client, new IPEndPoint(IPAddress.Parse("192.0.2.11"), 9000), 256512UL << 32 | 256000UL, 256, 256);
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(other, 9, FullB, OwnerOfObject, Legacy86(Full, FullPart)));   // the same local id in another region
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 10, FullB, OwnerOfObject, Legacy86(Full, FullPart)));
            Assert.Equal(3, raised.Count);
            t.OnObjectUpdatePacket(null, FullUpdate(other, 9, FullB, OwnerOfObject, []));   // stops only the other region's
            Assert.Equal(4, raised.Count);
            Assert.Null(raised[3].System);
            Assert.Equal(FullB, raised[3].FullId);
        }
    }

    [Fact]
    public void A_compressed_update_with_the_legacy_flag_raises_its_system_and_without_the_flags_stops_it()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            var with = Compressed(31, 9, 0x08 | 0x20, legacy: Legacy86(Full, FullPart), parent: 30);
            var without = Compressed(31, 9, 0x20, parent: 30);
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, without));   // never had one: nothing
            Assert.Empty(raised);
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, with));
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, with));      // unchanged, but raised again (the official viewer unpacks it again)
            Assert.Equal(2, raised.Count);
            var r = raised[0];
            Assert.Equal(31u, r.LocalId);
            Assert.Equal(FullIdOfObject, r.FullId);
            Assert.Equal(OwnerOfObject, r.OwnerId);
            Assert.Equal((byte)17, r.System!.BurstPartCount);
            Assert.Equal(r.System, raised[1].System);
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, without));
            Assert.Equal(3, raised.Count);
            Assert.Null(raised[2].System);
        }
    }

    [Fact]
    public void A_compressed_update_with_the_new_flag_raises_its_system_with_glow_and_blend()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            var blk = Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataGlow | ParticleFlags.DataBlend }, glow: [255, 255], blend: [7, 1]);
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, Compressed(32, 9, 0x400 | 0x40, newBlock: blk, te: new byte[20], ta: new byte[16])));
            var r = Assert.Single(raised);
            Assert.Equal(1f, r.System!.Part.StartGlow);
            Assert.Equal((byte)1, r.System.Part.BlendDest);
        }
    }

    [Fact]
    public void An_attachment_carries_its_system_like_any_other_object()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            // an attachment is a prim whose parent is the wearer's avatar object: nothing about its particle block differs
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 70, FullA, OwnerOfObject, Legacy86(Full, FullPart), parent: 5));
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, Compressed(71, 9, 0x08 | 0x20, legacy: Legacy86(Full, FullPart), parent: 5, full: FullB)));
            Assert.Equal([70u, 71u], raised.Select(r => r.LocalId).ToArray());
            Assert.All(raised, r => Assert.NotNull(r.System));
        }
    }

    [Fact]
    public void A_kill_stops_the_system_of_the_objects_killed_and_no_others()
    {
        var (t, sim, raised) = Adapter();
        using (t)
        {
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 10, FullB, OwnerOfObject, Legacy86(Full, FullPart)));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 11, FullB, OwnerOfObject, Legacy86(Full, FullPart)));
            raised.Clear();
            t.OnKillObject(null, new KillObjectEventArgs(sim, 9));
            t.OnKillObject(null, new KillObjectEventArgs(sim, 99));                       // an object that never had one: nothing
            t.OnKillObjects(null, new KillObjectsEventArgs(sim, [10, 98]));
            Assert.Equal([9u, 10u], raised.Select(r => r.LocalId).ToArray());
            Assert.All(raised, r => Assert.Null(r.System));
            Assert.Equal(FullA, raised[0].FullId);
            t.OnKillObject(null, new KillObjectEventArgs(sim, 9));                         // already gone: nothing more
            Assert.Equal(2, raised.Count);
            // the one left still changes normally
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 11, FullB, OwnerOfObject, []));
            Assert.Equal(11u, raised[2].LocalId);
        }
    }

    [Fact]
    public void The_raw_particle_bytes_are_reported_to_a_capture_tool()
    {
        var (t, sim, _) = Adapter();
        using (t)
        {
            var seen = new List<RawParticleBytes>();
            ((IRawParticleTransport)t).RawParticleSeen += seen.Add;
            var legacy = Legacy86(Full, FullPart);
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 9, FullA, OwnerOfObject, legacy));
            t.OnObjectUpdatePacket(null, FullUpdate(sim, 10, FullB, OwnerOfObject, []));   // no block: not reported
            var data = Compressed(31, 9, 0x08, legacy: legacy);
            t.OnObjectUpdateCompressedPacket(null, CompressedUpdate(sim, data));
            Assert.Equal(2, seen.Count);
            Assert.Equal(RawParticleKind.FullUpdate, seen[0].Kind);
            Assert.Equal(legacy, seen[0].Bytes);
            Assert.Equal(FullA, seen[0].FullId);
            Assert.Equal(RawParticleKind.CompressedUpdate, seen[1].Kind);
            Assert.Equal(data, seen[1].Bytes);
            Assert.Equal(31u, seen[1].LocalId);
            Assert.Equal(OwnerOfObject, seen[1].OwnerId);
        }
    }

    // ---------------- the world ----------------

    private static readonly object Here = new();
    private static readonly SimRef SimHere = new(256000UL << 32 | 256000UL, "Here");

    private static WorldState NewWorld()
    {
        var w = new WorldState(new CoreLog(new ListSink(), "test"));
        w.BeginRegion(Here, new RegionInfo("Here", 1000, 1000, 256, 256, true));
        return w;
    }

    private static PrimData Prim(uint id, Guid? full = null) => new(id, full ?? Guid.NewGuid(), 0, 0, default, Quaternion.Identity, Vector3.One);

    private static ParticleSystemData System1 => ParticleBlock.FromFullUpdate(Legacy86(Full, FullPart))!;

    [Fact]
    public void The_world_sets_updates_and_clears_an_objects_system()
    {
        var w = NewWorld();
        Assert.Null(w.ParticleSourceOf(9));
        w.ApplyParticleSource(Here, 9, FullA, OwnerOfObject, System1);
        var s = w.ParticleSourceOf(9)!;
        Assert.Equal(new ParticleSource(9, FullA, OwnerOfObject, System1), s);
        w.ApplyParticleSource(Here, 9, FullA, Owner2, System1 with { BurstPartCount = 3 });
        Assert.Equal((byte)3, w.ParticleSourceOf(9)!.System.BurstPartCount);
        Assert.Equal(Owner2, w.ParticleSourceOf(9)!.OwnerId);
        Assert.Single(w.ParticleSources());
        w.ApplyParticleSource(Here, 9, FullA, Owner2, null);
        Assert.Null(w.ParticleSourceOf(9));
        Assert.Empty(w.ParticleSources());
    }

    [Fact]
    public void The_world_keeps_a_system_that_arrives_before_its_object_and_across_the_objects_updates()
    {
        var w = NewWorld();
        w.ApplyParticleSource(Here, 9, FullA, OwnerOfObject, System1);   // before its object
        var p = Prim(9, FullA);
        w.ApplyObject(Here, p);
        w.ApplyObject(Here, p with { Position = new Vector3(1, 2, 3) });
        Assert.NotNull(w.ParticleSourceOf(9));
    }

    [Fact]
    public void A_system_is_removed_with_its_object_and_with_the_region()
    {
        var w = NewWorld();
        w.ApplyObject(Here, Prim(9, FullA));
        w.ApplyObject(Here, Prim(10, FullB));
        w.ApplyParticleSource(Here, 9, FullA, OwnerOfObject, System1);
        w.ApplyParticleSource(Here, 10, FullB, OwnerOfObject, System1);
        w.Kill(Here, [9]);
        Assert.Null(w.ParticleSourceOf(9));
        Assert.NotNull(w.ParticleSourceOf(10));
        w.BeginRegion(new object(), new RegionInfo("Else", 1256, 1000, 256, 256, true));
        Assert.Empty(w.ParticleSources());
    }

    [Fact]
    public void A_system_for_an_object_already_killed_or_from_another_region_is_not_kept()
    {
        var w = NewWorld();
        w.Kill(Here, [9]);   // a kill that beat its object's update
        w.ApplyParticleSource(Here, 9, FullA, OwnerOfObject, System1);
        Assert.Null(w.ParticleSourceOf(9));
        w.ApplyParticleSource(new object(), 12, FullB, OwnerOfObject, System1);   // not this world's region
        Assert.Null(w.ParticleSourceOf(12));
    }

    [Fact]
    public void The_debug_dump_lists_every_source_with_its_fields()
    {
        var w = NewWorld();
        Assert.Equal("", w.DumpParticleSources());
        w.ApplyParticleSource(Here, 10, FullB, Owner2, System1);
        w.ApplyParticleSource(Here, 9, FullA, OwnerOfObject, System1 with { Pattern = 0x02 });
        var lines = w.DumpParticleSources().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("local=9 ", lines[0]);   // by local id
        Assert.Contains($"id={FullA}", lines[0]);
        Assert.Contains($"owner={OwnerOfObject}", lines[0]);
        Assert.Contains("pattern=0x02", lines[0]);
        Assert.Contains("pattern=0x08", lines[1]);
        Assert.Contains("burstRate=0.75", lines[1]);
        Assert.Contains("partFlags=0x10B", lines[1]);
        Assert.Contains($"image={Image}", lines[1]);
    }

    // ---------------- the session and the capture ----------------

    private static IEnumerable<TransportEvent> Events()
    {
        var sim = SimHere;
        yield return new LoginProgressed(LoginPhase.ConnectingToSim, null);
        yield return new SimConnected(sim, 256, 256, true);
        yield return new ParticleSourceChanged(sim, 40, FullA, OwnerOfObject, System1);   // before its object
        yield return new ObjectUpdated(sim, Prim(40, FullA), false, null);
        yield return new ObjectUpdated(sim, Prim(41, FullB), true, null);
        yield return new ParticleSourceChanged(sim, 41, FullB, Owner2, ParticleBlock.FromFullUpdate(Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataGlow | ParticleFlags.DataBlend }, glow: [51, 255], blend: [7, 1])));
        yield return new EventQueueRunning(sim);
        yield return new MovementComplete(sim);
        yield return new ParticleSourceChanged(sim, 41, FullB, Owner2, null);
    }

    [Fact]
    public void The_session_applies_the_event_to_the_world_and_a_capture_round_trips_it()
    {
        var path = TestTemp.NewFilePath("particles", ".jsonl.gz");
        try
        {
            var fake = new FakeTransport { OnLogin = (_, _) => Task.FromResult(FakeTransport.Ok(Guid.Parse("00000000-0000-0000-0000-000000000001"), 256, 256)) };
            var aliases = new CaptureFile.Aliases(Guid.Empty);
            using (var writer = new CaptureFile.Writer(path, new CaptureHeader(CaptureFile.FormatVersion, "particles", Guid.Empty, 0, 0, "test")))
            {
                var rec = new RecordingTransport(fake, writer, aliases);
                using var session = new ViewerSession(new SessionOptions { LoginUri = "http://grid.invalid/" }, rec, new CoreLog(new ListSink(), "test"));
                Assert.True(session.LoginAsync(new LoginCredentials("Test", "User", new Secret("pw-not-real", SensitiveKind.PasswordDigest)), CancellationToken.None).Result.Ok);
                foreach (var e in Events())
                {
                    if (e is SimConnected) fake.ConnectedSimulatorCount = 1;
                    if (e is EventQueueRunning) fake.CurrentSim = SimHere;
                    fake.Raise(e);
                }
                Assert.Null(session.World.ParticleSourceOf(41));   // stopped again by the last event
                Assert.Equal(new ParticleSource(40, FullA, OwnerOfObject, System1), session.World.ParticleSourceOf(40));
                writer.WriteFooter(new CaptureFooter(rec.Stop(() => StateSummary.Of(session.World, aliases.Id))));
            }

            var c = CaptureFile.Read(path);
            var expected = Events().ToList();
            var got = c.Records.Select(r => r.Event).OfType<ParticleSourceChanged>().ToList();
            Assert.Equal(3, got.Count);
            Assert.Equal(40u, got[0].LocalId);
            Assert.Equal(System1, got[0].System);   // every field survives, glow, blend and the float values exactly
            Assert.Equal(((ParticleSourceChanged)expected[5]).System, got[1].System);
            Assert.Null(got[2].System);
            Assert.Equal(aliases.Id(Owner2), got[1].OwnerId);   // an owner is an agent id: a capture holds its alias
            Assert.NotEqual(Owner2, got[1].OwnerId);

            using var s = ReplayRunner.Load(c);
            Assert.Equal(System1, s.World.ParticleSourceOf(40)!.System);
            Assert.Null(s.World.ParticleSourceOf(41));
        }
        finally { TestTemp.Delete(path); }
    }
}
