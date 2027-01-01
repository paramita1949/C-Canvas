using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows.Threading;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.UI.Controls.Common;
using System.Windows.Controls.Primitives;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ImageColorChanger.Services.OnlineScores;
using SkiaSharp;
using SkiaSharp.Views.WPF;
using SkiaSharp.Views.Desktop;
using Brush = System.Windows.Media.Brush;
using Panel = System.Windows.Controls.Panel;
using FontFamily = System.Windows.Media.FontFamily;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using Application = System.Windows.Application;
using TextBox = System.Windows.Controls.TextBox;
using ToolTip = System.Windows.Controls.ToolTip;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Cursors = System.Windows.Input.Cursors;

namespace ImageColorChanger.UI
{
    /// <summary>主图片区原位编辑会话。Surface 贴在原图上，Toolbar 与按需弹层不参与图片布局。</summary>
    public sealed class StructuredScoreCanvasEditor : Grid, IDisposable
    {
        private readonly IReadOnlyList<StructuredScoreCanvasPage> pages;
        private readonly StructuredScoreCanvasEdits draft;
        private readonly SKElement surface;
        private readonly TextBlock selectionText, pageText, status, scaleHint;
        private readonly TextBox scale;
        private Popup palette;
        private readonly Button colorButton;
        private readonly Border scaleBox, scaleUnderline;
        private readonly ToolTip scaleTip;
        private bool sizeInvalid;
        private SKBitmap scene;
        private int sceneRevision = -1;
        private bool sceneDragging;
        private string savedState, dirtyState;
        private long dirtyRevision = -1;
        private readonly DispatcherTimer wheelTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
        private Dictionary<string, StructuredScoreCanvasEdit> wheelBefore;
        private StructuredScoreCanvasElement[] selectedElements = Array.Empty<StructuredScoreCanvasElement>();
        private readonly SKColor background;
        private readonly Stack<Change> undo = new(), redo = new();
        private int pageIndex;
        private StructuredScoreCanvasElement selected;
        private readonly HashSet<string> selectedIds = new(StringComparer.Ordinal);
        private readonly HashSet<TextBox> changedFields = new();
        private Dictionary<string, StructuredScoreCanvasEdit> dragBefore;
        private string[] selectionBefore;
        private SKPoint dragStart, marqueeEnd;
        private bool loading, dragging, marqueeSelecting, marqueeAdditive;
        private SKRect dragBounds;
        private bool dragMoved;
        private readonly record struct AlignmentAnchor(float Coordinate, float Start, float End, bool Center = false);
        private readonly record struct AlignmentIndex(AlignmentAnchor[] Edges, AlignmentAnchor[] Centers);
        private readonly record struct AlignmentGuide(float Coordinate, float Start, float End, float Adjustment);
        private AlignmentIndex verticalAnchors, horizontalAnchors;
        private AlignmentGuide? verticalGuide, horizontalGuide;
        private bool disposed, saving;
        private StructuredScoreCanvasElement hovered;
        private readonly record struct ElementChange(string Id, StructuredScoreCanvasEdit Before, StructuredScoreCanvasEdit After);
        private readonly record struct Change(int Page, ElementChange[] Elements, string[] BeforeSelection, string[] AfterSelection);
        private readonly record struct ChorusMember(StructuredScoreCanvasPage Page, StructuredScoreCanvasElement Element);
        private readonly Dictionary<string, ChorusMember> canvasMembers;
        private readonly Dictionary<string, ChorusMember[][]> repeatedChoruses;
        private string chorusSyncNotice = "";
        private StructuredScoreCanvasPage Page => pages[pageIndex];
        private StructuredScoreCanvasElement[] Selection => selectedElements;
        public FrameworkElement Surface => surface;
        public FrameworkElement Toolbar { get; }
        public Func<Task<bool>> SaveRequested { get; set; }
        public string InheritedColor { get; set; } = "#000000";
        public ImageColorChanger.Services.Interfaces.IUiSettingsStore SettingsStore { get; set; }
        public event EventHandler CloseRequested;
        public event EventHandler PageChanged;
        public int PageIndex => pageIndex;
        public int PageWidth => Page.Width;
        public int PageHeight => Page.Height;
        public SKRect SelectedBounds => SelectionBounds(Selection);
        // Portable appearance is immutable during editing; compare only small edit profiles.
        public bool IsDirty
        {
            get
            {
                if (changedFields.Count > 0) return true;
                long revision = pages.Sum(p => (long)p.Revision);
                if (revision != dirtyRevision) { dirtyState = JsonSerializer.Serialize(draft.Profiles); dirtyRevision = revision; }
                return dirtyState != savedState;
            }
        }
        public void MarkSaved(StructuredScoreCanvasEdits stored = null)
        {
            if (stored != null)
            {
                draft.Portable = stored.Portable; draft.PresetPortableCanvases = stored.PresetPortableCanvases;
                draft.LongPagePortableCanvases = stored.LongPagePortableCanvases; draft.SchemaVersion = stored.SchemaVersion;
            }
            savedState = dirtyState = JsonSerializer.Serialize(draft.Profiles); dirtyRevision = pages.Sum(p => (long)p.Revision);
        }
        public void SetInteractionEnabled(bool enabled)
        {
            if (disposed) return; Toolbar.IsEnabled = surface.IsEnabled = enabled;
            if (!enabled) { EndDrag(); palette?.SetCurrentValue(Popup.IsOpenProperty, false); scaleTip.IsOpen = false; }
        }
        public StructuredScoreCanvasEdits CreateSavedEdits(StructuredScoreDocument document)
        {
            EndWheel(); EndDrag(); if (!ApplyProperties()) throw new ScoreIntegrationException("画布属性无效，未保存。");
            var copy = draft.Clone(); document.CanvasEdits = copy;
            if (copy.GetMatchingPortable(document) == null)
                copy.CapturePortable(document, pages, background, CancellationToken.None);
            copy.UpdateChorusLinks(document, pages);
            return copy;
        }

        public Task<StructuredScoreCanvasEdits> CreateSavedEditsAsync(StructuredScoreDocument document)
        {
            EndWheel(); EndDrag(); if (!ApplyProperties()) throw new ScoreIntegrationException("画布属性无效，未保存。");
            // Host freezes the session until saving ends; background capture never races live edits/disposal.
            return Task.Run(() =>
            {
                var copy = draft.Clone(); document.CanvasEdits = copy;
                if (copy.GetMatchingPortable(document) == null)
                    copy.CapturePortable(document, pages, background, CancellationToken.None);
                copy.UpdateChorusLinks(document, pages);
                return copy;
            });
        }

        public StructuredScoreCanvasEditor(IReadOnlyList<StructuredScoreCanvasPage> pages, StructuredScoreCanvasEdits edits, string profileKey, SKColor background, int initialPage = 0)
        {
            if (pages == null || pages.Count == 0) throw new ScoreIntegrationException("没有可编辑的谱面。");
            this.pages = pages; this.background = background;
            draft = edits?.Clone() ?? new(); draft.Validate();
            var profile = draft.Profile(profileKey);
            foreach (var page in pages) page.Rebind(profile);
            canvasMembers = pages.SelectMany(p => p.Elements.Select(e => new ChorusMember(p, e))).ToDictionary(m => m.Element.Id, StringComparer.Ordinal);
            repeatedChoruses = new(StringComparer.Ordinal);
            foreach (var group in canvasMembers.Values.Where(m => m.Element.ChorusLink != null).GroupBy(m => m.Element.ChorusLink.Group))
            {
                var occurrences = group.GroupBy(m => m.Element.ChorusLink.Occurrence)
                    .Select(g => g.OrderBy(m => m.Element.ChorusLink.Index).ToArray()).ToArray();
                if (occurrences.Length < 2 || occurrences.Any(g => g.Select(m => m.Element.ChorusLink.Index).Distinct().Count() != g.Length)) continue;
                if (occurrences.Skip(1).Any(g => !g.Select(m => m.Element.ChorusLink.Index).SequenceEqual(occurrences[0].Select(m => m.Element.ChorusLink.Index)))) continue;
                // Frozen split pages or malformed/ambiguous correspondence must not be guessed.
                string Shape(ChorusMember[] members) => StructuredScoreChorusLink.Fingerprint(
                    members.Select(m => (m.Element.Kind, m.Element.Label, m.Element.OriginalBounds)), "canvas-chorus");
                if (occurrences.Select(Shape).Distinct().Count() != 1) continue;
                repeatedChoruses[group.Key] = occurrences;
            }
            pageIndex = Math.Clamp(initialPage, 0, pages.Count - 1);
            wheelTimer.Tick += (_, _) => EndWheel();
            var tools = new WrapPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(IconAction("框选 / 拖动自动对齐；Alt 临时关闭吸附", "IconLucideMousePointer", () => surface.Focus()));
            tools.Children.Add(IconAction("撤销", "IconLucideUndo2", Undo));
            tools.Children.Add(IconAction("重做", "IconLucideUndo2", Redo, mirror: true));
            tools.Children.Add(IconAction("删除", "IconLucideTrash2", DeleteSelection));
            tools.Children.Add(IconAction("重置", "IconLucideRefreshCw", ResetAll));
            tools.Children.Add(ToolSeparator());
            var sizeGrid = new Grid(); sizeGrid.ColumnDefinitions.Add(new ColumnDefinition());
            sizeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            scale = new TextBox { Text = "100", MinWidth = 46, Height = 32, FontSize = 14,
                TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(2, 0, 2, 0) };
            // Reuse the real TextBox editing/IME/selection behavior without its themed form chrome.
            var inputHost = new FrameworkElementFactory(typeof(ScrollViewer)); inputHost.Name = "PART_ContentHost";
            inputHost.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            inputHost.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            inputHost.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            scale.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = inputHost };
            scale.SetResourceReference(TextBox.CaretBrushProperty, "BrushMediaDialogText");
            scale.SetResourceReference(TextBox.SelectionBrushProperty, "BrushMediaDialogSelected");
            System.Windows.Automation.AutomationProperties.SetName(scale, "元素大小百分比");
            scaleHint = new TextBlock { Text = "—", HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, FontSize = 12, IsHitTestVisible = false };
            scaleHint.SetResourceReference(TextBlock.ForegroundProperty, "BrushMediaDialogMuted");
            var unit = new TextBlock { Text = "%", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, IsHitTestVisible = false };
            sizeGrid.Children.Add(scale); sizeGrid.Children.Add(scaleHint); sizeGrid.Children.Add(unit); Grid.SetColumn(unit, 1);
            scaleUnderline = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(6, 0, 6, 3), Opacity = 0, IsHitTestVisible = false };
            Grid.SetColumnSpan(scaleUnderline, 2); sizeGrid.Children.Add(scaleUnderline);
            scaleBox = new Border { Child = sizeGrid, Width = 78, Height = 36, Margin = new Thickness(4, 0, 4, 0),
                Padding = new Thickness(2, 0, 2, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            scaleBox.MouseEnter += (_, _) => UpdateSizeCue(); scaleBox.MouseLeave += (_, _) => UpdateSizeCue();
            selectionText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
            var hint = new StackPanel { MaxWidth = 280 }; hint.Children.Add(selectionText);
            hint.Children.Add(new TextBlock { Text = "大小 10%～500%；回车或失焦应用，Esc 取消。\n画布滚轮调整大小；Ctrl+滚轮缩放图片。", Margin = new Thickness(0, 6, 0, 0) });
            hint.Children.Add(status); scaleTip = new ToolTip { Content = hint, Placement = PlacementMode.Bottom, PlacementTarget = scaleBox };
            scaleBox.ToolTip = scaleTip;
            scale.TextChanged += (_, _) =>
            {
                scaleHint.Visibility = string.IsNullOrEmpty(scale.Text) ? Visibility.Visible : Visibility.Collapsed;
                if (!loading) { changedFields.Add(scale); scaleTip.IsOpen = false; sizeInvalid = false; UpdateSizeCue(); }
            };
            scale.GotKeyboardFocus += (_, _) =>
            {
                EndWheel(); EndDrag(); palette?.SetCurrentValue(Popup.IsOpenProperty, false);
                UpdateSizeCue();
                Dispatcher.BeginInvoke(new Action(() => { if (scale.IsKeyboardFocusWithin) scale.SelectAll(); }), DispatcherPriority.Input);
            };
            scale.LostKeyboardFocus += (_, _) =>
            {
                scaleTip.IsOpen = false;
                if (!loading && !disposed && !ApplyProperties()) RefreshSelection();
                UpdateSizeCue();
            };
            scale.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { if (ApplyProperties()) surface.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { RefreshSelection(); surface.Focus(); e.Handled = true; }
            };
            tools.Children.Add(scaleBox);
            colorButton = IconAction("颜色", "IconLucidePalette", ChooseColor); tools.Children.Add(colorButton);
            tools.Children.Add(ToolSeparator());
            tools.Children.Add(IconAction("上一页", "IconLucideChevronLeft", () => Navigate(-1)));
            pageText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0), FontSize = 12 };
            tools.Children.Add(pageText); tools.Children.Add(IconAction("下一页", "IconLucideChevronRight", () => Navigate(1)));
            tools.Children.Add(IconAction("保存", "IconLucideSave", () => _ = RequestSaveAsync(), accent: true));
            tools.Children.Add(IconAction("退出", "IconLucideX", () => CloseRequested?.Invoke(this, EventArgs.Empty)));
            Toolbar = Chrome(tools); Toolbar.MaxWidth = 880;
            surface = new SKElement { Focusable = true, ClipToBounds = true };
            surface.PaintSurface += Paint;
            surface.MouseLeftButtonDown += MouseDownOnCanvas; surface.MouseMove += MouseMoveOnCanvas; surface.MouseLeftButtonUp += (_, _) => EndDrag();
            surface.PreviewMouseWheel += (_, e) => TryHandleWheel(e);
            surface.LostMouseCapture += (_, _) => { if (dragging || marqueeSelecting) CancelDrag(); };
            UpdatePage();
            MarkSaved();
            SynchronizeExistingChoruses();
        }

        private static Border Chrome(UIElement child)
        {
            var border=new Border { Child=child,Padding=new Thickness(8),CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1) };
            border.SetResourceReference(Border.BackgroundProperty,"BrushMediaDialogSurface");border.SetResourceReference(Border.BorderBrushProperty,"BrushMediaDialogBorder");
            border.SetResourceReference(TextElement.ForegroundProperty,"BrushMediaDialogText");
            foreach(var type in new[]{typeof(Button),typeof(TextBox)})
            {
                var style=new Style(type,Application.Current?.TryFindResource(type) as Style);
                style.Setters.Add(new Setter(Control.ForegroundProperty,new DynamicResourceExtension("BrushMediaDialogText")));
                style.Setters.Add(new Setter(Control.BackgroundProperty,new DynamicResourceExtension(type==typeof(Button)?"BrushMediaDialogSurface":"BrushMediaDialogInput")));
                style.Setters.Add(new Setter(Control.BorderBrushProperty,new DynamicResourceExtension("BrushMediaDialogBorder")));
                border.Resources[type]=style;
            }
            return border;
        }
        public void Dispose() { if(disposed)return;disposed=true;CancelDrag();wheelTimer.Stop();palette?.SetCurrentValue(Popup.IsOpenProperty,false);scaleTip.IsOpen=false;scene?.Dispose();scene=null;foreach(var page in pages)page.Dispose(); }
        private async Task RequestSaveAsync()
        {
            if(saving||disposed)return; EndWheel();EndDrag();if(!ApplyProperties())return;saving=true; SetInteractionEnabled(false);
            try { if(SaveRequested!=null&&await SaveRequested()) { MarkSaved();status.Text="自定义布局已保存，可复制到支持第三版的电脑展示。"; } }
            catch(Exception ex){status.Text="未保存，草稿保留："+ex.Message;}
            finally {saving=false; if(!disposed)SetInteractionEnabled(true);}
        }
        private static Brush Brush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);
        private static Button Action(string text, Action action)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 0), MinHeight = 32 };
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            button.Click += (_, _) => action(); return button;
        }
        private static Border ToolSeparator() => new() { Width = 1, Height = 22, Margin = new Thickness(5, 7, 5, 7), Background = Brush("#D7DDE7") };
        private static Button IconAction(string name, string icon, Action action, bool accent = false, bool mirror = false)
        {
            var path = new System.Windows.Shapes.Path { StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform, Width = 20, Height = 20 };
            path.SetResourceReference(System.Windows.Shapes.Path.DataProperty, icon);
            path.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, accent ? "BrushMediaDialogOnAccent" : "BrushMediaDialogText");
            if (mirror) path.RenderTransform = new ScaleTransform(-1, 1, 10, 10);
            var button = new Button { Content = new Viewbox { Child = path, Width = 20, Height = 20 }, Width = 36, Height = 36,
                Padding = new Thickness(7), Margin = new Thickness(2, 0, 2, 0), BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = name };
            button.SetResourceReference(Control.BackgroundProperty, accent ? "BrushMediaDialogAccent" : "BrushMediaDialogSurface");
            var border = new FrameworkElementFactory(typeof(Border)); border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var content = new FrameworkElementFactory(typeof(ContentPresenter)); content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center); border.AppendChild(content);
            var style = new Style(typeof(Button)); style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Button)) { VisualTree = border }));
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(OpacityProperty, .7)); style.Triggers.Add(hover);
            var disabled = new Trigger { Property = IsEnabledProperty, Value = false }; disabled.Setters.Add(new Setter(OpacityProperty, .4)); style.Triggers.Add(disabled);
            button.Style = style; System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => action(); return button;
        }
        private static string Kind(string kind) => kind switch
        {
            "text" => "文字", "signature" => "调拍号", "lyric" => "歌词", "note" => "音符", "bar" => "小节线", "octave" => "八度点", "dot" => "附点", "accidental" => "升降号", "line" => "线条",
            "annotation" => "注释", "beams" => "线条组", "arc" => "连音线", "ending" => "反复框", "bracket" => "括号", "label" => "节号", _ => "元素"
        };
        private void UpdatePage()
        {
            sceneRevision = -1; Select(null); pageText.Text = $"{pageIndex + 1} / {pages.Count}";
            status.Text = "直接在当前图片上编辑；保存会写入歌谱文件。"; surface.InvalidateVisual();
        }
        private void Select(StructuredScoreCanvasElement element) => SelectSet(element == null ? Array.Empty<StructuredScoreCanvasElement>() : new[] { element });
        private void SelectSet(IEnumerable<StructuredScoreCanvasElement> elements)
        {
            EndWheel();
            hovered=null;var ids = elements.Select(e => e.Id).ToArray();
            selectedIds.Clear(); selectedIds.UnionWith(ids);
            RefreshSelection();
        }
        private void RefreshSelection()
        {
            selectedElements = Page.Elements.Where(e => selectedIds.Contains(e.Id)).ToArray();
            var selection = Selection; selected = selection.FirstOrDefault(); loading = true;
            selectionText.Text = selection.Length == 0 ? "先点击元素或框选，再调整大小" : selection.Length == 1
                ? Kind(selected.Kind) + " · " + selected.Label : $"已选择 {selection.Length} 个元素";
            var edits = selection.Where(e => !Page.GetEdit(e.Id).Deleted).Select(e => Page.GetEdit(e.Id)).ToArray();
            string Common(Func<StructuredScoreCanvasEdit, string> read) => edits.Length == 0 ? "" : edits.Select(read).Distinct().Count() == 1 ? read(edits[0]) : "";
            scale.Text = Common(v => (v.Scale * 100).ToString("0.##", CultureInfo.InvariantCulture));
            scaleHint.Text = edits.Length == 0 ? "—" : "混合";
            scale.IsEnabled = edits.Length > 0;
            changedFields.Clear();
            scaleBox.IsEnabled = colorButton.IsEnabled = edits.Length > 0;
            scaleTip.IsOpen = false;
            sizeInvalid = false; UpdateSizeCue();
            System.Windows.Automation.AutomationProperties.SetHelpText(scale, selectionText.Text + "；大小百分比 10～500");
            loading = false; surface.InvalidateVisual();
        }
        private bool ApplyProperties()
        {
            if (loading || changedFields.Count == 0) return true;
            try
            {
                float Number(TextBox field)
                {
                    if (!float.TryParse(field.Text.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                        throw new ScoreIntegrationException("大小请输入有效数字（10%～500%）。");
                    return number;
                }
                var values = new Dictionary<string, StructuredScoreCanvasEdit>();
                foreach (var element in Selection.Where(e => !Page.GetEdit(e.Id).Deleted))
                {
                    var value = Page.GetEdit(element.Id);
                    value.Scale = Number(scale) / 100;
                    values[element.Id] = value;
                }
                Commit(values); return true;
            }
            catch (ScoreIntegrationException ex)
            {
                status.Text = ex.Message; sizeInvalid = true; UpdateSizeCue();
                if (scale.IsKeyboardFocusWithin) scaleTip.IsOpen = true;
                return false;
            }
        }
        private void UpdateSizeCue()
        {
            if (scaleUnderline == null) return;
            scaleUnderline.Opacity = !scale.IsEnabled ? 0 : sizeInvalid || scale.IsKeyboardFocusWithin ? 1 : scaleBox.IsMouseOver ? .45 : 0;
            if (sizeInvalid) scaleUnderline.Background = Brush("#DC2626");
            else scaleUnderline.SetResourceReference(Border.BackgroundProperty, scale.IsKeyboardFocusWithin ? "BrushMediaDialogOutline" : "BrushMediaDialogMuted");
        }
        private SKRect SelectionBounds(IEnumerable<StructuredScoreCanvasElement> elements)
        {var all=elements.Select(e=>e.Bounds(Page.GetEdit(e.Id))).ToArray();return all.Length==0?SKRect.Empty:new(all.Min(b=>b.Left),all.Min(b=>b.Top),all.Max(b=>b.Right),all.Max(b=>b.Bottom));}
        private void ChooseColor()
        {
            EndWheel(); EndDrag(); if (!ApplyProperties()) return;
            var ids = Selection.Where(e => !Page.GetEdit(e.Id).Deleted).Select(e => e.Id).ToArray();
            if (ids.Length == 0) { status.Text = "先点击元素或框选，再选择颜色。"; return; }
            if (palette?.IsOpen == true) { palette.IsOpen = false; return; }
            scaleTip.IsOpen = false;
            var board = new TextColorSettingsPanel { SettingsStore = SettingsStore };
            board.BindSolidColor(Page.GetEdit(ids[0]).Color ?? InheritedColor);
            board.ColorApplied += (hex, _) => ApplyColor(hex, ids);
            var body = new StackPanel(); body.Children.Add(board);
            body.Children.Add(Action("跟随歌谱颜色", () => ApplyColor(null, ids)));
            palette = new Popup { PlacementTarget = colorButton, Placement = PlacementMode.Bottom, StaysOpen = false,
                AllowsTransparency = true, Child = Chrome(body) };
            palette.IsOpen = true;
        }
        private void ApplyColor(string hex, string[] ids)
        {
            var values = ids.ToDictionary(id => id, id => { var value = Page.GetEdit(id); value.Color = hex; return value; });
            Commit(values);
        }
        private static bool Same(StructuredScoreCanvasEdit a, StructuredScoreCanvasEdit b) => a.OffsetX == b.OffsetX && a.OffsetY == b.OffsetY && a.Scale == b.Scale && a.Color == b.Color && a.Deleted == b.Deleted;
        private void Commit(Dictionary<string, StructuredScoreCanvasEdit> values, bool clearSelection = false)
        {
            foreach (var pair in values)
            {
                if (!canvasMembers.ContainsKey(pair.Key)) throw new ScoreIntegrationException("画布元素已变化，请重新打开。");
                pair.Value.Validate();
            }
            values = LinkChorusChanges(values);
            var changes = values.Select(pair => new ElementChange(pair.Key, canvasMembers[pair.Key].Page.GetEdit(pair.Key), pair.Value.Clone()))
                .Where(change => !Same(change.Before, change.After)).ToArray();
            if (changes.Length == 0) { RefreshSelection(); return; }
            var beforeSelection = selectedIds.ToArray();
            foreach (var change in changes) canvasMembers[change.Id].Page.SetEdit(change.Id, change.After);
            if (clearSelection) selectedIds.Clear();
            AddHistory(new(pageIndex, changes, beforeSelection, selectedIds.ToArray()));
            RefreshSelection(); ShowBoundsNotice(); status.Text += chorusSyncNotice;
        }
        private Dictionary<string, StructuredScoreCanvasEdit> LinkChorusChanges(Dictionary<string, StructuredScoreCanvasEdit> values)
        {
            var result = values.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
            var targets = new HashSet<int>(); int skipped = 0, synchronized = 0;
            foreach (var group in values.Keys.Select(id => canvasMembers[id]).Where(m => m.Element.ChorusLink != null)
                .GroupBy(m => m.Element.ChorusLink.Group))
            {
                if (!repeatedChoruses.TryGetValue(group.Key, out var occurrences)) continue;
                string sourceOccurrence = group.First().Element.ChorusLink.Occurrence;
                var source = occurrences.First(g => g[0].Element.ChorusLink.Occurrence == sourceOccurrence);
                var template = source.ToDictionary(m => m.Element.ChorusLink.Index,
                    m => values.TryGetValue(m.Element.Id, out var edit) ? edit : m.Page.GetEdit(m.Element.Id));
                foreach (var occurrence in occurrences.Where(g => g[0].Element.ChorusLink.Occurrence != sourceOccurrence))
                {
                    if (occurrence.Length != template.Count || occurrence.Any(m => !template.ContainsKey(m.Element.ChorusLink.Index))) continue;
                    var changes = occurrence.ToDictionary(m => m.Element.Id, m => template[m.Element.ChorusLink.Index].Clone(), StringComparer.Ordinal);
                    if (changes.All(p => Same(p.Value, canvasMembers[p.Key].Page.GetEdit(p.Key)))) continue;
                    if (!CanPlaceLinkedChorus(occurrence, changes)) { skipped++; continue; }
                    foreach (var pair in changes) result[pair.Key] = pair.Value;
                    synchronized++;
                    foreach (var m in occurrence) targets.Add(m.Page.PageIndex);
                }
            }
            chorusSyncNotice = (synchronized > 0 ? $" 已同步另外 {synchronized} 处相同副歌（涉及 {targets.Count} 页），可一次撤销。" : "") +
                (skipped > 0 ? $" {skipped} 处副歌空间不足，未覆盖该处布局。" : "");
            return result;
        }
        private static bool Overlaps(SKRect a, SKRect b) => a.Left < b.Right - .5f && a.Right > b.Left + .5f && a.Top < b.Bottom - .5f && a.Bottom > b.Top + .5f;
        private bool CanPlaceLinkedChorus(ChorusMember[] occurrence, Dictionary<string, StructuredScoreCanvasEdit> values)
        {
            foreach (var member in occurrence)
            {
                var element = member.Element; var page = member.Page;
                var before = page.GetEdit(element.Id); var after = values[element.Id]; after.Validate();
                if (after.Deleted || Same(before, after)) continue;
                var b = element.Bounds(before); var a = element.Bounds(after);
                if (a.Left < Math.Min(0, b.Left) - .5f || a.Top < Math.Min(0, b.Top) - .5f ||
                    a.Right > Math.Max(page.Width, b.Right) + .5f || a.Bottom > Math.Max(page.Height, b.Bottom) + .5f) return false;
                foreach (var other in page.Elements.Where(e => !values.ContainsKey(e.Id)))
                {
                    var edit = page.GetEdit(other.Id); if (edit.Deleted) continue;
                    var obstacle = other.Bounds(edit);
                    if (Overlaps(a, obstacle) && (before.Deleted || !Overlaps(b, obstacle))) return false;
                }
            }
            return true;
        }
        private void SynchronizeExistingChoruses()
        {
            var values = new Dictionary<string, StructuredScoreCanvasEdit>(StringComparer.Ordinal);
            foreach (var occurrences in repeatedChoruses.Values)
            {
                var source = occurrences.OrderBy(g => g.Min(m => m.Page.PageIndex))
                    .FirstOrDefault(g => g.Any(m => !Same(m.Page.GetEdit(m.Element.Id), new())));
                if (source != null) foreach (var m in source) values[m.Element.Id] = m.Page.GetEdit(m.Element.Id);
            }
            if (values.Count > 0) Commit(values);
        }
        private void SelectAll() { CancelDrag(); SelectSet(Page.Elements.Where(e => !Page.GetEdit(e.Id).Deleted)); }
        private void DeleteSelection()
        {
            CancelDrag();
            var values = Page.PlanDeletion(selectedIds);
            int moved = values.Count(v => !v.Value.Deleted && v.Value.OffsetY < Page.GetEdit(v.Key).OffsetY);
            Commit(values, clearSelection: true);
            if (values.Count > 0) status.Text = $"已删除 {values.Count(v => v.Value.Deleted)} 个元素" +
                (moved > 0 ? $"；下方 {moved} 个元素已整体上移，可一次撤销。" : "，可撤销。") + "原始谱文不变。";
            status.Text += chorusSyncNotice;
        }
        private void RestoreSelection() { CancelDrag(); Commit(Selection.ToDictionary(e => e.Id, _ => new StructuredScoreCanvasEdit())); }
        private void MoveSelection(float dx, float dy)
        {
            CommitRelocation(Selection.Where(e => !Page.GetEdit(e.Id).Deleted).ToDictionary(e => e.Id, e =>
            { var value = Page.GetEdit(e.Id); value.OffsetX += dx; value.OffsetY += dy; return value; }));
        }
        private void CommitRelocation(Dictionary<string, StructuredScoreCanvasEdit> values)
        {
            var plan = Page.PlanRelocation(values);
            int moved = plan.Count(p => !values.ContainsKey(p.Key) && p.Value.OffsetY < Page.GetEdit(p.Key).OffsetY);
            Commit(plan);
            if (moved > 0) status.Text = $"已移动选中元素；下方 {moved} 个元素已整体上移，可一次撤销。原始谱文不变。";
            if (moved > 0) status.Text += chorusSyncNotice;
        }
        private void AddHistory(Change change)
        {
            undo.Push(change); redo.Clear();
            if (undo.Count > 100) { var keep = undo.Take(100).Reverse().ToArray(); undo.Clear(); foreach (var item in keep) undo.Push(item); }
        }
        private void Undo()
        {
            CancelDrag(); if (!undo.TryPop(out var change)) return;
            if(change.Page>=0)pageIndex = change.Page; foreach (var item in change.Elements) pages.First(p=>p.ContainsElement(item.Id)).SetEdit(item.Id, item.Before);
            redo.Push(change); UpdatePage(); SelectSet(Page.Elements.Where(e => change.BeforeSelection.Contains(e.Id)));PageChanged?.Invoke(this,EventArgs.Empty);
        }
        private void Redo()
        {
            CancelDrag(); if (!redo.TryPop(out var change)) return;
            if(change.Page>=0)pageIndex = change.Page; foreach (var item in change.Elements) pages.First(p=>p.ContainsElement(item.Id)).SetEdit(item.Id, item.After);
            undo.Push(change); UpdatePage(); SelectSet(Page.Elements.Where(e => change.AfterSelection.Contains(e.Id)));PageChanged?.Invoke(this,EventArgs.Empty);
        }
        private void Navigate(int delta) { if(!ApplyProperties())return;CancelDrag(); pageIndex = (pageIndex + delta + pages.Count) % pages.Count; UpdatePage();PageChanged?.Invoke(this,EventArgs.Empty); }
        private void ResetAll()
        {
            CancelDrag();var changes=pages.SelectMany(p=>p.Elements.Select(e=>new ElementChange(e.Id,p.GetEdit(e.Id),new()))).Where(c=>!Same(c.Before,c.After)).ToArray();
            foreach(var change in changes)pages.First(p=>p.ContainsElement(change.Id)).SetEdit(change.Id,change.After);
            if(changes.Length>0)AddHistory(new(-1,changes,selectedIds.ToArray(),Array.Empty<string>()));UpdatePage();status.Text="已恢复本首歌全部元素默认位置和样式；可撤销。";
        }
        private void ShowBoundsNotice()
        {
            bool outside = Selection.Where(e => !Page.GetEdit(e.Id).Deleted).Any(e =>
            { var bounds = e.Bounds(Page.GetEdit(e.Id)); return bounds.Left < 0 || bounds.Top < 0 || bounds.Right > Page.Width || bounds.Bottom > Page.Height; });
            status.Text = outside
                ? "所选元素超出页面，输出会按页面边界裁剪；可调整位置或恢复。" : "画布草稿已更新，可撤销；点击顶部保存写入歌谱。";
        }
        private SKPoint PagePoint(Point point)
        {
            if(surface.ActualWidth<=0||surface.ActualHeight<=0)return new(-1,-1);
            return new((float)(point.X*Page.Width/surface.ActualWidth),(float)(point.Y*Page.Height/surface.ActualHeight));
        }
        private void MouseDownOnCanvas(object sender, MouseButtonEventArgs e)
        {
            if(!ApplyProperties())return;surface.Focus(); BeginPointer(PagePoint(e.GetPosition(surface)), Keyboard.Modifiers); e.Handled = true;
        }
        private void BeginPointer(SKPoint point, ModifierKeys modifiers)
        {
            CancelDrag();
            if (point.X < 0 || point.Y < 0 || point.X > Page.Width || point.Y > Page.Height) return;
            dragStart = marqueeEnd = point; selectionBefore = selectedIds.ToArray();
            var hit = Page.HitTest(point.X, point.Y);
            if (hit == null)
            {
                marqueeAdditive = (modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                if (!marqueeAdditive) selectedIds.Clear();
                marqueeSelecting = surface.CaptureMouse(); RefreshSelection(); return;
            }
            bool control = (modifiers & ModifierKeys.Control) != 0;
            bool additive = control || (modifiers & ModifierKeys.Shift) != 0;
            if (control && selectedIds.Remove(hit.Id)) { RefreshSelection(); return; }
            if (!additive && !selectedIds.Contains(hit.Id)) selectedIds.Clear();
            selectedIds.Add(hit.Id); hovered = null; RefreshSelection();
            dragBefore = Selection.Where(e => !Page.GetEdit(e.Id).Deleted).ToDictionary(e => e.Id, e => Page.GetEdit(e.Id));
            dragging = surface.CaptureMouse();
            if (dragging) { dragBounds = SelectionBounds(Selection); CacheAlignmentAnchors(); }
        }
        // Store only geometry at gesture start. Pointer updates use two sorted indexes, not a full-page scan.
        private void CacheAlignmentAnchors()
        {
            var vertical = new List<AlignmentAnchor>(); var horizontal = new List<AlignmentAnchor>();
            void Add(SKRect box)
            {
                for (int i = 0; i < 3; i++)
                {
                    float x = i == 0 ? box.Left : i == 1 ? box.MidX : box.Right;
                    float y = i == 0 ? box.Top : i == 1 ? box.MidY : box.Bottom;
                    if (x >= 0 && x <= Page.Width) vertical.Add(new(x, box.Top, box.Bottom, i == 1));
                    if (y >= 0 && y <= Page.Height) horizontal.Add(new(y, box.Left, box.Right, i == 1));
                }
            }
            Add(new SKRect(0, 0, Page.Width, Page.Height));
            foreach (var element in Page.Elements)
            {
                if (selectedIds.Contains(element.Id)) continue;
                var edit = Page.GetEdit(element.Id); if (edit.Deleted) continue;
                var box = element.Bounds(edit);
                if (box.Right > 0 && box.Bottom > 0 && box.Left < Page.Width && box.Top < Page.Height) Add(box);
            }
            AlignmentIndex Index(List<AlignmentAnchor> anchors)
            {
                AlignmentAnchor[] Group(bool center) => anchors.Where(a => a.Center == center).GroupBy(a => a.Coordinate)
                    .Select(g => new AlignmentAnchor(g.Key, g.Min(a => a.Start), g.Max(a => a.End), center)).OrderBy(a => a.Coordinate).ToArray();
                return new(Group(false), Group(true));
            }
            verticalAnchors = Index(vertical); horizontalAnchors = Index(horizontal);
        }
        private SKPoint PageUnitsPerDip()
        {
            double width = surface.ActualWidth, height = surface.ActualHeight;
            // ActualWidth excludes ancestor zoom. Transform to the visual root to include image/adorner zoom,
            // while staying in DIPs (PointToScreen would also include monitor DPI).
            if (PresentationSource.FromVisual(surface)?.RootVisual is Visual root && root != surface)
            {
                var transform = surface.TransformToAncestor(root); var origin = transform.Transform(new Point());
                width = (transform.Transform(new Point(width, 0)) - origin).Length;
                height = (transform.Transform(new Point(0, height)) - origin).Length;
            }
            return new((float)(Page.Width / Math.Max(.01, width)), (float)(Page.Height / Math.Max(.01, height)));
        }
        private static AlignmentGuide? FindAlignment(AlignmentIndex index, float first, float middle, float last, float start, float end, float threshold)
        {
            AlignmentGuide? result = null; float distance = threshold;
            // Center wins equal-distance ties; exact matches do not drift between adjacent references.
            for (int part = 0; part < 3; part++)
            {
                float moving = part == 0 ? middle : part == 1 ? first : last;
                // Edges match edges (including opposite edges); centers match centers, not a nearby edge.
                var anchors = part == 0 ? index.Centers : index.Edges;
                int lo = 0, hi = anchors.Length;
                while (lo < hi) { int mid = lo + (hi - lo) / 2; if (anchors[mid].Coordinate < moving) lo = mid + 1; else hi = mid; }
                for (int i = Math.Max(0, lo - 1); i <= lo && i < anchors.Length; i++)
                {
                    var anchor = anchors[i]; float adjustment = anchor.Coordinate - moving, candidateDistance = Math.Abs(adjustment);
                    if (candidateDistance > distance || result != null && candidateDistance >= distance) continue;
                    distance = candidateDistance; result = new(anchor.Coordinate, Math.Min(start, anchor.Start), Math.Max(end, anchor.End), adjustment);
                }
            }
            return result;
        }
        private void ClearAlignment()
        {
            verticalGuide = horizontalGuide = null; dragMoved = false;
            verticalAnchors = horizontalAnchors = default;
        }
        private void MouseMoveOnCanvas(object sender, MouseEventArgs e) => MovePointer(PagePoint(e.GetPosition(surface)));
        private SKRect Marquee => new(Math.Min(dragStart.X, marqueeEnd.X), Math.Min(dragStart.Y, marqueeEnd.Y), Math.Max(dragStart.X, marqueeEnd.X), Math.Max(dragStart.Y, marqueeEnd.Y));
        private void MovePointer(SKPoint point)
        {
            if (marqueeSelecting)
            {
                marqueeEnd = point;
                var next = new HashSet<string>(Page.HitTestRectangle(Marquee).Select(e => e.Id), StringComparer.Ordinal);
                if (marqueeAdditive) next.UnionWith(selectionBefore);
                if (!selectedIds.SetEquals(next)) { selectedIds.Clear(); selectedIds.UnionWith(next); selectedElements = Page.Elements.Where(e => selectedIds.Contains(e.Id)).ToArray(); }
                // Only the canvas updates per frame; synchronize the virtual list and size once on release.
                surface.InvalidateVisual(); return;
            }
            if (!dragging)
            {
                var hit=Page.HitTest(point.X,point.Y);
                if(hit!=hovered){hovered=hit;surface.Cursor=hit==null?Cursors.Cross:Cursors.SizeAll;surface.InvalidateVisual();}
                return;
            }
            try
            {
                float dx = point.X - dragStart.X, dy = point.Y - dragStart.Y;
                if (!float.IsFinite(dx) || !float.IsFinite(dy)) throw new ScoreIntegrationException("画布位置超出范围。");
                var units = PageUnitsPerDip();
                if (!dragMoved && Math.Abs(dx / units.X) < 3 && Math.Abs(dy / units.Y) < 3) return;
                dragMoved = true; verticalGuide = horizontalGuide = null;
                // Always derive from pristine gesture geometry, never from the previous snapped frame.
                var moved = new SKRect(dragBounds.Left + dx, dragBounds.Top + dy, dragBounds.Right + dx, dragBounds.Bottom + dy);
                if ((Keyboard.Modifiers & ModifierKeys.Alt) == 0)
                {
                    verticalGuide = FindAlignment(verticalAnchors, moved.Left, moved.MidX, moved.Right, moved.Top, moved.Bottom, 6 * units.X);
                    horizontalGuide = FindAlignment(horizontalAnchors, moved.Top, moved.MidY, moved.Bottom, moved.Left, moved.Right, 6 * units.Y);
                    dx += verticalGuide?.Adjustment ?? 0; dy += horizontalGuide?.Adjustment ?? 0;
                    if (verticalGuide is { } v) verticalGuide = v with { Start = Math.Min(v.Start, dragBounds.Top + dy), End = Math.Max(v.End, dragBounds.Bottom + dy) };
                    if (horizontalGuide is { } h) horizontalGuide = h with { Start = Math.Min(h.Start, dragBounds.Left + dx), End = Math.Max(h.End, dragBounds.Right + dx) };
                }
                if (!float.IsFinite(dx) || !float.IsFinite(dy) || dragBefore.Values.Any(v => Math.Abs(v.OffsetX + dx) > 50000 || Math.Abs(v.OffsetY + dy) > 50000))
                    throw new ScoreIntegrationException("画布位置超出范围。");
                foreach (var pair in dragBefore)
                {
                    var value = pair.Value.Clone(); value.OffsetX += dx; value.OffsetY += dy;
                    if (!Same(value, Page.GetEdit(pair.Key))) Page.SetEdit(pair.Key, value);
                }
                surface.InvalidateVisual();
            }
            catch (ScoreIntegrationException) { CancelDrag(); }
        }
        private void EndDrag()
        {
            if (!dragging && !marqueeSelecting) return;
            bool wasDragging = dragging; dragging = marqueeSelecting = false;
            ClearAlignment();
            if (wasDragging)
            {
                var values = dragBefore.ToDictionary(pair => pair.Key, pair => Page.GetEdit(pair.Key));
                foreach (var pair in dragBefore) Page.SetEdit(pair.Key, pair.Value);
                CommitRelocation(values);
            }
            surface.ReleaseMouseCapture(); RefreshSelection(); ShowBoundsNotice();
        }
        private void CancelDrag()
        {
            EndWheel();
            ClearAlignment();
            if (!dragging && !marqueeSelecting) return;
            bool wasDragging = dragging; dragging = marqueeSelecting = false;
            if (wasDragging) foreach (var pair in dragBefore) Page.SetEdit(pair.Key, pair.Value);
            else { selectedIds.Clear(); selectedIds.UnionWith(selectionBefore); }
            surface.ReleaseMouseCapture(); RefreshSelection();
        }
        public bool TryHandleWheel(MouseWheelEventArgs e)
        {
            if (e.Handled || saving || disposed || !surface.IsEnabled || (Keyboard.Modifiers & ModifierKeys.Control) != 0) return false;
            var point = e.GetPosition(surface);
            if (point.X < 0 || point.Y < 0 || point.X > surface.ActualWidth || point.Y > surface.ActualHeight || !Selection.Any(element => !Page.GetEdit(element.Id).Deleted)) return false;
            e.Handled = true; if (ApplyProperties()) ScaleSelectionFromWheel(e.Delta); return true;
        }
        private void ScaleSelectionFromWheel(int delta)
        {
            if (delta == 0 || saving || disposed || dragging || marqueeSelecting) return;
            var elements = Selection.Where(e => !Page.GetEdit(e.Id).Deleted).ToArray();
            if (elements.Length == 0) return;
            var values = elements.ToDictionary(e => e.Id, e => Page.GetEdit(e.Id));
            float factor = (float)Math.Pow(1.08, Math.Clamp(delta / 120.0, -20, 20));
            factor = Math.Clamp(factor, .1f / values.Values.Min(v => v.Scale), 5f / values.Values.Max(v => v.Scale));
            if (Math.Abs(factor - 1) < .000001f) return;
            var box = SelectionBounds(elements);
            foreach (var element in elements)
            {
                var v = values[element.Id];
                v.OffsetX += (element.OriginalBounds.MidX + v.OffsetX - box.MidX) * (factor - 1);
                v.OffsetY += (element.OriginalBounds.MidY + v.OffsetY - box.MidY) * (factor - 1);
                v.Scale = Math.Clamp(v.Scale * factor, .1f, 5f);
                try { v.Validate(); } catch (ScoreIntegrationException ex) { status.Text = ex.Message; return; }
            }
            wheelBefore ??= elements.ToDictionary(e => e.Id, e => Page.GetEdit(e.Id));
            foreach (var pair in values) Page.SetEdit(pair.Key, pair.Value);
            loading = true; scale.Text = values.Values.Select(v => v.Scale).Distinct().Count() == 1 ?
                (values.Values.First().Scale * 100).ToString("0.##", CultureInfo.InvariantCulture) : ""; loading = false;
            wheelTimer.Stop(); wheelTimer.Start(); surface.InvalidateVisual();
        }
        private void EndWheel()
        {
            wheelTimer.Stop(); if (wheelBefore == null) return;
            var before = wheelBefore; wheelBefore = null;
            var values = before.ToDictionary(p => p.Key, p => Page.GetEdit(p.Key));
            foreach (var pair in before) Page.SetEdit(pair.Key, pair.Value);
            Commit(values);
        }
        public void HandleKey(KeyEventArgs e)
        {
            if(saving||disposed||!surface.IsEnabled){e.Handled=true;return;}
            if (e.Key == Key.Escape && (dragging || marqueeSelecting)) { CancelDrag(); e.Handled = true; return; }
            if (Keyboard.FocusedElement is TextBox) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if(e.Key==Key.S){_ = RequestSaveAsync();e.Handled=true;}
                if (e.Key == Key.A) { SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Z) { if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) Redo(); else Undo(); e.Handled = true; }
                else if (e.Key == Key.Y) { Redo(); e.Handled = true; }
                return;
            }
            if (e.Key is Key.Delete or Key.Back) { DeleteSelection(); e.Handled = true; return; }
            if (e.Key == Key.Escape && selectedIds.Count > 0) { Select(null); e.Handled = true; return; }
            if (selected == null || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
            float step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            try { MoveSelection(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0, e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0); }
            catch (ScoreIntegrationException ex) { status.Text = ex.Message; }
            e.Handled = true;
        }
        private void Paint(object sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas; canvas.Clear(background);
            float fit = Math.Min((float)e.Info.Width / Page.Width, (float)e.Info.Height / Page.Height);
            canvas.Scale((float)e.Info.Width/Page.Width,(float)e.Info.Height/Page.Height);
            if ((long)e.Info.Width * e.Info.Height > 16_000_000)
            {
                scene?.Dispose(); scene = null; Page.Draw(canvas);
            }
            else
            {
                bool transforming = dragging || wheelBefore != null;
                bool rebuild = scene == null || scene.Width != e.Info.Width || scene.Height != e.Info.Height ||
                    sceneDragging != transforming || (!transforming && sceneRevision != Page.Revision);
                if (rebuild)
                {
                    scene?.Dispose(); scene = new SKBitmap(e.Info.Width, e.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using var cached = new SKCanvas(scene); cached.Clear(background);
                    cached.Scale((float)e.Info.Width / Page.Width, (float)e.Info.Height / Page.Height);
                    cached.ClipRect(new SKRect(0, 0, Page.Width, Page.Height));
                    foreach (var element in Page.Elements)
                        if (!transforming || !selectedIds.Contains(element.Id)) element.Draw(cached, Page.GetEdit(element.Id));
                    sceneRevision = Page.Revision; sceneDragging = transforming;
                }
                canvas.DrawBitmap(scene, new SKRect(0, 0, Page.Width, Page.Height));
                if (transforming) foreach (var element in Selection) element.Draw(canvas, Page.GetEdit(element.Id));
            }
            using var pen = new SKPaint { Color = new SKColor(37, 99, 235), Style = SKPaintStyle.Stroke, StrokeWidth = 2 / Math.Max(.01f, fit), IsAntialias = true };
            foreach (var element in Selection.Where(element => !Page.GetEdit(element.Id).Deleted))
                canvas.DrawRect(element.Bounds(Page.GetEdit(element.Id)), pen);
            if(hovered!=null&&!selectedIds.Contains(hovered.Id)&&!Page.GetEdit(hovered.Id).Deleted){using var dash=SKPathEffect.CreateDash(new[]{6f,4f},0);pen.PathEffect=dash;canvas.DrawRect(hovered.Bounds(Page.GetEdit(hovered.Id)),pen);pen.PathEffect=null;}
            if (marqueeSelecting)
            {
                using var fill = new SKPaint { Color = new SKColor(37, 99, 235, 30) };
                canvas.DrawRect(Marquee, fill); canvas.DrawRect(Marquee, pen);
            }
            if (dragging && (verticalGuide != null || horizontalGuide != null)) DrawAlignmentGuides(canvas);
        }
        private void DrawAlignmentGuides(SKCanvas canvas)
        {
            var units = PageUnitsPerDip();
            using var pen = new SKPaint { Color = new SKColor(236, 72, 153), Style = SKPaintStyle.Stroke, IsAntialias = true };
            // Temporary editor overlay only: Page.Draw, portable appearance and exported images never see it.
            if (verticalGuide is { } v)
            {
                using var dash = SKPathEffect.CreateDash(new[] { 5 * units.Y, 3 * units.Y }, 0);
                pen.PathEffect = dash; pen.StrokeWidth = units.X;
                canvas.DrawLine(v.Coordinate, Math.Max(0, v.Start - 12 * units.Y), v.Coordinate, Math.Min(Page.Height, v.End + 12 * units.Y), pen);
            }
            if (horizontalGuide is { } h)
            {
                using var dash = SKPathEffect.CreateDash(new[] { 5 * units.X, 3 * units.X }, 0);
                pen.PathEffect = dash; pen.StrokeWidth = units.Y;
                canvas.DrawLine(Math.Max(0, h.Start - 12 * units.X), h.Coordinate, Math.Min(Page.Width, h.End + 12 * units.X), h.Coordinate, pen);
            }
        }
    }
}
