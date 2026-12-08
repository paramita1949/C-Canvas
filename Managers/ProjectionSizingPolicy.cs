using System;
using ImageColorChanger.Core;

namespace ImageColorChanger.Managers
{
    /// <summary>
    /// 投影尺寸计算策略，隔离纯计算逻辑，避免 UI 管理器膨胀。
    /// </summary>
    public static class ProjectionSizingPolicy
    {
        public static (int width, int height) Calculate(
            int imageWidth,
            int imageHeight,
            double canvasWidth,
            double canvasHeight,
            bool isOriginalMode,
            OriginalDisplayMode originalDisplayMode,
            int originalTopScalePercent,
            double zoomRatio)
        {
            if (isOriginalMode)
            {
                return CalculateOriginalModeSize(
                    imageWidth,
                    imageHeight,
                    canvasWidth,
                    canvasHeight,
                    originalDisplayMode,
                    originalTopScalePercent,
                    zoomRatio);
            }

            return CalculateNormalModeSize(imageWidth, imageHeight, canvasWidth, zoomRatio);
        }

        private static (int width, int height) CalculateOriginalModeSize(
            int imageWidth, int imageHeight, double canvasWidth, double canvasHeight,
            OriginalDisplayMode originalDisplayMode, int originalTopScalePercent, double zoomRatio) =>
            Services.Images.OriginalImageLayoutPolicy.Calculate(imageWidth, imageHeight, canvasWidth,
                canvasHeight, originalDisplayMode, originalTopScalePercent, zoomRatio);

        private static (int width, int height) CalculateNormalModeSize(
            int imageWidth,
            int imageHeight,
            double canvasWidth,
            double zoomRatio)
        {
            double baseRatio = canvasWidth / imageWidth;
            double finalRatio = baseRatio * zoomRatio;
            int width = (int)(imageWidth * finalRatio);
            int height = (int)(imageHeight * finalRatio);
            return (width, height);
        }
    }
}
