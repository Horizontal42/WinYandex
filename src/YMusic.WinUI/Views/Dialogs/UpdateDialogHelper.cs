#nullable enable

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using YMusic.WinUI.Helpers;
using YMusic.WinUI.Models;
using YMusic.WinUI.Services.Implementations;
using YMusic.WinUI.Services.Interfaces;
using YMusic.WinUI.ViewModels;

namespace YMusic.WinUI.Views.Dialogs;

public static class UpdateDialogHelper
{
    private static readonly SemaphoreSlim DialogLock = new(1, 1);

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var val) ? val as Brush : null;

    private static string L(ILocalizationService? loc, string key, bool isRussian, string ruFallback, string enFallback)
    {
        var val = loc?[key];
        if (!string.IsNullOrWhiteSpace(val) && !string.Equals(val, key, StringComparison.Ordinal))
        {
            return val;
        }
        return isRussian ? ruFallback : enFallback;
    }

    private static string FormatSizeMb(long bytes, bool isRussian)
    {
        if (bytes <= 0) return string.Empty;
        double mb = bytes / 1048576.0;
        string unit = isRussian ? "МБ" : "MB";
        return mb < 0.1 ? $"0.1 {unit}" : $"{mb:F1} {unit}";
    }

    public static async Task<bool> ShowUpdateDialogAsync(UpdateInfo update)
    {
        if (update == null || !update.IsUpdateAvailable)
        {
            return false;
        }

        if (!await DialogLock.WaitAsync(0))
        {
            return false;
        }

        try
        {
            var mainWindow = App.MainWindow;
            if (mainWindow == null || mainWindow.AppWindow?.IsVisible == false)
            {
                return false;
            }

            var xamlRoot = mainWindow.Content?.XamlRoot;
            if (xamlRoot == null)
            {
                return false;
            }

            var loc = App.GetService<ILocalizationService>();
            var updateService = App.GetService<IUpdateService>();
            var settingsService = App.GetService<ISettingsService>();
            var playerBar = App.GetService<PlayerBarViewModel>();
            bool isRussian = loc.CurrentLanguage != "en";

            bool isReady = update.IsReadyToInstall;
            string? downloadedPath = null;
            bool isDownloading = false;
            bool shouldInstallAndRestart = false;

            var accentBrush = GetBrush("AccentFillColorDefaultBrush");
            var secondaryTextBrush = GetBrush("TextFillColorSecondaryBrush");
            var primaryTextBrush = GetBrush("TextFillColorPrimaryBrush");
            var surfaceBaseBrush = GetBrush("SolidBackgroundFillColorBaseBrush") ?? GetBrush("LayerFillColorDefaultBrush");
            var cardDefaultBrush = GetBrush("CardBackgroundFillColorDefaultBrush");
            var cardSecondaryBrush = GetBrush("CardBackgroundFillColorSecondaryBrush");
            var strokeBrush = GetBrush("CardStrokeColorDefaultBrush");
            var accentButtonStyle = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var styleObj)
                ? styleObj as Style
                : null;

            // Header row: icon badge + title/meta + close X button
            var headerGrid = new Grid { ColumnSpacing = 12 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBadge = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(10),
                Background = cardDefaultBrush,
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = "\uE896",
                    FontSize = 16,
                    Foreground = accentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            headerGrid.Children.Add(iconBadge);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };

            var titleText = new TextBlock
            {
                Text = isReady
                    ? L(loc, "Update_Modal_TitleReady", isRussian, "Обновление готово", "Update Ready")
                    : L(loc, "Update_Modal_TitleAvailable", isRussian, "Доступно обновление", "Update Available"),
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = primaryTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            titleRow.Children.Add(titleText);

            // Subtitle metadata row
            var metaRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };

            var versionPill = new Border
            {
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(4),
                Background = cardDefaultBrush,
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = $"v{update.CurrentVersion} → v{update.LatestVersion}",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primaryTextBrush
                }
            };
            metaRow.Children.Add(versionPill);

            long sizeBytes = update.DownloadSizeBytes > 0 ? update.DownloadSizeBytes : update.FileSizeBytes;
            string sizeLabel = FormatSizeMb(sizeBytes, isRussian);
            string kindLabel = update.IsDeltaUpdate
                ? L(loc, "Update_Modal_DeltaLabel", isRussian, "Дельта-патч", "Delta patch")
                : L(loc, "Update_Modal_FullLabel", isRussian, "Полный пакет", "Full package");
            string metaInfoText = string.IsNullOrEmpty(sizeLabel) ? kindLabel : $"{kindLabel} • {sizeLabel}";

            var statusPillText = new TextBlock
            {
                Text = isReady
                    ? L(loc, "Update_Modal_ReadyStatus", isRussian, "Готово к установке", "Ready to install")
                    : metaInfoText,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = isReady ? accentBrush : secondaryTextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            metaRow.Children.Add(statusPillText);

            var headerTextStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            headerTextStack.Children.Add(titleRow);
            headerTextStack.Children.Add(metaRow);
            Grid.SetColumn(headerTextStack, 1);
            headerGrid.Children.Add(headerTextStack);

            var closeButton = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Top,
                Content = new FontIcon
                {
                    Glyph = "\uE711",
                    FontSize = 12,
                    Foreground = secondaryTextBrush
                }
            };
            ToolTipService.SetToolTip(closeButton, L(loc, "Update_Modal_Later", isRussian, "Позже", "Later"));
            CursorHelper.SetUseHandCursor(closeButton, true);
            Grid.SetColumn(closeButton, 2);
            headerGrid.Children.Add(closeButton);

            // Release notes card
            var notesRichText = new RichTextBlock
            {
                FontSize = 12.5,
                Foreground = secondaryTextBrush,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            MarkdownTextHelper.SetMarkdown(notesRichText, update.GetReleaseNotes(isRussian));

            var notesCard = new Border
            {
                Background = cardDefaultBrush ?? cardSecondaryBrush,
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 12, 16, 12),
                Child = new ScrollViewer
                {
                    MaxHeight = 250,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = notesRichText
                }
            };

            // Inline progress panel
            var progressBar = new ProgressBar
            {
                Maximum = 100,
                Value = 0,
                Height = 6,
                CornerRadius = new CornerRadius(3)
            };
            var progressLabel = new TextBlock
            {
                FontSize = 12,
                Foreground = secondaryTextBrush,
                TextWrapping = TextWrapping.Wrap
            };
            var progressPanel = new StackPanel
            {
                Spacing = 6,
                Visibility = Visibility.Collapsed
            };
            progressPanel.Children.Add(progressBar);
            progressPanel.Children.Add(progressLabel);

            // Custom Fluent 2 action footer (no clipped equal-width WinUI ContentDialog buttons)
            var skipLink = new HyperlinkButton
            {
                Content = L(loc, "Update_Modal_SkipVersion", isRussian, "Пропустить версию", "Skip version"),
                Padding = new Thickness(0),
                FontSize = 12,
                Foreground = secondaryTextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            CursorHelper.SetUseHandCursor(skipLink, true);

            var secondaryActionBtn = new Button
            {
                Height = 36,
                Padding = new Thickness(14, 0, 14, 0),
                CornerRadius = new CornerRadius(8),
                Content = L(loc, "Update_Modal_OnExit", isRussian, "При выходе", "On Exit"),
                Visibility = isReady ? Visibility.Visible : Visibility.Collapsed
            };
            CursorHelper.SetUseHandCursor(secondaryActionBtn, true);

            var primaryActionBtn = new Button
            {
                Height = 36,
                Padding = new Thickness(16, 0, 16, 0),
                CornerRadius = new CornerRadius(8),
                FontWeight = FontWeights.SemiBold,
                Style = accentButtonStyle
            };
            CursorHelper.SetUseHandCursor(primaryActionBtn, true);

            void RefreshActionButtons(bool readyState)
            {
                primaryActionBtn.Content = readyState
                    ? L(loc, "Update_Modal_InstallRestart", isRussian, "Обновить и перезапустить", "Update & Restart")
                    : L(loc, "Update_Modal_DownloadUpdate", isRussian, "Скачать и обновить", "Download & Update");
                secondaryActionBtn.Visibility = readyState ? Visibility.Visible : Visibility.Collapsed;
            }
            RefreshActionButtons(isReady);

            var rightButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            rightButtons.Children.Add(secondaryActionBtn);
            rightButtons.Children.Add(primaryActionBtn);

            var footerGrid = new Grid
            {
                ColumnSpacing = 12,
                Margin = new Thickness(0, 4, 0, 0)
            };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footerGrid.Children.Add(skipLink);
            Grid.SetColumn(rightButtons, 1);
            footerGrid.Children.Add(rightButtons);

            var contentStack = new StackPanel
            {
                Spacing = 14,
                MinWidth = 460,
                MaxWidth = 520
            };
            contentStack.Children.Add(headerGrid);
            contentStack.Children.Add(notesCard);
            contentStack.Children.Add(progressPanel);
            contentStack.Children.Add(footerGrid);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Content = contentStack,
                Background = surfaceBaseBrush,
                BorderBrush = strokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12)
            };

            // Override default WinUI ContentDialog grey surfaces so custom/OLED/Midnight themes match 1:1
            if (surfaceBaseBrush != null)
            {
                dialog.Resources["ContentDialogBackground"] = surfaceBaseBrush;
                dialog.Resources["ContentDialogTopOverlay"] = surfaceBaseBrush;
            }
            if (strokeBrush != null)
            {
                dialog.Resources["ContentDialogBorderBrush"] = strokeBrush;
            }
            dialog.Resources["ContentDialogCommandSpaceBackground"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            dialog.Resources["ContentDialogPadding"] = new Thickness(20, 20, 20, 20);

            closeButton.Click += (_, _) =>
            {
                if (!isDownloading) dialog.Hide();
            };

            dialog.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Escape && !isDownloading)
                {
                    e.Handled = true;
                    dialog.Hide();
                }
            };

            skipLink.Click += (_, _) =>
            {
                if (isDownloading) return;
                settingsService.SkippedUpdateVersion = update.LatestVersion;
                settingsService.Flush();
                string msg = string.Format(
                    L(loc, "Update_Toast_Skipped", isRussian, "Версия v{0} пропущена", "Skipped version v{0}"),
                    update.LatestVersion);
                playerBar.ShowToast(msg);
                dialog.Hide();
            };

            secondaryActionBtn.Click += (_, _) =>
            {
                if (!isReady || isDownloading) return;
                if (!updateService.ApproveInstallOnExit(update))
                {
                    playerBar.ShowToast(isRussian ? "Проверьте обновления ещё раз." : "Check for updates again.");
                    dialog.Hide();
                    return;
                }
                string msg = string.Format(
                    L(loc, "Update_Toast_OnExit", isRussian,
                        "Обновление v{0} установится автоматически при закрытии WinYandex",
                        "Update v{0} will install automatically when WinYandex closes"),
                    update.LatestVersion);
                playerBar.ShowToast(msg);
                dialog.Hide();
            };

            primaryActionBtn.Click += async (_, _) =>
            {
                if (isReady)
                {
                    shouldInstallAndRestart = true;
                    dialog.Hide();
                    return;
                }

                if (isDownloading) return;

                isDownloading = true;
                primaryActionBtn.IsEnabled = false;
                secondaryActionBtn.IsEnabled = false;
                closeButton.IsEnabled = false;
                skipLink.IsEnabled = false;
                progressPanel.Visibility = Visibility.Visible;
                progressBar.Value = 0;
                progressLabel.Text = isRussian ? "Подготовка к скачиванию..." : "Preparing download...";

                var progress = new Progress<(double Percentage, long DownloadedBytes, long TotalBytes)>(report =>
                {
                    App.MainDispatcherQueue?.TryEnqueue(() =>
                    {
                        progressBar.Value = report.Percentage;
                        string doneMb = (report.DownloadedBytes / 1048576.0).ToString("F1");
                        string totalMb = report.TotalBytes > 0 ? (report.TotalBytes / 1048576.0).ToString("F1") : "?";
                        progressLabel.Text = isRussian
                            ? $"Скачивание: {report.Percentage:F0}% ({doneMb} из {totalMb} МБ)"
                            : $"Downloading: {report.Percentage:F0}% ({doneMb} of {totalMb} MB)";
                    });
                });

                try
                {
                    downloadedPath = await updateService.DownloadUpdateAsync(update, progress);
                    isDownloading = false;
                    isReady = true;
                    shouldInstallAndRestart = true;
                    progressLabel.Text = isRussian ? "Перезапуск для установки..." : "Restarting to install...";
                    dialog.Hide();
                }
                catch (Exception ex)
                {
                    isDownloading = false;
                    progressPanel.Visibility = Visibility.Visible;
                    progressBar.Value = 0;
                    string errText = isRussian
                        ? $"Не удалось скачать обновление: {ex.Message}"
                        : $"Failed to download update: {ex.Message}";
                    progressLabel.Text = errText;
                    primaryActionBtn.IsEnabled = true;
                    secondaryActionBtn.IsEnabled = true;
                    closeButton.IsEnabled = true;
                    skipLink.IsEnabled = true;
                    playerBar.ShowToast(errText);
                }
            };

            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception showEx)
            {
                Debug.WriteLine($"[UpdateDialogHelper] ContentDialog.ShowAsync failed: {showEx.Message}");
                return false;
            }

            if (shouldInstallAndRestart)
            {
                try
                {
                    updateService.InstallAndRestart(update, downloadedPath);
                }
                catch (Exception ex)
                {
                    string errText = isRussian
                        ? $"Не удалось запустить установку: {ex.Message}"
                        : $"Failed to launch installer: {ex.Message}";
                    playerBar.ShowToast(errText);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UpdateDialogHelper] ShowUpdateDialogAsync error: {ex.Message}");
            return false;
        }
        finally
        {
            DialogLock.Release();
        }
    }
}
