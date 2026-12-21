#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.System;

namespace Japlayer.Helpers
{
    public class AppHandlers(
        IReadOnlyList<Windows.ApplicationModel.AppInfo> uwpHandlers,
        IReadOnlyList<Win32FileHandler> win32Handlers,
        StorageFile? sampleFile = null)
    {
        public IReadOnlyList<Windows.ApplicationModel.AppInfo> UwpHandlers { get; } = uwpHandlers;
        public IReadOnlyList<Win32FileHandler> Win32Handlers { get; } = win32Handlers;
        public StorageFile? SampleFile { get; } = sampleFile;

        private static readonly ConcurrentDictionary<string, AppHandlers> _handlerCache = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<AppHandlers?> LoadForFileAsync(string filePath)
        {
            try
            {
                var extension = Path.GetExtension(filePath);
                if (string.IsNullOrEmpty(extension))
                {
                    return null;
                }

                var normalizedExtension = extension.ToLowerInvariant();
                if (_handlerCache.TryGetValue(normalizedExtension, out var cachedHandlers))
                {
                    return cachedHandlers;
                }

                var uwpHandlers = await Launcher.FindFileHandlersAsync(normalizedExtension);
                var win32Handlers = FileAssociationResolver.GetHandlers(normalizedExtension);
                var handlers = new AppHandlers(uwpHandlers, win32Handlers);
                _handlerCache[normalizedExtension] = handlers;
                return handlers;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading app handlers: {ex.Message}");
                return null;
            }
        }
    }

    public static class AppLauncherHelper
    {
        public static void PopulateAppMenu(
            IList<MenuFlyoutItemBase> menuItems,
            string filePath,
            AppHandlers handlers,
            Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue,
            XamlRoot xamlRoot)
        {
            var addedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Add UWP Handlers
            foreach (var handler in handlers.UwpHandlers)
            {
                if (!addedNames.Add(handler.DisplayInfo.DisplayName))
                {
                    continue;
                }

                var item = new MenuFlyoutItem { Text = handler.DisplayInfo.DisplayName };
                LoadUwpIconAsync(item, handler, dispatcherQueue);

                item.Click += async (s, args) =>
                {
                    try
                    {
                        var targetFile = await StorageFile.GetFileFromPathAsync(filePath);
                        var options = new LauncherOptions { TargetApplicationPackageFamilyName = handler.PackageFamilyName };
                        await Launcher.LaunchFileAsync(targetFile, options);
                    }
                    catch (Exception ex)
                    {
                        await ShowErrorDialogAsync($"Could not open file: {ex.Message}", xamlRoot);
                    }
                };
                menuItems.Add(item);
            }

            // Add Win32 Handlers
            foreach (var handler in handlers.Win32Handlers)
            {
                if (!addedNames.Add(handler.Name))
                {
                    continue;
                }

                var item = new MenuFlyoutItem { Text = handler.Name };
                if (!string.IsNullOrEmpty(handler.ExePath))
                {
                    LoadWin32IconAsync(item, handler.ExePath, dispatcherQueue);
                }

                item.Click += (s, args) =>
                {
                    try
                    {
                        handler.Invoke(filePath);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Win32 Launch error: {ex.Message}");
                    }
                };
                menuItems.Add(item);
            }

            if (menuItems.Count > 0)
            {
                menuItems.Add(new MenuFlyoutSeparator());
            }

            var moreItem = new MenuFlyoutItem
            {
                Text = "Choose another app...",
                Icon = new SymbolIcon { Symbol = Symbol.OpenWith }
            };
            moreItem.Click += async (s, args) =>
            {
                try
                {
                    var targetFile = await StorageFile.GetFileFromPathAsync(filePath);
                    var options = new LauncherOptions { DisplayApplicationPicker = true };
                    await Launcher.LaunchFileAsync(targetFile, options);
                }
                catch (Exception ex)
                {
                    await ShowErrorDialogAsync($"Could not open application picker: {ex.Message}", xamlRoot);
                }
            };
            menuItems.Add(moreItem);
        }

        private static void LoadUwpIconAsync(
            MenuFlyoutItem item,
            Windows.ApplicationModel.AppInfo handler,
            Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var logoStream = await handler.DisplayInfo.GetLogo(new Windows.Foundation.Size(256, 256)).OpenReadAsync();
                    dispatcherQueue.TryEnqueue(async () =>
                    {
                        var bitmap = new BitmapImage
                        {
                            DecodePixelHeight = 72
                        };
                        await bitmap.SetSourceAsync(logoStream);

                        item.Icon = new ImageIcon
                        {
                            Source = bitmap,
                            Width = 48,
                            Height = 48,
                            Margin = new Thickness(-14)
                        };
                    });
                }
                catch
                {
                    try
                    {
                        var logoStream = await handler.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64)).OpenReadAsync();
                        dispatcherQueue.TryEnqueue(async () =>
                        {
                            var bitmap = new BitmapImage
                            {
                                DecodePixelHeight = 20
                            };
                            await bitmap.SetSourceAsync(logoStream);
                            item.Icon = new ImageIcon { Source = bitmap, Width = 20, Height = 20 };
                        });
                    }
                    catch { }
                }
            });
        }

        private static void LoadWin32IconAsync(
            MenuFlyoutItem item,
            string exePath,
            Microsoft.UI.Dispatching.DispatcherQueue dispatcherQueue)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var exeFile = await StorageFile.GetFileFromPathAsync(exePath);
                    var thumbnail = await exeFile.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 48);
                    if (thumbnail != null)
                    {
                        dispatcherQueue.TryEnqueue(async () =>
                        {
                            var bitmap = new BitmapImage
                            {
                                DecodePixelHeight = 20
                            };
                            await bitmap.SetSourceAsync(thumbnail);
                            item.Icon = new ImageIcon
                            {
                                Source = bitmap,
                                Width = 20,
                                Height = 20
                            };
                        });
                    }
                }
                catch { }
            });
        }

        public static async Task ShowErrorDialogAsync(string message, XamlRoot xamlRoot)
        {
            var messageTextBlock = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };

            var dialog = new ContentDialog
            {
                Title = "Error",
                Content = new ScrollViewer
                {
                    Content = messageTextBlock,
                    MaxHeight = 320,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = "Copy",
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot
            };

            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                var dataPackage = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dataPackage.SetText(message);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dataPackage);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                dialog.PrimaryButtonText = "Copied";
            };

            await dialog.ShowAsync();
        }
    }
}
