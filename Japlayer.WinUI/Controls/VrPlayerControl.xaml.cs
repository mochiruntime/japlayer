#nullable enable
using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using Japlayer.Contracts;
using Japlayer.Data.Models;
using Japlayer.Helpers;
using Japlayer.Rendering;
using Japlayer.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Japlayer.Controls
{
    public sealed partial class VrPlayerControl : UserControl, IVideoPlaybackHost, IDisposable
    {
        private const double SlowSeekIntervalSeconds = 10.0;
        private const double FastSeekIntervalSeconds = 60.0;
        private const double DragDegreesPerPixel = 0.22;
        private const double ZoomDegreesPerWheelDelta = 0.04;
        private const long AutoHideDelayMilliseconds = 2500;
        private static readonly TimeSpan ControlsFadeInDuration = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan ControlsFadeOutDuration = TimeSpan.FromMilliseconds(300);
        private static readonly SolidColorBrush HeadsetInactiveBrush = new(Microsoft.UI.Colors.White);
        private static readonly SolidColorBrush HeadsetActiveBrush = new(Microsoft.UI.ColorHelper.FromArgb(255, 96, 205, 255));

        public static readonly DependencyProperty IsFlat2DProperty =
            DependencyProperty.Register(
                nameof(IsFlat2D),
                typeof(bool),
                typeof(VrPlayerControl),
                new PropertyMetadata(false, OnIsFlat2DChanged));

        private readonly VrPlaybackSession _session = new();
        private readonly DispatcherTimer _positionTimer;
        private readonly DispatcherTimer _autoHideTimer;
        private readonly DispatcherTimer _resizeDebounceTimer;
        private readonly ILogger<VrPlayerControl>? _logger;

        private VrCameraState _camera = VrCameraState.Default;
        private VrFormatSettings _formatSettings = VrFormatSettings.Default;
        private MediaSceneViewModel? _subscribedSceneViewModel;
        private VrPlaybackSettingsViewModel? _vrSettings;
        private bool _isDragging;
        private Point _lastDragPoint;
        private bool _isUserScrubbing;
        private bool _isUpdatingSlider;
        private bool _isUpdatingVolume;
        private bool _isPointerOverControls;
        private bool _isVrSettingsFlyoutOpen;
        private bool _areControlsVisible = true;
        private bool _highlightsDirtyWhileHidden;
        private long _lastPointerActivityTicks = Environment.TickCount64;
        private double _lastPanelWidth;
        private double _lastPanelHeight;
        private int _pendingPixelWidth;
        private int _pendingPixelHeight;
        private double _lastHighlightsCanvasWidth;
        private double _lastHighlightsCanvasHeight;
        private bool _isInitialized;
        private volatile bool _isFlat2D;
        private volatile bool _isPanelLoaded;
        private volatile bool _isDisposed;
        private string? _pendingSourcePath;
        private string? _appliedSourcePath;
        private TimeSpan? _pendingSeekPosition;
        private bool _pendingAutoPlay = true;

        public VrPlayerControl()
        {
            _logger = App.GetService<ILogger<VrPlayerControl>>();
            InitializeComponent();

            _positionTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _positionTimer.Tick += PositionTimer_Tick;

            _autoHideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _autoHideTimer.Tick += AutoHideTimer_Tick;

            _resizeDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _resizeDebounceTimer.Tick += ResizeDebounceTimer_Tick;

            _session.FrameBridge.FrameUpdated += FrameBridge_FrameUpdated;
            _session.Renderer.DeviceLost += Renderer_DeviceLost;

            Loaded += VrPlayerControl_Loaded;
            Unloaded += VrPlayerControl_Unloaded;
            DataContextChanged += VrPlayerControl_DataContextChanged;
        }

        public event EventHandler? FullScreenToggleRequested;
        public event EventHandler? Activated;
        public event EventHandler? HeadsetToggleRequested;

        public VrPlaybackSession Session => _session;
        public MediaPlayer? MediaPlayer => _session.MediaPlayer;
        public FrameworkElement HostElement => this;
        public double NormalSeekResolution => SlowSeekIntervalSeconds;
        public double ModifierSeekResolution => FastSeekIntervalSeconds;

        public bool IsFlat2D
        {
            get => (bool)GetValue(IsFlat2DProperty);
            set => SetValue(IsFlat2DProperty, value);
        }

        public VrPlaybackSettingsViewModel? VrSettings
        {
            get => _vrSettings;
            set
            {
                if (ReferenceEquals(_vrSettings, value))
                {
                    return;
                }

                if (_vrSettings != null)
                {
                    _vrSettings.PropertyChanged -= VrSettings_PropertyChanged;
                }

                _vrSettings = value;

                if (_vrSettings != null)
                {
                    _vrSettings.PropertyChanged += VrSettings_PropertyChanged;
                }

                SyncFromVrSettings();
            }
        }

        private static void OnIsFlat2DChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
        {
            if (dependencyObject is not VrPlayerControl control || args.NewValue is not bool isFlat2D)
            {
                return;
            }

            control._isFlat2D = isFlat2D;
            control.UpdateRecenterButtonVisibility();
            control.RenderCurrentFrame();
        }

        public VrFormatSettings FormatSettings
        {
            get => _formatSettings;
            set
            {
                if (_formatSettings == value)
                {
                    return;
                }

                _formatSettings = value;
                _camera = VrProjectionMath.ClampCamera(_camera, _formatSettings.ProjectionType);
                RenderCurrentFrame();
            }
        }

        public void SetSource(string? filePath, TimeSpan? startPosition = null, bool autoPlay = true)
        {
            _pendingSourcePath = filePath;
            _pendingSeekPosition = startPosition;
            _pendingAutoPlay = autoPlay;

            if (!_isInitialized)
            {
                if (string.IsNullOrWhiteSpace(filePath) || !_isPanelLoaded || _isDisposed)
                {
                    return;
                }

                EnsureInitialized();
                if (!_isInitialized)
                {
                    return;
                }

                AttachSwapChainIfReady();
                _positionTimer.Start();
            }

            ApplyPendingSource();
        }

        public void ClearSource()
        {
            _pendingSourcePath = null;
            _appliedSourcePath = null;
            _pendingSeekPosition = null;
            StatusOverlay.Visibility = Visibility.Collapsed;

            var player = _session.MediaPlayer;
            if (player != null)
            {
                try
                {
                    player.Source = null;
                }
                catch
                {
                }
            }
        }

        public void Recenter()
        {
            _camera = VrCameraState.Default;
            RenderCurrentFrame();
        }

        public void ToggleFullScreen() => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);

        private void VrPlayerControl_Loaded(object sender, RoutedEventArgs e)
        {
            _logger?.LogInformation("VrPlayerControl loaded (headsetActive={HeadsetActive}, initialized={Initialized}, visibility={Visibility}, hasPendingSource={HasPendingSource})", _session.IsHeadsetRenderingActive, _isInitialized, Visibility, !string.IsNullOrWhiteSpace(_pendingSourcePath));
            _isPanelLoaded = true;

            if (_isInitialized || _session.IsInitialized || !string.IsNullOrWhiteSpace(_pendingSourcePath))
            {
                EnsureInitialized();
                AttachSwapChainIfReady(forceRebind: true);
                // Do not reload the source when reparented (e.g. entering/exiting fullscreen).
                if (!string.Equals(_appliedSourcePath, _pendingSourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyPendingSource();
                }

                if (_isInitialized)
                {
                    _positionTimer.Start();
                }
            }

            SyncFromVrSettings();
            UpdateRecenterButtonVisibility();
            UpdateHighlightControlsVisibility();
            RedrawHighlights();
            ShowControlsAndResetHideTimer();
        }

        protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
            new Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer(this);

        private void VrPlayerControl_Unloaded(object sender, RoutedEventArgs e)
        {
            _logger?.LogInformation("VrPlayerControl unloaded (headsetActive={HeadsetActive}, isLoaded={IsLoaded})", _session.IsHeadsetRenderingActive, IsLoaded);
            if (IsLoaded)
            {
                // Ignore stale Unloaded event fired after reparenting (e.g. entering/exiting fullscreen).
                return;
            }

            _isPanelLoaded = false;
            _positionTimer.Stop();
            _autoHideTimer.Stop();
            _resizeDebounceTimer.Stop();
        }

        private void EnsureInitialized()
        {
            if (_isInitialized || _isDisposed)
            {
                return;
            }

            try
            {
                _session.EnsureInitialized();

                var player = _session.MediaPlayer;
                if (player != null)
                {
                    player.MediaOpened += MediaPlayer_MediaOpened;
                    player.MediaFailed += MediaPlayer_MediaFailed;
                    player.PlaybackSession.PlaybackStateChanged += PlaybackSession_PlaybackStateChanged;
                    player.VolumeChanged += MediaPlayer_VolumeChanged;
                    player.IsMutedChanged += MediaPlayer_IsMutedChanged;
                    UpdateVolumeUi(player.Volume, player.IsMuted);
                }

                _isInitialized = true;
                StatusOverlay.Visibility = Visibility.Collapsed;
            }
            catch (Exception exception)
            {
                ShowStatus($"Could not initialize 3D VR renderer: {exception.Message}");
            }
        }

        private void AttachSwapChainIfReady(bool forceRebind = false)
        {
            if (!_isInitialized || _isDisposed || RenderPanel.ActualWidth <= 0 || RenderPanel.ActualHeight <= 0)
            {
                return;
            }

            var scaleX = RenderPanel.CompositionScaleX > 0.01f ? RenderPanel.CompositionScaleX : 1.0f;
            var scaleY = RenderPanel.CompositionScaleY > 0.01f ? RenderPanel.CompositionScaleY : 1.0f;
            var pixelWidth = Math.Max(1, (int)Math.Floor(RenderPanel.ActualWidth * scaleX));
            var pixelHeight = Math.Max(1, (int)Math.Floor(RenderPanel.ActualHeight * scaleY));
            lock (_session.GpuLock)
            {
                _session.Renderer.AttachSwapChainPanel(RenderPanel, pixelWidth, pixelHeight, scaleX, scaleY, forceRebind);
            }
            RenderCurrentFrame();
        }

        private void ApplyPendingSource()
        {
            var player = _session.MediaPlayer;
            if (player == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(_pendingSourcePath))
            {
                player.Source = null;
                _appliedSourcePath = null;
                StatusOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            if (string.Equals(Path.GetExtension(_pendingSourcePath), ".wsdcf", StringComparison.OrdinalIgnoreCase))
            {
                player.Source = null;
                _appliedSourcePath = null;
                ShowStatus("Proprietary .wsdcf container is not supported for in-app playback.");
                return;
            }

            if (!File.Exists(_pendingSourcePath))
            {
                player.Source = null;
                _appliedSourcePath = null;
                ShowStatus("Video file not found.");
                return;
            }

            try
            {
                StatusOverlay.Visibility = Visibility.Collapsed;
                player.AutoPlay = _pendingAutoPlay;
                player.Source = MediaSource.CreateFromUri(new Uri(_pendingSourcePath));
                _appliedSourcePath = _pendingSourcePath;
            }
            catch (Exception exception)
            {
                _appliedSourcePath = null;
                ShowStatus($"Could not open VR video: {exception.Message}");
            }
        }

        private void RenderPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_isInitialized || _isDisposed)
            {
                return;
            }

            var widthChanged = LayoutHelper.HasSignificantChange(ref _lastPanelWidth, e.NewSize.Width);
            var heightChanged = LayoutHelper.HasSignificantChange(ref _lastPanelHeight, e.NewSize.Height);
            if (!widthChanged && !heightChanged)
            {
                return;
            }

            if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
            {
                return;
            }

            var scaleX = RenderPanel.CompositionScaleX > 0.01f ? RenderPanel.CompositionScaleX : 1.0f;
            var scaleY = RenderPanel.CompositionScaleY > 0.01f ? RenderPanel.CompositionScaleY : 1.0f;
            _pendingPixelWidth = Math.Max(1, (int)Math.Floor(e.NewSize.Width * scaleX));
            _pendingPixelHeight = Math.Max(1, (int)Math.Floor(e.NewSize.Height * scaleY));

            // Coalesce swapchain resizes outside the synchronous XAML SizeChanged pass.
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Start();
        }

        private void RenderPanel_CompositionScaleChanged(SwapChainPanel sender, object args)
        {
            if (!_isInitialized || _isDisposed || RenderPanel.ActualWidth <= 0 || RenderPanel.ActualHeight <= 0)
            {
                return;
            }

            var scaleX = RenderPanel.CompositionScaleX > 0.01f ? RenderPanel.CompositionScaleX : 1.0f;
            var scaleY = RenderPanel.CompositionScaleY > 0.01f ? RenderPanel.CompositionScaleY : 1.0f;
            _pendingPixelWidth = Math.Max(1, (int)Math.Floor(RenderPanel.ActualWidth * scaleX));
            _pendingPixelHeight = Math.Max(1, (int)Math.Floor(RenderPanel.ActualHeight * scaleY));

            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Start();
        }

        private void ResizeDebounceTimer_Tick(object? sender, object e)
        {
            _resizeDebounceTimer.Stop();
            if (!_isInitialized || _isDisposed || !_isPanelLoaded || _pendingPixelWidth <= 0 || _pendingPixelHeight <= 0)
            {
                return;
            }

            var scaleX = RenderPanel.CompositionScaleX > 0.01f ? RenderPanel.CompositionScaleX : 1.0f;
            var scaleY = RenderPanel.CompositionScaleY > 0.01f ? RenderPanel.CompositionScaleY : 1.0f;
            lock (_session.GpuLock)
            {
                _session.Renderer.AttachSwapChainPanel(RenderPanel, _pendingPixelWidth, _pendingPixelHeight, scaleX, scaleY);
            }
            RenderCurrentFrame();
        }

        private void FrameBridge_FrameUpdated(object? sender, EventArgs e) => RenderCurrentFrame();

        private void Renderer_DeviceLost(object? sender, EventArgs e)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_isDisposed)
                {
                    return;
                }

                var resumePosition = _session.MediaPlayer?.PlaybackSession.Position;
                var wasPlaying = _session.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                _isInitialized = false;
                _session.Reset();
                EnsureInitialized();
                AttachSwapChainIfReady(forceRebind: true);
                if (!string.IsNullOrWhiteSpace(_pendingSourcePath))
                {
                    _pendingSeekPosition = resumePosition;
                    _pendingAutoPlay = wasPlaying;
                    ApplyPendingSource();
                }
            });
        }

        private void RenderCurrentFrame()
        {
            if (!_isInitialized || _isDisposed || !_isPanelLoaded || _session.IsHeadsetRenderingActive)
            {
                return;
            }

            _session.FrameBridge.ExecuteWithFrameSrv(frameSrv =>
            {
                if (_isDisposed || !_isPanelLoaded || _session.IsHeadsetRenderingActive)
                {
                    return;
                }

                _session.Renderer.RenderToSwapChain(
                    frameSrv,
                    _camera,
                    _formatSettings,
                    isFlat2D: _isFlat2D,
                    frameWidth: _session.FrameBridge.FrameWidth,
                    frameHeight: _session.FrameBridge.FrameHeight);
            });
        }

        private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_pendingSeekPosition.HasValue)
                {
                    try
                    {
                        sender.PlaybackSession.Position = _pendingSeekPosition.Value;
                    }
                    catch
                    {
                    }
                    _pendingSeekPosition = null;
                }

                var duration = sender.PlaybackSession.NaturalDuration.TotalSeconds;
                if (duration > 0)
                {
                    ProgressSlider.Maximum = duration;
                    DurationTextBlock.Text = FormatTime(sender.PlaybackSession.NaturalDuration);
                }

                RedrawHighlights();
            });
        }

        private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                ShowStatus($"Playback failed: {args.ErrorMessage}");
            });
        }

        private void PlaybackSession_PlaybackStateChanged(MediaPlaybackSession sender, object args)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                var isPlaying = sender.PlaybackState == MediaPlaybackState.Playing;
                PlayPauseIcon.Symbol = isPlaying ? Symbol.Pause : Symbol.Play;

                if (isPlaying)
                {
                    NotifyPointerActivity();
                }
                else
                {
                    ShowControlsAndResetHideTimer();
                }
            });
        }

        private void MediaPlayer_VolumeChanged(MediaPlayer sender, object args) =>
            DispatcherQueue?.TryEnqueue(() => UpdateVolumeUi(sender.Volume, sender.IsMuted));

        private void MediaPlayer_IsMutedChanged(MediaPlayer sender, object args) =>
            DispatcherQueue?.TryEnqueue(() => UpdateVolumeUi(sender.Volume, sender.IsMuted));

        private void UpdateVolumeUi(double volume, bool isMuted)
        {
            _isUpdatingVolume = true;
            try
            {
                var sliderValue = Math.Clamp(Math.Round(volume * 100.0), 0.0, 100.0);
                VolumeSlider.Value = isMuted ? 0.0 : sliderValue;
                VolumeIcon.Symbol = isMuted || volume <= 0.001 ? Symbol.Mute : Symbol.Volume;
            }
            finally
            {
                _isUpdatingVolume = false;
            }
        }

        private void PositionTimer_Tick(object? sender, object e)
        {
            var player = _session.MediaPlayer;
            if (player == null || _isUserScrubbing)
            {
                return;
            }

            try
            {
                var session = player.PlaybackSession;
                var duration = session.NaturalDuration;
                var position = session.Position;

                if (duration.TotalSeconds > 0 && Math.Abs(ProgressSlider.Maximum - duration.TotalSeconds) > 0.5)
                {
                    ProgressSlider.Maximum = duration.TotalSeconds;
                    DurationTextBlock.Text = FormatTime(duration);
                }

                _isUpdatingSlider = true;
                ProgressSlider.Value = Math.Clamp(position.TotalSeconds, 0, ProgressSlider.Maximum);
                PositionTextBlock.Text = FormatTime(position);
            }
            catch
            {
            }
            finally
            {
                _isUpdatingSlider = false;
            }
        }

        private void RootGrid_PointerEntered(object sender, PointerRoutedEventArgs e) =>
            NotifyPointerActivity();

        private void RootGrid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverControls = false;
            _lastPointerActivityTicks = Environment.TickCount64 - AutoHideDelayMilliseconds;
            EvaluateAutoHide();
        }

        private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            Activated?.Invoke(this, EventArgs.Empty);
            Focus(FocusState.Programmatic);
            NotifyPointerActivity();

            if (_isFlat2D || IsDescendantOf(e.OriginalSource as DependencyObject, ControlsOverlay))
            {
                return;
            }

            var point = e.GetCurrentPoint(RootGrid);
            if (point.Properties.IsLeftButtonPressed)
            {
                _isDragging = true;
                _lastDragPoint = point.Position;
                RootGrid.CapturePointer(e.Pointer);
                e.Handled = true;
            }
        }

        private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            NotifyPointerActivity();

            if (!_isDragging || _isFlat2D)
            {
                return;
            }

            var currentPoint = e.GetCurrentPoint(RootGrid).Position;
            var deltaX = currentPoint.X - _lastDragPoint.X;
            var deltaY = currentPoint.Y - _lastDragPoint.Y;
            _lastDragPoint = currentPoint;

            var updated = new VrCameraState(
                _camera.YawDegrees - (deltaX * DragDegreesPerPixel),
                _camera.PitchDegrees + (deltaY * DragDegreesPerPixel),
                _camera.HorizontalFovDegrees);

            _camera = VrProjectionMath.ClampCamera(updated, _formatSettings.ProjectionType);
            RenderCurrentFrame();
            e.Handled = true;
        }

        private void RootGrid_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                RootGrid.ReleasePointerCapture(e.Pointer);
            }
        }

        private void RootGrid_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_isFlat2D)
            {
                // Allow the parent ScrollViewer to handle wheel scrolling in 2D mode.
                return;
            }

            var delta = e.GetCurrentPoint(RootGrid).Properties.MouseWheelDelta;
            var updated = new VrCameraState(
                _camera.YawDegrees,
                _camera.PitchDegrees,
                _camera.HorizontalFovDegrees - (delta * ZoomDegreesPerWheelDelta));

            _camera = VrProjectionMath.ClampCamera(updated, _formatSettings.ProjectionType);
            RenderCurrentFrame();
            e.Handled = true;
        }

        private void RootGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (!_isFlat2D && !IsDescendantOf(e.OriginalSource as DependencyObject, ControlsOverlay))
            {
                Recenter();
                e.Handled = true;
            }
        }

        private void ControlsOverlay_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverControls = true;
            ShowControlsAndResetHideTimer();
        }

        private void ControlsOverlay_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            _isPointerOverControls = false;
            NotifyPointerActivity();
        }

        private void ControlsOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            Activated?.Invoke(this, EventArgs.Empty);
            NotifyPointerActivity();
        }

        private void NotifyPointerActivity()
        {
            _lastPointerActivityTicks = Environment.TickCount64;
            if (!_areControlsVisible)
            {
                SetControlsVisible(true);
            }

            if (_isPanelLoaded && !_autoHideTimer.IsEnabled)
            {
                _autoHideTimer.Start();
            }
        }

        private void ShowControlsAndResetHideTimer()
        {
            _lastPointerActivityTicks = Environment.TickCount64;
            SetControlsVisible(true);
            if (_isPanelLoaded && !_autoHideTimer.IsEnabled)
            {
                _autoHideTimer.Start();
            }
        }

        private void AutoHideTimer_Tick(object? sender, object e) => EvaluateAutoHide();

        private void EvaluateAutoHide()
        {
            if (!_isPanelLoaded || _isPointerOverControls || _isUserScrubbing || _isVrSettingsFlyoutOpen)
            {
                return;
            }

            var isPlaying = false;
            try
            {
                isPlaying = _session.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            }
            catch
            {
            }

            if (!isPlaying)
            {
                SetControlsVisible(true);
                _autoHideTimer.Stop();
                return;
            }

            if (Environment.TickCount64 - _lastPointerActivityTicks >= AutoHideDelayMilliseconds)
            {
                SetControlsVisible(false);
                _autoHideTimer.Stop();
            }
        }

        private void SetControlsVisible(bool visible)
        {
            if (_areControlsVisible == visible)
            {
                return;
            }

            _areControlsVisible = visible;
            if (visible && _highlightsDirtyWhileHidden)
            {
                _highlightsDirtyWhileHidden = false;
                RedrawHighlights();
            }

            if (ControlsOverlay.OpacityTransition != null)
            {
                ControlsOverlay.OpacityTransition.Duration = visible ? ControlsFadeInDuration : ControlsFadeOutDuration;
            }
            else
            {
                ControlsOverlay.OpacityTransition = new ScalarTransition
                {
                    Duration = visible ? ControlsFadeInDuration : ControlsFadeOutDuration
                };
            }
            ControlsOverlay.Opacity = visible ? 1.0 : 0.0;
            ControlsOverlay.IsHitTestVisible = visible;
        }

        private void ProgressSlider_PointerPressed(object sender, PointerRoutedEventArgs e) => _isUserScrubbing = true;

        private void ProgressSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_isUserScrubbing)
            {
                return;
            }

            _isUserScrubbing = false;
            SeekTo(TimeSpan.FromSeconds(ProgressSlider.Value));
        }

        private void ProgressSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (_isUpdatingSlider || _isUserScrubbing)
            {
                if (_isUserScrubbing)
                {
                    PositionTextBlock.Text = FormatTime(TimeSpan.FromSeconds(e.NewValue));
                }
                return;
            }

            if (Math.Abs(e.NewValue - e.OldValue) >= 1.0)
            {
                SeekTo(TimeSpan.FromSeconds(e.NewValue));
            }
        }

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            var player = _session.MediaPlayer;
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
        }

        private void MuteButton_Click(object sender, RoutedEventArgs e)
        {
            var player = _session.MediaPlayer;
            if (player == null)
            {
                return;
            }

            player.IsMuted = !player.IsMuted;
            UpdateVolumeUi(player.Volume, player.IsMuted);
        }

        private void VolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (_isUpdatingVolume)
            {
                return;
            }

            var player = _session.MediaPlayer;
            if (player == null)
            {
                return;
            }

            var newVolume = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
            player.Volume = newVolume;
            if (newVolume > 0.0 && player.IsMuted)
            {
                player.IsMuted = false;
            }
            UpdateVolumeUi(newVolume, newVolume <= 0.001 || player.IsMuted);
        }

        private void SlowSeekBackwardButton_Click(object sender, RoutedEventArgs e) => SeekBy(-SlowSeekIntervalSeconds);
        private void SlowSeekForwardButton_Click(object sender, RoutedEventArgs e) => SeekBy(SlowSeekIntervalSeconds);
        private void FastSeekBackwardButton_Click(object sender, RoutedEventArgs e) => SeekBy(-FastSeekIntervalSeconds);
        private void FastSeekForwardButton_Click(object sender, RoutedEventArgs e) => SeekBy(FastSeekIntervalSeconds);
        private void RecenterButton_Click(object sender, RoutedEventArgs e) => Recenter();
        private void FullWindowButton_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();
        private void HeadsetToggleButton_Click(object sender, RoutedEventArgs e) => HeadsetToggleRequested?.Invoke(this, EventArgs.Empty);

        private void VrSettingsFlyout_Opened(object sender, object e)
        {
            _isVrSettingsFlyoutOpen = true;
            UpdateVrSettingsUi();
            ShowControlsAndResetHideTimer();
        }

        private void VrSettingsFlyout_Closed(object sender, object e)
        {
            _isVrSettingsFlyoutOpen = false;
            NotifyPointerActivity();
        }

        private void PlayerMode3dToggle_Click(object sender, RoutedEventArgs e)
        {
            _vrSettings?.SelectedPlayerMode = VideoPlayerMode.VrSpherical;
            UpdateVrSettingsUi();
        }

        private void PlayerMode2dToggle_Click(object sender, RoutedEventArgs e)
        {
            _vrSettings?.SelectedPlayerMode = VideoPlayerMode.Standard2D;
            UpdateVrSettingsUi();
        }

        private void Projection180Toggle_Click(object sender, RoutedEventArgs e) => SetProjection(VrProjectionType.Degrees180);
        private void Projection270Toggle_Click(object sender, RoutedEventArgs e) => SetProjection(VrProjectionType.Degrees270);
        private void Projection360Toggle_Click(object sender, RoutedEventArgs e) => SetProjection(VrProjectionType.Degrees360);
        private void LayoutSbsToggle_Click(object sender, RoutedEventArgs e) => SetLayout(VrStereoLayout.SideBySide);
        private void LayoutTbToggle_Click(object sender, RoutedEventArgs e) => SetLayout(VrStereoLayout.TopBottom);
        private void LayoutMonoToggle_Click(object sender, RoutedEventArgs e) => SetLayout(VrStereoLayout.Mono);
        private void EyeLeftToggle_Click(object sender, RoutedEventArgs e) => SetEye(VrEyeSelection.Left);
        private void EyeRightToggle_Click(object sender, RoutedEventArgs e) => SetEye(VrEyeSelection.Right);

        private void SetProjection(VrProjectionType projectionType)
        {
            _vrSettings?.ProjectionType = projectionType;
            UpdateVrSettingsUi();
        }

        private void SetLayout(VrStereoLayout stereoLayout)
        {
            _vrSettings?.StereoLayout = stereoLayout;
            UpdateVrSettingsUi();
        }

        private void SetEye(VrEyeSelection eyeSelection)
        {
            _vrSettings?.EyeSelection = eyeSelection;
            UpdateVrSettingsUi();
        }

        private void VrSettings_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(VrPlaybackSettingsViewModel.CurrentFormatSettings)
                or nameof(VrPlaybackSettingsViewModel.IsVr)
                or nameof(VrPlaybackSettingsViewModel.IsVrModeActive)
                or nameof(VrPlaybackSettingsViewModel.SelectedPlayerMode)
                or nameof(VrPlaybackSettingsViewModel.IsHeadsetActive)
                or nameof(VrPlaybackSettingsViewModel.FormatSummaryText))
            {
                SyncFromVrSettings();
            }
        }

        private void SyncFromVrSettings()
        {
            if (_vrSettings == null)
            {
                HeadsetToggleButton.Visibility = Visibility.Collapsed;
                VrSettingsButton.Visibility = Visibility.Collapsed;
                return;
            }

            FormatSettings = _vrSettings.CurrentFormatSettings;
            IsFlat2D = !_vrSettings.IsVrModeActive;

            var vrVisibility = _vrSettings.IsVr ? Visibility.Visible : Visibility.Collapsed;
            HeadsetToggleButton.Visibility = vrVisibility;
            VrSettingsButton.Visibility = vrVisibility;

            HeadsetIcon.Fill = _vrSettings.IsHeadsetActive ? HeadsetActiveBrush : HeadsetInactiveBrush;
            ToolTipService.SetToolTip(
                HeadsetToggleButton,
                _vrSettings.IsHeadsetActive ? "Exit VR headset" : "View in VR headset");

            UpdateVrSettingsUi();
        }

        private void UpdateRecenterButtonVisibility() =>
            RecenterButton.Visibility = _isFlat2D ? Visibility.Collapsed : Visibility.Visible;

        private void UpdateVrSettingsUi()
        {
            if (_vrSettings == null)
            {
                return;
            }

            var is3dActive = _vrSettings.SelectedPlayerMode == VideoPlayerMode.VrSpherical;
            PlayerMode3dToggle.IsChecked = is3dActive;
            PlayerMode2dToggle.IsChecked = !is3dActive;

            Projection180Toggle.IsChecked = _vrSettings.ProjectionType == VrProjectionType.Degrees180;
            Projection270Toggle.IsChecked = _vrSettings.ProjectionType == VrProjectionType.Degrees270;
            Projection360Toggle.IsChecked = _vrSettings.ProjectionType == VrProjectionType.Degrees360;

            LayoutSbsToggle.IsChecked = _vrSettings.StereoLayout == VrStereoLayout.SideBySide;
            LayoutTbToggle.IsChecked = _vrSettings.StereoLayout == VrStereoLayout.TopBottom;
            LayoutMonoToggle.IsChecked = _vrSettings.StereoLayout == VrStereoLayout.Mono;

            EyeLeftToggle.IsChecked = _vrSettings.EyeSelection == VrEyeSelection.Left;
            EyeRightToggle.IsChecked = _vrSettings.EyeSelection == VrEyeSelection.Right;

            VrFormatOptionsPanel.IsHitTestVisible = is3dActive;
            VrFormatOptionsPanel.Opacity = is3dActive ? 1.0 : 0.4;

            var isEyeEnabled = is3dActive && _vrSettings.StereoLayout != VrStereoLayout.Mono;
            VrEyeOptionsRow.IsHitTestVisible = isEyeEnabled;
            VrEyeOptionsRow.Opacity = isEyeEnabled ? 1.0 : 0.4;

            VrFlyoutSummaryText.Text = is3dActive ? _vrSettings.FormatSummaryText : "2D Flat";
        }

        private async void SaveHighlightButton_Click(object sender, RoutedEventArgs e)
        {
            var player = _session.MediaPlayer;
            if (player == null || DataContext is not MediaSceneViewModel sceneViewModel)
            {
                return;
            }

            var currentSeconds = (int)Math.Round(player.PlaybackSession.Position.TotalSeconds);
            await sceneViewModel.AddHighlightAsync(currentSeconds);
        }

        private void SkipToPreviousHighlightButton_Click(object sender, RoutedEventArgs e)
        {
            var player = _session.MediaPlayer;
            if (player == null || DataContext is not MediaSceneViewModel sceneViewModel || !sceneViewModel.Highlights.Any())
            {
                return;
            }

            var previousHighlight = MediaPlaybackHelper.GetPreviousHighlightTime(
                player.PlaybackSession.Position.TotalSeconds,
                sceneViewModel.Highlights);
            if (previousHighlight.HasValue)
            {
                SeekTo(TimeSpan.FromSeconds(previousHighlight.Value));
            }
        }

        private void SkipToNextHighlightButton_Click(object sender, RoutedEventArgs e)
        {
            var player = _session.MediaPlayer;
            if (player == null || DataContext is not MediaSceneViewModel sceneViewModel || !sceneViewModel.Highlights.Any())
            {
                return;
            }

            var nextHighlight = MediaPlaybackHelper.GetNextHighlightTime(
                player.PlaybackSession.Position.TotalSeconds,
                sceneViewModel.Highlights);
            if (nextHighlight.HasValue)
            {
                SeekTo(TimeSpan.FromSeconds(nextHighlight.Value));
            }
        }

        private void SeekBy(double deltaSeconds)
        {
            var player = _session.MediaPlayer;
            if (player == null)
            {
                return;
            }

            var targetSeconds = Math.Clamp(
                player.PlaybackSession.Position.TotalSeconds + deltaSeconds,
                0,
                player.PlaybackSession.NaturalDuration.TotalSeconds);
            SeekTo(TimeSpan.FromSeconds(targetSeconds));
        }

        private void SeekTo(TimeSpan position)
        {
            var player = _session.MediaPlayer;
            if (player == null)
            {
                return;
            }

            try
            {
                player.PlaybackSession.Position = position;
            }
            catch
            {
            }
        }

        private void VrPlayerControl_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            if (_subscribedSceneViewModel != null)
            {
                _subscribedSceneViewModel.Highlights.CollectionChanged -= Highlights_CollectionChanged;
                _subscribedSceneViewModel = null;
            }

            if (args.NewValue is MediaSceneViewModel newSceneViewModel)
            {
                _subscribedSceneViewModel = newSceneViewModel;
                newSceneViewModel.Highlights.CollectionChanged += Highlights_CollectionChanged;
            }

            UpdateHighlightControlsVisibility();
            RedrawHighlights();
        }

        private void Highlights_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateHighlightControlsVisibility();
            RedrawHighlights();
        }

        private void UpdateHighlightControlsVisibility()
        {
            var visibility = DataContext is MediaSceneViewModel sceneViewModel && sceneViewModel.HasHighlights
                ? Visibility.Visible
                : Visibility.Collapsed;
            SkipToPreviousHighlightButton.Visibility = visibility;
            SkipToNextHighlightButton.Visibility = visibility;
        }

        private void HighlightsCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var widthChanged = LayoutHelper.HasSignificantChange(ref _lastHighlightsCanvasWidth, Math.Floor(e.NewSize.Width), threshold: 1.0);
            var heightChanged = LayoutHelper.HasSignificantChange(ref _lastHighlightsCanvasHeight, Math.Floor(e.NewSize.Height), threshold: 1.0);
            if (!widthChanged && !heightChanged)
            {
                return;
            }

            if (!_areControlsVisible)
            {
                _highlightsDirtyWhileHidden = true;
                return;
            }

            RedrawHighlights();
        }

        private void RedrawHighlights()
        {
            HighlightsCanvas.Children.Clear();

            var player = _session.MediaPlayer;
            if (player == null || DataContext is not MediaSceneViewModel sceneViewModel || sceneViewModel.Highlights.Count == 0)
            {
                return;
            }

            var duration = player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (duration <= 0 || ProgressSlider.ActualWidth <= 0 || HighlightsCanvas.ActualWidth <= 0)
            {
                return;
            }

            double sliderLeft;
            double sliderCenterY;
            try
            {
                var transform = ProgressSlider.TransformToVisual(HighlightsCanvas);
                var startPoint = transform.TransformPoint(new Point(0, ProgressSlider.ActualHeight / 2));
                sliderLeft = startPoint.X;
                sliderCenterY = startPoint.Y;
            }
            catch
            {
                return;
            }

            var layout = HighlightTimelineHelper.ComputeLayout(
                sceneViewModel.Highlights,
                duration,
                sliderLeft,
                ProgressSlider.ActualWidth,
                HighlightsCanvas.ActualWidth);

            var settingsService = App.GetService<ISettingsService>();
            for (var index = 0; index < sceneViewModel.Highlights.Count; index++)
            {
                var timestampSeconds = sceneViewModel.Highlights[index];
                var tick = new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    Width = 3,
                    Height = 12,
                    Fill = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"],
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(tick, layout.TickXPositions[index] - 1.5);
                Canvas.SetTop(tick, sliderCenterY - 6);
                HighlightsCanvas.Children.Add(tick);

                var closestThumbnail = sceneViewModel.Thumbnails
                    .OrderBy(thumbnail => Math.Abs(thumbnail.Timestamp - timestampSeconds))
                    .FirstOrDefault();

                if (closestThumbnail == null)
                {
                    continue;
                }

                var thumbnailPath = Path.Combine(settingsService.ImagePath, closestThumbnail.Path);
                if (!File.Exists(thumbnailPath))
                {
                    continue;
                }

                var bitmap = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Logical,
                    DecodePixelWidth = (int)HighlightTimelineHelper.ThumbnailWidth,
                    UriSource = new Uri(thumbnailPath)
                };

                var thumbnailButton = new Button
                {
                    Width = HighlightTimelineHelper.ThumbnailWidth,
                    Height = HighlightTimelineHelper.ThumbnailHeight,
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(1.5),
                    BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
                    Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
                    CornerRadius = new CornerRadius(8),
                    Content = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Child = new Image
                        {
                            Source = bitmap,
                            Stretch = Stretch.UniformToFill
                        }
                    }
                };

                var deleteMenuItem = new MenuFlyoutItem
                {
                    Text = "Delete",
                    Icon = new SymbolIcon(Symbol.Delete)
                };
                var timestampToDelete = timestampSeconds;
                deleteMenuItem.Click += async (_, _) =>
                {
                    if (DataContext is MediaSceneViewModel currentScene)
                    {
                        await currentScene.RemoveHighlightAsync(timestampToDelete);
                    }
                };
                var contextMenu = new MenuFlyout();
                contextMenu.Items.Add(deleteMenuItem);
                thumbnailButton.ContextFlyout = contextMenu;

                ToolTipService.SetToolTip(thumbnailButton, FormatTime(TimeSpan.FromSeconds(timestampSeconds)));
                var targetTimestamp = timestampSeconds;
                thumbnailButton.Click += (_, _) => SeekTo(TimeSpan.FromSeconds(targetTimestamp));

                Canvas.SetLeft(thumbnailButton, layout.BubbleLeftPositions[index]);
                Canvas.SetTop(thumbnailButton, sliderCenterY - 75);
                HighlightsCanvas.Children.Add(thumbnailButton);
            }
        }

        private void ShowStatus(string message)
        {
            StatusTextBlock.Text = message;
            StatusOverlay.Visibility = Visibility.Visible;
        }

        private static string FormatTime(TimeSpan time) =>
            time.TotalHours >= 1
                ? $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}"
                : $"{time.Minutes:D2}:{time.Seconds:D2}";

        private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
        {
            var current = element;
            while (current is UIElement)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _isPanelLoaded = false;
            _logger?.LogInformation("VrPlayerControl disposing (initialized={Initialized}).", _isInitialized);

            Loaded -= VrPlayerControl_Loaded;
            Unloaded -= VrPlayerControl_Unloaded;
            DataContextChanged -= VrPlayerControl_DataContextChanged;
            RenderPanel.SizeChanged -= RenderPanel_SizeChanged;
            RenderPanel.CompositionScaleChanged -= RenderPanel_CompositionScaleChanged;
            HighlightsCanvas.SizeChanged -= HighlightsCanvas_SizeChanged;

            _positionTimer.Stop();
            _positionTimer.Tick -= PositionTimer_Tick;
            _autoHideTimer.Stop();
            _autoHideTimer.Tick -= AutoHideTimer_Tick;
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Tick -= ResizeDebounceTimer_Tick;

            if (_vrSettings != null)
            {
                _vrSettings.PropertyChanged -= VrSettings_PropertyChanged;
                _vrSettings = null;
            }

            if (_subscribedSceneViewModel != null)
            {
                _subscribedSceneViewModel.Highlights.CollectionChanged -= Highlights_CollectionChanged;
                _subscribedSceneViewModel = null;
            }

            var player = _session.MediaPlayer;
            if (player != null)
            {
                player.MediaOpened -= MediaPlayer_MediaOpened;
                player.MediaFailed -= MediaPlayer_MediaFailed;
                player.PlaybackSession.PlaybackStateChanged -= PlaybackSession_PlaybackStateChanged;
                player.VolumeChanged -= MediaPlayer_VolumeChanged;
                player.IsMutedChanged -= MediaPlayer_IsMutedChanged;
            }

            _session.FrameBridge.FrameUpdated -= FrameBridge_FrameUpdated;
            _session.Renderer.DeviceLost -= Renderer_DeviceLost;

            _session.Dispose();
        }
    }
}
