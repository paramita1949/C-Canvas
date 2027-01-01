using System;
using System.Collections.Generic;
using System.Windows;
using ImageColorChanger.Database.Models.Enums;
using Point = System.Windows.Point;

namespace ImageColorChanger.Services.TextEditor.Rendering
{
    public static class SlideSplitGeometry
    {
        public static IReadOnlyList<(Point Start, Point End)> GetDividers(ViewSplitMode mode, double width, double height)
        {
            var result = new List<(Point, Point)>();
            foreach (var region in GetRegions(mode, width, height))
            {
                if (region.Left > 0) result.Add((new Point(region.Left, region.Top), new Point(region.Left, region.Bottom)));
                if (region.Top > 0) result.Add((new Point(region.Left, region.Top), new Point(region.Right, region.Top)));
            }
            return result;
        }

        public static IReadOnlyList<Rect> GetRegions(ViewSplitMode mode, double width, double height)
        {
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
                throw new ArgumentException("画布尺寸无效。");
            double w = width / 2, h = height / 2;
            return mode switch
            {
                ViewSplitMode.Single => new[] { new Rect(0, 0, width, height) },
                ViewSplitMode.Horizontal => new[] { new Rect(0, 0, w, height), new Rect(w, 0, w, height) },
                ViewSplitMode.Vertical => new[] { new Rect(0, 0, width, h), new Rect(0, h, width, h) },
                ViewSplitMode.Quad => new[] { new Rect(0, 0, w, h), new Rect(w, 0, w, h), new Rect(0, h, w, h), new Rect(w, h, w, h) },
                ViewSplitMode.TripleSplit => new[] { new Rect(0, 0, w, h), new Rect(0, h, w, h), new Rect(w, 0, w, height) },
                _ when (int)mode < 0 => Array.Empty<Rect>(),
                _ => throw new ArgumentException("分割模式无效。")
            };
        }
    }
}
