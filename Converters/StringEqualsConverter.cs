using System;
using System.Globalization;
using System.Windows.Data;

namespace ProWeighSuitePlatforms.Converters
{
    /// <summary>
    /// Returns true when the bound value equals the ConverterParameter (case-insensitive string compare).
    /// Use for binding RadioButton IsChecked to a string-valued property.
    /// </summary>
    public class StringEqualsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null) return false;
            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool boolValue && boolValue && parameter != null)
                return parameter.ToString() ?? string.Empty;
            return Binding.DoNothing;
        }
    }
}
