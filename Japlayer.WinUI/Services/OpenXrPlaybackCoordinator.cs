#nullable enable
using System;
using System.Linq;
using Japlayer.Data.Models;
using Japlayer.Helpers;
using Japlayer.OpenXr;
using Japlayer.OpenXr.Models;
using Japlayer.Rendering;
using Japlayer.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Windows.Media.Playback;

namespace Japlayer.Services
{
    public sealed class OpenXrPlaybackCoordinator(ILogger<OpenXrPlaybackCoordinator>? logger = null) : IDisposable
    {
        private readonly ILogger<OpenXrPlaybackCoordinator>? _logger = logger;
        private OpenXrNativeSession? _nativeSession;
        private VrPlaybackSession? _vrSession;
        private Func<VrFormatSettings>? _getFormatSettings;
        private Func<MediaSceneViewModel?>? _getActiveScene;
        private DispatcherQueue? _dispatcherQueue;
        private bool _isDisposed;

        public bool IsHeadsetActive => _nativeSession?.IsRunning == true;
        public string? StatusMessage { get; private set; }

        public event EventHandler? HeadsetStateChanged;

        public void StartHeadset(
            VrPlaybackSession vrSession,
            Func<VrFormatSettings> getFormatSettings,
            Func<MediaSceneViewModel?> getActiveScene,
            DispatcherQueue? dispatcherQueue)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (IsHeadsetActive)
            {
                return;
            }

            _vrSession = vrSession;
            _getFormatSettings = getFormatSettings;
            _getActiveScene = getActiveScene;
            _dispatcherQueue = dispatcherQueue;

            var requiredLuid = OpenXrNativeSession.QueryRequiredAdapterLuid();
            vrSession.EnsureInitialized(requiredLuid);

            if (vrSession.Device == null)
            {
                throw new InvalidOperationException("D3D11 device could not be initialized for OpenXR playback.");
            }

            var nativeSession = new OpenXrNativeSession();
            nativeSession.StatusChanged += NativeSession_StatusChanged;
            nativeSession.SessionEnded += NativeSession_SessionEnded;

            try
            {
                vrSession.IsHeadsetRenderingActive = true;
                nativeSession.Start(
                    vrSession.Device,
                    vrSession.GpuLock,
                    RenderEye,
                    HandleCommand);

                _nativeSession = nativeSession;
                _logger?.LogInformation("OpenXR session started: runtime={Runtime}, system={System}", nativeSession.RuntimeName, nativeSession.SystemName);
                StatusMessage = $"Playing in {nativeSession.SystemName ?? "OpenXR Headset"}";
                HeadsetStateChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                vrSession.IsHeadsetRenderingActive = false;
                nativeSession.StatusChanged -= NativeSession_StatusChanged;
                nativeSession.SessionEnded -= NativeSession_SessionEnded;
                nativeSession.Dispose();
                StatusMessage = exception.Message;
                _logger?.LogWarning(exception, "Failed to start OpenXR headset session");
                HeadsetStateChanged?.Invoke(this, EventArgs.Empty);
                throw;
            }
        }

        public void StopHeadset()
        {
            _logger?.LogInformation("OpenXR StopHeadset requested (hasSession={HasSession}).", _nativeSession != null);
            var session = _nativeSession;
            _nativeSession = null;

            _vrSession?.IsHeadsetRenderingActive = false;

            if (session != null)
            {
                session.StatusChanged -= NativeSession_StatusChanged;
                session.SessionEnded -= NativeSession_SessionEnded;
                session.Dispose();
                _logger?.LogInformation("OpenXR session stopped.");
            }

            StatusMessage = null;
            HeadsetStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RequestRecenter() => _nativeSession?.RequestRecenter();

        /// <summary>
        /// Routes a typed OpenXR command to playback or highlight actions.
        /// Public/internal so unit tests can verify command dispatch without hardware.
        /// </summary>
        public void HandleCommand(OpenXrCommand command)
        {
            if (command.Type == OpenXrCommandType.Recenter)
            {
                RequestRecenter();
                return;
            }

            if (command.Type == OpenXrCommandType.Zoom)
            {
                _nativeSession?.AdjustZoom((float)command.Value);
                return;
            }

            if (command.Type == OpenXrCommandType.Exit)
            {
                Dispatch(() => StopHeadset());
                return;
            }

            Dispatch(() => ExecuteMediaCommand(command));
        }

        private void ExecuteMediaCommand(OpenXrCommand command)
        {
            var player = _vrSession?.MediaPlayer;
            var activeScene = _getActiveScene?.Invoke();

            switch (command.Type)
            {
                case OpenXrCommandType.PlayPause:
                    if (player == null)
                    {
                        return;
                    }
                    if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                    {
                        player.Pause();
                    }
                    else
                    {
                        player.Play();
                    }
                    break;

                case OpenXrCommandType.Seek:
                    if (player == null)
                    {
                        return;
                    }
                    var duration = player.PlaybackSession.NaturalDuration.TotalSeconds;
                    if (duration <= 0)
                    {
                        return;
                    }
                    var targetSeconds = Math.Clamp(player.PlaybackSession.Position.TotalSeconds + command.Value, 0, duration);
                    player.PlaybackSession.Position = TimeSpan.FromSeconds(targetSeconds);
                    break;

                case OpenXrCommandType.SaveHighlight:
                    if (player == null || activeScene == null)
                    {
                        return;
                    }
                    var timestamp = (int)Math.Round(player.PlaybackSession.Position.TotalSeconds);
                    _ = activeScene.AddHighlightAsync(timestamp);
                    break;

                case OpenXrCommandType.SkipHighlight:
                    if (player == null || activeScene == null || !activeScene.Highlights.Any())
                    {
                        return;
                    }
                    var nextHighlight = MediaPlaybackHelper.GetNextHighlightTime(
                        player.PlaybackSession.Position.TotalSeconds,
                        activeScene.Highlights);
                    if (nextHighlight.HasValue)
                    {
                        player.PlaybackSession.Position = TimeSpan.FromSeconds(nextHighlight.Value);
                    }
                    break;

                case OpenXrCommandType.PreviousHighlight:
                    if (player == null || activeScene == null || !activeScene.Highlights.Any())
                    {
                        return;
                    }
                    var previousHighlight = MediaPlaybackHelper.GetPreviousHighlightTime(
                        player.PlaybackSession.Position.TotalSeconds,
                        activeScene.Highlights);
                    if (previousHighlight.HasValue)
                    {
                        player.PlaybackSession.Position = TimeSpan.FromSeconds(previousHighlight.Value);
                    }
                    break;
            }
        }

        private void RenderEye(OpenXrEyeView eyeView)
        {
            var vrSession = _vrSession;
            if (vrSession == null)
            {
                return;
            }

            var baseSettings = _getFormatSettings?.Invoke() ?? VrFormatSettings.Default;
            var eyeSettings = baseSettings.StereoLayout == VrStereoLayout.Mono
                ? baseSettings
                : baseSettings with { EyeSelection = eyeView.IsRightEye ? VrEyeSelection.Right : VrEyeSelection.Left };

            vrSession.FrameBridge.ExecuteWithFrameSrv(frameSrv =>
            {
                vrSession.Renderer.RenderToTarget(
                    eyeView.RenderTargetView,
                    eyeView.Width,
                    eyeView.Height,
                    eyeView.ViewRotation,
                    eyeView.TanFovBounds,
                    frameSrv,
                    eyeSettings,
                    eyeView.ConvertSrgbToLinear);
            });
        }

        private void NativeSession_StatusChanged(object? sender, string message)
        {
            _logger?.LogInformation("OpenXR status: {Message}", message);
            Dispatch(() =>
            {
                StatusMessage = message;
                HeadsetStateChanged?.Invoke(this, EventArgs.Empty);
            });
        }

        private void NativeSession_SessionEnded(object? sender, EventArgs e) => Dispatch(StopHeadset);

        private void Dispatch(Action action)
        {
            if (_dispatcherQueue != null)
            {
                _dispatcherQueue.TryEnqueue(() => action());
            }
            else
            {
                action();
            }
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            StopHeadset();
        }
    }
}
