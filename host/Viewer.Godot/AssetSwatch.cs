// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Imaging;
using Viewer.Core.Inventory;
using Viewer.Core.World;
using Viewer.Shell;
using Viewer.Shell.Inventory;

namespace Viewer.Godot;

/// <summary>
/// The picture of a face's texture or PBR material (its base color texture): a button that opens the chooser and takes one item of its
/// kind dragged from the inventory, as the official texture control does (lltexturectrl.cpp). Pictures are fetched off the main thread
/// and kept, the newest few only. A picture that cannot be read leaves the button blank. Main thread only.
/// </summary>
public partial class AssetSwatch : Button
{
    public const float Edge = 56;
    private const int Kept = 16;

    private readonly TextureRect _picture;
    private readonly Dictionary<Guid, ImageTexture> _images = new();
    private readonly Queue<Guid> _order = new();
    private Guid _asset, _wanted, _asked;
    private bool _material;

    /// <summary>Reads a texture asset; null while the host has given none.</summary>
    public Func<Guid, Task<DecodedTexture?>>? TextureImage { get; set; }

    /// <summary>A material asset's content: whether it is known yet, and it (null when it cannot be read).</summary>
    public Func<Guid, (bool Known, PbrMaterial? Material)>? MaterialAsset { get; set; }

    /// <summary>The inventory item a drag would give, or null when it is not one this swatch takes.</summary>
    public Func<Variant, Guid?>? Takes { get; set; }

    /// <summary>An item was dropped: its asset.</summary>
    public event Action<Guid>? Dropped;

    public AssetSwatch(string name, string accessible)
    {
        Name = name;
        AccessibilityName = accessible;
        TooltipText = accessible;
        CustomMinimumSize = new Vector2(Edge, Edge);
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _picture = new TextureRect
        {
            Name = "picture", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _picture.SetAnchorsPreset(LayoutPreset.FullRect);
        _picture.OffsetLeft = _picture.OffsetTop = 3;
        _picture.OffsetRight = _picture.OffsetBottom = -3;
        AddChild(_picture);
    }

    /// <summary>Whether a picture is shown.</summary>
    public bool HasPicture => _picture.Texture is not null;

    /// <summary>Shows a texture asset, or with <paramref name="material"/> a material's base color texture; empty shows nothing.</summary>
    public void Show(Guid asset, bool material)
    {
        if (asset == _asset && material == _material)
            return;
        (_asset, _material) = (asset, material);
        _wanted = material ? Guid.Empty : asset;
        _picture.Texture = null;
        Load();
    }

    public override void _Process(double delta)
    {
        // a material is read first, then its base color texture
        if (_material && _asset != Guid.Empty && _wanted == Guid.Empty && MaterialAsset?.Invoke(_asset) is { Known: true, Material: { } m } && m.BaseColorTexture != Guid.Empty)
        {
            _wanted = m.BaseColorTexture;
            Load();
        }
    }

    private void Load()
    {
        if (_wanted == Guid.Empty)
            return;
        if (_images.TryGetValue(_wanted, out var known))
            _picture.Texture = known;
        else if (TextureImage is { } load && _asked != _wanted)
            _ = Fill(_asked = _wanted, load);
    }

    private async Task Fill(Guid asset, Func<Guid, Task<DecodedTexture?>> load)
    {
        DecodedTexture? decoded;
        try { decoded = await load(asset); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { decoded = null; }
        if (!IsInstanceValid(this))
            return;
        if (_asked == asset)
            _asked = Guid.Empty;
        if (decoded is null)
            return;
        var image = ImageTexture.CreateFromImage(Image.CreateFromData(decoded.Width, decoded.Height, false, Image.Format.Rgba8, decoded.Rgba));
        _images[asset] = image;
        _order.Enqueue(asset);
        while (_order.Count > Kept)
            _images.Remove(_order.Dequeue());
        if (_wanted == asset)
            _picture.Texture = image;
    }

    public override bool _CanDropData(Vector2 atPosition, Variant data) => !Disabled && Takes?.Invoke(data) is not null;

    public override void _DropData(Vector2 atPosition, Variant data)
    {
        if (Takes?.Invoke(data) is { } asset)
            Dropped?.Invoke(asset);
    }

    /// <summary>The asset of the one inventory item of a kind that a drag carries, or null.</summary>
    public static Guid? AssetOf(Variant data, InventoryModel? model, ItemKind kind) =>
        data.VariantType == Variant.Type.String && InventoryDragSet.Decode(data.AsString()) is [var id] && model?.Item(id) is { } item
        && item.Kind == kind && item.AssetId is { } asset && asset != Guid.Empty ? asset : null;
}
