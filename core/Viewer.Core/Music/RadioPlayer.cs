// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Text;
using Viewer.Core.Media.Helper;

namespace Viewer.Core.Music;

/// <summary>Where a <see cref="RadioPlayer"/> is.</summary>
public enum RadioState { Idle, Connecting, Playing, Failed, NeedsAnswer }

/// <summary>Music that was not opened, or was stopped, because its address leads to the person's own network: the host of that address, and whether it was already playing.</summary>
public sealed record MusicRefusal(string Host, bool Stopped);

/// <summary>Music that was stopped because its stream is broken or passes a limit of <see cref="AudioLimits"/>, or is in a format the player
/// cannot play (<paramref name="Format"/>): the host of its address, and what was wrong (for the log, not for the person).</summary>
public sealed record MusicFault(string Host, string Why, bool Format = false);

/// <summary>
/// Plays one internet radio stream at a time into a <see cref="PcmQueue"/>. <see cref="Play"/> takes an http or https address: a station's own
/// address (even a bare server address), a redirect, or a .pls or .m3u playlist that names the stream. The stream is read and decoded on a
/// background thread of its own, never the caller's; <see cref="Play"/> with another address moves to it at once, and <see cref="Stop"/> closes the
/// connection and ends the thread. A stream that drops is reconnected a few times before the player gives up (<see cref="RadioState.Failed"/>).
/// Reading starts only when the address is passed to <see cref="Play"/>; nothing is opened by merely having the class.
/// </summary>
public sealed class RadioPlayer : IDisposable
{
    private const int MaxPlaylistDepth = 3;
    private const int MaxFailures = 4;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FirstBytesTimeout = TimeSpan.FromSeconds(15);
    /// <summary>Seconds of audio a connection must have given before a drop starts the count of failures again.</summary>
    private const int GoodSeconds = 5;

    private readonly object _gate = new();

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolver;
    private readonly Func<IPAddress, bool> _isLocal;
    private bool _allowLocal;
    private MusicRefusal? _refusal;
    // the host on the person's own network that the last connection went to; null when it went to a public address (also after a redirect or a
    // playlist that started at home)
    private string? _fromLocal;

    public RadioPlayer() : this(null, null) { }

    /// <param name="resolver">How a host name is turned into addresses (default: the system's lookup); a test puts its own here.</param>
    /// <param name="isLocal">Which addresses count as the person's own network (default: <see cref="LocalAddresses.IsLocal"/>); a test that has only loopback addresses to serve from puts its own here.</param>
    internal RadioPlayer(Func<string, CancellationToken, Task<IPAddress[]>>? resolver, Func<IPAddress, bool>? isLocal = null)
    {
        _resolver = resolver ?? ((name, token) => Dns.GetHostAddressesAsync(name, token));
        _isLocal = isLocal ?? LocalAddresses.IsLocal;
    }

    /// <summary>Whether a stream may come from an address on the person's own network (the Preferences switch "Allow media from my own network"; off until set).
    /// Turning it off stops a stream that comes from such an address, at once: its connection is closed and what was decoded is dropped.</summary>
    public bool AllowLocal
    {
        get { lock (_gate) return _allowLocal; }
        set
        {
            lock (_gate)
            {
                _allowLocal = value;
                if (value || _fromLocal is not { } host)
                    return;
                _cts?.Cancel();
                _cts = null;
                _generation++;
                _fromLocal = null;
                _fault = null;
                _state = RadioState.Failed;
                _refusal = new MusicRefusal(host, Stopped: true);
                _error = "the stream comes from the person's own network: " + host;
            }
            Output.Clear();
        }
    }

    /// <summary>Why the player is in the failed state, when that is because the stream's address leads to the person's own network; null otherwise.</summary>
    public MusicRefusal? Refusal { get { lock (_gate) return _refusal; } }

    /// <summary>Called before every connection: refuses one to the person's own network while that is not allowed.</summary>
    private void Admit(int generation, string host, bool local)
    {
        lock (_gate)
        {
            if (generation != _generation)
                throw new OperationCanceledException();
            if (local && !_allowLocal)
                throw new LocalAddressRefusedException(host);
            _fromLocal = local ? host : null;
        }
    }
    private MusicFault? _fault;
    // decoding threads given up on while still inside a decoder
    private int _stuck;
    private CancellationTokenSource? _cts;
    private int _generation;
    private RadioState _state;
    private Uri? _current, _resolved;
    private AudioFormat _format;
    private string? _error;

    /// <summary>The decoded sound: stereo frames at the stream's sample rate.</summary>
    public PcmQueue Output { get; } = new();

    public RadioState State { get { lock (_gate) return _state; } }

    /// <summary>The address last passed to <see cref="Play"/>, until <see cref="Stop"/>.</summary>
    public Uri? Current { get { lock (_gate) return _current; } }

    /// <summary>The stream's own address once playlists and redirects were followed.</summary>
    public Uri? Resolved { get { lock (_gate) return _resolved; } }

    public AudioFormat Format { get { lock (_gate) return _format; } }

    /// <summary>Why the player is in the failed state.</summary>
    public string? Error { get { lock (_gate) return _error; } }

    /// <summary>Why the player is in the failed state, when that is because the stream is broken, passes a limit or is in a format the player
    /// cannot play; null otherwise.</summary>
    public MusicFault? Fault { get { lock (_gate) return _fault; } }

    /// <summary>How long one decoding step may take (<see cref="AudioLimits.StepTime"/>; a test sets a shorter one).</summary>
    internal TimeSpan StepLimit { get; set; } = AudioLimits.StepTime;

    /// <summary>How the decoder of a stream is made; a test puts a decoder of its own here.</summary>
    internal Func<AudioFormat, Stream, IPcmReader> OpenReader { get; set; } = AudioReaders.Open;

    /// <summary>A site the stream led to that it may not open without an answer; null otherwise.</summary>
    public string? SiteNeeded { get { lock (_gate) return _siteNeeded; } }

    private string? _siteNeeded;

    /// <summary>Starts the stream at <paramref name="url"/>, ending the one that plays. A redirect or a playlist entry that leads to another
    /// site is opened only when <paramref name="mayOpen"/> (called on the player's thread) says that site may be; without it, never.</summary>
    public void Play(Uri url, Func<string, bool>? mayOpen = null)
    {
        if (!RadioUrl.TryParse(url.ToString(), out url))
            throw new ArgumentException("only http and https addresses are played", nameof(url));
        CancellationTokenSource cts;
        int generation;
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = cts = new CancellationTokenSource();
            generation = ++_generation;
            _state = RadioState.Connecting;
            _current = url;
            _resolved = null;
            _format = AudioFormat.Unknown;
            _error = null;
            _siteNeeded = null;
            _refusal = null;
            _fault = null;
            _fromLocal = null;
        }
        Output.Clear();
        _ = Task.Factory.StartNew(() => Run(url, mayOpen, cts.Token, generation), cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Ends the stream and closes its connection.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = null;
            _generation++;
            _state = RadioState.Idle;
            _current = _resolved = null;
            _format = AudioFormat.Unknown;
            _error = null;
            _siteNeeded = null;
            _refusal = null;
            _fault = null;
            _fromLocal = null;
        }
        Output.Clear();
    }

    public void Dispose() => Stop();

    private void Set(int generation, Action change)
    {
        lock (_gate)
            if (generation == _generation)
                change();
    }

    private async Task Run(Uri start, Func<string, bool>? mayOpen, CancellationToken ct, int generation)
    {
        int failures = 0;
        string why = "";
        bool decoderFailed = false;   // the last try ended in the decoder's own exception (on a stream that had ended)
        void Break(string what, bool format = false) => Set(generation, () => { _state = RadioState.Failed; _error = what; _fault = new MusicFault(start.Host, what, format); });
        while (!ct.IsCancellationRequested)
        {
            long before = Output.TotalFrames;
            try
            {
                await ReadStream(start, mayOpen, ct, generation);
                why = "the stream ended";
                decoderFailed = false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (LocalAddressRefusedException e)
            {
                // no retry: nothing but the person's switch can change the answer
                Set(generation, () => { _state = RadioState.Failed; _error = e.Message; _refusal = e.Refusal; });
                return;
            }
            catch (SiteNotAllowedException e)
            {
                Set(generation, () => { _state = RadioState.NeedsAnswer; _siteNeeded = e.Site; });
                return;
            }
            catch (StreamUnplayable e)
            {
                if (!ct.IsCancellationRequested)
                    Break(e.Message, format: true);
                return;
            }
            catch (StreamBroken e)
            {
                if (!ct.IsCancellationRequested)
                    Break(e.Message);
                return;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                decoderFailed = e is DecoderFailed;
                if (ct.IsCancellationRequested)
                    return;
                why = e is StreamRefused ? e.Message : e.Message.Length > 0 ? e.Message : e.GetType().Name;
                if (e is StreamRefused)
                {
                    Set(generation, () => { _state = RadioState.Failed; _error = why; });
                    return;
                }
            }
            if (ct.IsCancellationRequested)
                return;
            failures = Output.TotalFrames - before >= (long)Math.Max(1, Output.SampleRate) * GoodSeconds ? 1 : failures + 1;   // a stream that played for a while and dropped starts the count again
            if (failures > MaxFailures)
            {
                if (decoderFailed)
                    Break(why);
                else
                    Set(generation, () => { _state = RadioState.Failed; _error = why; });
                return;
            }
            Set(generation, () => _state = RadioState.Connecting);
            try { await Task.Delay(RetryDelay, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>The server answered, but not with a stream this player can read: no point in trying again.</summary>
    private sealed class StreamRefused(string message) : Exception(message);

    /// <summary>The server sent sound in a format the player cannot play: the person is told, and it is not tried again by itself.</summary>
    private sealed class StreamUnplayable(string what) : Exception(what);

    /// <summary>The decoder threw on a stream that had ended or dropped: tried again like any drop.</summary>
    private sealed class DecoderFailed(Exception cause) : Exception("the decoder failed: " + cause.GetType().Name, cause);

    private async Task ReadStream(Uri start, Func<string, bool>? mayOpen, CancellationToken ct, int generation)
    {
        string own = RadioUrl.Site(start);
        bool May(Uri next) => RadioUrl.Site(next) is var site && (site == own || mayOpen?.Invoke(site) == true);
        var target = start;
        bool triedSemicolon = false;
        for (int depth = 0; ; )
        {
            var net = new RadioNet(_resolver, _isLocal, (host, local) => Admit(generation, host, local));
            net.Check(target);   // an address that says it is on the person's own network is refused, not asked about
            if (!May(target))
                throw new SiteNotAllowedException(RadioUrl.Site(target));   // before anything is looked up or connected to
            using var response = await RadioHttp.GetAsync(target, May, net, ct);
            using var closer = ct.Register(response.Dispose);   // a stop closes the connection, which ends a read that is waiting
            if (response.Status >= 500)
                throw new IOException($"the server answered {response.Status}");   // busy or down: worth trying again
            if (response.Status != 200)
                throw new StreamRefused($"the server answered {response.Status}");
            using var firstBytes = CancellationTokenSource.CreateLinkedTokenSource(ct);
            firstBytes.CancelAfter(FirstBytesTimeout);
            var head = await ReadHead(response.Body, firstBytes.Token);
            string type = response.Header("content-type").ToLowerInvariant();
            // asked first: the data of a format the player cannot play may hold bytes that look like an MP3 or AAC frame header
            if (FormatSniffer.Unplayable(head) is { } unplayable)
                throw new StreamUnplayable(unplayable);
            var format = FormatSniffer.Detect(head);
            if (format == AudioFormat.Unknown)
            {
                string text = Encoding.UTF8.GetString(head);
                bool playlist = text.TrimStart().StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase) || text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase)
                    || type.Contains("mpegurl") || type.Contains("scpls") || type.Contains("x-pls")
                    || response.Uri.AbsolutePath.EndsWith(".pls", StringComparison.OrdinalIgnoreCase) || response.Uri.AbsolutePath.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase);
                if (playlist)
                {
                    if (text.Contains("#EXT-X-", StringComparison.Ordinal))
                        throw new StreamUnplayable("an HLS stream");
                    if (++depth > MaxPlaylistDepth)
                        throw new StreamRefused("the playlists lead to more playlists");
                    using var whole = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    whole.CancelAfter(FirstBytesTimeout);
                    var rest = await ReadRest(response.Body, head, whole.Token);
                    var entries = PlaylistParser.Parse(Encoding.UTF8.GetString(rest), response.Uri);
                    if (entries.Count == 0)
                        throw new StreamRefused("the playlist names no http or https stream");
                    target = entries[0];
                    continue;
                }
                // a bare Shoutcast address answers a page to a browser; the stream is at /;
                if (type.Contains("text/html") && !triedSemicolon && (response.Uri.AbsolutePath is "" or "/") && response.Uri.Query.Length == 0)
                {
                    triedSemicolon = true;
                    target = new UriBuilder(response.Uri) { Path = "/;" }.Uri;
                    continue;
                }
                if (FormatSniffer.UnplayableType(type))
                    throw new StreamUnplayable("a stream sent as " + type);
                throw new StreamRefused("the address is not an audio stream");
            }
            Set(generation, () => { _resolved = response.Uri; _format = format; });
            using var input = new PrefixedStream(head, response.Body);
            await DecodeGuarded(format, input, ct, generation);
            return;
        }
    }

    /// <summary>Decodes on a thread of its own and watches it: a step past <see cref="StepLimit"/> is given up (its connection is closed by the
    /// caller, and the thread ends at its next read; a decoder that never reads again stays at the lowest priority).</summary>
    private async Task DecodeGuarded(AudioFormat format, Stream input, CancellationToken ct, int generation)
    {
        if (Volatile.Read(ref _stuck) >= AudioLimits.StuckDecoders)
            throw new StreamBroken("earlier streams left the decoder stuck");
        var guard = new GuardedStream(input, format);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int givenUp = 0;
        var thread = new Thread(() =>
        {
            Exception? failed = null;
            try
            {
                guard.BeginStep();
                using var reader = OpenReader(format, guard);
                guard.EndStep(0);
                Decode(reader, guard, ct, generation);
            }
            catch (Exception e) { failed = e; }   // every exception, running out of memory included: nothing may end the program from here
            if (Interlocked.Exchange(ref givenUp, 2) == 1)
                Interlocked.Decrement(ref _stuck);
            if (failed is null)
                done.TrySetResult();
            else if (ct.IsCancellationRequested)
                done.TrySetCanceled();
            else if (guard.Breach is { } breach)
                done.TrySetException(new StreamBroken(breach));
            else if (failed is StreamBroken)
                done.TrySetException(failed);
            else if (failed is IOException or System.Net.Sockets.SocketException)
                done.TrySetException(failed);   // the connection, not the decoder
            else if (guard.Ended)
                done.TrySetException(new DecoderFailed(failed));
            else
                done.TrySetException(new StreamBroken("the decoder failed: " + failed.GetType().Name));
        }) { IsBackground = true, Name = "parcel_music_decode" };
        thread.Start();
        var every = TimeSpan.FromMilliseconds(100);
        while (!done.Task.IsCompleted)
        {
            await Task.WhenAny(done.Task, Task.Delay(every, ct));
            bool late = guard.StepElapsed > StepLimit;
            if (done.Task.IsCompleted || !late && !ct.IsCancellationRequested)
                continue;
            if (!late)
            {
                await Task.WhenAny(done.Task, Task.Delay(every));   // a stop: the closed connection ends the read
                if (done.Task.IsCompleted)
                    break;
            }
            guard.Abandon();
            if (Interlocked.CompareExchange(ref givenUp, 1, 0) == 0)
            {
                Interlocked.Increment(ref _stuck);
                try { thread.Priority = ThreadPriority.Lowest; } catch (ThreadStateException) { }
            }
            ct.ThrowIfCancellationRequested();
            throw new StreamBroken("a decoding step took too long");
        }
        await done.Task;
    }

    private void Decode(IPcmReader reader, GuardedStream guard, CancellationToken ct, int generation)
    {
        // read once, before the first samples: a decoder may have no answer once its stream has ended (NLayer throws)
        int channels = Channels(reader), rate = reader.SampleRate;
        var samples = new float[2048 * channels];
        var stereo = new float[2048 * 2];
        while (!ct.IsCancellationRequested)
        {
            guard.BeginStep();
            int n = reader.Read(samples, samples.Length);
            guard.EndStep(n);
            if (n <= 0)
                return;
            int frames = Math.Min(n, samples.Length) / channels;
            for (int i = 0; i < frames; i++)
            {
                stereo[i * 2] = samples[i * channels];
                stereo[i * 2 + 1] = channels > 1 ? samples[i * channels + 1] : samples[i * channels];
            }
            if (!Output.Write(stereo, frames, rate, ct))
                return;
            Set(generation, () => _state = RadioState.Playing);
        }
    }

    /// <summary>The stream's channel count, once it and the sample rate are ones a station can send.</summary>
    private static int Channels(IPcmReader reader)
    {
        int channels = reader.Channels, rate = reader.SampleRate;
        if (channels is < 1 or > AudioLimits.Channels || rate is < AudioLimits.LowestRate or > AudioLimits.HighestRate)
            throw new StreamBroken($"a sound format no station sends: {channels} channels at {rate} Hz");
        return channels;
    }

    /// <summary>The first bytes of the body: enough to tell the format (or to see that it is a page or a playlist).</summary>
    private static async Task<byte[]> ReadHead(Stream body, CancellationToken ct)
    {
        var buffer = new byte[4096];
        int have = 0;
        while (have < 2048)
        {
            int n = await body.ReadAsync(buffer.AsMemory(have, buffer.Length - have), ct);
            if (n == 0)
                break;
            have += n;
            // a playlist or page is short and the server closes after it: do not wait for more than has come
            if (have >= 64 && FormatSniffer.Detect(buffer.AsSpan(0, have)) != AudioFormat.Unknown)
                break;
        }
        if (have == 0)
            throw new IOException("the stream sent nothing");
        return buffer.AsSpan(0, have).ToArray();
    }

    private static async Task<byte[]> ReadRest(Stream body, byte[] head, CancellationToken ct)
    {
        using var all = new MemoryStream();
        all.Write(head);
        var buffer = new byte[4096];
        while (true)
        {
            if (all.Length > AudioLimits.PlaylistBytes)
                throw new StreamBroken("the playlist is too long");
            int n = await body.ReadAsync(buffer, ct);
            if (n == 0)
                break;
            all.Write(buffer, 0, n);
        }
        return all.ToArray();
    }
}
