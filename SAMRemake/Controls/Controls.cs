using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using SAMRemake.ViewModels;

namespace SAMRemake.Controls
{
    /// <summary>
    /// One tick per achievement: brass = unlocked, pewter = locked, teal = will change on save.
    /// The whole game's progress at a glance, in the header.
    /// </summary>
    public sealed class AchievementRail : FrameworkElement
    {
        private IReadOnlyList<AchievementItem> _items = Array.Empty<AchievementItem>();

        private static readonly Brush BrassBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD6, 0xAB, 0x52)));
        private static readonly Brush PewterBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0x4F, 0x48, 0x58)));
        private static readonly Brush TealBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x55, 0xB5, 0xA6)));
        private static readonly Brush TealLockBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0x55, 0xB5, 0xA6)));

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        public void SetItems(IReadOnlyList<AchievementItem> items)
        {
            _items = items ?? Array.Empty<AchievementItem>();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) =>
            new(double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width, 8);

        protected override void OnRender(DrawingContext dc)
        {
            var count = _items.Count;
            var width = ActualWidth;
            var height = ActualHeight;
            if (count == 0 || width <= 0)
            {
                dc.DrawRoundedRectangle(PewterBrush, null, new Rect(0, 0, width, height), 2, 2);
                return;
            }

            // Gaps only while ticks are wide enough to read as separate pieces.
            var gap = width / count >= 6 ? 2.0 : (width / count >= 3 ? 1.0 : 0.0);
            var tick = (width - gap * (count - 1)) / count;

            // Unlocked first, so the rail reads as a fill from left to right.
            var ordered = new List<AchievementItem>(_items);
            ordered.Sort((a, b) => Rank(a).CompareTo(Rank(b)));

            var x = 0.0;
            foreach (var item in ordered)
            {
                Brush brush = item.IsChanged
                    ? (item.IsUnlocked ? TealBrush : TealLockBrush)
                    : (item.IsUnlocked ? BrassBrush : PewterBrush);
                var rect = new Rect(x, 0, Math.Max(tick, 0.5), height);
                if (gap > 0)
                {
                    dc.DrawRoundedRectangle(brush, null, rect, 1.5, 1.5);
                }
                else
                {
                    dc.DrawRectangle(brush, null, rect);
                }
                x += tick + gap;
            }
        }

        private static int Rank(AchievementItem item) =>
            item.IsUnlocked ? (item.IsChanged ? 1 : 0) : (item.IsChanged ? 2 : 3);
    }

    public sealed class NullToCollapsed : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value == null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    public sealed class Invert : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is bool b ? !b : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is bool b ? !b : value;
    }
}
