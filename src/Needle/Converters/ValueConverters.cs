using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Needle.Models;

namespace Needle.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool flag = value is bool b && b;
            bool invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
            if (invert) flag = !flag;
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is Visibility v && v == Visibility.Visible;
    }

    public class NullToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool isNull = value == null || (value is string s && string.IsNullOrWhiteSpace(s));
            bool invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
            if (invert) isNull = !isNull;
            return isNull ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>Visible when a count or collection is not empty; ConverterParameter=invert flips it.</summary>
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            int count = value switch
            {
                int i => i,
                long l => (int)l,
                ICollection collection => collection.Count,
                _ => 0
            };
            bool visible = count > 0;
            bool invert = string.Equals(parameter as string, "invert", StringComparison.OrdinalIgnoreCase);
            if (invert) visible = !visible;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>Visible when the value's text equals ConverterParameter.</summary>
    public class TextEqualsToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool equal = string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
            return equal ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public class EnumEqualsConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return false;
            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is bool b && b && parameter != null)
                return Enum.Parse(targetType, parameter.ToString()!, true);
            return Binding.DoNothing;
        }
    }

    public class TimeSecondsConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            double seconds = 0;
            if (value is double d) seconds = d;
            else if (value is int i) seconds = i;
            if (!double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds)
                seconds = 0;

            var ts = TimeSpan.FromSeconds(seconds);
            return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : ts.ToString(@"m\:ss");
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public class RepeatModeTooltipConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is RepeatMode mode)
            {
                return mode switch
                {
                    RepeatMode.All => "Repeat all (R)",
                    RepeatMode.One => "Repeat one (R)",
                    _ => "Repeat off (R)"
                };
            }
            return "Repeat off (R)";
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public class BarFractionToWidthConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is not double fraction || values[1] is not double maxWidth)
                return 0d;

            if (!double.IsFinite(fraction) || !double.IsFinite(maxWidth) || maxWidth <= 0)
                return 0d;

            fraction = Math.Clamp(fraction, 0.04, 1.0);
            return fraction * maxWidth;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => Array.Empty<object>();
    }

    /// <summary>
    /// One-based position of an item in its list, for the number column of a track row.
    /// AlternationIndex cannot be used: with virtualization it resets per container batch,
    /// so numbers wrap back to 1 in the middle of a long list.
    /// </summary>
    public class RowNumberConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
        {
            if (values.Length >= 2 && values[0] is ItemsControl items && values[1] != null)
            {
                var index = items.Items.IndexOf(values[1]);
                if (index >= 0)
                    return (index + 1).ToString(culture);
            }
            return string.Empty;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
            => Array.Empty<object>();
    }

    /// <summary>
    /// Fits as many tiles as possible into an available width. ConverterParameter is
    /// "minimum tile width;outer gap", e.g. "170;20".
    /// </summary>
    public class TileWidthConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            double min = 170, gap = 20;
            var parts = (parameter as string)?.Split(';');
            if (parts is { Length: 2 })
            {
                if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out min) || !double.IsFinite(min) || min <= 0)
                    min = 170;
                if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out gap) || !double.IsFinite(gap) || gap < 0)
                    gap = 20;
            }

            if (value is not double width || !double.IsFinite(width) || width <= 0)
                return min;

            var columns = Math.Max(1, (int)Math.Floor((width + gap) / (min + gap)));
            return Math.Max(min, (width - gap * (columns - 1)) / columns);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>Up to two initials for an artist or album name, used where no picture exists.</summary>
    public class InitialsConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var text = (value as string)?.Trim();
            if (string.IsNullOrEmpty(text))
                return "·";

            var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var taken = new List<string>(2);
            foreach (var word in words)
            {
                if (taken.Count == 0 && word.Length <= 3 && word.EndsWith(",", StringComparison.Ordinal))
                    continue; // "The," / "A," prefixes such as "Beatles, The"
                var c = word[0];
                if (char.IsLetterOrDigit(c))
                    taken.Add(c.ToString().ToUpperInvariant());
                if (taken.Count == 2)
                    break;
            }

            return taken.Count == 0 ? "·" : string.Concat(taken);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>True only for the row at CurrentQueueIndex, using its container index so
    /// duplicate queue entries do not all light up as playing.</summary>
    public class QueueRowIsCurrentConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is not DependencyObject container || values[1] is not int currentIndex)
                return false;
            var itemsControl = ItemsControl.ItemsControlFromItemContainer(container);
            if (itemsControl == null)
                return false;
            var index = itemsControl.ItemContainerGenerator.IndexFromContainer(container);
            return index >= 0 && index == currentIndex;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => Array.Empty<object>();
    }

    /// <summary>"3 plays", "1 play": a count followed by a noun that agrees with it.</summary>
    public class CountTextConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var count = value switch
            {
                int i => i,
                long l => l > int.MaxValue ? int.MaxValue : (int)Math.Max(0, l),
                double d => !double.IsFinite(d) || d >= int.MaxValue ? int.MaxValue : (int)Math.Max(0, d),
                _ => 0
            };
            var noun = parameter as string ?? "item";
            return $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
