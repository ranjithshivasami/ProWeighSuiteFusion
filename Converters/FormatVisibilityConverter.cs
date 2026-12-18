using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProWeighSuitePlatforms.Converters
{
    /// <summary>
    /// Returns Visibility.Visible when the bound value equals the ConverterParameter
    /// (case-insensitive string compare), otherwise Collapsed.
    /// Useful for showing/hiding UI based on a string-valued property such as QR format.
    /// </summary>
    public class FormatVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null)
                return Visibility.Collapsed;
            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
