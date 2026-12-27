// SPDX-License-Identifier: GPL-3.0-only
// See WINDOWS-PERMISSION.txt for the limited GPLv3 section 7 permission.
using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;
using Phonograph.Audio;

namespace Phonograph.App
{
    public sealed partial class UiBridge
    {
        private bool _systemMedia;
        private SystemMediaTransportControls _controls;
        private string _mediaPath;
        private string _mediaArtwork;
        private System.Text.Json.Nodes.JsonObject _trackArtwork;

        private string ArtworkFor(string path)
        {
            if (_trackArtwork?[path] is System.Text.Json.Nodes.JsonValue value &&
                value.TryGetValue<string>(out var key) && Guid.TryParseExact(key, "N", out var guid))
                return Path.Combine(_svc.PlaylistCovers, guid.ToString("N") + ".jpg");
            return null;
        }

        private void SetSystemMedia(bool enabled)
        {
            var cfg = _svc.LoadConfig();
            cfg.SystemMedia = _systemMedia = enabled;
            _svc.SaveConfig(cfg);
            UpdateSystemMedia();
        }

        // This is a window-bound Windows transport session. It has no audio renderer.
        // Publish only when the engine really has a stream, never for a saved bookmark.
        private void UpdateSystemMedia()
        {
            var engine = _svc.Engine;
            var state = engine.State;
            var path = engine.CurrentPath;
            if (!_systemMedia || path == null || state == PlayerState.Stopped)
            {
                ReleaseSystemMedia();
                return;
            }
            try
            {
                if (_controls == null)
                {
                    var hwnd = new WindowInteropHelper(Window.GetWindow(_web)).Handle;
                    _controls = Phonograph.WindowsMedia.WindowControls.GetForWindow(hwnd);
                    _controls.ButtonPressed += MediaButton;
                    _controls.PlaybackPositionChangeRequested += MediaSeek;
                    _controls.IsPlayEnabled = _controls.IsPauseEnabled = true;
                    _controls.IsPreviousEnabled = _controls.IsNextEnabled = true;
                    _controls.IsStopEnabled = true;
                    _controls.IsEnabled = true;
                    StartupLog.Write("Windows 媒体控制已连接");
                }
                var artwork = ArtworkFor(path);
                if (_mediaPath != path || _mediaArtwork != artwork)
                {
                    _mediaPath = path;
                    _mediaArtwork = artwork;
                    var track = _svc.Queue.Current;
                    if (track?.Path != path) track = _svc.Library.Tracks.Find(t => t.Path == path);
                    var display = _controls.DisplayUpdater;
                    display.ClearAll();
                    display.Type = MediaPlaybackType.Music;
                    display.MusicProperties.Title = track?.DisplayTitle ?? Path.GetFileNameWithoutExtension(path);
                    display.MusicProperties.Artist = track == null ? "" : ArtistText(track);
                    display.MusicProperties.AlbumTitle = track == null ? "" : AlbumName(track);
                    display.Update();
                    var image = File.Exists(artwork) ? artwork : track?.CoverPath;
                    if (!string.IsNullOrEmpty(image)) SetMediaImage(_controls, path, image);
                }
                _controls.PlaybackStatus = state == PlayerState.Playing
                    ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
                var end = engine.Duration;
                if (end > TimeSpan.Zero)
                {
                    _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties {
                        StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero,
                        MaxSeekTime = end, EndTime = end,
                        Position = TimeSpan.FromTicks(Math.Clamp(engine.Position.Ticks, 0, end.Ticks))
                    });
                }
            }
            catch (Exception ex)
            {
                ReleaseSystemMedia();
                _systemMedia = false;
                StartupLog.Write("Windows 媒体控制不可用 " + ex.Message);
                Post("notice", new System.Text.Json.Nodes.JsonObject { ["text"] = "Windows 媒体控制暂不可用，仍可在播放器内操作" });
            }
        }

        private async void SetMediaImage(SystemMediaTransportControls controls, string path, string image)
        {
            var artwork = _mediaArtwork;
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(image);
                if (_controls != controls || _mediaPath != path || _mediaArtwork != artwork) return;
                controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
                controls.DisplayUpdater.Update();
            }
            catch (Exception ex) { StartupLog.Write("系统媒体封面不可用 " + ex.Message); }
        }

        private void MediaButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            var button = args.Button;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || sender != _controls) return;
                var engine = _svc.Engine;
                switch (button)
                {
                    case SystemMediaTransportControlsButton.Play:
                        if (engine.State == PlayerState.Paused) engine.Play();
                        break;
                    case SystemMediaTransportControlsButton.Pause:
                        if (engine.State == PlayerState.Playing) engine.Pause();
                        break;
                    case SystemMediaTransportControlsButton.Previous: HandleStep(-1); break;
                    case SystemMediaTransportControlsButton.Next: HandleStep(1); break;
                    case SystemMediaTransportControlsButton.Stop: engine.Stop(); break;
                }
            }));
        }

        private void MediaSeek(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
        {
            var position = args.RequestedPlaybackPosition;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed && sender == _controls) _svc.Engine.Seek(position);
            }));
        }

        private void ReleaseSystemMedia()
        {
            var controls = _controls;
            _controls = null;
            _mediaPath = null;
            _mediaArtwork = null;
            if (controls == null) return;
            try
            {
                controls.ButtonPressed -= MediaButton;
                controls.PlaybackPositionChangeRequested -= MediaSeek;
                controls.PlaybackStatus = MediaPlaybackStatus.Closed;
                controls.DisplayUpdater.ClearAll();
                controls.DisplayUpdater.Update();
                controls.IsEnabled = false;
            }
            catch (Exception ex) { StartupLog.Write("关闭媒体控制失败 " + ex.Message); }
        }
    }
}
