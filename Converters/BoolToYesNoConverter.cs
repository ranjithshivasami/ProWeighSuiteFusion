using System;
using System.Globalization;
using System.Windows.Data;

namespace ProWeighSuitePlatforms.Converters
{
    /// <summary>Renders a boolean as Yes/No for read-only grids.</summary>
    public class BoolToYesNoConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool flag && flag ? "Yes" : "No";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }
}
