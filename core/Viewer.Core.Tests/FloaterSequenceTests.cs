// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Seeded random runs of what moves windows about: opening, closing, minimizing, restoring, the view changing size, the dock
/// appearing, moving and leaving, the chat bar's added lines lifting the dock, windows growing to their content, and the settings
/// saved and read again. The same seed gives the same run, and a failure names it.
/// </summary>
public class FloaterSequenceTests
{
    private const int Seeds = 300, Steps = 100;

    private sealed class Store : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    private static readonly FloaterSpec[] Specs =
    {
        new("cascade", "cascade.title", new UiSize(400, 300), new UiSize(200, 150)),
        new("corner", "corner.title", new UiSize(600, 500), new UiSize(250, 200), FromBottomRight: new CornerGap(10, 10)),
        new("tall", "tall.title", new UiSize(350, 700), new UiSize(200, 150), OpensTopLeft: true),
    };

    private static readonly UiRect[] Views =
    {
        new(0, 0, 1920, 1080), new(0, 0, 2560, 1440), new(0, 0, 1600, 900), new(0, 0, 1280, 720),
        new(0, 0, 800, 600), new(0, 0, 640, 360), new(0, 0, 400, 220),
    };

    [Fact]
    public void Without_a_drag_no_window_ends_below_the_dock_and_no_remembered_size_shrinks()
    {
        for (int seed = 0; seed < Seeds; seed++)
            new Sequence(seed, drags: false).Run();
    }

    [Fact]
    public void A_dragged_place_survives_every_step()
    {
        for (int seed = 0; seed < Seeds; seed++)
            new Sequence(seed, drags: true).Run();
    }

    private sealed class Sequence
    {
        private readonly int _seed;
        private readonly bool _drags;
        private readonly Random _random;
        private readonly Store _store = new();
        private readonly Dictionary<string, UiRect> _dragged = new();
        // windows whose size a drag set: content never grows one again
        private readonly HashSet<string> _sized = new();
        private readonly Dictionary<string, UiSize> _sizes = new();
        // windows the person placed that are shown grown to their content just now: where the fit left them
        private readonly Dictionary<string, UiRect> _grown = new();
        // where a move or resize left a window, which it shows until something places it again (the person's place may be larger:
        // a size the view was squeezing when they moved it is still theirs)
        private readonly Dictionary<string, UiRect> _left = new();
        // what each window's content last measured (in this run of the viewer)
        private readonly Dictionary<string, UiSize> _needs = new();
        // whether this step placed the open windows again, and the one it restored from its title bar
        private bool _placedAll;
        // the size each moved window was last judged right at: it keeps it until something places it again
        private readonly Dictionary<string, UiRect> _judged = new();
        private string? _restored;
        // windows opened and not measured since: the first measurement lowers one whose size was not dragged
        private readonly HashSet<string> _unmeasured = new();
        // the height that first measurement lowered a window to: what is remembered may come down to it at the next save
        private readonly Dictionary<string, float> _lowered = new();
        private SettingsFloaterPlaces _places = null!;
        private FloaterManager _m = null!;
        private UiRect _view = Views[0];
        private float? _dock;   // where the dock rests
        private float _lift;    // how far the chat bar's added lines hold it above that
        private int _step;
        private string _did = "start";

        public Sequence(int seed, bool drags)
        {
            _seed = seed;
            _drags = drags;
            _random = new Random(seed);
            Load();
        }

        private void Load()
        {
            _places = new SettingsFloaterPlaces(new SettingsService(_store));
            _m = new FloaterManager(_places);
            _m.SetBounds(_view);
            foreach (var spec in Specs)
                _m.Register(spec);
            _grown.Clear();
            _left.Clear();
            _needs.Clear();
            _judged.Clear();
            Dock();
        }

        // as the shell lays out: the lift, then where the dock is with it
        private void Dock()
        {
            float lift = Math.Min(_lift, _dock ?? _lift);
            _m.DockLift = lift;
            _m.SetDockTop(_dock - lift);
        }

        public void Run()
        {
            for (_step = 1; _step <= Steps; _step++)
            {
                var (view, dock) = (_view, _dock);
                _restored = null;
                var bars = Specs.Select(s => s.Id).Where(_m.IsMinimized).ToArray();
                var open = Specs.Select(s => s.Id).Where(_m.IsOpen).ToArray();
                Step();
                foreach (var opened in Specs.Select(s => s.Id).Where(id => _m.IsOpen(id) && !open.Contains(id)))
                    _unmeasured.Add(opened);
                foreach (var closed in Specs.Select(s => s.Id).Where(id => !_m.IsOpen(id)))
                    _judged.Remove(closed);
                _restored = bars.FirstOrDefault(id => _m.IsOpen(id) && !_m.IsMinimized(id));
                // a view or a dock that changed has placed every window again: none still shows where a move left it
                _placedAll = view != _view || dock != _dock;
                if (_placedAll)
                    _left.Clear();
                Check();
            }
        }

        private void Step()
        {
            var spec = Specs[_random.Next(Specs.Length)];
            string id = spec.Id;
            int op = _random.Next(_drags ? 16 : 11);
            if (!_drags && op >= 9)
                op += 3;   // past the drag operations
            _did = $"op {op} on {id}";
            switch (op)
            {
                case 0: _m.Open(id); break;
                case 1: _m.Close(id); break;
                case 2: _m.SetMinimized(id, true); break;
                case 3: _m.SetMinimized(id, false); break;
                case 4:
                    _view = Views[_random.Next(Views.Length)];
                    _m.SetBounds(_view);
                    if (_dock is { } d)
                        _dock = Math.Min(d, _view.H);
                    Dock();
                    break;
                case 5: _dock = _random.Next(100, (int)_view.H + 1); Dock(); break;
                case 6: _dock = null; Dock(); break;
                case 7: _m.SavePlaces(); Load(); break;
                case 8: _m.Toggle(id); break;
                case 12:
                    var need = new UiSize(_random.Next(100, 1400), _random.Next(100, 1400));
                    if (_m.IsOpen(id))
                        _needs[id] = need;
                    bool first = _m.IsOpen(id) && !_m.IsMinimized(id) && _unmeasured.Remove(id) && !_sized.Contains(id);
                    float most = (float)Math.Ceiling(Math.Max(need.H, spec.MinSize.H));
                    var prior = _m.RectOf(id);
                    bool grew = _m.FitToContent(id, need.W, need.H);
                    if (first)
                    {
                        // the height over the content goes, from what is remembered too; nothing else may lower it
                        _lowered[id] = most;
                        if (_dragged.TryGetValue(id, out var placed) && placed.H - most >= 8)
                        {
                            _dragged[id] = placed with { Y = spec.FromBottomRight is null ? placed.Y : placed.Bottom - most, H = most };
                            _left.Remove(id);
                            _grown.Remove(id);
                            _judged.Remove(id);
                        }
                    }
                    else if (prior is { } before1 && !_m.IsMinimized(id))
                        Assert.True(_m.RectOf(id)!.Value.H >= Math.Min(before1.H, Math.Max(_m.FitHeight, 240)), $"seed {_seed} step {_step}: contents lowered {id} after its first measurement");
                    Assert.False(grew && _sized.Contains(id), $"seed {_seed} step {_step}: contents grew {id}, whose size was dragged");
                    if (grew && _dragged.ContainsKey(id))
                        _grown[id] = _m.RectOf(id)!.Value;
                    break;
                case 13:
                    var still = _m.OpenFloaters.Select(f => (f.Id, f.Rect)).ToArray();
                    _lift = _random.Next(0, 6) * 40;
                    Dock();
                    Assert.True(still.SequenceEqual(_m.OpenFloaters.Select(f => (f.Id, f.Rect))),
                        $"seed {_seed} step {_step}: chat lines lifting the dock by {_lift} moved a window");
                    break;
                default:
                    if (_m.RectOf(id) is not { } before)
                        break;
                    bool resize = op is 11 or 14 or 15;
                    _m.SavePlaces();
                    var wanted = _places.Get(id)!.Value;   // where it is wanted before the change
                    if (resize)
                        // 14 and 15 drag well inwards, to less than the contents
                        _m.ResizeBy(id, ResizeEdges.Right | ResizeEdges.Bottom, before,
                            op == 11 ? _random.Next(-200, 200) : -_random.Next(200, 900), op == 11 ? _random.Next(-200, 200) : -_random.Next(200, 900));
                    else
                        _m.Move(id, _random.Next(0, (int)_view.W), _random.Next(0, (int)_view.H));
                    // a minimized bar dragged about goes back on restore: not a place
                    if (!_m.IsMinimized(id) && _m.RectOf(id) is { } after && after != before)
                    {
                        // a move keeps the size the window had, or was to have where the view squeezes it; a resize sets both
                        // and an axis a resize did not change keeps the person's size and place on it
                        bool across = !resize || after.W == before.W, down = !resize || after.H == before.H;
                        bool was = _dragged.ContainsKey(id);
                        _dragged[id] = new UiRect(
                            resize && across && was ? wanted.X : after.X, resize && down && was ? wanted.Y : after.Y,
                            across ? Math.Max(after.W, wanted.W) : after.W, down ? Math.Max(after.H, wanted.H) : after.H);
                        _left[id] = after;
                        _grown.Remove(id);
                        if (resize)
                            _sized.Add(id);
                    }
                    break;
            }
        }

        private void Check()
        {
            foreach (var spec in Specs)
            {
                string id = spec.Id, at = $"seed {_seed} step {_step} ({_did}) window {id} view {_view.W}x{_view.H} dock {_dock}";
                var shown = _m.IsMinimized(id) ? null : _m.RectOf(id);
                var saved = _places.Get(id);
                if (_dragged.TryGetValue(id, out var place))
                {
                    if (shown is { } r)
                    {
                        var own = Fitted(spec, place);
                        // grown to its content it is where the fit left it, above the dock; anything that places it again ends that
                        if (_left.TryGetValue(id, out var left) && r == left)
                        {
                        }
                        else if (_grown.TryGetValue(id, out var grown) && r == grown && r != own)
                        {
                            // never smaller than it showed before: the person's size, or where a move left it squeezed, that
                            var floor = _left.TryGetValue(id, out var squeezed) ? squeezed : own;
                            Assert.True(r.W >= floor.W && r.H >= floor.H, $"{at}: shown {r}, smaller than {floor}, dragged {place}");
                            if (r.H > own.H && _dock is { } rest && Math.Min(rest, _view.H) >= 240)
                                Assert.True(r.Bottom <= rest, $"{at}: grown, ends at {r.Bottom}");
                        }
                        else
                        {
                            _grown.Remove(id);
                            _left.Remove(id);
                            // the person's place, grown to what the content last measured as far as the view and the dock allow
                            var full = own;
                            if (_needs.TryGetValue(id, out var need))
                                full = own with { W = Math.Max(own.W, Math.Min(need.W, _view.W)), H = Math.Max(own.H, Math.Min(need.H, _m.FitHeight)) };
                            bool grownNow = r.W == full.W && r.H == full.H && (r.H > own.H || r.Y == own.Y) && (r.W > own.W || r.X == own.X);
                            // one that was only moved shows everything whenever it has just been placed again or restored
                            if (!_sized.Contains(id) && (_placedAll || _restored == id))
                                Assert.True(grownNow, $"{at}: shown {r}, moved to {place}, content needs {full.W}x{full.H}");
                            else
                                Assert.True(r == own || grownNow || (_judged.TryGetValue(id, out var was) && r == was), $"{at}: shown {r}, dragged {place}");
                            _judged[id] = r;
                        }
                    }
                    if (!_m.IsOpen(id))
                    {
                        _grown.Remove(id);
                        _left.Remove(id);
                        Assert.True(saved == place, $"{at}: saved {saved}, dragged {place}");
                    }
                    continue;
                }
                if (shown is { } now && _dock is { } top && Math.Min(top, _view.H) >= 240)
                    Assert.True(now.Bottom <= top, $"{at}: ends at {now.Bottom}");
                if (saved is { } kept)
                {
                    if (_sizes.TryGetValue(id, out var was))
                        Assert.True(kept.W >= was.W && kept.H >= Math.Min(was.H, _lowered.GetValueOrDefault(id, was.H)), $"{at}: remembered {kept.W}x{kept.H}, was {was.W}x{was.H}");
                    _sizes[id] = new UiSize(kept.W, kept.H);
                    if (!_m.IsOpen(id))
                        _lowered.Remove(id);   // saved as it was closed: nothing lowers it again until it is opened and measured
                }
            }
        }

        private UiRect Fitted(FloaterSpec spec, UiRect r)
        {
            float w = Math.Min(Math.Max(r.W, spec.MinSize.W), _view.W), h = Math.Min(Math.Max(r.H, spec.MinSize.H), _view.H);
            return new UiRect(Math.Clamp(r.X, 0, _view.W - w), Math.Clamp(r.Y, 0, _view.H - h), w, h);
        }
    }
}
