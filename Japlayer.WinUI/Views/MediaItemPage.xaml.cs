#nullable enable
using System;
using System.ComponentModel;
using Japlayer.Contracts;
using Japlayer.Controls;
using Japlayer.Data.Models;
using Japlayer.Helpers;
using Japlayer.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Japlayer.Views
{
    public sealed partial class MediaItemPage : Page
    {
        private const int LightboxMaxDecodePixelHeight = 660;

        public MediaItemViewModel ViewModel { get; private set; } = null!;
        private FrameworkElement? _fullScreenElement;
        private Grid? _originalPlayerParent;
        private double _originalParentHeight;
        private MediaPlayerElement? _activePlayer;
        private IVideoPlaybackHost? _activePlaybackHost;
        private MediaSceneViewModel? _subscribedFocusScene;
        private Services.OpenXrPlaybackCoordinator? _openXrCoordinator;
        private int _lightboxIndex;
        private bool _isDockedToScenes;
        private double _lastGenresAvailableWidth;
        private bool _isSuppressingPostSubmitReopen;
        private int _tagDropdownCloseGeneration;
        private double? _galleryTargetHorizontalOffset;
        private int _galleryScrollCorrelationId = -1;
        private readonly PointerEventHandler _galleryWheelHandler;
        private readonly PointerEventHandler _highlightsWheelHandler;
        private readonly PointerEventHandler _rootGridPointerPressedHandler;
        private readonly PointerEventHandler _tagBoxPointerPressedHandler;
        private readonly PointerEventHandler _mediaPlayerPointerPressedHandler;
        private readonly ILogger<MediaItemPage>? _logger;

        public MediaItemPage()
        {
            _logger = App.GetService<ILogger<MediaItemPage>>();
            this.InitializeComponent();
            _galleryWheelHandler = new PointerEventHandler(GalleryScrollViewer_PointerWheelChanged);
            _highlightsWheelHandler = new PointerEventHandler(HighlightsScrollViewer_PointerWheelChanged);
            _rootGridPointerPressedHandler = new PointerEventHandler(RootGrid_PointerPressed);
            _tagBoxPointerPressedHandler = new PointerEventHandler(TagAutoSuggestBox_PointerPressed);
            _mediaPlayerPointerPressedHandler = new PointerEventHandler(MediaPlayerElement_PointerPressed);
            GalleryWheelTarget.AddHandler(UIElement.PointerWheelChangedEvent, _galleryWheelHandler, true);
            RootGrid.AddHandler(UIElement.PointerPressedEvent, _rootGridPointerPressedHandler, true);
            TagAutoSuggestBox.AddHandler(UIElement.PointerPressedEvent, _tagBoxPointerPressedHandler, true);
            this.Unloaded += MediaItemPage_Unloaded;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs eventArgs)
        {
            base.OnNavigatedTo(eventArgs);

            if (eventArgs.Parameter is LibraryItemViewModel libraryItem)
            {
                _logger?.LogInformation("MediaItemPage navigated to (mediaId={MediaId}, mode={NavigationMode})", libraryItem.Id, eventArgs.NavigationMode);
                ViewModel = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<MediaItemViewModel>(App.Current.Services, libraryItem.LibraryItem);
                ViewModel.LibraryItemViewModel = libraryItem;
                await ViewModel.LoadDetailsAsync();

                ViewModel.PropertyChanged += ViewModel_PropertyChanged;
                ViewModel.VrSettings.PropertyChanged += VrSettings_PropertyChanged;
                SubscribeFocusScene(ViewModel.SelectedScene);

                _openXrCoordinator = new Services.OpenXrPlaybackCoordinator(
                    App.GetService<ILogger<Services.OpenXrPlaybackCoordinator>>());
                _openXrCoordinator.HeadsetStateChanged += OpenXrCoordinator_HeadsetStateChanged;

                Bindings.Update();
                HeaderBreadcrumbBar.ItemsSource = new[] { "Library", ViewModel.Id };
                UpdateGenreCollapseLimit();
                UpdateSceneRailColumnWidth();
                FocusVrPlayer.FormatSettings = ViewModel.VrSettings.CurrentFormatSettings;
                SyncFocusPlayerSource(ViewModel.SelectedScene, resumePosition: null, autoPlay: false);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs eventArgs)
        {
            base.OnNavigatedFrom(eventArgs);
            _logger?.LogInformation("MediaItemPage navigated from (mediaId={MediaId}, mode={NavigationMode})", ViewModel?.Id, eventArgs.NavigationMode);
            DisposeOpenXrCoordinator();
            UnsubscribeViewModel();
            FocusVrPlayer.Dispose();
            DecodedImageCache.Clear();
        }

        private void BackButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }

        private void HeaderBreadcrumbBar_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs eventArgs)
        {
            if (eventArgs.Index == 0 && Frame.CanGoBack)
            {
                Frame.GoBack();
            }
        }

        private void ScrollToggleButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (_isDockedToScenes)
            {
                RootScrollViewer.ChangeView(null, 0, null, false);
            }
            else
            {
                RootScrollViewer.ChangeView(null, OverviewSection.ActualHeight, null, false);
            }
        }

        private void RootScrollViewer_SizeChanged(object sender, SizeChangedEventArgs eventArgs)
        {
            if (LightboxOverlay.Visibility == Visibility.Visible)
            {
                UpdateLightboxImageHeight();
            }
        }

        private void RootScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs eventArgs)
        {
            var dockThreshold = Math.Max(0, OverviewSection.ActualHeight - 40);
            _isDockedToScenes = RootScrollViewer.VerticalOffset >= dockThreshold && dockThreshold > 0;
            ScrollToggleButton.Content = _isDockedToScenes
                ? "↑ Back to Details & Gallery"
                : "Scroll to Scenes ↓";
        }

        private void UpdateSceneRailColumnWidth()
        {
            if (ViewModel == null)
            {
                return;
            }

            SceneRailColumn.Width = ViewModel.HasMultipleScenes ? new GridLength(320) : new GridLength(0);
        }

        private void ToggleGenres_Click(object sender, RoutedEventArgs eventArgs) => ViewModel.ToggleGenresExpanded();

        private void GenresContainerGrid_SizeChanged(object sender, SizeChangedEventArgs eventArgs)
        {
            if (LayoutHelper.HasSignificantChange(ref _lastGenresAvailableWidth, eventArgs.NewSize.Width))
            {
                UpdateGenreCollapseLimit();
            }
        }

        private void UpdateGenreCollapseLimit()
        {
            if (ViewModel == null || ViewModel.Genres.Count == 0)
            {
                return;
            }

            var availableWidth = GenresContainerGrid.ActualWidth;
            if (availableWidth <= 0)
            {
                return;
            }

            // Reserve space for the "+XX more" button + column spacing (8px) when items overflow
            const double overflowButtonReserveWidth = 84d;
            const double chipHorizontalPaddingAndBorder = 22d;
            const double chipSpacing = 6d;

            var totalAllChipsWidth = 0d;
            var chipWidths = new double[ViewModel.Genres.Count];
            var measureBlock = new TextBlock { FontSize = 12 };

            for (var index = 0; index < ViewModel.Genres.Count; index++)
            {
                measureBlock.Text = ViewModel.Genres[index];
                measureBlock.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var chipWidth = measureBlock.DesiredSize.Width + chipHorizontalPaddingAndBorder;
                chipWidths[index] = chipWidth;
                totalAllChipsWidth += chipWidth + (index > 0 ? chipSpacing : 0d);
            }

            if (totalAllChipsWidth <= availableWidth)
            {
                ViewModel.SetGenreCollapseLimit(ViewModel.Genres.Count);
                return;
            }

            var maxChipsWidth = Math.Max(100d, availableWidth - overflowButtonReserveWidth);
            var cumulativeWidth = 0d;
            var fitCount = 0;

            for (var index = 0; index < chipWidths.Length; index++)
            {
                var nextWidth = index == 0 ? chipWidths[index] : cumulativeWidth + chipSpacing + chipWidths[index];
                if (nextWidth > maxChipsWidth && fitCount > 0)
                {
                    break;
                }

                cumulativeWidth = nextWidth;
                fitCount++;
            }

            ViewModel.SetGenreCollapseLimit(Math.Max(1, fitCount));
        }

        private async void RemoveTag_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is FrameworkElement element && element.Tag is string tagName)
            {
                var wasDropdownOpen = TagAutoSuggestBox.IsSuggestionListOpen;
                if (!wasDropdownOpen)
                {
                    FocusNeutralSink();
                }

                await ViewModel.RemoveUserTagAsync(tagName);
                if (IsLoaded && !wasDropdownOpen)
                {
                    CloseTagDropdownDeferred(suppressGotFocus: false);
                }
            }
        }

        private void CloseTagDropdownDeferred(bool suppressGotFocus)
        {
            _isSuppressingPostSubmitReopen = suppressGotFocus;
            var closeGeneration = ++_tagDropdownCloseGeneration;
            TagAutoSuggestBox.IsSuggestionListOpen = false;
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _isSuppressingPostSubmitReopen = false;
                if (IsLoaded && _tagDropdownCloseGeneration == closeGeneration)
                {
                    TagAutoSuggestBox.IsSuggestionListOpen = false;
                }
            });
        }

        private void TagAutoSuggestBox_GotFocus(object sender, RoutedEventArgs eventArgs)
        {
            if (_isSuppressingPostSubmitReopen)
            {
                return;
            }

            OpenTagSuggestionsIfAvailable();
        }

        private void TagAutoSuggestBox_PointerPressed(object sender, PointerRoutedEventArgs eventArgs)
        {
            _isSuppressingPostSubmitReopen = false;
            OpenTagSuggestionsIfAvailable();
        }

        private void OpenTagSuggestionsIfAvailable()
        {
            _tagDropdownCloseGeneration++;
            if (ViewModel != null && !TagAutoSuggestBox.IsSuggestionListOpen)
            {
                TagAutoSuggestBox.IsSuggestionListOpen = ViewModel.TagSuggestions.Count > 0;
            }
        }

        private void TagAutoSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs eventArgs)
        {
            if (eventArgs.SelectedItem is TagSuggestionItem && ViewModel != null)
            {
                _isSuppressingPostSubmitReopen = true;
            }
        }

        private async void TagAutoSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs eventArgs)
        {
            if (ViewModel == null)
            {
                return;
            }

            var tagName = eventArgs.ChosenSuggestion is TagSuggestionItem suggestion
                ? suggestion.Name
                : eventArgs.QueryText;

            ViewModel.TagSearchText = string.Empty;
            CloseTagDropdownDeferred(suppressGotFocus: true);
            var closeGeneration = _tagDropdownCloseGeneration;

            if (!string.IsNullOrWhiteSpace(tagName))
            {
                await ViewModel.AddUserTagAsync(tagName);
                if (IsLoaded && _tagDropdownCloseGeneration == closeGeneration)
                {
                    CloseTagDropdownDeferred(suppressGotFocus: true);
                }
            }
        }

        private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs eventArgs)
        {
            if (eventArgs.OriginalSource is DependencyObject source && IsDescendantOf(source, TagAutoSuggestBox))
            {
                return;
            }

            if (TagAutoSuggestBox.IsSuggestionListOpen)
            {
                TagAutoSuggestBox.IsSuggestionListOpen = false;
            }

            if (IsTagAutoSuggestBoxFocused())
            {
                DispatcherQueue?.TryEnqueue(BlurTagAutoSuggestBox);
            }
        }

        private bool IsTagAutoSuggestBoxFocused() =>
            XamlRoot != null &&
            FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focusedElement &&
            IsDescendantOf(focusedElement, TagAutoSuggestBox);

        private void BlurTagAutoSuggestBox()
        {
            if (!IsLoaded || !IsTagAutoSuggestBoxFocused())
            {
                return;
            }

            FocusNeutralSink();
        }

        private void FocusNeutralSink()
        {
            if (!IsLoaded)
            {
                return;
            }

            NeutralFocusSink.IsTabStop = true;
            NeutralFocusSink.Focus(FocusState.Programmatic);
            DispatcherQueue?.TryEnqueue(() => NeutralFocusSink.IsTabStop = false);
        }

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

        private void GalleryScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs eventArgs)
        {
            var pointerPoint = eventArgs.GetCurrentPoint(GalleryScrollViewer);
            if (pointerPoint.Properties.IsHorizontalMouseWheel || GalleryScrollViewer.ScrollableWidth <= 0)
            {
                return;
            }

            var currentOffset = GalleryScrollViewer.HorizontalOffset;
            var baseOffset = _galleryTargetHorizontalOffset ?? currentOffset;
            var targetOffset = LayoutHelper.ComputeCumulativeScrollTarget(
                currentOffset,
                _galleryTargetHorizontalOffset,
                GalleryScrollViewer.ScrollableWidth,
                pointerPoint.Properties.MouseWheelDelta);

            eventArgs.Handled = true;

            if (Math.Abs(targetOffset - baseOffset) < 0.5 && Math.Abs(targetOffset - currentOffset) < 0.5)
            {
                _galleryTargetHorizontalOffset = null;
                _galleryScrollCorrelationId = -1;
                return;
            }

            _galleryTargetHorizontalOffset = targetOffset;
            _galleryScrollCorrelationId = GalleryScrollViewer.ScrollTo(
                targetOffset,
                0,
                new ScrollingScrollOptions(ScrollingAnimationMode.Enabled, ScrollingSnapPointsMode.Ignore));
        }

        private void GalleryScrollViewer_ScrollCompleted(ScrollView sender, ScrollingScrollCompletedEventArgs args)
        {
            if (args.CorrelationId == _galleryScrollCorrelationId)
            {
                _galleryTargetHorizontalOffset = null;
                _galleryScrollCorrelationId = -1;
            }
        }

        private void HighlightsScrollViewer_Loaded(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is ScrollViewer scrollViewer)
            {
                scrollViewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _highlightsWheelHandler);
                scrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, _highlightsWheelHandler, true);
            }
        }

        private void HighlightsScrollViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs eventArgs)
        {
            if (sender is ScrollViewer scrollViewer)
            {
                HandleHorizontalWheelScroll(scrollViewer, eventArgs);
            }
        }

        private static void HandleHorizontalWheelScroll(ScrollViewer scrollViewer, PointerRoutedEventArgs eventArgs)
        {
            var pointerPoint = eventArgs.GetCurrentPoint(scrollViewer);
            if (pointerPoint.Properties.IsHorizontalMouseWheel || scrollViewer.ScrollableWidth <= 0)
            {
                return;
            }

            var delta = pointerPoint.Properties.MouseWheelDelta;
            var newOffset = Math.Clamp(scrollViewer.HorizontalOffset - (delta * 2.5), 0, scrollViewer.ScrollableWidth);
            scrollViewer.ChangeView(newOffset, null, null, false);
            eventArgs.Handled = true;
        }

        private void GalleryImage_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is FrameworkElement element && element.Tag is string imagePath)
            {
                var index = ViewModel.GalleryImages.IndexOf(imagePath);
                OpenLightbox(Math.Max(0, index));
            }
        }

        private void OpenLightbox(int index)
        {
            if (ViewModel.GalleryImages.Count == 0)
            {
                return;
            }

            _lightboxIndex = Math.Clamp(index, 0, ViewModel.GalleryImages.Count - 1);
            var imagePath = ViewModel.GalleryImages[_lightboxIndex];
            UpdateLightboxImageHeight();
            LightboxImage.Source = DecodedImageCache.GetOrCreate(imagePath, DecodedImageAxis.Height, LightboxMaxDecodePixelHeight);
            LightboxCounterText.Text = $"{_lightboxIndex + 1} / {ViewModel.GalleryImages.Count}";
            LightboxOverlay.Visibility = Visibility.Visible;
        }

        private void UpdateLightboxImageHeight()
        {
            if (ActualHeight <= 0)
            {
                return;
            }

            var targetHeight = Math.Floor(Math.Clamp(ActualHeight * 0.72, 320, LightboxMaxDecodePixelHeight));
            LayoutHelper.SetHeightIfChanged(LightboxImage, targetHeight);
            if (LightboxImage.Parent is FrameworkElement parentBorder)
            {
                LayoutHelper.SetHeightIfChanged(parentBorder, targetHeight);
            }
        }

        private void CloseLightbox()
        {
            LightboxOverlay.Visibility = Visibility.Collapsed;
            LightboxImage.Source = null;
        }

        private void LightboxPrevious_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (ViewModel.GalleryImages.Count == 0)
            {
                return;
            }

            var previousIndex = (_lightboxIndex - 1 + ViewModel.GalleryImages.Count) % ViewModel.GalleryImages.Count;
            OpenLightbox(previousIndex);
        }

        private void LightboxNext_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (ViewModel.GalleryImages.Count == 0)
            {
                return;
            }

            var nextIndex = (_lightboxIndex + 1) % ViewModel.GalleryImages.Count;
            OpenLightbox(nextIndex);
        }

        private void LightboxClose_Click(object sender, RoutedEventArgs eventArgs) => CloseLightbox();

        private void LightboxOverlay_PointerPressed(object sender, PointerRoutedEventArgs eventArgs)
        {
            if (ReferenceEquals(eventArgs.OriginalSource, LightboxOverlay))
            {
                CloseLightbox();
            }
        }

        private void Page_PreviewKeyDown(object sender, KeyRoutedEventArgs eventArgs)
        {
            if (LightboxOverlay.Visibility != Visibility.Visible)
            {
                return;
            }

            if (eventArgs.Key == Windows.System.VirtualKey.Escape)
            {
                CloseLightbox();
                eventArgs.Handled = true;
            }
            else if (eventArgs.Key == Windows.System.VirtualKey.Left)
            {
                LightboxPrevious_Click(this, new RoutedEventArgs());
                eventArgs.Handled = true;
            }
            else if (eventArgs.Key == Windows.System.VirtualKey.Right)
            {
                LightboxNext_Click(this, new RoutedEventArgs());
                eventArgs.Handled = true;
            }
        }

        private void FocusViewButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            PausePlayersIn(MultiGridContainer);
            ViewModel.IsGridMode = false;
            FocusViewButton.Style = null;
            if (Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) && subtleStyle is Style style)
            {
                GridViewButton.Style = style;
            }
        }

        private void GridViewButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            PausePlayersIn(FocusTheaterContainer);
            ViewModel.IsGridMode = true;
            GridViewButton.Style = null;
            if (Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var subtleStyle) && subtleStyle is Style style)
            {
                FocusViewButton.Style = style;
            }
        }

        private void SceneRailItem_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is FrameworkElement element && element.DataContext is MediaSceneViewModel sceneViewModel)
            {
                if (ViewModel.SelectedScene != sceneViewModel)
                {
                    PausePlayersIn(FocusTheaterContainer);
                    ViewModel.SelectedScene = sceneViewModel;
                }
            }
        }

        private static void PausePlayersIn(DependencyObject parent)
        {
            var childrenCount = VisualTreeHelper.GetChildrenCount(parent);
            for (var index = 0; index < childrenCount; index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is MediaPlayerElement mediaPlayerElement)
                {
                    try
                    {
                        mediaPlayerElement.MediaPlayer?.Pause();
                    }
                    catch
                    {
                    }
                }
                else
                {
                    PausePlayersIn(child);
                }
            }
        }

        private void FocusSourceDropDownButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is not FrameworkElement element || ViewModel.SelectedScene is not MediaSceneViewModel sceneViewModel)
            {
                return;
            }

            var flyout = new MenuFlyout();
            foreach (var source in sceneViewModel.Sources)
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = source.DisplayLabel,
                    IsChecked = source == sceneViewModel.SelectedSource
                };
                item.Click += (_, _) => sceneViewModel.SelectedSource = source;
                flyout.Items.Add(item);
            }

            flyout.ShowAt(element);
        }

        private void Button_PointerEntered(object sender, PointerRoutedEventArgs eventArgs)
            => ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);

        private void Button_PointerExited(object sender, PointerRoutedEventArgs eventArgs)
            => ProtectedCursor = null;

        private void PlayOverlay_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is FrameworkElement element && element.DataContext is MediaSceneViewModel sceneViewModel)
            {
                sceneViewModel.PendingSeekPosition = null;
                sceneViewModel.PlayerSource = sceneViewModel.File;
                sceneViewModel.IsPlayerLoaded = true;
            }
        }

        private void HighlightThumbnail_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is not FrameworkElement element || element.DataContext is not HighlightThumbnailItem highlightItem)
            {
                return;
            }

            var sceneViewModel = FindAncestorDataContext<MediaSceneViewModel>(element) ?? ViewModel.SelectedScene;
            if (sceneViewModel == null)
            {
                return;
            }

            sceneViewModel.PendingSeekPosition = TimeSpan.FromSeconds(highlightItem.TimestampSeconds);
            sceneViewModel.PlayerSource = sceneViewModel.File;
            sceneViewModel.IsPlayerLoaded = true;
        }

        private static T? FindAncestorDataContext<T>(DependencyObject element) where T : class
        {
            var parent = VisualTreeHelper.GetParent(element);
            while (parent != null)
            {
                if (parent is FrameworkElement frameworkElement && frameworkElement.DataContext is T match)
                {
                    return match;
                }
                parent = VisualTreeHelper.GetParent(parent);
            }
            return null;
        }

        private void MediaPlayerElement_Loaded(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is MediaPlayerElement mediaPlayerElement)
            {
                _activePlayer = mediaPlayerElement;

                try
                {
                    var player = mediaPlayerElement.MediaPlayer;
                    if (player != null)
                    {
                        player.MediaOpened += MediaPlayer_MediaOpened;
                    }
                }
                catch
                {
                }

                mediaPlayerElement.Focus(FocusState.Programmatic);
                mediaPlayerElement.RemoveHandler(UIElement.PointerPressedEvent, _mediaPlayerPointerPressedHandler);
                mediaPlayerElement.AddHandler(UIElement.PointerPressedEvent, _mediaPlayerPointerPressedHandler, true);
            }
        }

        private void MediaPlayerElement_Unloaded(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is MediaPlayerElement mediaPlayerElement)
            {
                mediaPlayerElement.RemoveHandler(UIElement.PointerPressedEvent, _mediaPlayerPointerPressedHandler);

                if (_activePlayer == mediaPlayerElement)
                {
                    _activePlayer = null;
                }

                DetachAndDisposeMediaPlayer(mediaPlayerElement);
            }
        }

        private void DetachAndDisposeMediaPlayer(MediaPlayerElement mediaPlayerElement)
        {
            MediaPlayer? player = null;
            try
            {
                player = mediaPlayerElement.MediaPlayer;
                if (player != null)
                {
                    player.MediaOpened -= MediaPlayer_MediaOpened;
                    player.Pause();
                }
            }
            catch
            {
            }

            // Detach the MediaPlayer before UIAffinityReleaseQueue::DoCleanup runs inside NWDrawTree.
            // Otherwise ~MediaPlayerElement() synchronously calls MediaPlayer.Close(), which enters
            // combase's modal PeekMessageW loop and trips XAML's reentrancy guard (0x8000ffff).
            mediaPlayerElement.Source = null;
            mediaPlayerElement.SetMediaPlayer(null);

            if (player == null)
            {
                return;
            }

            if (DispatcherQueue == null || !DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => DisposePlayerSafely(player)))
            {
                DisposePlayerSafely(player);
            }
        }

        private static void DisposePlayerSafely(MediaPlayer player)
        {
            try
            {
                player.Dispose();
            }
            catch
            {
            }
        }

        private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var mediaPlayerElement = FindMediaPlayerElement(ScenesTheaterSection, sender);
                if (mediaPlayerElement?.DataContext is MediaSceneViewModel sceneViewModel && sceneViewModel.PendingSeekPosition.HasValue)
                {
                    try
                    {
                        sender.PlaybackSession.Position = sceneViewModel.PendingSeekPosition.Value;
                    }
                    catch
                    {
                    }
                    sceneViewModel.PendingSeekPosition = null;
                }
            });
        }

        private MediaPlayerElement? FindMediaPlayerElement(DependencyObject parent, MediaPlayer player)
        {
            if (parent == null)
            {
                return null;
            }

            if (parent is MediaPlayerElement mediaPlayerElement)
            {
                try
                {
                    if (mediaPlayerElement.MediaPlayer == player)
                    {
                        return mediaPlayerElement;
                    }
                }
                catch
                {
                }
            }

            var childrenCount = VisualTreeHelper.GetChildrenCount(parent);
            for (var index = 0; index < childrenCount; index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                var result = FindMediaPlayerElement(child, player);
                if (result != null)
                {
                    return result;
                }
            }

            return null;
        }

        private async void OpenIn_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is not FrameworkElement element || element.DataContext is not MediaSceneViewModel sceneViewModel)
            {
                return;
            }

            if (string.IsNullOrEmpty(sceneViewModel.File))
            {
                return;
            }

            try
            {
                var handlers = await AppHandlers.LoadForFileAsync(sceneViewModel.File);
                if (handlers == null)
                {
                    return;
                }

                var menu = new MenuFlyout();
                AppLauncherHelper.PopulateAppMenu(menu.Items, sceneViewModel.File, handlers, DispatcherQueue, XamlRoot);

                if (menu.Items.Count > 0)
                {
                    menu.ShowAt(element);
                }
            }
            catch (Exception exception)
            {
                await AppLauncherHelper.ShowErrorDialogAsync($"Could not open file handlers: {exception.Message}", XamlRoot);
            }
        }

        private void MediaItemPage_Unloaded(object sender, RoutedEventArgs eventArgs)
        {
            _logger?.LogInformation("MediaItemPage unloaded (mediaId={MediaId})", ViewModel?.Id);
            GalleryWheelTarget.RemoveHandler(UIElement.PointerWheelChangedEvent, _galleryWheelHandler);
            RootGrid.RemoveHandler(UIElement.PointerPressedEvent, _rootGridPointerPressedHandler);
            TagAutoSuggestBox.RemoveHandler(UIElement.PointerPressedEvent, _tagBoxPointerPressedHandler);
            _galleryTargetHorizontalOffset = null;
            _galleryScrollCorrelationId = -1;
            CloseLightbox();
            DisposeOpenXrCoordinator();
            UnsubscribeViewModel();
            FocusVrPlayer.Dispose();
            DecodedImageCache.Clear();

            if (_fullScreenElement != null)
            {
                ToggleFullScreenElement(_fullScreenElement);
            }
        }

        public void ToggleFullScreen(MediaPlayerElement player) => ToggleFullScreenElement(player);

        private void FocusVrPlayer_FullScreenToggleRequested(object? sender, EventArgs eventArgs) => ToggleFullScreenElement(FocusVrPlayer);

        private void FocusVrPlayer_Activated(object? sender, EventArgs eventArgs) => _activePlaybackHost = FocusVrPlayer;

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
        {
            if (eventArgs.PropertyName == nameof(MediaItemViewModel.SelectedScene))
            {
                SubscribeFocusScene(ViewModel.SelectedScene);
                SyncFocusPlayerSource(ViewModel.SelectedScene, resumePosition: null, autoPlay: ViewModel.SelectedScene?.IsPlayerLoaded ?? false);
            }
        }

        private void VrSettings_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
        {
            if (eventArgs.PropertyName == nameof(VrPlaybackSettingsViewModel.CurrentFormatSettings))
            {
                FocusVrPlayer.FormatSettings = ViewModel.VrSettings.CurrentFormatSettings;
                return;
            }

            if (eventArgs.PropertyName == nameof(VrPlaybackSettingsViewModel.IsVrModeActive))
            {
                SwitchFocusPlayerMode();
            }
        }

        private void SubscribeFocusScene(MediaSceneViewModel? sceneViewModel)
        {
            if (_subscribedFocusScene != null)
            {
                _subscribedFocusScene.PropertyChanged -= FocusScene_PropertyChanged;
                _subscribedFocusScene = null;
            }

            if (sceneViewModel != null)
            {
                _subscribedFocusScene = sceneViewModel;
                sceneViewModel.PropertyChanged += FocusScene_PropertyChanged;
            }
        }

        private void FocusScene_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
        {
            if (sender is not MediaSceneViewModel sceneViewModel)
            {
                return;
            }

            if (eventArgs.PropertyName == nameof(MediaSceneViewModel.PlayerSource))
            {
                SyncFocusPlayerSource(sceneViewModel, sceneViewModel.PendingSeekPosition, autoPlay: true);
            }
            else if (eventArgs.PropertyName == nameof(MediaSceneViewModel.SelectedSource))
            {
                _ = ViewModel.VrSettings.LoadForSourceAsync(ViewModel.Id, sceneViewModel.SceneNumber, sceneViewModel.SelectedSource);
            }
        }

        private void UnsubscribeViewModel()
        {
            SubscribeFocusScene(null);
            if (ViewModel != null)
            {
                ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                ViewModel.VrSettings.PropertyChanged -= VrSettings_PropertyChanged;
            }
        }

        private void SwitchFocusPlayerMode()
        {
            var scene = ViewModel?.SelectedScene;
            if (scene == null || !scene.IsPlayerLoaded || string.IsNullOrWhiteSpace(scene.PlayerSource))
            {
                FocusMediaPlayer.Source = null;
                FocusVrPlayer.ClearSource();
                return;
            }

            TimeSpan? resumePosition = null;
            var wasPlaying = true;
            if (ViewModel!.VrSettings.IsVrModeActive)
            {
                try
                {
                    var player = FocusMediaPlayer.MediaPlayer;
                    if (player != null)
                    {
                        resumePosition = player.PlaybackSession.Position;
                        wasPlaying = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                    }
                }
                catch
                {
                }
                FocusMediaPlayer.Source = null;
                _activePlaybackHost = FocusVrPlayer;
            }
            else
            {
                try
                {
                    var player = FocusVrPlayer.MediaPlayer;
                    if (player != null)
                    {
                        resumePosition = player.PlaybackSession.Position;
                        wasPlaying = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                    }
                }
                catch
                {
                }
                FocusVrPlayer.ClearSource();
                _activePlaybackHost = new MediaPlayerElementPlaybackHost(FocusMediaPlayer, this);
            }

            SyncFocusPlayerSource(scene, resumePosition, wasPlaying);
        }

        private void SyncFocusPlayerSource(MediaSceneViewModel? sceneViewModel, TimeSpan? resumePosition, bool autoPlay)
        {
            if (sceneViewModel == null || string.IsNullOrWhiteSpace(sceneViewModel.PlayerSource))
            {
                FocusMediaPlayer.Source = null;
                FocusVrPlayer.ClearSource();
                return;
            }

            if (ViewModel.VrSettings.IsVrModeActive)
            {
                FocusMediaPlayer.Source = null;
                FocusVrPlayer.FormatSettings = ViewModel.VrSettings.CurrentFormatSettings;
                FocusVrPlayer.SetSource(sceneViewModel.PlayerSource, resumePosition, autoPlay);
                _activePlaybackHost = FocusVrPlayer;
            }
            else
            {
                FocusVrPlayer.ClearSource();
                sceneViewModel.PendingSeekPosition = resumePosition;
                try
                {
                    FocusMediaPlayer.AutoPlay = autoPlay;
                    FocusMediaPlayer.Source = MediaSource.CreateFromUri(new Uri(sceneViewModel.PlayerSource));
                }
                catch
                {
                    FocusMediaPlayer.Source = null;
                }
                _activePlaybackHost = new MediaPlayerElementPlaybackHost(FocusMediaPlayer, this);
            }
        }

        private void PlayerModeDropDownButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is not FrameworkElement element || ViewModel == null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            var vrItem = new RadioMenuFlyoutItem
            {
                Text = "3D Spherical",
                GroupName = "PlayerMode",
                IsChecked = ViewModel.VrSettings.SelectedPlayerMode == VideoPlayerMode.VrSpherical
            };
            vrItem.Click += (_, _) => ViewModel.VrSettings.SelectedPlayerMode = VideoPlayerMode.VrSpherical;
            flyout.Items.Add(vrItem);

            var standardItem = new RadioMenuFlyoutItem
            {
                Text = "2D Standard",
                GroupName = "PlayerMode",
                IsChecked = ViewModel.VrSettings.SelectedPlayerMode == VideoPlayerMode.Standard2D
            };
            standardItem.Click += (_, _) => ViewModel.VrSettings.SelectedPlayerMode = VideoPlayerMode.Standard2D;
            flyout.Items.Add(standardItem);

            flyout.ShowAt(element);
        }

        private async void HeadsetToggleButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (ViewModel == null || _openXrCoordinator == null)
            {
                return;
            }

            if (_openXrCoordinator.IsHeadsetActive)
            {
                _openXrCoordinator.StopHeadset();
                return;
            }

            var detector = App.GetService<OpenXr.Contracts.IOpenXrRuntimeDetector>();
            var runtimeStatus = detector.DetectRuntime();
            if (!runtimeStatus.IsAvailable)
            {
                await AppLauncherHelper.ShowErrorDialogAsync(runtimeStatus.Message, XamlRoot);
                return;
            }

            var scene = ViewModel.SelectedScene;
            if (scene != null && !scene.IsPlayerLoaded)
            {
                scene.PendingSeekPosition = null;
                scene.PlayerSource = scene.File;
                scene.IsPlayerLoaded = true;
            }

            ViewModel.VrSettings.SelectedPlayerMode = VideoPlayerMode.VrSpherical;

            try
            {
                _openXrCoordinator.StartHeadset(
                    FocusVrPlayer.Session,
                    () => ViewModel.VrSettings.CurrentFormatSettings,
                    () => ViewModel.SelectedScene,
                    DispatcherQueue);
            }
            catch (Exception exception)
            {
                await AppLauncherHelper.ShowErrorDialogAsync($"Could not start VR headset playback: {exception.Message}", XamlRoot);
            }
        }

        private void OpenXrCoordinator_HeadsetStateChanged(object? sender, EventArgs eventArgs)
        {
            if (ViewModel == null || _openXrCoordinator == null)
            {
                return;
            }

            ViewModel.VrSettings.IsHeadsetActive = _openXrCoordinator.IsHeadsetActive;
            ViewModel.VrSettings.HeadsetStatusMessage = _openXrCoordinator.StatusMessage;
        }

        private void DisposeOpenXrCoordinator()
        {
            if (_openXrCoordinator == null)
            {
                return;
            }

            _openXrCoordinator.HeadsetStateChanged -= OpenXrCoordinator_HeadsetStateChanged;
            _openXrCoordinator.Dispose();
            _openXrCoordinator = null;
        }

        private void VrFormatDropDownButton_Click(object sender, RoutedEventArgs eventArgs)
        {
            if (sender is not FrameworkElement element || ViewModel == null)
            {
                return;
            }

            var vrSettings = ViewModel.VrSettings;
            var flyout = new MenuFlyout();

            AddProjectionOption(flyout, "180°", VrProjectionType.Degrees180, vrSettings);
            AddProjectionOption(flyout, "270°", VrProjectionType.Degrees270, vrSettings);
            AddProjectionOption(flyout, "360°", VrProjectionType.Degrees360, vrSettings);
            flyout.Items.Add(new MenuFlyoutSeparator());

            AddLayoutOption(flyout, "Side-by-Side (SBS)", VrStereoLayout.SideBySide, vrSettings);
            AddLayoutOption(flyout, "Top-Bottom (OU)", VrStereoLayout.TopBottom, vrSettings);
            AddLayoutOption(flyout, "Mono", VrStereoLayout.Mono, vrSettings);
            flyout.Items.Add(new MenuFlyoutSeparator());

            AddEyeOption(flyout, "Left Eye", VrEyeSelection.Left, vrSettings);
            AddEyeOption(flyout, "Right Eye", VrEyeSelection.Right, vrSettings);

            flyout.ShowAt(element);
        }

        private static void AddProjectionOption(MenuFlyout flyout, string text, VrProjectionType projectionType, VrPlaybackSettingsViewModel vrSettings)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text,
                GroupName = "VrProjection",
                IsChecked = vrSettings.ProjectionType == projectionType
            };
            item.Click += (_, _) => vrSettings.ProjectionType = projectionType;
            flyout.Items.Add(item);
        }

        private static void AddLayoutOption(MenuFlyout flyout, string text, VrStereoLayout stereoLayout, VrPlaybackSettingsViewModel vrSettings)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text,
                GroupName = "VrLayout",
                IsChecked = vrSettings.StereoLayout == stereoLayout
            };
            item.Click += (_, _) => vrSettings.StereoLayout = stereoLayout;
            flyout.Items.Add(item);
        }

        private static void AddEyeOption(MenuFlyout flyout, string text, VrEyeSelection eyeSelection, VrPlaybackSettingsViewModel vrSettings)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text,
                GroupName = "VrEye",
                IsChecked = vrSettings.EyeSelection == eyeSelection,
                IsEnabled = vrSettings.StereoLayout != VrStereoLayout.Mono
            };
            item.Click += (_, _) => vrSettings.EyeSelection = eyeSelection;
            flyout.Items.Add(item);
        }

        private void ToggleFullScreenElement(FrameworkElement element)
        {
            var mainWindow = App.GetService<MainWindow>();
            if (mainWindow == null)
            {
                return;
            }

            if (_fullScreenElement != null)
            {
                var activePlayer = GetMediaPlayerFromElement(_fullScreenElement);
                var wasPlaying = false;
                try
                {
                    if (activePlayer != null)
                    {
                        wasPlaying = activePlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                    }
                }
                catch
                {
                }

                if (_fullScreenElement is MediaPlayerElement mediaPlayerElement)
                {
                    mediaPlayerElement.Unloaded -= MediaPlayerElement_Unloaded;
                }

                if (_originalPlayerParent != null)
                {
                    mainWindow.ExitFullScreen(_fullScreenElement, _originalPlayerParent, _originalParentHeight);

                    var targetParent = _originalPlayerParent;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        targetParent.StartBringIntoView();
                    });
                }

                if (_fullScreenElement is MediaPlayerElement restoredMediaPlayer)
                {
                    restoredMediaPlayer.Unloaded += MediaPlayerElement_Unloaded;
                    if (restoredMediaPlayer.TransportControls is CustomMediaTransportControls controls)
                    {
                        VisualStateManager.GoToState(controls, "NonFullWindowState", true);
                    }
                }

                if (wasPlaying)
                {
                    try
                    {
                        activePlayer?.Play();
                    }
                    catch
                    {
                    }
                }

                _fullScreenElement = null;
                _originalPlayerParent = null;
            }
            else
            {
                var sceneDataContext = element.DataContext;
                _originalPlayerParent = VisualTreeHelper.GetParent(element) as Grid;
                var activePlayer = GetMediaPlayerFromElement(element);

                var wasPlaying = false;
                try
                {
                    if (activePlayer != null)
                    {
                        wasPlaying = activePlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                    }
                }
                catch
                {
                }

                if (_originalPlayerParent != null)
                {
                    _originalParentHeight = _originalPlayerParent.Height;

                    if (element is MediaPlayerElement mediaPlayerElement)
                    {
                        mediaPlayerElement.Unloaded -= MediaPlayerElement_Unloaded;
                    }

                    _originalPlayerParent.Children.Remove(element);
                    _originalPlayerParent.Height = 0;
                }

                _fullScreenElement = element;
                mainWindow.EnterFullScreen(_fullScreenElement, _originalPlayerParent!);
                _fullScreenElement.DataContext = sceneDataContext;

                if (_fullScreenElement is MediaPlayerElement fullScreenMediaPlayer)
                {
                    fullScreenMediaPlayer.Unloaded += MediaPlayerElement_Unloaded;
                    if (fullScreenMediaPlayer.TransportControls is CustomMediaTransportControls controls)
                    {
                        VisualStateManager.GoToState(controls, "FullWindowState", true);
                    }
                }

                if (wasPlaying)
                {
                    try
                    {
                        activePlayer?.Play();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static MediaPlayer? GetMediaPlayerFromElement(FrameworkElement element) => element switch
        {
            MediaPlayerElement mediaPlayerElement => mediaPlayerElement.MediaPlayer,
            IVideoPlaybackHost playbackHost => playbackHost.MediaPlayer,
            _ => null
        };

        public MediaPlayerElement? ActivePlayer
        {
            get => _activePlayer;
            set
            {
                _activePlayer = value;
                _activePlaybackHost = value != null
                    ? new MediaPlayerElementPlaybackHost(value, this)
                    : null;
            }
        }

        public IVideoPlaybackHost? ActivePlaybackHost => _activePlaybackHost ?? (
            ViewModel?.VrSettings.IsVrModeActive == true
                ? FocusVrPlayer
                : (_activePlayer != null ? new MediaPlayerElementPlaybackHost(_activePlayer, this) : null));

        private void MediaPlayerElement_PointerPressed(object sender, PointerRoutedEventArgs eventArgs)
        {
            if (sender is MediaPlayerElement mediaPlayerElement)
            {
                ActivePlayer = mediaPlayerElement;
            }
        }

        private sealed class MediaPlayerElementPlaybackHost(MediaPlayerElement mediaPlayerElement, MediaItemPage page) : IVideoPlaybackHost
        {
            public MediaPlayer? MediaPlayer => mediaPlayerElement.MediaPlayer;
            public FrameworkElement HostElement => mediaPlayerElement;

            public double NormalSeekResolution =>
                (mediaPlayerElement.TransportControls as CustomMediaTransportControls)?.NormalSeekResolution ?? 10.0;

            public double ModifierSeekResolution =>
                (mediaPlayerElement.TransportControls as CustomMediaTransportControls)?.ModifierSeekResolution ?? 60.0;

            public void ToggleFullScreen() => page.ToggleFullScreen(mediaPlayerElement);
        }
    }
}
