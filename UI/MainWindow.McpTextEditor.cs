using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.OnlineScores;
using ImageColorChanger.Services.TextEditor.Application.Models;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;
using WpfCanvas = System.Windows.Controls.Canvas;
using WpfPanel = System.Windows.Controls.Panel;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildCanvasMcpTextEditorState()
        {
            return new
            {
                project = _currentTextProject == null
                    ? null
                    : new
                    {
                        id = _currentTextProject.Id,
                        name = _currentTextProject.Name,
                        canvasWidth = _currentTextProject.CanvasWidth,
                        canvasHeight = _currentTextProject.CanvasHeight
                    },
                slide = _currentSlide == null
                    ? null
                    : new
                    {
                        id = _currentSlide.Id,
                        title = _currentSlide.Title,
                        sortOrder = _currentSlide.SortOrder,
                        splitMode = _currentSlide.SplitMode,
                        outputMode = _currentSlide.OutputMode.ToString()
                    },
                canvas = new
                {
                    width = GetCanvasMcpSlideSize().Width,
                    height = GetCanvasMcpSlideSize().Height,
                    units = "WPF DIP",
                    origin = "top-left",
                    actualWidth = EditorCanvas?.ActualWidth ?? 0,
                    actualHeight = EditorCanvas?.ActualHeight ?? 0
                },
                selectedTextBoxIds = GetActiveSelectedTextBoxes()
                    .Where(tb => tb?.Data != null)
                    .Select(tb => tb.Data.Id)
                    .ToArray(),
                textBoxes = _textBoxes
                    .Where(tb => tb?.Data != null)
                    .Select(BuildCanvasMcpTextBoxState)
                    .ToArray()
            };
        }

        private object BuildCanvasMcpTextBoxState(DraggableTextBox textBox)
        {
            var data = textBox.Data;
            return new
            {
                id = data.Id,
                slideId = data.SlideId,
                x = data.X,
                y = data.Y,
                width = data.Width,
                height = data.Height,
                fontFamily = data.FontFamily, fontSize = data.FontSize, fontColor = data.FontColor,
                textAlign = data.TextAlign, textVerticalAlign = data.TextVerticalAlign,
                isBold = data.IsBold, isItalic = data.IsItalic, isUnderline = data.IsUnderline,
                lineSpacing = data.LineSpacing, letterSpacing = data.LetterSpacing,
                zIndex = data.ZIndex,
                componentType = data.ComponentType ?? string.Empty,
                content = data.Content ?? string.Empty,
                isSelected = textBox.IsSelected,
                isEditing = textBox.IsInEditMode,
                panelZIndex = WpfPanel.GetZIndex(textBox)
            };
        }

        private CanvasMcpToolResponse SelectCanvasMcpTextBox(string tool, JsonElement arguments)
        {
            var textBox = RequireCanvasMcpTextBox(arguments);
            SelectSingleTextBox(textBox);
            textBox.Focus();
            return CanvasMcpToolResponse.Success(tool, "文本框已选中", BuildCanvasMcpTextBoxState(textBox));
        }

        private CanvasMcpToolResponse MoveCanvasMcpTextBox(string tool, JsonElement arguments)
        {
            var textBox = RequireCanvasMcpTextBox(arguments);
            if (IsCanvasMcpNoticeTextBox(textBox))
            {
                return CanvasMcpToolResponse.Failure(tool, "通知组件位置由参数控制，不能直接拖动。", "notice_locked");
            }

            double x = CanvasMcpArguments.GetRequiredDouble(arguments, "x");
            double y = CanvasMcpArguments.GetRequiredDouble(arguments, "y");
            var size = GetCanvasMcpSlideSize();
            if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 ||
                x + textBox.Data.Width > size.Width || y + textBox.Data.Height > size.Height)
                return CanvasMcpToolResponse.Failure(tool, "文本框位置应在实际画布内。", "out_of_bounds");

            textBox.Data.X = x;
            textBox.Data.Y = y;
            WpfCanvas.SetLeft(textBox, x);
            WpfCanvas.SetTop(textBox, y);
            MarkContentAsModified();
            RefreshCanvasMcpProjectionIfNeeded();

            return CanvasMcpToolResponse.Success(tool, "文本框已移动", BuildCanvasMcpTextBoxState(textBox));
        }

        private CanvasMcpToolResponse EnterCanvasMcpTextBoxEditMode(string tool, JsonElement arguments)
        {
            var textBox = RequireCanvasMcpTextBox(arguments);
            bool selectAll = CanvasMcpArguments.GetOptionalBoolean(arguments, "selectAll", false);
            SelectSingleTextBox(textBox);
            textBox.FocusTextBox(selectAll);

            return CanvasMcpToolResponse.Success(tool, "文本框已进入编辑模式", BuildCanvasMcpTextBoxState(textBox));
        }

        private CanvasMcpToolResponse SetCanvasMcpTextBoxText(string tool, JsonElement arguments)
        {
            var textBox = RequireCanvasMcpTextBox(arguments);
            string text = CanvasMcpArguments.GetRequiredString(arguments, "text");
            textBox.SetPlainTextContentFromAutomation(text);
            MarkContentAsModified();
            RefreshCanvasMcpProjectionIfNeeded();

            return CanvasMcpToolResponse.Success(tool, "文本框文本已更新", BuildCanvasMcpTextBoxState(textBox));
        }

        private async Task<CanvasMcpToolResponse> SaveCanvasMcpTextEditorStateAsync(
            string tool,
            CancellationToken cancellationToken)
        {
            if (_currentSlide == null)
            {
                return CanvasMcpToolResponse.Failure(tool, "当前没有打开幻灯片。", "no_active_slide");
            }
            _yongmuMcpRegistry.RequireCurrentCallAccess();
            if (_isSwitchingSlide) return CanvasMcpToolResponse.Failure(tool, "页面正在切换，请完成后再保存。", "state_conflict");
            int? projectId = _currentTextProject?.Id; int slideId = _currentSlide.Id;
            long revision = _textEditorContentRevision;

            var result = await SaveTextEditorStateAsync(
                SaveTrigger.Manual,
                _textBoxes.ToList(),
                persistAdditionalState: true,
                saveThumbnail: true,
                cancellationToken: cancellationToken);
            _yongmuMcpRegistry.RequireCurrentCallAccess();
            bool unchanged = projectId == _currentTextProject?.Id && slideId == _currentSlide?.Id && revision == _textEditorContentRevision;
            bool synchronized = false; string refreshError = null;
            if (result.Succeeded && result.ThumbnailSaved && unchanged)
            {
                BtnSaveTextProject.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);
                try { await RefreshSlideList(); synchronized = true; }
                catch (Exception ex) { refreshError = ex.Message; }
            }

            var data = new
            {
                result.Succeeded,
                trigger = result.Trigger.ToString(),
                result.TextElementsSaved,
                result.AdditionalStateSaved,
                result.ThumbnailSaved,
                result.ThumbnailPath,
                editorSynchronized = synchronized, hasNewerLocalEdits = !unchanged, refreshError,
                error = result.Exception?.Message
            };

            return result.Succeeded && result.ThumbnailSaved
                ? CanvasMcpToolResponse.Success(tool, "幻灯片状态已保存", data)
                : CanvasMcpToolResponse.Failure(tool, result.Exception?.Message ?? "保存失败", "save_failed", data);
        }

        private DraggableTextBox RequireCanvasMcpTextBox(JsonElement arguments)
        {
            int id = CanvasMcpArguments.GetRequiredInt32(arguments, "id");
            var textBox = _textBoxes.FirstOrDefault(tb => tb?.Data?.Id == id);
            if (textBox == null)
            {
                throw new InvalidOperationException($"未找到文本框 id={id}。");
            }

            return textBox;
        }

        private static bool IsCanvasMcpNoticeTextBox(DraggableTextBox textBox)
        {
            return string.Equals(textBox?.Data?.ComponentType, "Notice", StringComparison.OrdinalIgnoreCase);
        }

        private void RefreshCanvasMcpProjectionIfNeeded()
        {
            if (_projectionManager?.IsProjectionActive == true && _currentSlide != null && !_isProjectionLocked)
            {
                UpdateProjectionFromCanvas();
            }
        }
    }
}
