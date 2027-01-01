using System;
using System.Globalization;
using System.Windows.Data;
using ImageColorChanger.Services.Images;

namespace ImageColorChanger.UI.Converters
{
    /// <summary>滑条位置只用于交互；客户看到的是实际缩放比例，1倍为100%。</summary>
    public sealed class ImageZoomPercentageConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is double position
                ? $"{OriginalImageLayoutPolicy.SliderPercentToZoom(position) * 100:0.#}%"
                : "100%";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }
}
