using System;
using System.Globalization;
using System.Windows.Data;

namespace DeskSphere.App
{
    public class SliderTrackFillConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length != 4) return 0.0;
            if (values[0] is not double value) return 0.0;
            if (values[1] is not double minimum) return 0.0;
            if (values[2] is not double maximum) return 0.0;
            if (values[3] is not double trackWidth) return 0.0;

            if (maximum <= minimum) return 0.0;
            if (trackWidth <= 0) return 0.0;

            double ratio = (value - minimum) / (maximum - minimum);
            ratio = Math.Max(0, Math.Min(1, ratio));
            return trackWidth * ratio;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
