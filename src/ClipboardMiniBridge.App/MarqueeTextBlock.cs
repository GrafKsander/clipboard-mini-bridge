using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ClipboardMiniBridge;

/// <summary>
/// Keeps long option labels on one line and scrolls only the text when it
/// exceeds the available width.
/// </summary>
public sealed class MarqueeTextBlock : TextBlock
{
    private readonly TranslateTransform _translation = new();

    static MarqueeTextBlock()
    {
        TextProperty.OverrideMetadata(
            typeof(MarqueeTextBlock),
            new FrameworkPropertyMetadata(string.Empty, OnTextChanged));
    }

    public MarqueeTextBlock()
    {
        TextWrapping = TextWrapping.NoWrap;
        ClipToBounds = true;
        RenderTransform = _translation;
        Loaded += (_, _) => ScheduleUpdate();
        Unloaded += (_, _) => StopAnimation();
        SizeChanged += (_, _) => ScheduleUpdate();

        RegisterLayoutProperty(FontSizeProperty);
        RegisterLayoutProperty(FontFamilyProperty);
        RegisterLayoutProperty(FontStyleProperty);
        RegisterLayoutProperty(FontWeightProperty);
        RegisterLayoutProperty(FontStretchProperty);
        RegisterLayoutProperty(ForegroundProperty);
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is MarqueeTextBlock control)
        {
            control.ScheduleUpdate();
        }
    }

    private void RegisterLayoutProperty(DependencyProperty property)
    {
        DependencyPropertyDescriptor
            .FromProperty(property, typeof(MarqueeTextBlock))?
            .AddValueChanged(this, (_, _) => ScheduleUpdate());
    }

    private void ScheduleUpdate()
    {
        if (!IsLoaded)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateAnimation));
    }

    private void UpdateAnimation()
    {
        StopAnimation();

        if (string.IsNullOrEmpty(Text) || ActualWidth <= 0 || !IsVisible)
        {
            return;
        }

        var formatted = new FormattedText(
            Text,
            CultureInfo.CurrentUICulture,
            FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize,
            Foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

        var overflow = formatted.WidthIncludingTrailingWhitespace - ActualWidth;
        if (overflow <= 2)
        {
            return;
        }

        var seconds = Math.Clamp(overflow / 28.0, 3.5, 12.0);
        var animation = new DoubleAnimation
        {
            From = 0,
            To = -overflow,
            Duration = TimeSpan.FromSeconds(seconds),
            BeginTime = TimeSpan.FromSeconds(1),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        };

        _translation.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopAnimation()
    {
        _translation.BeginAnimation(TranslateTransform.XProperty, null);
        _translation.X = 0;
    }
}
