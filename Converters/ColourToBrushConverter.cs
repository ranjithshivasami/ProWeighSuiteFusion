using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ProWeighSuitePlatforms.Converters
{
    public class ColourToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return Brushes.Gray;

            string colour = value.ToString()?.Trim();
            if (string.IsNullOrEmpty(colour)) return Brushes.Gray;

            switch (colour.ToLowerInvariant())
            {
                case "orange": return new SolidColorBrush(Color.FromArgb(255, 242, 140, 30));
                case "blue": return new SolidColorBrush(Color.FromArgb(255, 47, 126, 230));
                case "mixed": return new SolidColorBrush(Color.FromArgb(255, 123, 97, 255));
                case "virtual": return Brushes.Gray;
                default: return Brushes.Gray;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}