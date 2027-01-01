using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Markup;
using ImageColorChanger.Services.OnlineScores;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using CheckBox = System.Windows.Controls.CheckBox;

namespace ImageColorChanger.UI
{
    /// <summary>统一自动分页与紧凑数字人工覆盖；不执行输入代码。</summary>
    public sealed class StructuredScoreEditorWindow : Window
    {
        private readonly TextBox _title, _notation, _pageMarks;
        private readonly ComboBox _layout, _textColor, _lyricColor;
        private readonly Button _sameScoreColor, _separateScoreColor;
        private readonly Border _colorModeBar;
        private readonly TextBlock _noteColorLabel;
        private readonly StackPanel _lyricColorRow;
        private readonly StackPanel _scoreColors;
        private readonly CheckBox _renderChords;
        private readonly ComboBoxItem _combinedLayoutItem;
        private string _textColorHex;
        private readonly string _defaultTextColor;
        [System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
        private sealed record ColorChoice(string Name, string Hex)
        {
            public string Swatch => Hex == null || Hex == "custom" ? "#94A3B8" : Hex;
            public override string ToString() => Name;
        }
        private readonly TextBlock _status, _pageSummary, _pageNumber, _pageHint, _previewLabel, _codeLineCount;
        private readonly Button _save;
        private readonly StructuredScoreRenderConfigViewModel _configModel;
        private readonly StructuredScoreRenderConfigView _configView;
        private readonly Border _configPane;
        private readonly GridSplitter _configSplitter;
        private bool _configOpen=true;
        private bool _configDirty;
        private bool _manualCutsEdited;
        private string _pageLinesGeometryKey, _combinedPageLinesGeometryKey;
        private string _paginationReflowNotice;
        private readonly Grid _body, _labels;
        private readonly Border _codePane;
        private readonly GridSplitter _codeSplitter;
        private readonly Button _expandCode;
        private GridLength _codeWidth, _previewWidth;
        private bool _codeExpanded;
        private readonly Border _previewPane;
        private readonly Image _preview;
        private readonly StructuredScoreDocument _original;
        private StructuredScoreCanvasEdits _canvasEdits;
        private readonly Func<StructuredScoreDocument, Task> _applyCuts;
        private readonly DispatcherTimer _editTimer;
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private CancellationTokenSource _analysisCts;
        private CancellationTokenSource _previewCts, _previewPageCts;
        private readonly Dictionary<string, Task<BitmapSource>> _previewBitmaps = new(StringComparer.Ordinal);
        private int[][] _pageLines;
        private int[] _combinedPageLines;
        private int[][] _defaultPageLines;
        private int[] _defaultCombinedPageLines;
        private bool? _pageLinesManual, _combinedPageLinesManual;
        private int _totalLines, _previewPage;
        private bool _suppressChanges, _busy, _needsAnalysis, _numbersDirty, _writing, _closed, _closingEdit;
        private string _analyzedNotation;
        private long _editVersion;
        private IReadOnlyList<string> _previewPages;
        public StructuredScoreDocument Result { get; private set; }

        public StructuredScoreEditorWindow(StructuredScoreDocument document) : this(document, null) { }
        public StructuredScoreEditorWindow(StructuredScoreDocument document, Func<StructuredScoreDocument, Task> applyCuts) : this(document, applyCuts, Core.ConfigManager.Instance.StructuredScoreTextColor) { }
        public StructuredScoreEditorWindow(StructuredScoreDocument document, Func<StructuredScoreDocument, Task> applyCuts, string defaultTextColor)
        {
            StructuredScorePaginationProfiles.Collect(document);
            // 长页有效样式仅用于显示，不把临时标准版当成原分页/合页草稿。
            var selectedStyle=document.Layout==StructuredScoreLayout.LongPage
                ? Core.ConfigManager.Instance.GetSavedStructuredScoreFolderRenderStyle(document.OriginPath) ??
                    (document.UseEmbeddedRenderStyle?document.RenderStyle:null) ?? Core.ConfigManager.Instance.GetStructuredScoreFolderRenderStyle(document.OriginPath)
                : document.EffectiveRenderStyle;
            _configModel=new(selectedStyle, document.OriginPath);
            _original = document; _applyCuts = applyCuts; _textColorHex = defaultTextColor; _defaultTextColor = defaultTextColor;
            _canvasEdits = document.CanvasEdits?.Clone();
            _pageLines = document.PageLines?.Select(p => p.ToArray()).ToArray();
            _combinedPageLines = document.CombinedPageLines?.ToArray();
            _pageLinesManual = document.PageLinesManual; _combinedPageLinesManual = document.CombinedPageLinesManual;
            _pageLinesGeometryKey = document.PageLinesGeometryKey;
            _combinedPageLinesGeometryKey = document.CombinedPageLinesGeometryKey;
            Title = "结构化歌谱"; Width = Math.Min(1420,SystemParameters.WorkArea.Width*.95); Height = 730; MinWidth = 840; MinHeight = 520;
            FontFamily = new FontFamily("Microsoft YaHei"); FontSize = 13;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            InitializeEditorStyles(); Background = EditorBrush("#F3F4F7"); Foreground = EditorBrush("#242B38");
            var root = new DockPanel { Margin = new Thickness(24, 16, 24, 16), Background = Background }; Content = root;
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right); footer.Children.Add(actions);
            var close = MakeButton(applyCuts == null ? "取消" : "关闭"); close.IsCancel = true; actions.Children.Add(close);
            _save = MakeButton("保存"); _save.Background = EditorBrush("#2563EB"); _save.Foreground = Brushes.White;
            _save.ToolTip = _configModel.IsFolderScoped
                ? "保存谱文；分页和合页的谱面配置对当前文件夹生效。" : "保存当前歌谱及谱面配置。";
            _save.Click += async (_, _) => await SaveScoreAsync(); actions.Children.Add(_save);
            _status = new TextBlock { Foreground = EditorBrush("#64748B"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            footer.Children.Add(_status);
            _title = new TextBox { Text = document.Title, FontSize = 22, Height = 36, FontWeight = FontWeights.SemiBold,
                Style = (Style)Resources["ScoreEditorTitle"], Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 1, 8, 1),
                Margin = new Thickness(-4, 0, 0, 4), ToolTip = "点击编辑歌谱标题", VerticalContentAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(_title, "歌谱标题");
            DockPanel.SetDock(_title, Dock.Top); root.Children.Add(_title);
            var tools = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Height = 36 };
            DockPanel.SetDock(tools, Dock.Top); root.Children.Add(tools);
            _layout = new ComboBox { Width = 96,
                Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(8, 0, 0, 0), ToolTip = "显示版式" };
            _layout.Items.Add(new ComboBoxItem { Content = "分页" });
            _combinedLayoutItem = new ComboBoxItem { Content = "合页", IsEnabled = false, ToolTip = "同旋律不同歌词，并且合成后只有一页时可用" };
            _layout.Items.Add(_combinedLayoutItem);
            _layout.Items.Add(new ComboBoxItem { Content = "长页" });
            _layout.SelectedIndex = (int)document.Layout;
            System.Windows.Automation.AutomationProperties.SetName(_layout, "显示版式");
            _textColor = CreateScoreColorPicker(_textColorHex, "音符颜色");
            var globalColors = Core.ConfigManager.Instance;
            _lyricColor = CreateScoreColorPicker(globalColors.StructuredScoreLyricColor ?? _textColorHex, "歌词颜色");
            _scoreColors = new StackPanel();
            var colorModes = new Grid();
            colorModes.ColumnDefinitions.Add(new ColumnDefinition());
            colorModes.ColumnDefinitions.Add(new ColumnDefinition());
            _sameScoreColor = MakeButton("同色");
            _separateScoreColor = MakeButton("分色");
            foreach (var button in new[] { _sameScoreColor, _separateScoreColor })
            {
                button.Margin = new Thickness(0); button.Padding = new Thickness(10, 4, 10, 4);
                button.MinHeight = 30; button.MinWidth = 0; button.FontSize = 13;
            }
            _sameScoreColor.ToolTip = "音符与歌词共用一种颜色";
            _separateScoreColor.ToolTip = "音符与歌词分别设置颜色";
            System.Windows.Automation.AutomationProperties.SetName(_sameScoreColor, "音符歌词同色");
            System.Windows.Automation.AutomationProperties.SetName(_separateScoreColor, "音符歌词分色");
            colorModes.Children.Add(_sameScoreColor);
            Grid.SetColumn(_separateScoreColor, 1); colorModes.Children.Add(_separateScoreColor);
            _colorModeBar = new Border { Child = colorModes, Background = EditorBrush("#E7EAF0"),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Margin = new Thickness(0, 0, 0, 10) };
            _scoreColors.Children.Add(_colorModeBar);
            _noteColorLabel = new TextBlock { Text = "音符颜色", Margin = new Thickness(0, 0, 0, 4) };
            _scoreColors.Children.Add(_noteColorLabel);
            _scoreColors.Children.Add(_textColor);
            _lyricColorRow = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            _lyricColorRow.Children.Add(new TextBlock { Text = "歌词颜色", Margin = new Thickness(0, 0, 0, 4) });
            _lyricColorRow.Children.Add(_lyricColor);
            _scoreColors.Children.Add(_lyricColorRow);
            UpdateScoreColorControls();
            var numberRow = new StackPanel { Orientation = Orientation.Horizontal }; tools.Children.Add(numberRow);
            numberRow.Children.Add(new TextBlock { Text = "分页脚本", Foreground = EditorBrush("#5C6474"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            _pageMarks = new TextBox { Width = 172, MaxWidth = 220, AcceptsReturn = false, FontFamily = new FontFamily("Consolas"), FontSize = 17,
                Background = EditorBrush("#E7EAF0"), BorderThickness = new Thickness(0), Padding = new Thickness(4, 5, 4, 5), VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Left, HorizontalContentAlignment = HorizontalAlignment.Left,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, ToolTip = "空白使用统一自动分页；手动如444，最后一位收余。兼容空格，多位行数如12 4。" };
            System.Windows.Automation.AutomationProperties.SetName(_pageMarks, "每页谱行数");
            var marksHost = new Grid(); marksHost.Children.Add(_pageMarks);
            _pageHint = new TextBlock { IsHitTestVisible = false, Foreground = EditorBrush("#929CAA"), FontFamily = new FontFamily("Consolas"), FontSize = 17,
                Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            marksHost.Children.Add(_pageHint); numberRow.Children.Add(marksHost);
            var auto = MakeButton("默认"); auto.ToolTip = "恢复当前排版方案的自动分页"; auto.Background = Brushes.Transparent; auto.Foreground = EditorBrush("#2563EB"); numberRow.Children.Add(auto);
            _pageSummary = new TextBlock { Foreground = EditorBrush("#64748B"), MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            numberRow.Children.Add(_pageSummary);
            var labels = new Grid { Margin = new Thickness(0, 0, 0, 8) }; _labels = labels; labels.ColumnDefinitions.Add(new ColumnDefinition()); labels.ColumnDefinitions.Add(new ColumnDefinition());
            labels.ColumnDefinitions[0].Width = new GridLength(0.88, GridUnitType.Star); labels.ColumnDefinitions[1].Width = new GridLength(1.12, GridUnitType.Star);
            labels.ColumnDefinitions.Insert(1, new ColumnDefinition { Width = new GridLength(14) });
            DockPanel.SetDock(labels, Dock.Top); root.Children.Add(labels);
            var codeLabel = new DockPanel();
            _expandCode = MakeButton("⛶"); _expandCode.Padding = new Thickness(4, 0, 4, 0); _expandCode.MinHeight = 22; _expandCode.FontSize = 16;
            _expandCode.Background = Brushes.Transparent; _expandCode.ToolTip = "展开编辑"; _expandCode.Click += (_, _) => ToggleCodeExpanded();
            System.Windows.Automation.AutomationProperties.SetName(_expandCode, "展开或收起代码编辑区");
            DockPanel.SetDock(_expandCode, Dock.Right); codeLabel.Children.Add(_expandCode);
            var codeHeading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            codeHeading.Children.Add(new TextBlock { Text = "歌谱代码", Foreground = EditorBrush("#64748B") });
            _codeLineCount = new TextBlock { Foreground = EditorBrush("#64748B"), Margin = new Thickness(6, 0, 0, 0) };
            codeHeading.Children.Add(_codeLineCount); codeLabel.Children.Add(codeHeading); labels.Children.Add(codeLabel);
            var previewHeading = new DockPanel(); Grid.SetColumn(previewHeading, 2); labels.Children.Add(previewHeading);
            _renderChords = new CheckBox { Content = "和弦标记", IsChecked = Core.ConfigManager.Instance.StructuredScoreRenderChords,
                Style = (Style)Resources["ScoreEditorCheckBox"], VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "勾选后显示Eb、Cm等和弦；全局默认关闭，修改立即保存，切歌和重启后保持。谱码中的Off:hx仍优先隐藏。" };
            System.Windows.Automation.AutomationProperties.SetName(_renderChords, "和弦标记");
            var configButton=MakeButton("谱面配置");configButton.Content=new MaterialDesignThemes.Wpf.PackIcon{Kind=MaterialDesignThemes.Wpf.PackIconKind.Tune};configButton.ToolTip="谱面配置 / 返回预览";configButton.MinHeight=24;configButton.Padding=new Thickness(4);
            configButton.Click+=(_,_)=>{_configOpen=!_configOpen;UpdateConfigLayout();};DockPanel.SetDock(configButton,Dock.Right);previewHeading.Children.Add(configButton);
            var previewTitleRow=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            var previewLabel = new TextBlock { Text = "预览", Foreground = EditorBrush("#64748B"),VerticalAlignment=VerticalAlignment.Center }; _previewLabel = previewLabel; previewTitleRow.Children.Add(previewLabel);
            _layout.Width=86;_layout.Padding=new Thickness(6,3,6,3);_layout.Margin=new Thickness(8,0,0,0);_layout.MinHeight=26;
            previewTitleRow.Children.Add(_layout);previewHeading.Children.Add(previewTitleRow);
            _body = new Grid(); _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.88, GridUnitType.Star), MinWidth = 220 });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star), MinWidth = 260 }); root.Children.Add(_body);
            _notation = new TextBox { Text = document.Notation, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei"), FontSize = 14, Padding = new Thickness(4),
                BorderThickness = new Thickness(0), Background = Brushes.White };
            System.Windows.Automation.AutomationProperties.SetName(_notation, "歌谱代码");
            var codePane = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(16), Padding = new Thickness(14), Child = _notation }; _codePane = codePane;
            _body.Children.Add(codePane);
            _codeSplitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch,
                Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, ShowsPreview = true, Cursor = System.Windows.Input.Cursors.SizeWE };
            Grid.SetColumn(_codeSplitter, 1); _body.Children.Add(_codeSplitter);
            _codeSplitter.DragCompleted += (_, _) => { _labels.ColumnDefinitions[0].Width = _body.ColumnDefinitions[0].Width; _labels.ColumnDefinitions[2].Width = _body.ColumnDefinitions[2].Width; };
            _previewPane = new Border { Visibility = Visibility.Visible, Background = Brushes.Black,
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(16), ClipToBounds = true };
            _previewPane.SizeChanged += (_, _) => _previewPane.Clip = new RectangleGeometry(new Rect(0, 0, _previewPane.ActualWidth, _previewPane.ActualHeight), 16, 16);
            Grid.SetColumn(_previewPane, 2); _body.Children.Add(_previewPane);
            var previewRoot = new Grid(); _previewPane.Child = previewRoot;
            var paging = new StackPanel { Orientation = Orientation.Horizontal };
            var pagingCapsule = new Border { Child = paging, Background = EditorBrush("#282B34"), CornerRadius = new CornerRadius(20), Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12) };
            var previous = MakeButton("‹"); previous.Style = (Style)Resources["ScoreEditorPagingButton"]; previous.Margin = new Thickness(0);
            previous.ToolTip = "上一页"; System.Windows.Automation.AutomationProperties.SetName(previous, "预览上一页");
            previous.Click += (_, _) => ShowPreviewPage(_previewPage - 1); paging.Children.Add(previous);
            _pageNumber = new TextBlock { Foreground = EditorBrush("#4ADE80"), FontWeight = FontWeights.Bold, FontSize = 16,
                Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }; paging.Children.Add(_pageNumber);
            var next = MakeButton("›"); next.Style = (Style)Resources["ScoreEditorPagingButton"];
            next.ToolTip = "下一页"; System.Windows.Automation.AutomationProperties.SetName(next, "预览下一页");
            next.Click += (_, _) => ShowPreviewPage(_previewPage + 1); paging.Children.Add(next);
            _preview = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
            previewRoot.Children.Add(new ScrollViewer { Content = _preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 8, 8, 64) });
            previewRoot.Children.Add(pagingCapsule);
            _body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
            _body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310)});
            _labels.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
            _labels.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(310)});
            _configView=new StructuredScoreRenderConfigView(_configModel,_scoreColors,_renderChords);
            _configView.SetLayout(document.Layout);
            _configPane=new Border{Child=_configView,Background=Brushes.White,CornerRadius=new CornerRadius(14),ClipToBounds=true};Grid.SetColumn(_configPane,4);_body.Children.Add(_configPane);
            _configSplitter=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Center,ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=EditorBrush("#DCE3EC"),ShowsPreview=true,Cursor=System.Windows.Input.Cursors.SizeWE};Grid.SetColumn(_configSplitter,3);_body.Children.Add(_configSplitter);
            _configView.CloseRequested+=()=>{_configOpen=false;UpdateConfigLayout();};
            _configModel.Changed+=()=>{_configDirty=true;_manualCutsEdited=false;ScheduleEdit(true);};
            _configModel.ValidationChanged+=()=>{if(!_configModel.IsValid){_save.IsEnabled=false;_status.Text=_configModel.Error;}};
            SizeChanged+=(_,_)=>UpdateConfigLayout();
            Core.ConfigManager.Instance.ImageBackgroundColorChanged+=OnPreviewBackgroundChanged;
            UpdateConfigLayout();
            _editTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            _editTimer.Tick += async (_, _) => { _editTimer.Stop(); if (_needsAnalysis) await AnalyzeAsync(true); else if (_numbersDirty) await ApplyNumbersAsync(); };
            _notation.TextChanged += (_, _) => ScheduleEdit(true);
            _title.TextChanged += (_, _) => ScheduleEdit(false);
            _pageMarks.TextChanged += (_, _) => { if(!_suppressChanges)_manualCutsEdited=true;UpdatePageHintVisibility(); ScheduleEdit(false); };
            _pageMarks.GotKeyboardFocus += (_, _) => UpdatePageHintVisibility();
            _pageMarks.LostKeyboardFocus += (_, _) => UpdatePageHintVisibility();
            _layout.SelectionChanged += (_, _) =>
            { _configView.SetLayout((StructuredScoreLayout)_layout.SelectedIndex);ScheduleEdit(true); };
            _renderChords.Checked += OnRenderChordsToggled;
            _renderChords.Unchecked += OnRenderChordsToggled;
            Core.ConfigManager.Instance.StructuredScoreRenderChordsChanged += OnGlobalRenderChordsChanged;
            auto.Click += async (_, _) =>
            {
                _suppressChanges = true; _pageMarks.Clear(); _suppressChanges = false;
                if (_analyzedNotation != _notation.Text) await AnalyzeAsync(true);
                if (_analyzedNotation == _notation.Text) await ApplyNumbersAsync();
            };
            _textColor.SelectionChanged += (_, _) => OnScoreColorSelected(_textColor, false);
            _lyricColor.SelectionChanged += (_, _) => OnScoreColorSelected(_lyricColor, true);
            _sameScoreColor.Click += (_, _) => SetScoreColorMode(true);
            _separateScoreColor.Click += (_, _) => SetScoreColorMode(false);
            Core.ConfigManager.Instance.StructuredScoreTextColorChanged += OnGlobalScoreColorsChanged;
            WriteMarks();
            Loaded += async (_, _) => await AnalyzeAsync(false);
            Closing += async (_, e) =>
            {
                if (_writing || _closingEdit) { e.Cancel = true; _status.Text = "正在自动保存，请稍候…"; return; }
                if (_numbersDirty && !_needsAnalysis && _applyCuts != null && _notation.Text == _original.Notation)
                {
                    e.Cancel = true; _closingEdit = true;
                    await ApplyNumbersAsync(); _closingEdit = false;
                    // 同步完成的保存也不能在Closing事件栈内再次Close，交给下一轮Dispatcher。
                    if (_save.IsEnabled) _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Close));
                }
            };
            Closed += (_, _) => { Core.ConfigManager.Instance.StructuredScoreTextColorChanged-=OnGlobalScoreColorsChanged;Core.ConfigManager.Instance.StructuredScoreRenderChordsChanged-=OnGlobalRenderChordsChanged;Core.ConfigManager.Instance.ImageBackgroundColorChanged-=OnPreviewBackgroundChanged;_closed = true; ++_editVersion; _editTimer.Stop(); _analysisCts?.Cancel(); CancelPreviewWork(); _previewBitmaps.Clear(); };
        }

        private ComboBox CreateScoreColorPicker(string hex, string name)
        {
            var choices = Core.ConfigManager.Instance.GetStructuredScoreColorPresets()
                .Select(p => new ColorChoice(p.Name, $"#{p.R:X2}{p.G:X2}{p.B:X2}")).ToList();
            if (!choices.Any(c => c.Hex == hex)) choices.Add(new("自定义", hex));
            choices.Add(new("更多色盘…", "custom"));
            var picker = new ComboBox { ItemsSource = choices, SelectedItem = choices.First(c => c.Hex == hex),
                ItemTemplate = (DataTemplate)Resources["ScoreEditorColorChoice"], Margin = new Thickness(0, 0, 0, 6),
                ToolTip = name + "，选择立即保存，对全部码谱生效" };
            System.Windows.Automation.AutomationProperties.SetName(picker, name);
            return picker;
        }

        private void UpdateScoreColorControls()
        {
            var config = Core.ConfigManager.Instance;
            bool previous = _suppressChanges; _suppressChanges = true;
            try
            {
                _textColorHex = config.StructuredScoreTextColor;
                void Select(ComboBox picker, string hex)
                {
                    var choices = (List<ColorChoice>)picker.ItemsSource;
                    var choice = choices.FirstOrDefault(c => c.Hex == hex);
                    if (choice == null) { choice = new("自定义", hex); choices.Insert(choices.Count - 1, choice); picker.Items.Refresh(); }
                    picker.SelectedItem = choice;
                }
                Select(_textColor, _textColorHex);
                Select(_lyricColor, config.StructuredScoreLyricColor ?? _textColorHex);
                bool same = config.StructuredScoreLyricColor == null;
                _noteColorLabel.Text = same ? "音符与歌词颜色" : "音符颜色";
                _lyricColorRow.Visibility = same ? Visibility.Collapsed : Visibility.Visible;
                void Highlight(Button button, bool active)
                {
                    button.Background = active ? EditorBrush("#2563EB") : Brushes.Transparent;
                    button.Foreground = active ? Brushes.White : EditorBrush("#64748B");
                    button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                }
                Highlight(_sameScoreColor, same); Highlight(_separateScoreColor, !same);
            }
            finally { _suppressChanges = previous; }
        }

        private void OnScoreColorSelected(ComboBox picker, bool lyrics)
        {
            if (_suppressChanges || _closed || picker.SelectedItem is not ColorChoice selected) return;
            string hex = selected.Hex;
            if (hex == "custom")
            {
                using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
                var config = Core.ConfigManager.Instance;
                var color = StructuredScoreDocument.ParseTextColor(lyrics ? config.StructuredScoreLyricColor ?? config.StructuredScoreTextColor : config.StructuredScoreTextColor);
                dialog.Color = System.Drawing.Color.FromArgb(color.Red, color.Green, color.Blue);
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) { UpdateScoreColorControls(); return; }
                hex = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
            }
            try
            {
                if (lyrics) Core.ConfigManager.Instance.StructuredScoreLyricColor = hex;
                else Core.ConfigManager.Instance.StructuredScoreTextColor = hex;
                UpdateScoreColorControls();
            }
            catch (Exception ex) { UpdateScoreColorControls(); _status.Text = "码谱颜色未保存：" + ex.Message; }
        }

        private void SetScoreColorMode(bool same)
        {
            if (_suppressChanges || _closed) return;
            try
            {
                var config = Core.ConfigManager.Instance;
                if ((config.StructuredScoreLyricColor == null) != same)
                    config.StructuredScoreLyricColor = same ? null : config.StructuredScoreTextColor;
                UpdateScoreColorControls();
            }
            catch (Exception ex) { UpdateScoreColorControls(); _status.Text = "码谱颜色未保存：" + ex.Message; }
        }

        private void OnGlobalScoreColorsChanged()
        {
            if (_closed) return;
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)OnGlobalScoreColorsChanged); return; }
            UpdateScoreColorControls();
            CancelPreviewWork();
            _status.Text = "码谱颜色已保存";
            if (!_busy && !_needsAnalysis && _configModel.IsValid && _previewPane.Visibility == Visibility.Visible)
            {
                try { _ = RefreshPreviewAsync(ReadEditor()); }
                catch (Exception ex) { _status.Text = "颜色已保存，预览未刷新：" + ex.Message; }
            }
        }

        private void OnRenderChordsToggled(object sender, RoutedEventArgs e)
        {
            if (_suppressChanges || _closed) return;
            try { Core.ConfigManager.Instance.StructuredScoreRenderChords = _renderChords.IsChecked == true; }
            catch (Exception ex)
            {
                _suppressChanges = true;
                _renderChords.IsChecked = Core.ConfigManager.Instance.StructuredScoreRenderChords;
                _suppressChanges = false;
                _status.Text = "全局和弦设置未保存：" + ex.Message;
            }
        }

        private void OnGlobalRenderChordsChanged()
        {
            if (_closed) return;
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)OnGlobalRenderChordsChanged); return; }
            _suppressChanges = true;
            _renderChords.IsChecked = Core.ConfigManager.Instance.StructuredScoreRenderChords;
            _suppressChanges = false;
            CancelPreviewWork();
            _status.Text = "全局和弦设置已保存";
            ScheduleEdit(true);
        }

        private void OnPreviewBackgroundChanged(string hex)
        { if(_closed)return;Dispatcher.BeginInvoke(new Action(()=>{if(!_closed&&_configModel.DisplayStyle!=null)_previewPane.Background=EditorBrush(hex);})); }
        private void UpdateConfigLayout()
        {
            if(_body==null||_configPane==null)return;
            bool open=_configOpen&&!_codeExpanded;bool wide=ActualWidth>=1240 || ActualWidth==0&&Width>=1240;
            _configPane.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            _configSplitter.Visibility=open&&wide?Visibility.Visible:Visibility.Collapsed;
            _body.ColumnDefinitions[3].Width=new GridLength(open&&wide?10:0);_body.ColumnDefinitions[4].Width=new GridLength(open&&wide?310:0);
            _labels.ColumnDefinitions[3].Width=_body.ColumnDefinitions[3].Width;_labels.ColumnDefinitions[4].Width=_body.ColumnDefinitions[4].Width;
            Grid.SetColumn(_configPane,wide?4:2);Grid.SetColumnSpan(_configPane,wide?1:3);
            _previewPane.Visibility=_codeExpanded||open&&!wide?Visibility.Collapsed:Visibility.Visible;
            _previewLabel.Text=open&&!wide?"配置 · 点右侧按钮返回预览":"预览";
        }
        private static Brush EditorBrush(string hex) => (Brush)new BrushConverter().ConvertFromString(hex);
        private void ToggleCodeExpanded()
        {
            if (!_codeExpanded)
            {
                _codeWidth = _body.ColumnDefinitions[0].Width; _previewWidth = _body.ColumnDefinitions[2].Width;
                Grid.SetColumnSpan(_codePane, 3); _previewPane.Visibility = Visibility.Collapsed; _codeSplitter.Visibility = Visibility.Collapsed;
                _previewLabel.Visibility = Visibility.Collapsed;
                _expandCode.ToolTip = "返回预览";
            }
            else
            {
                Grid.SetColumnSpan(_codePane, 1); _body.ColumnDefinitions[0].Width = _codeWidth; _body.ColumnDefinitions[2].Width = _previewWidth;
                _previewPane.Visibility = Visibility.Visible; _codeSplitter.Visibility = Visibility.Visible; _expandCode.ToolTip = "展开编辑";
                _previewLabel.Visibility = Visibility.Visible;
                if (_analyzedNotation == _notation.Text && !_busy)
                {
                    try { _ = RefreshPreviewAsync(ReadEditor()); }
                    catch (ScoreIntegrationException) { /* 编辑未完成时保持当前预览，不打断展开/收起。 */ }
                }
            }
            _codeExpanded = !_codeExpanded;
            UpdateConfigLayout();_notation.Focus();
        }
        private Button MakeButton(string text) => new() { Content = text, Style = (Style)Resources["ScoreEditorButton"], Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0) };
        private void InitializeEditorStyles()
        {
            // 局部轻量模板隔离应用全局深色Material主题，不改变其它窗口，也不引入动画和图片装饰。
            Resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <Style x:Key='ScoreEditorCheckBox' TargetType='CheckBox'>
  <Setter Property='Foreground' Value='#334155'/><Setter Property='Background' Value='Transparent'/>
  <Setter Property='Cursor' Value='Hand'/><Setter Property='MinHeight' Value='28'/>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
   <Border x:Name='FocusFrame' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1' CornerRadius='6' Padding='3'>
    <Grid>
     <Grid.ColumnDefinitions><ColumnDefinition Width='18'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
     <Border x:Name='Box' Width='18' Height='18' Background='White' BorderBrush='#64748B' BorderThickness='1.5' CornerRadius='3' VerticalAlignment='Center'>
      <Path x:Name='CheckMark' Data='M 1,6 L 4,9 L 10,2' Stroke='White' StrokeThickness='2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' HorizontalAlignment='Center' VerticalAlignment='Center' Visibility='Collapsed'/>
     </Border>
     <ContentPresenter Grid.Column='1' Margin='7,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='True'/>
    </Grid>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#2563EB'/></Trigger>
    <Trigger Property='IsChecked' Value='True'>
     <Setter TargetName='Box' Property='Background' Value='#2563EB'/><Setter TargetName='Box' Property='BorderBrush' Value='#2563EB'/>
     <Setter TargetName='CheckMark' Property='Visibility' Value='Visible'/>
    </Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='FocusFrame' Property='BorderBrush' Value='#2563EB'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='FocusFrame' Property='Opacity' Value='0.6'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='ScoreEditorButton' TargetType='Button'>
  <Setter Property='Background' Value='#E7EAF0'/><Setter Property='Foreground' Value='#334155'/>
  <Setter Property='BorderBrush' Value='Transparent'/><Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Cursor' Value='Hand'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='MinHeight' Value='36'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
   <Border x:Name='Surface' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='10' Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Surface' Property='Opacity' Value='0.85'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='Surface' Property='Opacity' Value='0.65'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Surface' Property='Opacity' Value='0.45'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Surface' Property='BorderBrush' Value='#2563EB'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='ScoreEditorPagingButton' TargetType='Button' BasedOn='{StaticResource ScoreEditorButton}'>
  <Setter Property='Background' Value='Transparent'/><Setter Property='Foreground' Value='White'/><Setter Property='FontSize' Value='20'/>
  <Setter Property='MinWidth' Value='32'/><Setter Property='MinHeight' Value='30'/><Setter Property='Padding' Value='8,0'/>
 </Style>
 <Style TargetType='TextBox'>
  <Setter Property='Background' Value='White'/><Setter Property='Foreground' Value='#172338'/><Setter Property='CaretBrush' Value='#172338'/>
  <Setter Property='SelectionBrush' Value='#BFDBFE'/><Setter Property='BorderBrush' Value='Transparent'/><Setter Property='BorderThickness' Value='0'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
   <Border x:Name='Surface' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='10'>
    <ScrollViewer x:Name='PART_ContentHost'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Surface' Property='BorderBrush' Value='#CCD3DE'/></Trigger>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='Surface' Property='BorderBrush' Value='#2563EB'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Surface' Property='Opacity' Value='0.5'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='ScoreEditorTitle' TargetType='TextBox' BasedOn='{StaticResource {x:Type TextBox}}'>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
   <Border x:Name='Underline' BorderBrush='Transparent' BorderThickness='0,0,0,1'>
    <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'/>
   </Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Underline' Property='BorderBrush' Value='#CCD3DE'/></Trigger>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='Underline' Property='BorderBrush' Value='#2563EB'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ScrollBar'>
  <Setter Property='Width' Value='8'/><Setter Property='Background' Value='Transparent'/><Setter Property='Foreground' Value='#929CAA'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
   <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='{TemplateBinding Orientation}'>
    <Track.DecreaseRepeatButton><RepeatButton x:Name='Decrease' Command='ScrollBar.PageUpCommand' Focusable='False'>
     <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
    </RepeatButton></Track.DecreaseRepeatButton>
    <Track.Thumb><Thumb>
     <Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='#929CAA' CornerRadius='3' Margin='1' Opacity='0.55'/></ControlTemplate></Thumb.Template>
    </Thumb></Track.Thumb>
    <Track.IncreaseRepeatButton><RepeatButton x:Name='Increase' Command='ScrollBar.PageDownCommand' Focusable='False'>
     <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template>
    </RepeatButton></Track.IncreaseRepeatButton>
   </Track>
   <ControlTemplate.Triggers>
    <Trigger Property='Orientation' Value='Horizontal'><Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/><Setter TargetName='Decrease' Property='Command' Value='{x:Static ScrollBar.PageLeftCommand}'/><Setter TargetName='Increase' Property='Command' Value='{x:Static ScrollBar.PageRightCommand}'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
  <Style.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter Property='Width' Value='Auto'/><Setter Property='Height' Value='8'/></Trigger></Style.Triggers>
 </Style>
 <DataTemplate x:Key='ScoreEditorColorChoice'>
  <StackPanel Orientation='Horizontal'>
   <Border Width='12' Height='12' CornerRadius='6' Background='{Binding Swatch}' BorderBrush='#8A93A3' BorderThickness='1' Margin='0,0,8,0' VerticalAlignment='Center'/>
   <TextBlock Text='{Binding Name}' VerticalAlignment='Center'/>
  </StackPanel>
 </DataTemplate>
 <Style TargetType='ComboBoxItem'>
  <Setter Property='Foreground' Value='#172338'/><Setter Property='Background' Value='White'/><Setter Property='Padding' Value='12,9'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
   <Border x:Name='Item' Padding='{TemplateBinding Padding}' Background='{TemplateBinding Background}' CornerRadius='6'><ContentPresenter/></Border>
   <ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Item' Property='Background' Value='#EFF6FF'/></Trigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style TargetType='ComboBox'>
  <Setter Property='Foreground' Value='#172338'/><Setter Property='Background' Value='Transparent'/><Setter Property='BorderBrush' Value='Transparent'/><Setter Property='BorderThickness' Value='0'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
   <Grid>
    <ToggleButton Style='{x:Null}' OverridesDefaultStyle='True' HorizontalAlignment='Stretch' VerticalAlignment='Stretch' MinWidth='0' MinHeight='0' Padding='0' Focusable='False' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}' ClickMode='Press'>
     <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border Background='{Binding Background, RelativeSource={RelativeSource AncestorType=ComboBox}}' CornerRadius='10'/></ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}' Margin='10,6,28,6' VerticalAlignment='Center' IsHitTestVisible='False'/>
    <Path Data='M0 0L4 4L8 0' Stroke='#64748B' StrokeThickness='1.5' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,14,0' IsHitTestVisible='False'/>
    <Border x:Name='FocusRing' CornerRadius='10' BorderBrush='Transparent' BorderThickness='1' IsHitTestVisible='False'/>
    <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
     <Border Background='White' BorderBrush='#DCE3EC' BorderThickness='1' CornerRadius='12' Padding='4' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' Margin='0,4,0,0'>
      <ScrollViewer MaxHeight='240'><ItemsPresenter/></ScrollViewer>
     </Border>
    </Popup>
   </Grid>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='FocusRing' Property='BorderBrush' Value='#CCD3DE'/></Trigger>
    <Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='FocusRing' Property='BorderBrush' Value='#2563EB'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
   </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
 <Style x:Key='ScoreEditorExpander' TargetType='Expander'>
  <Setter Property='Background' Value='Transparent'/><Setter Property='Foreground' Value='#334155'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Expander'>
   <StackPanel>
    <ToggleButton Style='{x:Null}' OverridesDefaultStyle='True' IsChecked='{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'
                  Foreground='{TemplateBinding Foreground}' Background='#EFF2F6' HorizontalContentAlignment='Stretch' MinHeight='34'>
     <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'>
      <Border x:Name='ExpanderHeader' Background='{TemplateBinding Background}' CornerRadius='8' Padding='10,8' BorderBrush='Transparent' BorderThickness='1'>
       <DockPanel>
        <Path x:Name='Chevron' DockPanel.Dock='Right' Data='M0 0L4 4L8 0' Stroke='#64748B' StrokeThickness='1.5' Width='8' Height='4' Margin='8,0,0,0' VerticalAlignment='Center' RenderTransformOrigin='0.5,0.5'/>
        <ContentPresenter Content='{Binding Header, RelativeSource={RelativeSource AncestorType=Expander}}' VerticalAlignment='Center'/>
       </DockPanel>
      </Border>
      <ControlTemplate.Triggers>
       <Trigger Property='IsChecked' Value='True'><Setter TargetName='Chevron' Property='RenderTransform'><Setter.Value><RotateTransform Angle='180'/></Setter.Value></Setter></Trigger>
       <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='ExpanderHeader' Property='Background' Value='#E5EBF3'/></Trigger>
       <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ExpanderHeader' Property='BorderBrush' Value='#2563EB'/></Trigger>
      </ControlTemplate.Triggers>
     </ControlTemplate></ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter x:Name='ExpandedContent' Content='{TemplateBinding Content}' Visibility='Collapsed' Margin='2,8,2,0'/>
   </StackPanel>
   <ControlTemplate.Triggers><Trigger Property='IsExpanded' Value='True'><Setter TargetName='ExpandedContent' Property='Visibility' Value='Visible'/></Trigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
 </Style>
</ResourceDictionary>");
        }
        private void ScheduleEdit(bool analyze)
        {
            if (_suppressChanges || _closed || !_configModel.IsValid) return;
            ++_editVersion; _analysisCts?.Cancel(); CancelPreviewWork();
            _needsAnalysis |= analyze; _numbersDirty |= !analyze;
            _save.IsEnabled = false; _editTimer.Stop(); _editTimer.Start();
            if (!analyze) UpdateSummary();
        }
        private void WriteMarks()
        {
            _suppressChanges = true;
            var layout = (StructuredScoreLayout)_layout.SelectedIndex;
            var values = layout == StructuredScoreLayout.Paginated ? _pageLines?.SelectMany(p => p).ToArray() : _combinedPageLines;
            bool manual = layout == StructuredScoreLayout.Paginated ? _pageLinesManual == true : _combinedPageLinesManual == true;
            _pageMarks.Text = layout == StructuredScoreLayout.LongPage || values == null || !manual ? "" : FormatNumbers(values);
            var defaults = layout == StructuredScoreLayout.Paginated ? _defaultPageLines?.SelectMany(p => p).ToArray() : _defaultCombinedPageLines;
            _pageHint.Text = layout == StructuredScoreLayout.LongPage ? "" : FormatNumbers(defaults ?? values);
            UpdatePageHintVisibility();
            _pageMarks.IsEnabled = layout != StructuredScoreLayout.LongPage;
            _suppressChanges = false; UpdateSummary();
        }
        private void UpdatePageHintVisibility()
        {
            _pageHint.Visibility = string.IsNullOrWhiteSpace(_pageMarks.Text) && !_pageMarks.IsKeyboardFocusWithin
                ? Visibility.Visible : Visibility.Collapsed;
        }
        private static string FormatNumbers(int[] values) => values == null ? "" : string.Join(values.All(n => n < 10) ? "" : " ", values);
        private int[] ReadNumbers()
        {
            if (string.IsNullOrWhiteSpace(_pageMarks.Text))
            {
                var defaults = (StructuredScoreLayout)_layout.SelectedIndex == StructuredScoreLayout.Paginated ? _defaultPageLines?.SelectMany(p => p).ToArray() : _defaultCombinedPageLines;
                if (defaults == null) throw new ScoreIntegrationException("谱文正在分析，请稍候。");
                return defaults.ToArray();
            }
            var values = ParsePageNumbers(_pageMarks.Text, _totalLines);
            if (values.Length > 6000 || values.Sum(n => (long)n) != _totalLines)
                throw new ScoreIntegrationException($"本版式共 {_totalLines} 行，当前合计 {values.Sum(n => (long)n)} 行；请完整分配，不漏行、不重复。");
            return values;
        }
        private static int[] ParsePageNumbers(string text, int totalLines)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ScoreIntegrationException("填写分页脚本，或点击自动分配。");
            if (text.Length > 30000) throw new ScoreIntegrationException("分页脚本过长。");
            var tokens = Regex.Split(text.Trim(), @"\s+");
            if (tokens.Any(t => t.Any(c => c < '0' || c > '9')))
                throw new ScoreIntegrationException("分页脚本只接受正整数，可连续输入或用空格隔开。");
            var spaced = tokens.Select(t => int.TryParse(t, out int value) && value > 0 && value <= 6000 ? value : 0).ToArray();
            // 完整旧方案保持原义；有空格且各段不超过总行数时，兼容12 4这样的多位行数。
            // 4444、4 423仍分别是4 4 4 4、4 4 2 3。只在编辑器解析末页收余，文件仍保存完整方案。
            if (spaced.All(n => n > 0) && spaced.Sum(n => (long)n) == totalLines) return spaced;
            if (tokens.Where((t, i) => t.Contains('0') && spaced[i] == 0).Any())
                throw new ScoreIntegrationException("每页行数必须大于0，且不能超过6000。");
            var compact = tokens.SelectMany((t, i) => t.Contains('0') ? new[] { spaced[i] } : t.Select(c => c - '0')).ToArray();
            if (compact.Length > 6000) throw new ScoreIntegrationException("分页脚本过长。");
            var requested = tokens.Length > 1 && spaced.All(n => n > 0 && n <= totalLines) ? spaced : compact;
            if (totalLines <= 0) return requested;
            var pages = new List<int>(); int remaining = totalLines;
            for (int i = 0; i < requested.Length && remaining > 0; i++)
            {
                int count = i == requested.Length - 1 ? remaining : Math.Min(requested[i], remaining);
                if (count > 6000) throw new ScoreIntegrationException("每页行数必须大于0，且不能超过6000。");
                pages.Add(count); remaining -= count;
            }
            return pages.ToArray();
        }
        private void UpdateSummary()
        {
            if ((StructuredScoreLayout)_layout.SelectedIndex == StructuredScoreLayout.LongPage)
            { _pageSummary.Text = "长页"; return; }
            // 首次回填手动分页早于 Loaded 分析，尚无当前谱文的行数可供校验。
            if (_totalLines <= 0 || _needsAnalysis || _analyzedNotation != _notation.Text)
            { _pageSummary.Text = "待分析"; return; }
            try
            {
                var values = ReadNumbers();
                long total = values.Sum(n => (long)n);
                string kind = !string.IsNullOrWhiteSpace(_pageMarks.Text) ? "手动" : "自动";
                _pageSummary.Text = $"{kind} · {values.Length} 页 · {total} 行";
                _pageSummary.Foreground = _totalLines > 0 && total != _totalLines ? Brushes.Firebrick : Brushes.DimGray;
            }
            catch (ScoreIntegrationException) { _pageSummary.Text = "待分析"; }
        }
        private StructuredScoreDocument ReadEditor(bool readNumbers = true)
        {
            if(!_configModel.IsValid)throw new ScoreIntegrationException(_configModel.Error);
            if (_analyzedNotation != _notation.Text) throw new ScoreIntegrationException("谱文正在分析或分析失败，请先完成自动分析。");
            string title = _title.Text.Trim(), notation = _notation.Text;
            var heading = new Regex(@"^T(?:<[^>]*>)?[:：]([^\r\n]*)", RegexOptions.Multiline);
            var match = heading.Match(notation);
            if (!match.Success) notation = "T:" + title + "\n" + notation;
            else if (match.Groups[1].Value.Trim() != title)
                notation = heading.Replace(notation, _ => "T:" + title, 1);
            var layout = (StructuredScoreLayout)_layout.SelectedIndex;
            var document = new StructuredScoreDocument { Id = _original.Id, Title = title, Notation = notation, ShigebenId = _original.ShigebenId,
                CanvasEdits = _canvasEdits?.Clone(),
                Lyrics = _original.Lyrics, LyricsFromNotation = _original.LyricsFromNotation,
                ManualPaginationProfiles = notation == _original.Notation ? _original.ManualPaginationProfiles : null,
                UseEmbeddedRenderStyle=_original.UseEmbeddedRenderStyle,
                RenderStyle=_configModel.DisplayStyle, RenderStyleOverride=_configModel.DisplayStyle, OriginPath=_original.OriginPath, ExpectedNotation=_original.ExpectedNotation??_original.Notation, ExtensionData=_original.ExtensionData==null?null:new(_original.ExtensionData), PageLinesGeometryKey=_pageLinesGeometryKey, CombinedPageLinesGeometryKey=_combinedPageLinesGeometryKey,
                NotationType = _original.NotationType, TextColor = _original.TextColor, RenderChords = _original.RenderChords, RenderChordsOverride = Core.ConfigManager.Instance.StructuredScoreRenderChords, Layout = layout, LongPageMode = _original.LongPageMode, Page = _previewPage, RenderRevision = _original.RenderRevision, PreferredOpeningLayout = _original.PreferredOpeningLayout,
                PageLinesManual = _pageLinesManual, CombinedPageLinesManual = _combinedPageLinesManual,
                PageLines = _pageLines?.Select(p => p.ToArray()).ToArray(), CombinedPageLines = _combinedPageLines?.ToArray() };
            if (readNumbers && layout != StructuredScoreLayout.LongPage)
            {
                var numbers = ReadNumbers();
                bool manual = !string.IsNullOrWhiteSpace(_pageMarks.Text);
                string editedGeometry = _manualCutsEdited && !manual ? document.PaginationGeometry(document.RenderStyle) : null;
                if (_manualCutsEdited && manual && document.RenderStyle?.IsAdaptive == true)
                {
                    // A fresh script is explicitly authored for the current analyzed smart layout.
                    // Bind it here; a null key is reserved for unowned legacy cuts and must not
                    // make the shared preparation path silently replace this edit with defaults.
                    var style = document.EffectiveRenderStyle;
                    string bands = StructuredScoreLayoutRenderer.BandIdentity(document.Notation, layout,
                        CancellationToken.None, document.EffectiveRenderChords, style);
                    editedGeometry = StructuredScoreDocument.ManualPaginationGeometryKey(bands, document.EffectiveRenderChords, style);
                }
                if (layout == StructuredScoreLayout.Paginated)
                {
                    if (_manualCutsEdited) document.PageLinesGeometryKey = editedGeometry;
                    document.PageLinesManual = manual;
                    document.PageLines = manual ? new[] { numbers } : _defaultPageLines.Select(p => p.ToArray()).ToArray();
                }
                else
                {
                    if (_manualCutsEdited) document.CombinedPageLinesGeometryKey = editedGeometry;
                    document.CombinedPageLinesManual = manual;
                    document.CombinedPageLines = numbers;
                }
            }
            return document;
        }
        private async Task AnalyzeAsync(bool reset)
        {
            if(!_configModel.IsValid)return;
            _editTimer.Stop(); _needsAnalysis = false; _numbersDirty = false;
            _analysisCts?.Cancel(); var cts = new CancellationTokenSource(); _analysisCts = cts;
            long version = ++_editVersion; _busy = true; _save.IsEnabled = false;
            string source = _notation.Text; bool sourceChanged = source != _analyzedNotation;
            if (sourceChanged) _codeLineCount.Text = "";
            string titleBeforeAnalysis = _title.Text;
            var layout = sourceChanged && reset ? StructuredScoreLayout.Paginated : (StructuredScoreLayout)_layout.SelectedIndex;
            var renderStyle = _configModel.DisplayStyle;
            if (_original.ManualPaginationProfiles != null && source == _original.Notation && !_manualCutsEdited)
            {
                var draft = new StructuredScoreDocument
                {
                    ManualPaginationProfiles = _original.ManualPaginationProfiles, RenderChordsOverride = Core.ConfigManager.Instance.StructuredScoreRenderChords,
                    PageLines = _pageLines, PageLinesManual = _pageLinesManual, PageLinesGeometryKey = _pageLinesGeometryKey,
                    CombinedPageLines = _combinedPageLines, CombinedPageLinesManual = _combinedPageLinesManual,
                    CombinedPageLinesGeometryKey = _combinedPageLinesGeometryKey
                };
                StructuredScorePaginationProfiles.Restore(draft, draft.PaginationGeometry(renderStyle));
                _pageLines = draft.PageLines; _pageLinesManual = draft.PageLinesManual; _pageLinesGeometryKey = draft.PageLinesGeometryKey;
                _combinedPageLines = draft.CombinedPageLines; _combinedPageLinesManual = draft.CombinedPageLinesManual;
                _combinedPageLinesGeometryKey = draft.CombinedPageLinesGeometryKey;
            }
            var combinedPlan = sourceChanged && reset ? null : _combinedPageLines?.ToArray();
            bool? combinedManual = sourceChanged && reset ? false : _combinedPageLinesManual;
            string renderRevision = _original.RenderRevision;
            bool renderChords = Core.ConfigManager.Instance.StructuredScoreRenderChords;
            string pageGeometry = _pageLinesGeometryKey, combinedGeometry = _combinedPageLinesGeometryKey;
            bool manualPage = _pageLinesManual != false && _pageLines != null;
            bool manualCombined = _combinedPageLinesManual != false && _combinedPageLines != null;
            bool reconfirmedCuts = _manualCutsEdited;
            _status.Text = "正在分析谱文…";
            try
            {
                var analysis = await Task.Run(() =>
                {
                    // 几何标识属于编辑草稿，不在分析/预览过程中修改原文档。
                    // 来源未知的旧手动数字也先按原配置建立标识，不能直接绑定新字号。
                    if (layout != StructuredScoreLayout.LongPage && manualPage && pageGeometry == null)
                        pageGeometry = StructuredScoreDocument.ManualPaginationGeometryKey(StructuredScoreLayoutRenderer.BandIdentity(_original.Notation, StructuredScoreLayout.Paginated, cts.Token, _original.RenderChords, _original.EffectiveRenderStyle), _original.RenderChords, _original.EffectiveRenderStyle);
                    if (layout != StructuredScoreLayout.LongPage && manualCombined && combinedGeometry == null)
                        combinedGeometry = StructuredScoreDocument.ManualPaginationGeometryKey(StructuredScoreLayoutRenderer.BandIdentity(_original.Notation, StructuredScoreLayout.Combined, cts.Token, _original.RenderChords, _original.EffectiveRenderStyle), _original.RenderChords, _original.EffectiveRenderStyle);
                    // 初次加载不是修改谱文，也必须核对旧数字是否属于当前布局引擎。
                    bool layoutOnly = !sourceChanged || !reset && source == _original.Notation;
                    bool reflowPage = layout != StructuredScoreLayout.LongPage && layoutOnly && !reconfirmedCuts && manualPage &&
                        ManualPageLinesNeedReflow(pageGeometry, source, StructuredScoreLayout.Paginated, renderChords, renderStyle, cts.Token);
                    bool reflowCombined = layout != StructuredScoreLayout.LongPage && layoutOnly && !reconfirmedCuts && manualCombined &&
                        ManualPageLinesNeedReflow(combinedGeometry, source, StructuredScoreLayout.Combined, renderChords, renderStyle, cts.Token);
                    var analysisStyle = StructuredScoreRenderStyle.ForLayout(renderStyle, layout);
                    var availability = new StructuredScoreDocument { Notation = source, RenderRevision = renderRevision, RenderChordsOverride = renderChords, RenderStyle=analysisStyle, RenderStyleOverride=analysisStyle,
                        CombinedPageLines = reflowCombined ? null : combinedPlan, CombinedPageLinesManual = reflowCombined ? false : combinedManual };
                    bool canCombine = availability.PrepareSinglePageCombinedAvailability(cts.Token);
                    var selected = layout == StructuredScoreLayout.Combined && !canCombine ? StructuredScoreLayout.Paginated : layout;
                    var plan = selected==StructuredScoreLayout.LongPage ? StructuredScoreLayoutRenderer.MeasureBandLines(source,cts.Token,renderChords,analysisStyle,StructuredScoreLayout.LongPage) :
                        StructuredScoreLayoutRenderer.CreatePageLines(source,selected,cts.Token,renderChords,renderStyle);
                    var sourceCounts = ExtendedScoreNotationRenderer.SourceRowCounts(source, cts.Token);
                    int sourceRows = selected == StructuredScoreLayout.Combined ? sourceCounts[0] : sourceCounts.Sum();
                    return (Plan: plan, SourceRows: sourceRows, Selected: selected, CanCombine: canCombine, ReflowPage: reflowPage,
                        ReflowCombined: reflowCombined, PageGeometry: pageGeometry, CombinedGeometry: combinedGeometry);
                }, cts.Token);
                if (version != _editVersion || _closed) return;
                var result = analysis.Plan; layout = analysis.Selected;
                if (result.Length == 0 || result.Sum(p => p.Length) == 0) throw new ScoreIntegrationException("谱文无效，没有可显示的完整谱行。");
                _suppressChanges = true;
                if (sourceChanged)
                {
                    var title = Regex.Match(source, @"^T(?:<[^>]*>)?[:：]([^\r\n]*)", RegexOptions.Multiline);
                    if (title.Success && !string.IsNullOrWhiteSpace(title.Groups[1].Value) && _title.Text == titleBeforeAnalysis) _title.Text = title.Groups[1].Value.Trim();
                }
                _combinedLayoutItem.IsEnabled = analysis.CanCombine;
                _combinedLayoutItem.ToolTip=analysis.CanCombine?"合页在当前方案中完整放入一页":"当前方案合页超高或不是同旋律多节；请使用分页/长页。";
                _layout.SelectedIndex = (int)layout; _suppressChanges = false;
                _totalLines = result.Sum(p => p.Sum());
                _codeLineCount.Text = analysis.SourceRows == _totalLines ? $"· 源谱 {_totalLines} 行" : $"· 源谱 {analysis.SourceRows} 行 / 显示 {_totalLines} 行";
                _pageLinesGeometryKey = analysis.PageGeometry;
                _combinedPageLinesGeometryKey = analysis.CombinedGeometry;
                if (analysis.ReflowPage)
                { _pageLines = null; _pageLinesManual = false; _pageLinesGeometryKey = null; }
                if (analysis.ReflowCombined)
                { _combinedPageLines = null; _combinedPageLinesManual = false; _combinedPageLinesGeometryKey = null; }
                if (analysis.ReflowPage || analysis.ReflowCombined)
                    _paginationReflowNotice = "新配置改变了谱行，预览已自动重新分页；原文件未改，点击保存后应用。";
                if (sourceChanged && reset)
                {
                    _pageLines = null; _combinedPageLines = null; _pageLinesManual = false; _combinedPageLinesManual = false;
                    _pageLinesGeometryKey = null; _combinedPageLinesGeometryKey = null;
                }
                if (layout == StructuredScoreLayout.Combined)
                {
                    _defaultCombinedPageLines = result[0];
                    if (_combinedPageLinesManual == null) _combinedPageLinesManual = _combinedPageLines != null;
                    if (_combinedPageLinesManual != true || _combinedPageLines == null) _combinedPageLines = result[0];
                }
                else
                {
                    _defaultPageLines = result;
                    if (_pageLinesManual == null) _pageLinesManual = _pageLines != null;
                    if (_pageLinesManual != true || _pageLines == null) _pageLines = result;
                }
                _analyzedNotation = source; WriteMarks();
                _save.IsEnabled = _configModel.IsValid; _status.Text = _configDirty?"配置草稿 · 尚未保存":"已自动分配";
                if (_previewPane.Visibility == Visibility.Visible) await RefreshPreviewAsync(ReadEditor());
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (version == _editVersion && !_closed) _status.Text = "分析失败，原文件不变：" + ex.Message; }
            finally { if (version == _editVersion) _busy = false; cts.Dispose(); if (_analysisCts == cts) _analysisCts = null; }
        }
        private static bool ManualPageLinesNeedReflow(string geometry, string notation, StructuredScoreLayout layout,
            bool renderChords, StructuredScoreRenderStyle style, CancellationToken ct)
        {
            return !StructuredScoreDocument.ManualPaginationMatches(geometry, StructuredScoreLayoutRenderer.BandIdentity(notation, layout, ct, renderChords, style), renderChords, style);
        }
        private async Task ApplyNumbersAsync()
        {
            _editTimer.Stop(); _numbersDirty = false;
            long version = ++_editVersion; _busy = true; _save.IsEnabled = false;
            try
            {
                var document = ReadEditor(); document.Validate();
                if (document.Layout == StructuredScoreLayout.Combined &&
                    !await Task.Run(() => document.PrepareSinglePageCombinedAvailability(CancellationToken.None)))
                    throw new ScoreIntegrationException("合页须在正常字号下完整放入一页且不超过5个谱行，请改用分页；原方案未保存。");
                await Task.Run(() => document.PreparePageLines(CancellationToken.None));
                if (version != _editVersion || _closed) return;
                bool persist = !_configDirty && _applyCuts != null && document.Notation == _original.Notation && document.Title == _original.Title;
                await _writeGate.WaitAsync();
                try
                {
                    if (version != _editVersion || _closed) return;
                    if (persist)
                    {
                        _writing = true; _status.Text = "正在自动保存分页脚本…";
                        var cuts=new StructuredScoreDocument{Id=document.Id,Title=document.Title,Notation=document.Notation,ShigebenId=document.ShigebenId,NotationType=document.NotationType,Layout=document.Layout,LongPageMode=document.LongPageMode,Page=document.Page,
                            CanvasEdits=_original.CanvasEdits?.Clone(),
                            ExpectedNotation=_original.ExpectedNotation??_original.Notation,ExtensionData=_original.ExtensionData,
                            ManualPaginationProfiles = document.ManualPaginationProfiles,
                            UseEmbeddedRenderStyle = document.UseEmbeddedRenderStyle,
                            TextColor=_original.TextColor,RenderChords=_original.RenderChords,RenderChordsOverride=document.EffectiveRenderChords,RenderStyle=document.EffectiveRenderStyle?.Clone(),RenderStyleOverride=document.EffectiveRenderStyle,Lyrics=_original.Lyrics,LyricsFromNotation=_original.LyricsFromNotation,RenderRevision=document.RenderRevision,PreferredOpeningLayout=_original.PreferredOpeningLayout,
                            PageLines=document.PageLines,CombinedPageLines=document.CombinedPageLines,PageLinesManual=document.PageLinesManual,CombinedPageLinesManual=document.CombinedPageLinesManual,
                            PageLinesGeometryKey=document.PageLinesGeometryKey,CombinedPageLinesGeometryKey=document.CombinedPageLinesGeometryKey};
                        var oldBands=await Task.Run(()=>StructuredScoreLayoutRenderer.BandIdentity(cuts.Notation,cuts.Layout,CancellationToken.None,cuts.EffectiveRenderChords,cuts.EffectiveRenderStyle));
                        var newBands=await Task.Run(()=>StructuredScoreLayoutRenderer.BandIdentity(document.Notation,document.Layout,CancellationToken.None,document.EffectiveRenderChords,document.EffectiveRenderStyle));
                        if(oldBands!=newBands)throw new ScoreIntegrationException("新配置改变了谱行，分页数字须随配置一起保存，未覆盖当前投影。");
                        await _applyCuts(cuts);
                        StructuredScorePaginationProfiles.Collect(cuts);
                        _original.ManualPaginationProfiles = cuts.ManualPaginationProfiles;
                        _original.RenderStyle=cuts.RenderStyle?.Clone();
                        _original.RenderRevision=cuts.RenderRevision;
                        _original.PageLinesGeometryKey=cuts.PageLinesGeometryKey;_original.CombinedPageLinesGeometryKey=cuts.CombinedPageLinesGeometryKey;
                        _pageLinesGeometryKey=cuts.PageLinesGeometryKey;_combinedPageLinesGeometryKey=cuts.CombinedPageLinesGeometryKey;
                        _original.PageLines = document.PageLines?.Select(p => p.ToArray()).ToArray();
                        _original.CombinedPageLines = document.CombinedPageLines?.ToArray();
                        _original.PageLinesManual = document.PageLinesManual; _original.CombinedPageLinesManual = document.CombinedPageLinesManual;

                    }
                }
                finally { _writing = false; _writeGate.Release(); }
                if (version != _editVersion || _closed) return;
                _pageLines = document.PageLines; _combinedPageLines = document.CombinedPageLines;
                _pageLinesManual = document.PageLinesManual; _combinedPageLinesManual = document.CombinedPageLinesManual;
                _pageLinesGeometryKey = document.PageLinesGeometryKey;
                _combinedPageLinesGeometryKey = document.CombinedPageLinesGeometryKey;
                _manualCutsEdited=false;
                _paginationReflowNotice=null;
                _save.IsEnabled = true; UpdateSummary();
                _status.Text = persist ? "已自动保存" : "已调整";
                if (_previewPane.Visibility == Visibility.Visible) await RefreshPreviewAsync(document);
            }
            catch (Exception ex) { if (version == _editVersion && !_closed) _status.Text = "未保存，原方案保留：" + ex.Message; }
            finally { if (version == _editVersion) _busy = false; }
        }

        private async Task SaveScoreAsync()
        {
            if (_busy || _writing) return;
            _save.IsEnabled = false;
            try
            {
                _editTimer.Stop();
                if (_needsAnalysis) await AnalyzeAsync(true);
                if(!_configModel.IsValid)throw new ScoreIntegrationException(_configModel.Error);
                var document = ReadEditor();
                await _writeGate.WaitAsync();
                try
                {
                    _writing = true;
                    await Task.Run(() =>
                    {
                        if (document.Layout == StructuredScoreLayout.Combined && !document.PrepareSinglePageCombinedAvailability(CancellationToken.None))
                            throw new ScoreIntegrationException("合页须在正常字号下完整放入一页且不超过5个谱行，请改用分页。");
                        document.Render(CancellationToken.None);
                    });
                    if (_configModel.IsFolderScoped && _configModel.CanEditLayout)
                    {
                        // 保存即确认文件夹样式，包括首次把已有单曲字体应用到同目录。
                        _configModel.SaveFolder();
                        document.UseEmbeddedRenderStyle = false;
                    }
                    document.RenderStyleOverride = null;
                    Result = document; _numbersDirty = false; _needsAnalysis = false;
                }
                finally { _writing = false; _writeGate.Release(); }
                DialogResult = true;
            }
            catch (Exception ex) { _status.Text = "未保存：" + ex.Message; }
            finally { _writing = false; _save.IsEnabled = true; }
        }
        private static Task<IReadOnlyList<string>> RenderPreviewAsync(StructuredScoreDocument document, SkiaSharp.SKColor color, CancellationToken ct, Action<IReadOnlyList<string>,int> pageReady=null)
        {
            var lyricColor = StructuredScoreDocument.ResolveLyricColor(color);
            // 编辑预览不是导出：被新输入替代的任务正常结束，不把取消保存变成故障任务。
            // 不传Task.Run的调度取消令牌，让工作体统一观察取消并释放自己的渲染资源。
            return Task.Run<IReadOnlyList<string>>(() =>
            {
                if (ct.IsCancellationRequested) return Array.Empty<string>();
                try
                {
                    return document.RenderForDisplay(color, StructuredScoreDocument.TextBackground(color), ct, pageReady ?? ((_, _) => { }), lyricColor);
                }
                catch (OperationCanceledException ex) when (ct.IsCancellationRequested && ex.CancellationToken == ct)
                {
                    Utils.StructuredScorePerfTrace.Event("editor-preview-canceled");
                    return Array.Empty<string>();
                }
            });
        }

        private async Task RefreshPreviewAsync(StructuredScoreDocument document)
        {
            CancelPreviewWork();
            var cts = new CancellationTokenSource(); _previewCts = cts;
            var token=cts.Token;
            long version = _editVersion;
            try
            {
                var previewColor = StructuredScoreDocument.ParseTextColor(_textColorHex ?? _defaultTextColor);
                var pages = await RenderPreviewAsync(document, previewColor, cts.Token, (ready,index)=>
                {
                    if(index!=Math.Min(document.Page,ready.Count-1))return;
                    Dispatcher.BeginInvoke(new Action(async ()=>
                    {
                        try{var first=await LoadPreviewBitmapAsync(ready[index],token);if(cts.IsCancellationRequested||_previewCts!=cts||version!=_editVersion||_closed)return;
                            _preview.Source=first;_pageNumber.Text=$"{index+1} / {ready.Count}";}
                        catch(OperationCanceledException){}catch(Exception ex){if(!_closed)Utils.StructuredScorePerfTrace.Error("editor-priority-page",ex);}
                    }));
                });
                if (cts.IsCancellationRequested || _previewCts != cts || version != _editVersion || _closed || _previewPane.Visibility != Visibility.Visible) return;
                if (pages.Count == 0) throw new ScoreIntegrationException("谱文没有可预览的页面。");
                if (_previewPages == null || !_previewPages.SequenceEqual(pages)) _previewBitmaps.Clear();
                int page = Math.Min(_previewPage, pages.Count - 1);
                var bitmap = await LoadPreviewBitmapAsync(pages[page], cts.Token);
                if (cts.IsCancellationRequested || _previewCts != cts || version != _editVersion || _closed) return;
                _previewPages = pages; _previewPage = page; _preview.Source = bitmap; _pageNumber.Text = $"{page + 1} / {pages.Count}";
                var background = StructuredScoreDocument.ParseTextColor(Core.ConfigManager.Instance.ImageBackgroundColor);
                _previewPane.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(background.Red, background.Green, background.Blue));
                var diagnostics = await Task.Run(() => ExtendedScoreNotationRenderer.GetDiagnostics(document.Notation, cts.Token), cts.Token);
                if (cts.IsCancellationRequested || _previewCts != cts || version != _editVersion || _closed) return;
                _status.ToolTip = diagnostics.Count > 0 || document.PaginationNotice != null ? string.Join("\n", diagnostics.Concat(document.PaginationNotice == null ? Array.Empty<string>() : new[] { document.PaginationNotice })) : null;
                if (_paginationReflowNotice != null) _status.Text = _paginationReflowNotice;
                else if (diagnostics.Count > 0) _status.Text = $"可预览 · {diagnostics.Count} 项谱文提示";
                else if (document.PaginationNotice!=null) _status.Text=document.PaginationNotice;
                else if(_configDirty)_status.Text="配置草稿 · 尚未保存";
                double light=.2126*previewColor.Red+.7152*previewColor.Green+.0722*previewColor.Blue;double bgLight=.2126*background.Red+.7152*background.Green+.0722*background.Blue;
                if(Math.Abs(light-bgLight)<60)_status.Text="字色与背景对比偏低，请调整字色或右键背景。";
            }
            catch (OperationCanceledException ex) when (cts.IsCancellationRequested && ex.CancellationToken == cts.Token) { }
            catch (Exception ex)
            {
                Utils.StructuredScorePerfTrace.Error("editor-preview-failed", ex);
                if (_previewCts == cts && version == _editVersion && !_closed) _status.Text = "预览失败，原文件不变：" + ex.Message;
            }
            finally { if (_previewCts == cts) _previewCts = null; cts.Dispose(); }
        }
        private async void ShowPreviewPage(int page)
        {
            if (_previewPages == null || _previewPages.Count == 0) return;
            _previewPageCts?.Cancel();
            var cts = new CancellationTokenSource(); _previewPageCts = cts;
            page = (page % _previewPages.Count + _previewPages.Count) % _previewPages.Count;
            _previewPage = page; var pages = _previewPages;
            try
            {
                var bitmap = await LoadPreviewBitmapAsync(pages[page], cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (_closed || pages != _previewPages || page != _previewPage) return;
                _preview.Source = bitmap; _pageNumber.Text = $"{page + 1} / {pages.Count}";
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex) { if (!_closed) _status.Text = "预览失败：" + ex.Message; }
            finally { if (_previewPageCts == cts) _previewPageCts = null; cts.Dispose(); }
        }

        private void CancelPreviewWork()
        {
            _previewCts?.Cancel(); _previewPageCts?.Cancel();
        }

        private async Task<BitmapSource> LoadPreviewBitmapAsync(string path, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string key = Core.ImageFileCacheKey.GetRawKey(path) ?? throw new IOException("歌谱预览缓存不存在。");
            if (!_previewBitmaps.TryGetValue(key, out var task) || task.IsCanceled || task.IsFaulted)
            {
                // 同一页的解码任务可被后续点击复用；取消等待不能毒化共享缓存。
                task = Task.Run(() => LoadBitmap(path));
                _previewBitmaps[key] = task;
            }
            return await task.WaitAsync(ct);
        }
        internal static BitmapSource LoadBitmap(string path)
        {
            var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
            using (var stream = File.OpenRead(path)) { bitmap.StreamSource = stream; bitmap.EndInit(); }
            bitmap.Freeze(); return bitmap;
        }
    }
}
