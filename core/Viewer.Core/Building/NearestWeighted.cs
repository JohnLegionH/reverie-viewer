// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.Building;

/// <summary>
/// The nearest of a set of places (a k-d tree). The official viewer gives a glTF vertex without a weight the weights of the nearest place that has
/// some (llmodel.cpp LLModel::getJointInfluences; behaviour only). Every step is spent from the file's <see cref="ModelWork"/>: places that are all
/// as far from the one asked about make a search visit every one.
/// </summary>
internal sealed class NearestWeighted
{
    private readonly Vector3[] _places;
    private readonly int[] _order;
    private readonly ModelWork _work;

    public NearestWeighted(Vector3[] places, ModelWork work)
    {
        _places = places;
        _work = work;
        _order = Enumerable.Range(0, places.Length).ToArray();
        Build(0, places.Length, 0);
    }

    private void Build(int from, int to, int axis)
    {
        if (to - from < 2) return;
        _work.Spend(to - from);
        _order.AsSpan(from, to - from).Sort((a, b) => _places[a][axis].CompareTo(_places[b][axis]));
        int middle = (from + to) / 2;
        Build(from, middle, (axis + 1) % 3);
        Build(middle + 1, to, (axis + 1) % 3);
    }

    /// <summary>The index of the place nearest to <paramref name="p"/>; the set must not be empty.</summary>
    public int Of(Vector3 p)
    {
        int best = _order[0];
        float distance = float.PositiveInfinity;
        Search(0, _places.Length, 0, p, ref best, ref distance);
        return best;
    }

    private void Search(int from, int to, int axis, Vector3 p, ref int best, ref float distance)
    {
        if (to <= from) return;
        _work.Spend(1);
        int middle = (from + to) / 2, here = _order[middle];
        float d = Vector3.DistanceSquared(_places[here], p);
        if (d < distance) { distance = d; best = here; }
        float side = p[axis] - _places[here][axis];
        int next = (axis + 1) % 3;
        if (side < 0) Search(from, middle, next, p, ref best, ref distance);
        else Search(middle + 1, to, next, p, ref best, ref distance);
        if (side * side >= distance) return;
        if (side < 0) Search(middle + 1, to, next, p, ref best, ref distance);
        else Search(from, middle, next, p, ref best, ref distance);
    }
}
