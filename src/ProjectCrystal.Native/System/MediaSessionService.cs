using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using Windows.Media.Control;

namespace ProjectCrystal.Native.System;

public sealed class MediaSessionService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string _cachedTrackKey = "";
    private byte[]? _cachedThumb;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Media", $"SMTC unavailable: {ex.Message}");
        }
    }

    public async Task<MediaSessionInfo> GetCurrentAsync(bool includeThumbnail = false)
    {
        if (_manager is null)
            return new MediaSessionInfo(false, "", "No Media Playing", "", "", false, false, false, false, null);

        try
        {
            var session = _manager.GetCurrentSession();
            if (session is null)
                return new MediaSessionInfo(false, "", "No Media Playing", "", "", false, false, false, false, null);

            var props = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            var playback = session.GetPlaybackInfo();
            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var controls = playback.Controls;

            string srcApp = session.SourceAppUserModelId ?? "Media";
            string title = string.IsNullOrWhiteSpace(props.Title) ? "Active Media" : props.Title;
            string artist = props.Artist ?? "";
            string album = props.AlbumTitle ?? "";
            string trackKey = $"{srcApp}|{title}|{artist}|{album}";

            byte[]? thumb = null;
            if (includeThumbnail)
            {
                if (string.Equals(_cachedTrackKey, trackKey, StringComparison.Ordinal))
                {
                    thumb = _cachedThumb;
                }
                else
                {
                    if (props.Thumbnail != null)
                    {
                        try
                        {
                            using var stream = await props.Thumbnail.OpenReadAsync().AsTask().ConfigureAwait(false);
                            using var netStream = stream.AsStreamForRead();
                            using var ms = new MemoryStream();
                            await netStream.CopyToAsync(ms).ConfigureAwait(false);
                            thumb = ms.ToArray();
                        }
                        catch { }
                    }
                    _cachedTrackKey = trackKey;
                    _cachedThumb = thumb;
                }
            }
            else if (!string.Equals(_cachedTrackKey, trackKey, StringComparison.Ordinal))
            {
                _cachedTrackKey = trackKey;
                _cachedThumb = null;
            }

            return new MediaSessionInfo(
                HasSession: true,
                SourceApp: srcApp,
                Title: title,
                Artist: artist,
                Album: album,
                IsPlaying: playing,
                CanPlayPause: controls.IsPauseEnabled || controls.IsPlayEnabled,
                CanNext: controls.IsNextEnabled,
                CanPrevious: controls.IsPreviousEnabled,
                ThumbnailPng: thumb);
        }
        catch
        {
            return new MediaSessionInfo(false, "", "No Media Playing", "", "", false, false, false, false, null);
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        try { var s = _manager?.GetCurrentSession(); if (s != null) await s.TryTogglePlayPauseAsync(); } catch { }
    }

    public async Task NextAsync()
    {
        try { var s = _manager?.GetCurrentSession(); if (s != null) await s.TrySkipNextAsync(); } catch { }
    }

    public async Task PreviousAsync()
    {
        try { var s = _manager?.GetCurrentSession(); if (s != null) await s.TrySkipPreviousAsync(); } catch { }
    }
}
