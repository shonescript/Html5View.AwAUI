using AwAUI;
using AwAUI.Media;
using AwAUI.Media.Win32;
using AwAUI.Platform;

namespace Shone.Html5;

public sealed partial class ShoneBrowser
{
    /// <summary>Opt in only for trusted media endpoints whose complete redirect and
    /// streaming policy can be delegated to Media Foundation. Other HTTP assets
    /// use this browser's bounded download and its own redirect policy.</summary>
    public Func<Uri, bool>? UseNativeMediaStreaming
    {
        get => _pages.UseNativeMediaStreaming;
        init => _pages.UseNativeMediaStreaming = value;
    }
}

internal sealed partial class BrowserPageHost
{
    internal Func<Uri, bool>? UseNativeMediaStreaming { get; set; }

    partial void ConfigureMedia(HtmlDocument document)
    {
        if (!OperatingSystem.IsWindows() || Root?.Host is not { } host || host.Dispatcher is not { } dispatcher) return;
        document.SetMediaHandler(session =>
        {
            if (!ReferenceEquals(document, Document) || !Uri.TryCreate(document.Address, session.Source, out var url) ||
                url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0) return null;
            return new BrowserPlayer(session, _http, url, UseNativeMediaStreaming?.Invoke(url) == true,
                host.Window, action => dispatcher.Post(action),
                () => (_viewer.View?.ViewportBounds ?? default, document.Zoom)) { WindowOwner = host.TopLevel };
        }, BrowserPlayer.Supports);
    }

    // Let Media Foundation decode the bytes, but keep fetch policy, redirects,
    // lifetime and byte accounting in the browser host.
    private sealed partial class BrowserPlayer : IHtmlMediaPlayer, IMediaPlayerEvents, IHtmlPictureInPicturePlayer
    {
        private readonly HtmlMediaSession _session;
        private readonly Action<Action> _post;
        private readonly Func<(Rect Bounds, float Zoom)> _viewport;
        private readonly WindowImpl _window;
        private readonly CancellationTokenSource _stop = new();
        private MediaPlayerInstance? _player;
        private NativeViewSlot? _slot;
        private MediaVideoSize _size;
        private Rect _bounds, _clip;
        private bool _ready, _play, _disposed, _muted, _loop, _visible, _controls, _playing;
        private TimeSpan? _lastPresented;
        private double _volume = 1, _rate = 1, _duration;
        private TimeSpan? _seek;

        internal static bool Supports(string type)
        {
            // "maybe" only. Optional codecs depend on the installed Windows extensions.
            var parts = type.ToLowerInvariant().Split(';', StringSplitOptions.TrimEntries);
            if (parts[0] is not ("audio/wav" or "audio/x-wav" or "audio/mpeg" or "audio/mp3" or
                "audio/mp4" or "audio/x-m4a" or "audio/aac" or "audio/flac" or "audio/x-ms-wma" or
                "video/mp4" or "video/x-ms-wmv" or "video/x-msvideo" or "video/quicktime" or
                "video/x-matroska" or "video/3gpp" or "video/webm" or "audio/webm")) return false;
            foreach (var parameter in parts.Skip(1))
            {
                if (!parameter.StartsWith("codecs=", StringComparison.Ordinal)) continue;
                foreach (var codec in parameter[7..].Trim('"').Split(',', StringSplitOptions.TrimEntries))
                {
                    string name = codec.Split('.')[0];
                    if (parts[0].EndsWith("/webm", StringComparison.Ordinal))
                    {
                        if (name != "opus" && !(parts[0] == "video/webm" && name is "vp9" or "vp09" or "av01")) return false;
                    }
                    else if (name is not ("mp4a" or "mp3" or "flac" or "1") &&
                        !(parts[0].StartsWith("video/", StringComparison.Ordinal) &&
                          name is "avc1" or "avc3" or "hvc1" or "hev1" or "vp09" or "av01")) return false;
                }
            }
            return true;
        }

        public BrowserPlayer(HtmlMediaSession session, HttpClient http, Uri url, bool stream, WindowImpl window,
            Action<Action> post, Func<(Rect, float)> viewport)
        {
            (_session, _window, _post, _viewport) = (session, window, post, viewport);
            if (stream) Post(() => Open(MediaSource.FromUri(url)));
            else _ = FetchAsync(http, url, _stop.Token);
        }

        private async Task FetchAsync(HttpClient http, Uri url, CancellationToken ct)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                for (int redirects = 0; redirects <= 5; redirects++)
                {
                    if (url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0) break;
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.TryAddWithoutValidation("User-Agent", HtmlDocument.DefaultUserAgent);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                        timeout.Token).ConfigureAwait(false);
                    if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                    {
                        url = new Uri(url, location);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    string type = response.Content.Headers.ContentType?.MediaType ?? "";
                    if (!Supports(type)) break;
                    const int limit = 32 * 1024 * 1024;
                    if (response.Content.Headers.ContentLength > limit) break;
                    var bytes = await ReadBoundedAsync(response.Content, limit, timeout.Token,
                        fraction => Post(() => _session.Progress(fraction))).ConfigureAwait(false);
                    if (!ct.IsCancellationRequested) Post(() =>
                    {
                        _session.Progress(1);
                        using var input = new MemoryStream(bytes, writable: false);
                        Open(MediaSource.FromStream(input, type));
                    });
                    return;
                }
                throw new InvalidDataException("Unavailable media type, redirect or size.");
            }
            catch (Exception) when (!ct.IsCancellationRequested) { Post(() => _session.Fail()); }
            catch (Exception) when (ct.IsCancellationRequested) { }
        }

        private void Open(MediaSource source)
        {
            if (_disposed) return;
            try
            {
                // Win32 creates the native child synchronously on the owning STA.
                _player = new Win32MediaBackend().CreatePlayerAsync(_session.IsVideo ? MediaKind.Video : MediaKind.Audio,
                    _window, new MediaCreationOptions(), this, _stop.Token).GetAwaiter().GetResult();
                if (!_player.NativeHandle.IsEmpty)
                {
                    var manager = _window.GetFeature<NativeViewHostManager>() ?? throw new NotSupportedException();
                    _slot = manager.Attach(_player.NativeHandle);
                    SetPresentation(_bounds, _clip, _controls);
                }
                _player.Open(source);
            }
            catch (Exception) { _session.Fail(); Dispose(); }
        }

        public void SetPresentation(Rect bounds, Rect visibleBounds, bool controls)
        {
            (_bounds, _clip, _controls) = (bounds, visibleBounds, controls);
            if (_slot == null || _pictureWindow != null) return;
            var (view, zoom) = _viewport();
            Rect Project(Rect r) => new(view.X + r.X * zoom, view.Y + r.Y * zoom, r.Width * zoom, r.Height * zoom);
            if (controls)
                bounds = new Rect(bounds.X, bounds.Y, bounds.Width, Math.Max(0,bounds.Height - 32));
            var clip = Project(visibleBounds.Intersect(bounds)).Intersect(view);
            _visible = !clip.IsEmpty;
            _slot.UpdateLayout(new NativeViewLayout(Project(bounds), clip, default, 0, !clip.IsEmpty, _window.RenderScale));
        }

        public void Play() { _play = true; if (_ready) _player!.Play(); }
        public void Pause() { _play = false; if (_ready) _player!.Pause(); }
        public void Seek(double seconds)
        {
            _seek = TimeSpan.FromSeconds(seconds);
            if (_ready) _player!.Seek(_seek.Value);
        }
        public void SetVolume(double volume, bool muted)
        {
            (_volume, _muted) = (volume, muted);
            if (_ready) { _player!.SetVolume(volume); _player.SetMuted(muted); }
        }
        public void SetPlaybackRate(double rate) { _rate = rate; if (_ready) _player!.SetPlaybackRate(rate); }
        public void SetLooping(bool loop) { _loop = loop; if (_ready) _player!.SetLooping(loop); }
        private void Post(Action callback) => _post(() =>
        {
            if (_disposed) return;
            try { callback(); }
            catch (Exception) { _session.Fail(); Dispose(); }
        });
        public void OnStateChanged(MediaPlaybackState state) => Post(() =>
        {
            if (state == MediaPlaybackState.Playing && _play && !_playing)
            {
                _playing = true;
                _session.Playing();
            }
            if (state is MediaPlaybackState.Paused or MediaPlaybackState.Stopped)
            {
                _playing = false;
                if (!_play) _session.Paused();
            }
            if (state != MediaPlaybackState.Ready || _ready) return;
            _ready = true;
            _session.Metadata(_duration, _size.Width, _size.Height);
            _session.Ready();
            _player!.SetLooping(_loop);
            SetVolume(_volume, _muted);
            if (_rate != 1) SetPlaybackRate(_rate);
            if (_seek.HasValue) _player!.Seek(_seek.Value);
            if (_play) Play();
        });
        public void OnDurationChanged(TimeSpan duration) => Post(() =>
        {
            _duration = duration.TotalSeconds;
            if (_ready) _session.Metadata(_duration, _size.Width, _size.Height);
        });
        public void OnVideoSizeChanged(MediaVideoSize size) => Post(() =>
        {
            _size = size;
            if (_ready) _session.Metadata(_duration, size.Width, size.Height);
        });
        public void OnPositionChanged(TimeSpan position, TimeSpan duration) => Post(() =>
        {
            if (duration > TimeSpan.Zero && duration.TotalSeconds != _duration)
            {
                _duration = duration.TotalSeconds;
                _session.Metadata(_duration, _size.Width, _size.Height);
            }
            // Media Foundation reports clock samples, not decoded frame IDs. Only
            // advance callbacks on a distinct sample with an actual visible surface.
            if (_session.IsVideo && _play && _playing && (_visible || _pictureWindow != null) &&
                _slot != null && _size.Width > 0 && _size.Height > 0 && _lastPresented != position)
            {
                if (_session.VideoPosition(position.TotalSeconds, _size.Width, _size.Height)) _lastPresented = position;
            }
            else _session.Position(position.TotalSeconds);
        });
        public void OnCompleted() => Post(() =>
        {
            _play = _playing = false;
            if (_duration > 0) _session.Position(_duration);
            _session.Ended();
        });
        public void OnError(MediaErrorCode code, string message, Exception? exception = null) => Post(() => _session.Fail());
        public void OnBufferingChanged(bool buffering, double progress) => Post(() =>
        {
            if (double.IsFinite(progress)) _session.Buffering(buffering, Math.Clamp(progress, 0, 1));
        });
        public void OnTracksChanged(IReadOnlyList<MediaTrack> tracks) { }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ClosePictureInPicture();
            _stop.Cancel();
            _slot?.Dispose();
            _player?.Dispose();
            _stop.Dispose();
        }
    }
}
