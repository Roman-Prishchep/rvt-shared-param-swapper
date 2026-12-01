using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace RvtParamSwapper.App.UI
{
    /// <summary>
    /// Reusable lightweight click-to-read "(i)" help popup helper shared across standalone desktop windows.
    /// </summary>
    public static class HelpPopupHelper
    {
        private static Popup? _activePopup;

        public static void ShowInfo(FrameworkElement anchor, string title, string description)
        {
            if (_activePopup != null)
            {
                _activePopup.IsOpen = false;
                _activePopup = null;
            }

            var popup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                VerticalOffset = 4
            };

            var closeBtn = new Button
            {
                Content = "✕",
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                FontWeight = FontWeights.Bold,
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Top
            };
            closeBtn.Click += (_, _) => popup.IsOpen = false;

            var headerGrid = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(closeBtn, Dock.Right);
            headerGrid.Children.Add(closeBtn);
            headerGrid.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });

            var bodyBlock = new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            };

            var stack = new StackPanel();
            stack.Children.Add(headerGrid);
            stack.Children.Add(bodyBlock);

            var card = new Border
            {
                MaxWidth = 400,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(4),
                Child = stack,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 14,
                    ShadowDepth = 3,
                    Opacity = 0.18
                }
            };

            popup.Child = card;
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activePopup, popup))
                {
                    _activePopup = null;
                }
            };

            _activePopup = popup;
            popup.IsOpen = true;
        }

        public static void ShowByKey(object? sender, IReadOnlyDictionary<string, (string Title, string Body)> helpMap)
        {
            if (sender is FrameworkElement fe &&
                fe.Tag is string key &&
                helpMap.TryGetValue(key, out var entry))
            {
                ShowInfo(fe, entry.Title, entry.Body);
            }
        }
    }
}
