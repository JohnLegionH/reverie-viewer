// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Assets;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Viewer.Godot.Presentation;
using Viewer.Shell;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;
using GVector3 = Godot.Vector3;

namespace Viewer.Godot;

/// <summary>
/// A rigged model worn by an avatar in its own small 3D view, standing or in one bent pose. The meshes are written as the upload would write
/// them, decoded again, and drawn by the layers that draw the world's avatars and what they wear; a mesh of the file without a skin is left
/// out. Nothing is sent anywhere.
/// </summary>
public partial class ModelAvatarPreview : SubViewportContainer
{
    private sealed class NoLog : Viewer.Core.Diagnostics.ILogSink { public void Write(Viewer.Core.Diagnostics.LogEntry entry) { } }

    private static readonly Guid Wearer = new("a77a0000-0000-4000-8000-000000000001"), BentPose = new("a77a3000-0000-4000-8000-000000000001");
    private const uint WearerLocal = 800;

    private readonly object _sim = new();
    private readonly SubViewport _viewport;
    private readonly World3D _world3D = new();   // the preview's own world, made and kept here (never read back from the viewport)
    private readonly ImportedModel _model;
    private readonly Task<AvatarPresenter.LoadedBody?> _body;
    private Task<List<(Guid Id, MeshGeometry Geometry, Rgba Colour)>>? _pieces;
    private WorldState? _world;
    private WorldPresenter? _presenter;
    private AvatarPresenter? _avatars;
    private PrimLayer? _prims;
    private AnimationSource? _animations;
    private MeshSource? _meshes;
    private Camera3D? _camera;
    private int _count, _sequence;
    private bool _bent, _failed;
    // the poses are still ones, so the presenter's clock moves only when the pose changes: what is drawn is then the pose for "now"
    private double _now;

    /// <summary>Whether the avatar and every mesh it wears are drawn in the pose asked for.</summary>
    public bool Settled => _presenter is not null && _avatars!.Drawn == 1 && _avatars.BodiesPending == 0 && _prims!.Instances == _count && _prims.Dirty == 0
        && _animations!.InFlight == 0 && _animations.Waiting == 0 && _avatars.PosesCurrent;

    /// <summary>What the view is waiting for (the render cases' failure message).</summary>
    public string Describe() => _presenter is null ? $"not built: pieces {_pieces?.Status}, body {_body.Status}, failed {_failed}, in tree {IsVisibleInTree()}"
        : $"avatars {_avatars!.Drawn}, bodies pending {_avatars.BodiesPending}, meshes {_prims!.Instances} of {_count}, dirty {_prims.Dirty}, animations {_animations!.InFlight}+{_animations.Waiting}, poses current {_avatars.PosesCurrent}, visible {IsVisibleInTree()}";

    /// <summary>Whether the model or the avatar could not be drawn.</summary>
    public bool Failed => _failed;

    /// <summary>The model or the avatar could not be drawn (main thread, once).</summary>
    public event Action? Unavailable;

    public ModelAvatarPreview(ImportedModel model, Task<AvatarPresenter.LoadedBody?> body, int side)
    {
        Name = "avatar_preview";
        Stretch = true;
        CustomMinimumSize = new Vector2(side, side);
        _model = model;
        _body = body;
        _viewport = new SubViewport { Name = "view", Size = new Vector2I(side, side), World3D = _world3D, TransparentBg = false, RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible };
        AddChild(_viewport);
    }

    public bool Bent
    {
        get => _bent;
        set
        {
            if (_bent == value) return;
            _bent = value;
            Pose();
        }
    }

    public override void _Ready()
    {
        if (_pieces is not null) return;
        var model = _model;
        _pieces = Task.Run(() =>
        {
            if (ModelRigInfo.TooManyForAvatarView(model)) return new List<(Guid, MeshGeometry, Rgba)>();   // said as "no avatar view"
            // only the skinned meshes are shown, so only they are planned: what the cap above counts
            var skinned = model with { Meshes = model.Meshes.Where(m => m.Skin is not null).ToArray() };
            var plan = LmvModelUpload.Plan(skinned, new ModelSettings(IncludeTextures: false), "preview", "", Guid.Empty, Guid.Empty, _ => null);
            var pieces = new List<(Guid, MeshGeometry, Rgba)>();
            for (int i = 0; i < plan.Meshes.Count; i++)
            {
                var id = new Guid(i + 1, 0x77a3, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 0);
                if (LmvMesh.Decode(id, plan.Meshes[i]) is not { Ok: true, Geometry: { } geometry } || geometry.Skin?.Data?.Block is null) continue;
                var c = plan.Instances[i].Faces.Count > 0 ? plan.Instances[i].Faces[0].Color : System.Numerics.Vector4.One;
                pieces.Add((id, geometry, new Rgba(c.X, c.Y, c.Z, 1)));
            }
            return pieces;
        });
    }

    private void Build(AvatarPresenter.LoadedBody body, List<(Guid Id, MeshGeometry Geometry, Rgba Colour)> pieces)
    {
        var root = new Node3D { Name = "stage" };
        _viewport.AddChild(root);
        root.AddChild(Stage.Environment());
        root.AddChild(Stage.Sun());
        _camera = new Camera3D { Name = "camera", Current = true, Fov = 36f, Near = 0.1f, Far = 100f };
        root.AddChild(_camera);
        // in front of the avatar, which faces east, and to its left
        _camera.LookAtFromPosition(new GVector3(131.4f, 21.6f, -130.6f), new GVector3(128f, 20.95f, -128f), GVector3.Up);
        var scenario = _world3D.Scenario;
        _world = new WorldState(new Viewer.Core.Diagnostics.CoreLog(new NoLog(), "model-preview"));
        _world.BeginRegion(_sim, new Viewer.Core.Session.RegionInfo("model preview", 1000, 1000, 256, 256, true));
        // only the bent pose is at hand: with anything else answered by it, the avatar "stands" bent too
        _animations = new AnimationSource((id, _) => Task.FromResult(id == BentPose ? AssetFetchResult.Ok(BentAnimation()) : AssetFetchResult.Of(AssetFetchStatus.NotFound)));
        _avatars = new AvatarPresenter(scenario, _world, Wearer, Task.FromResult<AvatarPresenter.LoadedBody?>(body), _animations, null, null, () => _now);
        var geometry = pieces.ToDictionary(p => p.Id, p => p.Geometry);
        _meshes = new MeshSource(new SessionMeshes(new SessionAssets(new SharedAssetStore(1024 * 1024), _ => true,
            (id, _) => Task.FromResult(geometry.ContainsKey(id) ? AssetFetchResult.Ok(new byte[] { 1 }) : AssetFetchResult.Of(AssetFetchStatus.NotFound))),
            (id, _) => (geometry.GetValueOrDefault(id), null)));
        _prims = new PrimLayer(scenario, _world, _meshes, null, Viewer.Core.Residency.TextureBudget.Minimum) { Camera = _camera.Position };
        _presenter = new WorldPresenter(_world, new ServerTerrainView(scenario), prims: _prims, avatars: _avatars);
        _world.ApplyAvatar(_sim, new(WearerLocal, Wearer, "", new(128, 128, 20.95f), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
        _count = pieces.Count;
        uint local = WearerLocal * 10;
        foreach (var piece in pieces)
        {
            _world.ApplyObject(_sim, new PrimData(local, new Guid((int)local, 0x77a3, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 1), WearerLocal, 9, Vector3.Zero, Quaternion.Identity, Vector3.One,
                Shape: PrimShape.Box with { SculptType = PrimShape.SculptTypeMesh, SculptId = piece.Id }, Colors: new FaceColors(piece.Colour)), eventIsAttachment: true);
            local++;
        }
        Pose();
    }

    private void Pose()
    {
        if (_world is null) return;
        _now += 1;
        _world.ApplyAnimations(_sim, Wearer, _bent ? [new(BentPose, ++_sequence)] : []);
    }

    public override void _Process(double delta)
    {
        if (_presenter is null)
        {
            if (_failed || _pieces is not { IsCompleted: true } pieces || !_body.IsCompleted) return;
            if (!pieces.IsCompletedSuccessfully || pieces.Result.Count == 0 || !_body.IsCompletedSuccessfully || _body.Result is not { } body)
            {
                _failed = true;
                Unavailable?.Invoke();
                return;
            }
            _failed = true;   // a build that throws is not tried again every frame, on top of what it left
            Build(body, pieces.Result);
            _failed = false;
        }
        if (!IsVisibleInTree()) return;
        _prims!.UpdateLods();
        _presenter!.Frame();
    }

    public override void _ExitTree()
    {
        _presenter?.Dispose();
        _presenter = null;
        _prims = null;
        _avatars = null;
        _animations?.Dispose();
        _meshes?.Dispose();
        _world?.Dispose();
        _world = null;
        foreach (var child in _viewport.GetChildren()) child.QueueFree();
        _pieces = null;
    }

    private static byte[] BentAnimation() => HeldPose(("mShoulderLeft", Vector3.UnitX, -45), ("mElbowLeft", Vector3.UnitZ, -90),
        ("mHipLeft", Vector3.UnitY, -60), ("mKneeLeft", Vector3.UnitY, 80));

    /// <summary>A looping animation in the grid's format that holds each named joint turned as given.</summary>
    internal static byte[] HeldPose(params (string Joint, Vector3 Axis, float Degrees)[] turns)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Text(string s) { w.Write(System.Text.Encoding.ASCII.GetBytes(s)); w.Write((byte)0); }
        static ushort Signed(float v) => (ushort)Math.Round((Math.Clamp(v, -1f, 1f) + 1f) / 2f * 65535f);
        w.Write((ushort)1); w.Write((ushort)0);
        w.Write(4); w.Write(10f); Text("");                    // priority, duration, no emote
        w.Write(0f); w.Write(10f); w.Write(1);                 // loop in, loop out, looping
        w.Write(0f); w.Write(0f); w.Write(1); w.Write(turns.Length);   // no easing, relaxed hands
        foreach (var (joint, axis, degrees) in turns)
        {
            var q = Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);
            if (q.W < 0) q = Quaternion.Negate(q);
            Text(joint); w.Write(4);
            w.Write(1); w.Write((ushort)0); w.Write(Signed(q.X)); w.Write(Signed(q.Y)); w.Write(Signed(q.Z));
            w.Write(0);                                        // no position keys
        }
        w.Write(0);                                            // no constraints
        return ms.ToArray();
    }
}
