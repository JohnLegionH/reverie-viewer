// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Viewer.Core.Media.Helper;

namespace Viewer.MediaHelper;

/// <summary>
/// The video engine of the helper: libvlc 3.x from the video pack, loaded by its full path, used through its C interface with the
/// "memory" callbacks only, so it draws no window and plays no sound of its own. The pictures go into a <see cref="SharedFrame"/> (RGBA)
/// and the sound is measured (count of samples and level), for now not played. Written from libvlc's public documentation
/// (libvlc_media_player.h, the "video callbacks" and "audio callbacks" sections); no VLC code is copied.
/// </summary>
internal sealed class VlcEngine : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LockCallback(IntPtr opaque, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void UnlockCallback(IntPtr opaque, IntPtr picture, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DisplayCallback(IntPtr opaque, IntPtr picture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void PlayCallback(IntPtr opaque, IntPtr samples, uint count, long pts);

    private const int StateEnded = 6, StateError = 7;
    private static readonly string[] Options =
    [
        "--no-plugins-cache", "--ignore-config", "--no-video-title-show", "--no-osd", "--quiet", "--intf=dummy",
        "--no-stats", "--no-media-library", "--no-snapshot-preview",
    ];

    /// <summary>Roots the gates of this process trust besides the operating system's own: set only by a test build of the helper (see Program.cs), never otherwise.</summary>
    internal static X509Certificate2Collection? TestRoots { get; set; }

    private static volatile bool _allowLocal;

    /// <summary>Whether a video may be fetched from an address on the person's own network (the viewer's "Allow media from my own network" switch, sent as the helper's "local" command). Off until the viewer says otherwise; read by every gate for every request.</summary>
    internal static bool AllowLocal { get => _allowLocal; set => _allowLocal = value; }

    private readonly IntPtr _library, _instance;
    private readonly Api _api;

    private VlcEngine(IntPtr library, IntPtr instance, Api api) => (_library, _instance, _api) = (library, instance, api);

    /// <summary>Loads libvlc from a pack folder. Throws <see cref="InvalidOperationException"/> with a reason when it cannot.</summary>
    public static VlcEngine Load(string packFolder)
    {
        if (!Path.IsPathFullyQualified(packFolder)) throw new InvalidOperationException("the pack folder is not a full path");
        string dll = Path.Combine(packFolder, OperatingSystem.IsWindows() ? "libvlc.dll" : "libvlc.so");
        string plugins = Path.Combine(packFolder, "plugins");
        if (!File.Exists(dll)) throw new InvalidOperationException("no libvlc in the pack folder");
        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(packFolder, "libvlccore.dll"))) throw new InvalidOperationException("no libvlccore in the pack folder");
        if (!Directory.Exists(plugins)) throw new InvalidOperationException("no plugins folder in the pack folder");
        // libvlc looks in this folder (and in the plugins folder beside libvlccore.dll, which is the pack's own when libvlccore.dll is in the pack)
        Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", plugins);
        IntPtr library;
        try { library = NativeLibrary.Load(dll); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) { throw new InvalidOperationException("libvlc could not be loaded (" + e.GetType().Name + ")"); }
        IntPtr instance = IntPtr.Zero;
        try
        {
            var api = new Api(library);
            var options = new IntPtr[Options.Length];
            for (int i = 0; i < options.Length; i++) options[i] = Marshal.StringToCoTaskMemUTF8(Options[i]);
            try { instance = api.New(options.Length, options); }
            finally { foreach (var option in options) Marshal.FreeCoTaskMem(option); }
            if (instance == IntPtr.Zero) throw new InvalidOperationException("libvlc did not start");
            return new VlcEngine(library, instance, api);
        }
        catch (Exception e) when (e is EntryPointNotFoundException or ArgumentException or MarshalDirectiveException or DllNotFoundException or BadImageFormatException)
        {
            NativeLibrary.Free(library);
            throw new InvalidOperationException("that libvlc does not have the functions the helper needs (" + e.GetType().Name + ")");
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
    }

    /// <summary>One file playing on one surface. Disposing stops it.</summary>
    public sealed class Session : IDisposable
    {
        private readonly VlcEngine _engine;
        private readonly SharedFrame _surface;
        private readonly IntPtr _media, _player, _picture;
        private readonly byte[] _pixels;
        private readonly Thread _watch;
        private readonly ManualResetEventSlim _stop = new();
        private readonly LockCallback _lock;
        private readonly UnlockCallback _unlock;
        private readonly DisplayCallback _display;
        private readonly PlayCallback _play;
        private long _frames, _samples, _clockBase;
        private bool _closing;
        private double _sumOfSquares;
        private readonly object _gate = new();

        private readonly Action<byte[]>? _sound;
        private readonly SiteGate? _sites;
        private string? _blockedAddress;
        private (Uri Address, GateRefusal Why)? _refusal;
        private readonly System.Diagnostics.Stopwatch _clock = new();

        /// <param name="location">A plain http address: the one the engine is given, which for an https address is the gate's marked form (<see cref="SiteGate.ForEngine"/>).</param>
        /// <param name="sound">Where the decoded sound goes (16-bit mono), paced to real time; null measures it only.</param>
        internal Session(VlcEngine engine, SharedFrame surface, string location, bool loop, Action<byte[]>? sound,
            Action<long, long, int> ended, Action<string> failed, Func<string, bool>? allowedSite = null, Action<string>? needSite = null, Action<Uri, GateRefusal>? refused = null, bool judgeType = false)
        {
            (_engine, _surface, _sound) = (engine, surface, sound);
            var api = engine._api;
            _media = api.MediaNewLocation(engine._instance, location);
            if (_media == IntPtr.Zero) throw new InvalidOperationException("libvlc cannot open that address");
            // the engine is told to fetch http through the gate, which lets only the sites the person allowed through: a request or redirect for
            // any other http site is not made, and the viewer is told. Other schemes are not given to the engine (see PlayUrl). A redirect or
            // a playlist entry in another scheme finds nothing to open it: the pack holds no playlist reader and no access module but
            // http, which tools/media-pack/video-plugins.tsv lists. libvlc takes no option that
            // limits a media to one access module (an access name it does not know is ignored), so the pack's list is the restriction.
            _sites = new SiteGate(allowedSite ?? (_ => false), address => Interlocked.CompareExchange(ref _blockedAddress, address.AbsoluteUri, null),
                refused: (address, why) => { lock (_gate) _refusal ??= (address, why); }, testRoots: TestRoots, judgeType: judgeType, allowLocal: () => AllowLocal);
            api.MediaAddOption(_media, ":http-proxy=" + _sites.Proxy.AbsoluteUri.TrimEnd('/'));
            api.MediaAddOption(_media, ":no-http-forward-cookies");
            api.MediaAddOption(_media, ":network-caching=500");
            api.MediaAddOption(_media, ":no-playlist-autostart");
            if (loop) api.MediaAddOption(_media, ":input-repeat=65535");
            _player = api.PlayerNew(_media);
            if (_player == IntPtr.Zero) { api.MediaRelease(_media); _sites?.Dispose(); throw new InvalidOperationException("libvlc made no player"); }
            _pixels = new byte[surface.Width * surface.Height * 4];
            _picture = Marshal.AllocHGlobal(_pixels.Length);
            _lock = (_, planes) => { Marshal.WriteIntPtr(planes, _picture); return IntPtr.Zero; };
            _unlock = (_, _, _) => { };
            _display = (_, _) => ShowPicture();
            _play = (_, samples, count, _) => Measure(samples, (int)count);
            api.VideoSetCallbacks(_player, _lock, _unlock, _display, IntPtr.Zero);
            api.VideoSetFormat(_player, "RGBA", (uint)surface.Width, (uint)surface.Height, (uint)surface.Width * 4);
            api.AudioSetCallbacks(_player, _play, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            api.AudioSetFormat(_player, "S16N", 44100, 1);
            if (api.PlayerPlay(_player) != 0) { Release(); throw new InvalidOperationException("libvlc would not start"); }
            _watch = new Thread(() => Watch(ended, failed, needSite, refused)) { IsBackground = true };
            _watch.Start();
        }

        private void ShowPicture()
        {
            // libvlc's picture is RGBA with whatever alpha the converter left; the surface wants opaque pixels
            lock (_gate)
            {
                Marshal.Copy(_picture, _pixels, 0, _pixels.Length);
                for (int i = 3; i < _pixels.Length; i += 4) _pixels[i] = 255;
                _frames++;
                _surface.Write(_pixels, _frames);
            }
        }

        private void Measure(IntPtr samples, int count)
        {
            var block = new short[count];
            Marshal.Copy(samples, block, 0, count);
            double sum = 0;
            foreach (short v in block) sum += (double)v * v;
            long before;
            lock (_gate) { before = _samples; _sumOfSquares += sum; _samples += count; }
            if (_sound is null || Volatile.Read(ref _closing)) return;
            var bytes = new byte[count * 2];
            Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length);
            _sound(bytes);
            // the engine hands over sound as fast as it decodes it, the viewer plays it as it comes: keep to real time (the picture follows the sound)
            if (!_clock.IsRunning) _clock.Start();
            double ahead = (before - _clockBase) * 1000.0 / HelperWire.SoundRate - _clock.Elapsed.TotalMilliseconds - 60;
            // far behind (the engine stalled and caught up): measure from now on from here, so the burst after a stall is not sent unpaced
            if (ahead < -250) { _clock.Restart(); _clockBase = before; ahead = 0; }
            if (ahead > 1) _stop.Wait((int)ahead);
        }

        private void Watch(Action<long, long, int> ended, Action<string> failed, Action<string>? needSite, Action<Uri, GateRefusal>? refused)
        {
            // state 3 is playing; a file that ends on its own is state 6, one that cannot be decoded 7
            while (!_stop.Wait(20))
            {
                // the state is read before the gate's flag: the gate sets the flag before the engine can reach an end or an error because of it
                int state = _engine._api.PlayerState(_player);
                // the video leads to a site that is not allowed: playback stops here, the viewer asks, and nothing was requested from that site
                // the gate refused to go on (a certificate that failed the checks, a move from https down to http): the same, and the person is told plainly
                (Uri Address, GateRefusal Why)? refusal;
                lock (_gate) refusal = _refusal;
                if (refusal is { } turned)
                {
                    _engine._api.PlayerStop(_player);
                    refused?.Invoke(turned.Address, turned.Why);
                    return;
                }
                if (Volatile.Read(ref _blockedAddress) is { } blocked)
                {
                    _engine._api.PlayerStop(_player);
                    needSite?.Invoke(blocked);
                    return;
                }
                if (state is not (StateEnded or StateError)) continue;
                if (state == StateError) { failed("libvlc could not play that file"); return; }
                // an address that led to no picture and no sound (a playlist or manifest, a list of other addresses) ends with a plain message
                // instead of an empty "ended": the engine plays nothing but the one http address it was given
                if (_sites is not null && Interlocked.Read(ref _frames) == 0 && Interlocked.Read(ref _samples) == 0)
                {
                    failed("nothing was played: that address does not lead to a video from an allowed site");
                    return;
                }
                lock (_gate)
                    ended(_frames, _samples, _samples == 0 ? 0 : (int)Math.Round(Math.Sqrt(_sumOfSquares / _samples)));
                return;
            }
        }

        private void Release()
        {
            _engine._api.PlayerRelease(_player);
            _engine._api.MediaRelease(_media);
            Marshal.FreeHGlobal(_picture);
            _sites?.Dispose();
        }

        public void Dispose()
        {
            Volatile.Write(ref _closing, true);   // sound decoded while the engine is stopping is not sent (it would go out unpaced)
            _stop.Set();
            if (Thread.CurrentThread != _watch) _watch.Join();
            _engine._api.PlayerStop(_player);
            Release();
            _stop.Dispose();
            GC.KeepAlive(_lock); GC.KeepAlive(_unlock); GC.KeepAlive(_display); GC.KeepAlive(_play);
        }
    }

    /// <summary>
    /// Plays an http or https address on a surface and sends its sound to <paramref name="sound"/>. Anything else is refused here too. The engine is given
    /// plain http only: an https address goes to it in the gate's marked form and the gate fetches it with the platform's TLS and certificate checks.
    /// With <paramref name="judgeType"/> (an address that named no video file) the gate passes the site's answer to the engine only if its Content-Type says video.
    /// </summary>
    public Session PlayUrl(SharedFrame surface, string address, bool loop, Action<byte[]> sound, Action<long, long, int> ended, Action<string> failed,
        Func<string, bool> allowedSite, Action<string> needSite, Action<Uri, GateRefusal> refused, bool judgeType = false)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || SiteGate.ForEngine(uri) is not { } forEngine)
            throw new InvalidOperationException("only an http or https address can be played");
        // the address's own site is allowed (the viewer asked the person about it before sending it); any other site is the person's to allow
        string own = uri.Host.ToLowerInvariant();
        return new Session(this, surface, forEngine.AbsoluteUri, loop, sound, ended, failed, site => site == own || allowedSite(site), needSite, refused, judgeType);
    }

    public void Dispose()
    {
        _api.Release(_instance);
        NativeLibrary.Free(_library);
    }

    /// <summary>The libvlc functions this helper uses, looked up in the one library it loaded.</summary>
    private sealed class Api
    {
        private delegate IntPtr NewFn(int argc, IntPtr[] argv);
        private delegate void ReleaseFn(IntPtr p);
        private delegate IntPtr MediaNewPathFn(IntPtr instance, IntPtr path);
        private delegate void MediaAddOptionFn(IntPtr media, IntPtr option);
        private delegate IntPtr PlayerNewFn(IntPtr media);
        private delegate int PlayFn(IntPtr player);
        private delegate void StopFn(IntPtr player);
        private delegate int StateFn(IntPtr player);
        private delegate void VideoCallbacksFn(IntPtr player, LockCallback l, UnlockCallback u, DisplayCallback d, IntPtr opaque);
        private delegate void VideoFormatFn(IntPtr player, IntPtr chroma, uint width, uint height, uint pitch);
        private delegate void AudioCallbacksFn(IntPtr player, PlayCallback play, IntPtr pause, IntPtr resume, IntPtr flush, IntPtr drain, IntPtr opaque);
        private delegate void AudioFormatFn(IntPtr player, IntPtr format, uint rate, uint channels);

        private readonly NewFn _new;
        private readonly ReleaseFn _release, _mediaRelease, _playerRelease;
        private readonly MediaNewPathFn _mediaNewLocation;
        private readonly MediaAddOptionFn _mediaAddOption;
        private readonly PlayerNewFn _playerNew;
        private readonly PlayFn _play;
        private readonly StopFn _stop;
        private readonly StateFn _state;
        private readonly VideoCallbacksFn _videoCallbacks;
        private readonly VideoFormatFn _videoFormat;
        private readonly AudioCallbacksFn _audioCallbacks;
        private readonly AudioFormatFn _audioFormat;

        public Api(IntPtr library)
        {
            T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
            _new = Get<NewFn>("libvlc_new");
            _release = Get<ReleaseFn>("libvlc_release");
            _mediaRelease = Get<ReleaseFn>("libvlc_media_release");
            _playerRelease = Get<ReleaseFn>("libvlc_media_player_release");
            _mediaNewLocation = Get<MediaNewPathFn>("libvlc_media_new_location");
            _mediaAddOption = Get<MediaAddOptionFn>("libvlc_media_add_option");
            _playerNew = Get<PlayerNewFn>("libvlc_media_player_new_from_media");
            _play = Get<PlayFn>("libvlc_media_player_play");
            _stop = Get<StopFn>("libvlc_media_player_stop");
            _state = Get<StateFn>("libvlc_media_player_get_state");
            _videoCallbacks = Get<VideoCallbacksFn>("libvlc_video_set_callbacks");
            _videoFormat = Get<VideoFormatFn>("libvlc_video_set_format");
            _audioCallbacks = Get<AudioCallbacksFn>("libvlc_audio_set_callbacks");
            _audioFormat = Get<AudioFormatFn>("libvlc_audio_set_format");
        }

        public IntPtr New(int argc, IntPtr[] argv) => _new(argc, argv);
        public void Release(IntPtr instance) => _release(instance);
        public void MediaRelease(IntPtr media) => _mediaRelease(media);
        public void PlayerRelease(IntPtr player) => _playerRelease(player);
        public IntPtr PlayerNew(IntPtr media) => _playerNew(media);
        public int PlayerPlay(IntPtr player) => _play(player);
        public void PlayerStop(IntPtr player) => _stop(player);
        public int PlayerState(IntPtr player) => _state(player);

        public IntPtr MediaNewLocation(IntPtr instance, string address)
        {
            IntPtr text = Marshal.StringToCoTaskMemUTF8(address);
            try { return _mediaNewLocation(instance, text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

        public void MediaAddOption(IntPtr media, string option)
        {
            IntPtr text = Marshal.StringToCoTaskMemUTF8(option);
            try { _mediaAddOption(media, text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

        public void VideoSetCallbacks(IntPtr player, LockCallback l, UnlockCallback u, DisplayCallback d, IntPtr opaque) => _videoCallbacks(player, l, u, d, opaque);

        public void VideoSetFormat(IntPtr player, string chroma, uint width, uint height, uint pitch)
        {
            IntPtr text = Marshal.StringToCoTaskMemUTF8(chroma);
            try { _videoFormat(player, text, width, height, pitch); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

        public void AudioSetCallbacks(IntPtr player, PlayCallback play, IntPtr pause, IntPtr resume, IntPtr flush, IntPtr drain, IntPtr opaque) =>
            _audioCallbacks(player, play, pause, resume, flush, drain, opaque);

        public void AudioSetFormat(IntPtr player, string format, uint rate, uint channels)
        {
            IntPtr text = Marshal.StringToCoTaskMemUTF8(format);
            try { _audioFormat(player, text, rate, channels); }
            finally { Marshal.FreeCoTaskMem(text); }
        }
    }
}
