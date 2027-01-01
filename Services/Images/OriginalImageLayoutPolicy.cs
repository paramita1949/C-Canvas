using System;
using ImageColorChanger.Core;

namespace ImageColorChanger.Services.Images
{
    /// <summary>主图和投影共同使用的原图尺寸、范围与对齐规则。只计算，不操作 UI。</summary>
    public static class OriginalImageLayoutPolicy
    {
        public static int NormalizeTopPercent(int value)
        {
            int clamped = Math.Clamp(value, 60, 100);
            return 60 + (int)Math.Round((clamped - 60) / 5.0) * 5;
        }

        public static double NormalizeZoom(double value) => double.IsFinite(value)
            ? Math.Clamp(value, Constants.MinZoomRatio, Constants.MaxZoomRatio) : 1.0;

        // 0–100 为连续调节位置：保留原有 0.1–10 倍范围，50 对应默认大小。
        public static double SliderPercentToZoom(double percent)
        {
            percent = double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 50;
            return NormalizeZoom(Constants.MinZoomRatio * Math.Pow(
                Constants.MaxZoomRatio / Constants.MinZoomRatio, percent / 100.0));
        }

        public static double ZoomToSliderPercent(double zoom) => Math.Clamp(100 *
            Math.Log(NormalizeZoom(zoom) / Constants.MinZoomRatio) /
            Math.Log(Constants.MaxZoomRatio / Constants.MinZoomRatio), 0, 100);

        public static OriginalDisplayMode NormalizeMode(OriginalDisplayMode value) =>
            Enum.IsDefined(value) ? value : OriginalDisplayMode.Fit;

        public static bool ShouldAlignTop(bool original, bool scorePage, OriginalDisplayMode mode) =>
            original && (scorePage || mode == OriginalDisplayMode.FitTop);

        public static (int width, int height) Calculate(int imageWidth, int imageHeight,
            double canvasWidth, double canvasHeight, OriginalDisplayMode mode, int topPercent, double zoom = 1.0)
        {
            if (imageWidth <= 0 || imageHeight <= 0 || !double.IsFinite(canvasWidth) ||
                !double.IsFinite(canvasHeight) || canvasWidth <= 0 || canvasHeight <= 0) return (0, 0);
            mode = NormalizeMode(mode);
            double ratio = mode == OriginalDisplayMode.Stretch
                ? canvasHeight / imageHeight : Math.Min(canvasWidth / imageWidth, canvasHeight / imageHeight);
            if (ratio >= 1)
            {
                double area = canvasWidth * canvasHeight / ((double)imageWidth * imageHeight);
                double limit = area > Constants.AreaRatioThreshold16X ? Constants.OriginalModeMaxScaleArea16X :
                    area > Constants.AreaRatioThreshold9X ? Constants.OriginalModeMaxScaleArea9X :
                    area > Constants.AreaRatioThreshold4X ? Constants.OriginalModeMaxScaleArea4X :
                    Constants.OriginalModeMaxScaleDefault;
                ratio = Math.Min(ratio, limit);
            }
            if (mode == OriginalDisplayMode.FitTop) ratio *= NormalizeTopPercent(topPercent) / 100.0;
            double scale = NormalizeZoom(zoom);
            // 主屏先生成基准尺寸再应用 LayoutTransform；投影使用完全相同的取整顺序。
            int baseWidth = Math.Max(1, (int)(mode == OriginalDisplayMode.Stretch ? canvasWidth : imageWidth * ratio));
            int baseHeight = Math.Max(1, (int)(imageHeight * ratio));
            return (Math.Max(1, (int)(baseWidth * scale)), Math.Max(1, (int)(baseHeight * scale)));
        }
    }
}
