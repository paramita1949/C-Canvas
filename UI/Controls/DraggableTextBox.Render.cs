using System;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Core;
using ImageColorChanger.Utils;
using WpfBorder = System.Windows.Controls.Border;
using WpfCanvas = System.Windows.Controls.Canvas;
using WpfGrid = System.Windows.Controls.Grid;
using WpfImage = System.Windows.Controls.Image;
using WpfPanel = System.Windows.Controls.Panel;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfThumb = System.Windows.Controls.Primitives.Thumb;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKey = System.Windows.Input.Key;
using WpfMouseButton = System.Windows.Input.MouseButton;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfRect = System.Windows.Rect;

namespace ImageColorChanger.UI.Controls
{
    public partial class DraggableTextBox
    {
        #region 渲染输出

        public System.Windows.Media.Imaging.BitmapSource GetRenderedBitmap(double scaleX = 1.0, double scaleY = 1.0, double textOffsetX = 0.0)
        {
            Dispatcher.VerifyAccess();
            if (_border == null) return null;
            if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0 || !double.IsFinite(textOffsetX))
                throw new ArgumentOutOfRangeException(nameof(scaleX), "渲染缩放与文字位移须为有效有限值。");

            var previousTransform = _richTextBox?.RenderTransform;
            var previousCache = _richTextBox?.CacheMode;
            bool appliedNoticeOffset = _richTextBox != null && Math.Abs(textOffsetX) > 0.01;
            var textSlot = _richTextBox == null ? default(WpfRect) :
                System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(_richTextBox);
            try
            {
                if (appliedNoticeOffset)
                {
                    // RenderTransform is incorporated into the visual transform during ArrangeCore.
                    // A detached tree has no presentation-source layout pass to do that for us.
                    // Explicitly arrange the same slot before RTB; do not pump the dispatcher or change PNG metadata.
                    _richTextBox.SetCurrentValue(System.Windows.UIElement.CacheModeProperty, null);
                    _richTextBox.SetCurrentValue(System.Windows.UIElement.RenderTransformProperty,
                        new System.Windows.Media.TranslateTransform(textOffsetX, 0));
                    ArrangeTextForBitmapCapture(textSlot);
                }
                _border.UpdateLayout();
                int physicalWidth = Math.Max(1, (int)Math.Ceiling(ActualWidth * scaleX));
                int physicalHeight = Math.Max(1, (int)Math.Ceiling(ActualHeight * scaleY));
                var target = new System.Windows.Media.Imaging.RenderTargetBitmap(physicalWidth, physicalHeight,
                    96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                if (Math.Abs(scaleX - 1.0) < 0.01 && Math.Abs(scaleY - 1.0) < 0.01)
                {
                    target.Render(_border);
                    return target;
                }
                var visual = new System.Windows.Media.DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    var brush = new System.Windows.Media.VisualBrush(_border)
                    {
                        Stretch = System.Windows.Media.Stretch.None,
                        ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute,
                        Viewbox = new WpfRect(0, 0, ActualWidth, ActualHeight)
                    };
                    context.PushTransform(new System.Windows.Media.ScaleTransform(scaleX, scaleY));
                    context.DrawRectangle(brush, null, new WpfRect(0, 0, ActualWidth, ActualHeight));
                    context.Pop();
                }
                target.Render(visual);
                return target;
            }
            finally
            {
                if (appliedNoticeOffset)
                {
                    // Restore both the property and its arranged visual state before returning to the live renderer.
                    _richTextBox.SetCurrentValue(System.Windows.UIElement.RenderTransformProperty, previousTransform);
                    _richTextBox.SetCurrentValue(System.Windows.UIElement.CacheModeProperty, previousCache);
                    ArrangeTextForBitmapCapture(textSlot);
                }
            }
        }

        private void ArrangeTextForBitmapCapture(WpfRect slot)
        {
            _richTextBox.InvalidateArrange();
            _richTextBox.Arrange(slot);
            _richTextBox.InvalidateVisual();
            _richTextBox.UpdateLayout();
            _border.InvalidateVisual();
            _border.UpdateLayout();
        }

        #endregion
    }
}


