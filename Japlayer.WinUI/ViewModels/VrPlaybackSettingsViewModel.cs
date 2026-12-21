#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Japlayer.Contracts;
using Japlayer.Data.Contracts;
using Japlayer.Data.Helpers;
using Japlayer.Data.Models;
using Japlayer.Services;

namespace Japlayer.ViewModels
{
    public partial class VrPlaybackSettingsViewModel(
        IMediaSceneProvider sceneProvider,
        IVrFormatDetector formatDetector,
        IDatabaseChangeMonitor? databaseChangeMonitor = null,
        OpenXr.Contracts.IOpenXrRuntimeDetector? openXrRuntimeDetector = null) : ObservableObject
    {
        private readonly IMediaSceneProvider _sceneProvider = sceneProvider;
        private readonly IVrFormatDetector _formatDetector = formatDetector;
        private readonly IDatabaseChangeMonitor? _databaseChangeMonitor = databaseChangeMonitor;
        private readonly OpenXr.Contracts.IOpenXrRuntimeDetector? _openXrRuntimeDetector = openXrRuntimeDetector;

        private string? _activeMediaId;
        private int? _activeSceneNumber;
        private MediaSceneSourceItem? _activeSource;
        private bool _isApplyingFormat;
        private int _loadGeneration;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsVrModeActive))]
        [NotifyPropertyChangedFor(nameof(IsStandard2DModeActive))]
        [NotifyPropertyChangedFor(nameof(PlayerModeDisplayText))]
        public partial bool IsVr { get; set; }

        /// <summary>
        /// Transient UI selection (never persisted). Always resets to VrSpherical for VR items.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsVrModeActive))]
        [NotifyPropertyChangedFor(nameof(IsStandard2DModeActive))]
        [NotifyPropertyChangedFor(nameof(PlayerModeDisplayText))]
        public partial VideoPlayerMode SelectedPlayerMode { get; set; } = VideoPlayerMode.Standard2D;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentFormatSettings))]
        [NotifyPropertyChangedFor(nameof(FormatSummaryText))]
        public partial VrProjectionType ProjectionType { get; set; } = VrProjectionType.Degrees180;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentFormatSettings))]
        [NotifyPropertyChangedFor(nameof(FormatSummaryText))]
        public partial VrStereoLayout StereoLayout { get; set; } = VrStereoLayout.SideBySide;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentFormatSettings))]
        [NotifyPropertyChangedFor(nameof(FormatSummaryText))]
        public partial VrEyeSelection EyeSelection { get; set; } = VrEyeSelection.Left;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HeadsetButtonText))]
        public partial bool IsHeadsetActive { get; set; }

        [ObservableProperty]
        public partial string? HeadsetStatusMessage { get; set; }

        public bool CanUseHeadset => _openXrRuntimeDetector?.DetectRuntime().IsAvailable ?? false;

        public string HeadsetButtonText => IsHeadsetActive ? "Exit Headset" : "Play in Headset";

        public bool IsVrModeActive => IsVr && SelectedPlayerMode == VideoPlayerMode.VrSpherical;
        public bool IsStandard2DModeActive => !IsVrModeActive;

        public string PlayerModeDisplayText => SelectedPlayerMode == VideoPlayerMode.VrSpherical
            ? "3D Spherical"
            : "2D Standard";

        public VrFormatSettings CurrentFormatSettings => new(ProjectionType, StereoLayout, EyeSelection);

        public string FormatSummaryText
        {
            get
            {
                var projectionLabel = ProjectionType switch
                {
                    VrProjectionType.Degrees180 => "180°",
                    VrProjectionType.Degrees270 => "270°",
                    VrProjectionType.Degrees360 => "360°",
                    _ => "180°"
                };

                var layoutLabel = StereoLayout switch
                {
                    VrStereoLayout.SideBySide => "SBS",
                    VrStereoLayout.TopBottom => "TB",
                    VrStereoLayout.Mono => "Mono",
                    _ => "SBS"
                };

                return StereoLayout == VrStereoLayout.Mono
                    ? $"{projectionLabel} {layoutLabel}"
                    : $"{projectionLabel} {layoutLabel} ({(EyeSelection == VrEyeSelection.Right ? "R" : "L")})";
            }
        }

        public void UpdateFromTags(IEnumerable<string>? userTags)
        {
            var wasVr = IsVr;
            var isNowVr = VrTagMatcher.IsVrTagged(userTags);
            IsVr = isNowVr;

            if (!isNowVr)
            {
                SelectedPlayerMode = VideoPlayerMode.Standard2D;
            }
            else if (!wasVr)
            {
                SelectedPlayerMode = VideoPlayerMode.VrSpherical;
            }
        }

        public async Task LoadForSourceAsync(string? mediaId, int? sceneNumber, MediaSceneSourceItem? source)
        {
            _activeMediaId = mediaId;
            _activeSceneNumber = sceneNumber;
            _activeSource = source;

            var generation = ++_loadGeneration;
            if (source == null)
            {
                ApplyFormatWithoutPersistence(VrFormatSettings.Default);
                return;
            }

            if (source.HasSavedVrSettings)
            {
                ApplyFormatWithoutPersistence(new VrFormatSettings(
                    source.VrProjectionType ?? VrProjectionType.Degrees180,
                    source.VrStereoLayout ?? VrStereoLayout.SideBySide,
                    source.VrEyeSelection ?? VrEyeSelection.Left));
                return;
            }

            var detected = await _formatDetector.DetectFromFileAsync(source.FilePath);
            if (generation != _loadGeneration)
            {
                return;
            }

            ApplyFormatWithoutPersistence(detected);
        }

        partial void OnProjectionTypeChanged(VrProjectionType value)
        {
            if (!_isApplyingFormat)
            {
                _ = PersistCurrentFormatAsync();
            }
        }

        partial void OnStereoLayoutChanged(VrStereoLayout value)
        {
            if (!_isApplyingFormat)
            {
                _ = PersistCurrentFormatAsync();
            }
        }

        partial void OnEyeSelectionChanged(VrEyeSelection value)
        {
            if (!_isApplyingFormat)
            {
                _ = PersistCurrentFormatAsync();
            }
        }

        private void ApplyFormatWithoutPersistence(VrFormatSettings settings)
        {
            _isApplyingFormat = true;
            try
            {
                ProjectionType = settings.ProjectionType;
                StereoLayout = settings.StereoLayout;
                EyeSelection = settings.EyeSelection;
            }
            finally
            {
                _isApplyingFormat = false;
            }
        }

        private async Task PersistCurrentFormatAsync()
        {
            if (string.IsNullOrWhiteSpace(_activeMediaId) ||
                !_activeSceneNumber.HasValue ||
                _activeSource == null ||
                string.IsNullOrWhiteSpace(_activeSource.Hostname))
            {
                return;
            }

            var projection = ProjectionType;
            var layout = StereoLayout;
            var eye = EyeSelection;
            var source = _activeSource;

            source.VrProjectionType = projection;
            source.VrStereoLayout = layout;
            source.VrEyeSelection = eye;

            try
            {
                using (_databaseChangeMonitor?.BeginInternalWrite())
                {
                    await _sceneProvider.SetVrPropertiesAsync(
                        _activeMediaId,
                        _activeSceneNumber.Value,
                        source.Hostname,
                        source.FilePath,
                        projection,
                        layout,
                        eye);
                }
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save VR properties: {exception.Message}");
            }
        }
    }
}
