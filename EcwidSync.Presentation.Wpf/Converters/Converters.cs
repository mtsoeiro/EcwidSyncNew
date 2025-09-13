using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace EcwidSync.Presentation.Converters
{
    // true se value != null (útil para IsEnabled)
    public sealed class NullToBoolConverter : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var notNull = value is not null;
            return Invert ? !notNull : notNull;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    // Boolean -> Visibility, suporta "Invert" via ConverterParameter
    public sealed class BooleanToVisibilityConverterEx : IValueConverter
    {
        public bool CollapseWhenFalse { get; set; } = true;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var b = value is bool v && v;

            var invert = parameter is string s &&
                         s.Equals("Invert", StringComparison.OrdinalIgnoreCase);
            if (invert) b = !b;

            if (b) return Visibility.Visible;
            return CollapseWhenFalse ? Visibility.Collapsed : Visibility.Hidden;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class InverseBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : DependencyProperty.UnsetValue;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : DependencyProperty.UnsetValue;
    }

}


