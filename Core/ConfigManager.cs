using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;
using System.Security.Cryptography;
using ImageColorChanger.Services.Lyrics.Output;
using ImageColorChanger.Services.Projection.Output;
using SkiaSharp;

namespace ImageColorChanger.Core
{
    /// <summary>
    /// 配置管理器 - 统一管理应用程序配置
    /// </summary>
    public partial class ConfigManager : ILyricsNdiConfigProvider, IProjectionNdiConfigProvider
    {
        private const string LegacyProjectionNdiSenderName = "CanvasCast-Projection";
        private const string StaticProjectionNdiSenderName = "YongMu-NDI";
        private const string ProjectionNdiDeviceCodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        private const int ProjectionNdiDeviceCodeLength = 4;
        private static ConfigManager _instance;
        private static readonly object _lock = new object();
        
        /// <summary>
        /// 单例实例
        /// </summary>
        public static ConfigManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new ConfigManager();
                        }
                    }
                }
                return _instance;
            }
        }
        
        private readonly string _configFilePath;
        private AppConfig _config;
        
        /// <summary>
        /// 内置颜色预设（不可修改）
        /// </summary>
        private static readonly List<ColorPreset> BuiltInPresets = new List<ColorPreset>
        {
            new ColorPreset { Name = "淡黄", R = 174, G = 159, B = 112 },
            new ColorPreset { Name = "纯黄", R = 255, G = 255, B = 0 },
            new ColorPreset { Name = "秋麒麟", R = 218, G = 165, B = 32 },
            new ColorPreset { Name = "晒黑", R = 210, G = 180, B = 140 },
            new ColorPreset { Name = "结实的树", R = 222, G = 184, B = 135 },
            new ColorPreset { Name = "沙棕色", R = 244, G = 164, B = 96 },
            new ColorPreset { Name = "纯白", R = 255, G = 255, B = 255 }
        };

        private static readonly List<LyricsThemePreset> BuiltInLyricsThemePresets = new List<LyricsThemePreset>
        {
            new LyricsThemePreset { Name = "黑色", BackgroundHex = "#000000" },
            new LyricsThemePreset { Name = "白色", BackgroundHex = "#FFFFFF" },
            new LyricsThemePreset { Name = "深绿", BackgroundHex = "#0B3D2E" },
            new LyricsThemePreset { Name = "深蓝", BackgroundHex = "#102A43" }
        };

        /// <summary>
        /// 文件夹标记颜色池（明亮且易区分的颜色）
        /// </summary>
        private static readonly string[] FolderColorPool = new[]
        {
            "#FF6B6B", // 红色
            "#4ECDC4", // 青色
            "#45B7D1", // 蓝色
            "#FFA07A", // 橙色
            "#98D8C8", // 薄荷绿
            "#F7DC6F", // 黄色
            "#BB8FCE", // 紫色
            "#85C1E2", // 天蓝
            "#F8B88B", // 桃色
            "#52B788", // 森林绿
            "#E76F51", // 珊瑚色
            "#2A9D8F", // 深青
            "#E9C46A", // 金黄
            "#F4A261", // 杏色
            "#8E7AB5", // 淡紫
            "#FB6F92", // 粉红
            "#06AED5", // 深蓝
            "#FFB703", // 琥珀色
            "#06FFA5", // 翡翠绿
            "#FF006E"  // 玫红
        };

        public ConfigManager(string configFilePath = null)
        {
            // 如果没有指定路径，则使用主程序所在目录
            if (string.IsNullOrEmpty(configFilePath))
            {
                string appDirectory = AppDomain.CurrentDomain.BaseDirectory;
                _configFilePath = Path.Combine(appDirectory, "config.json");
            }
            else
            {
                _configFilePath = configFilePath;
            }
            
            // Debug.WriteLine($" 配置文件路径: {_configFilePath}");
            LoadConfig();
        }

        /// <summary>
        /// 加载配置文件
        /// </summary>
        public void LoadConfig()
        {
            try
            {
                if (File.Exists(_configFilePath))
                {
                    string json = File.ReadAllText(_configFilePath);
                    _config = JsonSerializer.Deserialize<AppConfig>(json);
                    if (_config == null)
                    {
                        _config = new AppConfig();
                    }

                    bool migrated = MigrateLegacyNdiConfig();
                    migrated = MigrateLegacyAiProviderConfig(json) || migrated;
                    migrated = MigrateLegacyLiveCaptionSpacing(json) || migrated;
                    migrated = MigrateLegacyLiveCaptionInputDefaults(json) || migrated;
                    if (migrated)
                    {
                        SaveConfig();
                    }
                    
                    //  确保最近颜色列表不为 null
                    
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($" [ConfigManager] 配置文件已加载: {_configFilePath}");
#endif
                }
                else
                {
                    #if DEBUG
                    Debug.WriteLine($" [ConfigManager] 配置文件不存在，使用默认配置");
                    #endif
                    _config = new AppConfig();
                    SaveConfig();
                }
            }
            catch (Exception
            #if DEBUG
            ex
            #endif
            )
            {
                #if DEBUG
                Debug.WriteLine($" [ConfigManager] 加载配置文件失败: {ex.Message}");
                #endif
                _config = new AppConfig();
            }
        }

        /// <summary>
        /// 保存配置文件
        /// </summary>
        public void SaveConfig() => TrySaveConfig();

        /// <summary>沿用原配置序列化与路径，并返回真实写入结果供业务接口核验。</summary>
        public bool TrySaveConfig()
        {
            try
            {
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                };

                string json = JsonSerializer.Serialize(_config, options);
                File.WriteAllText(_configFilePath, json);
                return true;
                
                //#if DEBUG
                //Debug.WriteLine($" [ConfigManager] 配置文件已保存: {_configFilePath}");
                //#endif
            }
            catch (Exception
            #if DEBUG
            ex
            #endif
            )
            {
                #if DEBUG
                Debug.WriteLine($" [ConfigManager] 保存配置文件失败: {ex.Message}");
                #endif
                return false;
            }
        }

        #region 配置属性访问器

        /// <summary>
        /// 原图显示模式
        /// </summary>
        public OriginalDisplayMode OriginalDisplayMode
        {
            get => _config.OriginalDisplayMode;
            set
            {
                if (_config.OriginalDisplayMode != value)
                {
                    _config.OriginalDisplayMode = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>结构化逐页原图子模式；独立保存，旧配置默认置顶。</summary>
        public OriginalDisplayMode StructuredScoreOriginalDisplayMode
        {
            get => Enum.IsDefined(_config.StructuredScoreOriginalDisplayMode)
                ? _config.StructuredScoreOriginalDisplayMode : OriginalDisplayMode.FitTop;
            set
            {
                var normalized = Enum.IsDefined(value) ? value : OriginalDisplayMode.FitTop;
                if (_config.StructuredScoreOriginalDisplayMode != normalized)
                {
                    _config.StructuredScoreOriginalDisplayMode = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>码谱置顶比例独立保存；旧配置默认100%，不继承普通图片的80%。</summary>
        public int StructuredScoreOriginalTopScalePercent
        {
            get => NormalizeOriginalTopScalePercent(_config.StructuredScoreOriginalTopScalePercent);
            set
            {
                int normalized = NormalizeOriginalTopScalePercent(value);
                if (_config.StructuredScoreOriginalTopScalePercent != normalized)
                {
                    _config.StructuredScoreOriginalTopScalePercent = normalized;
                    SaveConfig();
                }
            }
        }

        public bool StructuredScoreToolbarPinned
        {
            get => _config.StructuredScoreToolbarPinned;
            set
            {
                if (_config.StructuredScoreToolbarPinned != value)
                { _config.StructuredScoreToolbarPinned = value; SaveConfig(); }
            }
        }

        public const string DefaultStructuredScoreTextColor = "#FFFF00";
        public event Action StructuredScoreRenderChordsChanged;
        /// <summary>全局和弦开关；旧配置缺字段时关闭，写盘成功后才通知所有渲染入口。</summary>
        public bool StructuredScoreRenderChords
        {
            get => _config.StructuredScoreRenderChords;
            set
            {
                if (_config.StructuredScoreRenderChords == value) return;
                bool previous = _config.StructuredScoreRenderChords;
                _config.StructuredScoreRenderChords = value;
                try { SaveScoreRenderConfig(); }
                catch { _config.StructuredScoreRenderChords = previous; throw; }
                StructuredScoreRenderChordsChanged?.Invoke();
            }
        }
        public event Action StructuredScoreTextColorChanged;
        public string StructuredScoreTextColor
        {
            get
            {
                try
                {
                    Services.OnlineScores.StructuredScoreDocument.ParseTextColor(_config.StructuredScoreTextColor);
                    return _config.StructuredScoreTextColor.ToUpperInvariant();
                }
                catch (Services.OnlineScores.ScoreIntegrationException)
                {
                    return DefaultStructuredScoreTextColor;
                }
            }
            set
            {
                Services.OnlineScores.StructuredScoreDocument.ParseTextColor(value);
                string normalized = value.ToUpperInvariant();
                if (_config.StructuredScoreTextColor == normalized) return;
                string previous = _config.StructuredScoreTextColor;
                _config.StructuredScoreTextColor = normalized;
                try { SaveScoreRenderConfig(); }
                catch { _config.StructuredScoreTextColor = previous; throw; }
                StructuredScoreTextColorChanged?.Invoke();
            }
        }

        /// <summary>歌词独立颜色；null 表示随音符。无效旧配置也回退为跟随。</summary>
        public string StructuredScoreLyricColor
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_config.StructuredScoreLyricColor)) return null;
                try
                {
                    Services.OnlineScores.StructuredScoreDocument.ParseTextColor(_config.StructuredScoreLyricColor);
                    return _config.StructuredScoreLyricColor.ToUpperInvariant();
                }
                catch (Services.OnlineScores.ScoreIntegrationException) { return null; }
            }
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? null : value.ToUpperInvariant();
                if (normalized != null) Services.OnlineScores.StructuredScoreDocument.ParseTextColor(normalized);
                if (_config.StructuredScoreLyricColor == normalized) return;
                string previous = _config.StructuredScoreLyricColor;
                _config.StructuredScoreLyricColor = normalized;
                try { SaveScoreRenderConfig(); }
                catch { _config.StructuredScoreLyricColor = previous; throw; }
                // 两种字色共享刷新通知，主显示/投影不会保留旧配色的预备帧。
                StructuredScoreTextColorChanged?.Invoke();
            }
        }

        private static string StructuredScoreFolderKey(string scorePath)
        {
            if (string.IsNullOrWhiteSpace(scorePath)) return null;
            try
            {
                string fullPath = Path.GetFullPath(scorePath);
                string folder = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
                return string.IsNullOrEmpty(folder) ? null : Path.TrimEndingDirectorySeparator(folder);
            }
            catch { return null; }
        }

        public bool IsStructuredScoreFolderPaginationLocked(string scorePath)
        {
            string key = StructuredScoreFolderKey(scorePath);
            return key != null && (_config.StructuredScorePaginatedFolders ?? new()).Any(
                folder => string.Equals(StructuredScoreFolderKey(folder), key, StringComparison.OrdinalIgnoreCase));
        }

        public void SetStructuredScoreFolderPaginationLocked(string scorePath, bool locked)
        {
            string key = StructuredScoreFolderKey(scorePath);
            if (key == null) throw new ArgumentException("歌谱文件夹路径无效。", nameof(scorePath));
            var folders = new HashSet<string>((_config.StructuredScorePaginatedFolders ?? new())
                .Select(StructuredScoreFolderKey).Where(folder => folder != null), StringComparer.OrdinalIgnoreCase);
            bool changed = locked ? folders.Add(key) : folders.Remove(key);
            if (!changed) return;
            _config.StructuredScorePaginatedFolders = folders.OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase).ToList();
            SaveConfig();
        }

        /// <summary>
        /// 窗口状态
        /// </summary>
        public string WindowState
        {
            get => _config.WindowState;
            set
            {
                if (_config.WindowState != value)
                {
                    _config.WindowState = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 最后打开的文件夹
        /// </summary>
        public string LastOpenedFolder
        {
            get => _config.LastOpenedFolder;
            set
            {
                if (_config.LastOpenedFolder != value)
                {
                    _config.LastOpenedFolder = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 缩放比例
        /// </summary>
        public double ZoomRatio
        {
            get => _config.ZoomRatio;
            set
            {
                if (Math.Abs(_config.ZoomRatio - value) > 0.001)
                {
                    _config.ZoomRatio = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 自动保存启用
        /// </summary>
        public bool AutoSaveEnabled
        {
            get => _config.AutoSaveEnabled;
            set
            {
                if (_config.AutoSaveEnabled != value)
                {
                    _config.AutoSaveEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 目标颜色 - 红色分量
        /// </summary>
        public byte TargetColorR
        {
            get => _config.TargetColorR;
            set
            {
                if (_config.TargetColorR != value)
                {
                    _config.TargetColorR = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 目标颜色 - 绿色分量
        /// </summary>
        public byte TargetColorG
        {
            get => _config.TargetColorG;
            set
            {
                if (_config.TargetColorG != value)
                {
                    _config.TargetColorG = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 目标颜色 - 蓝色分量
        /// </summary>
        public byte TargetColorB
        {
            get => _config.TargetColorB;
            set
            {
                if (_config.TargetColorB != value)
                {
                    _config.TargetColorB = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 目标颜色名称
        /// </summary>
        public string TargetColorName
        {
            get => _config.TargetColorName;
            set
            {
                if (_config.TargetColorName != value)
                {
                    _config.TargetColorName = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 文件夹字号
        /// </summary>
        public double FolderFontSize
        {
            get => _config.FolderFontSize;
            set
            {
                if (Math.Abs(_config.FolderFontSize - value) > 0.001)
                {
                    _config.FolderFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 文件字号
        /// </summary>
        public double FileFontSize
        {
            get => _config.FileFontSize;
            set
            {
                if (Math.Abs(_config.FileFontSize - value) > 0.001)
                {
                    _config.FileFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 导航栏宽度
        /// </summary>
        public double NavigationPanelWidth
        {
            get => _config.NavigationPanelWidth;
            set
            {
                if (Math.Abs(_config.NavigationPanelWidth - value) > 0.001)
                {
                    _config.NavigationPanelWidth = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经历史记录区域高度（0表示使用比例布局，>0表示使用固定高度）
        /// </summary>
        public double BibleHistoryRowHeight
        {
            get => _config.BibleHistoryRowHeight;
            set
            {
                if (Math.Abs(_config.BibleHistoryRowHeight - value) > 0.001)
                {
                    _config.BibleHistoryRowHeight = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 文件夹标签字号（搜索结果显示）
        /// </summary>
        public double FolderTagFontSize
        {
            get => _config.FolderTagFontSize;
            set
            {
                if (Math.Abs(_config.FolderTagFontSize - value) > 0.001)
                {
                    _config.FolderTagFontSize = value;
                    SaveConfig();
                }
            }
        }
        
        /// <summary>
        /// 顶部菜单字号（12-40，优先读取 TopMenuFontSize，兼容旧版 MenuFontSize）
        /// </summary>
        public double TopMenuFontSize
        {
            get
            {
                if (_config.TopMenuFontSize > 0.001)
                {
                    return _config.TopMenuFontSize;
                }

                if (_config.MenuFontSize > 0.001)
                {
                    return _config.MenuFontSize;
                }

                return 22.0;
            }
            set
            {
                double next = Math.Max(12, Math.Min(40, value));
                bool changed =
                    Math.Abs((_config.TopMenuFontSize <= 0.001 ? TopMenuFontSize : _config.TopMenuFontSize) - next) > 0.001 ||
                    Math.Abs(_config.MenuFontSize - next) > 0.001;

                if (changed)
                {
                    _config.TopMenuFontSize = next;
                    _config.MenuFontSize = next; // 兼容旧字段
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 幻灯片菜单按钮大小（12-40，独立设置，默认22）
        /// </summary>
        public double EditorToolbarFontSize
        {
            get
            {
                if (double.IsFinite(_config.EditorToolbarFontSize) && _config.EditorToolbarFontSize > 0.001)
                {
                    return Math.Clamp(_config.EditorToolbarFontSize, 12, 40);
                }

                return 22.0;
            }
            set
            {
                double next = double.IsFinite(value) ? Math.Clamp(value, 12, 40) : 22.0;
                if (!double.IsFinite(_config.EditorToolbarFontSize) ||
                    _config.EditorToolbarFontSize <= 0.001 ||
                    Math.Abs(_config.EditorToolbarFontSize - next) > 0.001)
                {
                    _config.EditorToolbarFontSize = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 菜单栏字号（兼容旧逻辑，映射到 TopMenuFontSize）
        /// </summary>
        public double MenuFontSize
        {
            get => TopMenuFontSize;
            set => TopMenuFontSize = value;
        }

        /// <summary>
        /// 全局默认歌词颜色
        /// </summary>
        public string DefaultLyricsColor
        {
            get => _config.DefaultLyricsColor;
            set
            {
                if (_config.DefaultLyricsColor != value)
                {
                    _config.DefaultLyricsColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 分割图片显示模式
        /// </summary>
        public SplitImageDisplayMode SplitImageDisplayMode
        {
            get => _config.SplitImageDisplayMode;
            set
            {
                if (_config.SplitImageDisplayMode != value)
                {
                    _config.SplitImageDisplayMode = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词投影字号（仅影响投影，不影响主屏编辑字号）
        /// </summary>
        public double LyricsProjectionFontSize
        {
            get => _config.LyricsProjectionFontSize;
            set
            {
                if (Math.Abs(_config.LyricsProjectionFontSize - value) > 0.001)
                {
                    _config.LyricsProjectionFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词投影纵向位置，0为顶部，1为底部；未设置时保留原有布局。
        /// </summary>
        public double? LyricsProjectionVerticalPosition
        {
            get
            {
                double? value = _config.LyricsProjectionVerticalPosition;
                return value.HasValue && double.IsFinite(value.Value)
                    ? Math.Clamp(value.Value, 0, 1) : null;
            }
            set
            {
                double? normalized = value.HasValue && double.IsFinite(value.Value)
                    ? Math.Clamp(value.Value, 0, 1) : null;
                if (_config.LyricsProjectionVerticalPosition != normalized)
                {
                    _config.LyricsProjectionVerticalPosition = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词主屏字号（仅影响主屏编辑，不影响投影字号）
        /// </summary>
        public double LyricsMainScreenFontSize
        {
            get => _config.LyricsMainScreenFontSize;
            set
            {
                if (Math.Abs(_config.LyricsMainScreenFontSize - value) > 0.001)
                {
                    _config.LyricsMainScreenFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词文字水印字号
        /// </summary>
        public double LyricsTextWatermarkFontSize
        {
            get => _config.LyricsTextWatermarkFontSize;
            set
            {
                if (Math.Abs(_config.LyricsTextWatermarkFontSize - value) > 0.001)
                {
                    _config.LyricsTextWatermarkFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 应用最后一次运行版本（用于一次性升级任务判定）
        /// </summary>
        public string LastRunAppVersion
        {
            get => _config.LastRunAppVersion ?? string.Empty;
            set
            {
                string next = value ?? string.Empty;
                if (!string.Equals(_config.LastRunAppVersion ?? string.Empty, next, StringComparison.OrdinalIgnoreCase))
                {
                    _config.LastRunAppVersion = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经译本
        /// </summary>
        public string BibleVersion
        {
            get => _config.BibleVersion;
            set
            {
                if (_config.BibleVersion != value)
                {
                    _config.BibleVersion = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经数据库文件名
        /// </summary>
        public string BibleDatabaseFileName
        {
            get => _config.BibleDatabaseFileName;
            set
            {
                if (_config.BibleDatabaseFileName != value)
                {
                    _config.BibleDatabaseFileName = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经字体
        /// </summary>
        public string BibleFontFamily
        {
            get => _config.BibleFontFamily;
            set
            {
                if (_config.BibleFontFamily != value)
                {
                    _config.BibleFontFamily = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经字体大小
        /// </summary>
        public double BibleFontSize
        {
            get => _config.BibleFontSize;
            set
            {
                if (Math.Abs(_config.BibleFontSize - value) > 0.001)
                {
                    _config.BibleFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经行距
        /// </summary>
        public double BibleLineHeight
        {
            get => _config.BibleLineHeight;
            set
            {
                if (Math.Abs(_config.BibleLineHeight - value) > 0.001)
                {
                    _config.BibleLineHeight = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经背景色
        /// </summary>
        public string BibleBackgroundColor
        {
            get => _config.BibleBackgroundColor;
            set
            {
                if (_config.BibleBackgroundColor != value)
                {
                    _config.BibleBackgroundColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经经文文字颜色
        /// </summary>
        public string BibleTextColor
        {
            get => _config.BibleTextColor;
            set
            {
                if (_config.BibleTextColor != value)
                {
                    _config.BibleTextColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经标题颜色
        /// </summary>
        public string BibleTitleColor
        {
            get => _config.BibleTitleColor;
            set
            {
                if (_config.BibleTitleColor != value)
                {
                    _config.BibleTitleColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经节号颜色
        /// </summary>
        public string BibleVerseNumberColor
        {
            get => _config.BibleVerseNumberColor;
            set
            {
                if (_config.BibleVerseNumberColor != value)
                {
                    _config.BibleVerseNumberColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经选中高亮颜色
        /// </summary>
        public string BibleHighlightColor
        {
            get => _config.BibleHighlightColor;
            set
            {
                if (_config.BibleHighlightColor != value)
                {
                    _config.BibleHighlightColor = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经标题字体大小
        /// </summary>
        public double BibleTitleFontSize
        {
            get => _config.BibleTitleFontSize;
            set
            {
                if (Math.Abs(_config.BibleTitleFontSize - value) > 0.001)
                {
                    _config.BibleTitleFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经节号字体大小
        /// </summary>
        public double BibleVerseNumberFontSize
        {
            get => _config.BibleVerseNumberFontSize;
            set
            {
                if (Math.Abs(_config.BibleVerseNumberFontSize - value) > 0.001)
                {
                    _config.BibleVerseNumberFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经左右边距
        /// </summary>
        public double BibleMargin
        {
            get => _config.BibleMargin;
            set
            {
                if (Math.Abs(_config.BibleMargin - value) > 0.001)
                {
                    _config.BibleMargin = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经节间距（节与节之间的间距）
        /// </summary>
        public double BibleVerseSpacing
        {
            get => _config.BibleVerseSpacing;
            set
            {
                if (Math.Abs(_config.BibleVerseSpacing - value) > 0.001)
                {
                    _config.BibleVerseSpacing = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经搜索结果悬浮模式字号
        /// </summary>
        public double BibleSearchFloatingFontSize
        {
            get => _config.BibleSearchFloatingFontSize;
            set
            {
                if (Math.Abs(_config.BibleSearchFloatingFontSize - value) > 0.001)
                {
                    _config.BibleSearchFloatingFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经搜索结果内嵌模式字号
        /// </summary>
        public double BibleSearchEmbeddedFontSize
        {
            get => _config.BibleSearchEmbeddedFontSize;
            set
            {
                if (Math.Abs(_config.BibleSearchEmbeddedFontSize - value) > 0.001)
                {
                    _config.BibleSearchEmbeddedFontSize = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经标题显示模式（true=固定，false=随经文滚动）
        /// </summary>
        public bool BibleFixedTitle
        {
            get => _config.BibleFixedTitle;
            set
            {
                if (_config.BibleFixedTitle != value)
                {
                    _config.BibleFixedTitle = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经滚动置顶偏移（0-4，0表示目标节置顶，1表示目标节显示在第2行）
        /// </summary>
        public int BibleScrollTopOffset
        {
            get
            {
                int raw = _config.BibleScrollTopOffset;
                return Math.Clamp(raw, 0, 4);
            }
            set
            {
                int normalized = Math.Clamp(value, 0, 4);
                if (_config.BibleScrollTopOffset != normalized)
                {
                    _config.BibleScrollTopOffset = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词文字水印颜色（空字符串表示跟随歌词颜色）
        /// </summary>
        public string LyricsTextWatermarkColorHex
        {
            get => _config.LyricsTextWatermarkColorHex ?? string.Empty;
            set
            {
                string next = value ?? string.Empty;
                if (!string.Equals(_config.LyricsTextWatermarkColorHex ?? string.Empty, next, StringComparison.OrdinalIgnoreCase))
                {
                    _config.LyricsTextWatermarkColorHex = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 原图模式滚轮缩放比例（独立于置顶百分比）
        /// </summary>
        public double OriginalModeZoomRatio
        {
            get => _config.OriginalModeZoomRatio;
            set
            {
                double clamped = Math.Max(Constants.MinZoomRatio, Math.Min(Constants.MaxZoomRatio, value));
                if (Math.Abs(_config.OriginalModeZoomRatio - clamped) > 0.001)
                {
                    _config.OriginalModeZoomRatio = clamped;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 原图置顶模式缩放百分比（60-100）
        /// </summary>
        public int OriginalTopScalePercent
        {
            get => _config.OriginalTopScalePercent;
            set
            {
                int normalized = NormalizeOriginalTopScalePercent(value);
                if (_config.OriginalTopScalePercent != normalized)
                {
                    _config.OriginalTopScalePercent = normalized;
                    SaveConfig();
                }
            }
        }

        private static int NormalizeOriginalTopScalePercent(int value) =>
            Services.Images.OriginalImageLayoutPolicy.NormalizeTopPercent(value);

        /// <summary>
        /// 圣经拼音预览字号
        /// </summary>
        public double BiblePreviewFontSize
        {
            get
            {
                double raw = _config.BiblePreviewFontSize;
                if (raw <= 0)
                {
                    raw = AppConfig.DefaultBiblePreviewFontSize;
                }

                return Math.Clamp(raw, 15.0, 70.0);
            }
            set
            {
                double normalized = Math.Clamp(value, 15.0, 70.0);
                if (Math.Abs(_config.BiblePreviewFontSize - normalized) > 0.001)
                {
                    _config.BiblePreviewFontSize = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经设置窗口X坐标（null表示使用自动计算位置）
        /// </summary>
        public double? BibleSettingsWindowLeft
        {
            get => _config.BibleSettingsWindowLeft;
            set
            {
                if (_config.BibleSettingsWindowLeft != value)
                {
                    _config.BibleSettingsWindowLeft = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经设置窗口Y坐标（null表示使用自动计算位置）
        /// </summary>
        public double? BibleSettingsWindowTop
        {
            get => _config.BibleSettingsWindowTop;
            set
            {
                if (_config.BibleSettingsWindowTop != value)
                {
                    _config.BibleSettingsWindowTop = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否在退出程序时保存圣经投影记录（默认：false）
        /// </summary>
        public bool SaveBibleHistory
        {
            get => _config.SaveBibleHistory;
            set
            {
                if (_config.SaveBibleHistory != value)
                {
                    _config.SaveBibleHistory = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否启用圣经历史记录悬浮预览（默认：true）
        /// </summary>
        public bool BibleHistoryHoverPreviewEnabled
        {
            get => _config.BibleHistoryHoverPreviewEnabled;
            set
            {
                if (_config.BibleHistoryHoverPreviewEnabled != value)
                {
                    _config.BibleHistoryHoverPreviewEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否启用圣经 AI 语音识别（默认：true）
        /// </summary>
        public bool BibleAiVoiceRecognitionEnabled
        {
            get => _config.BibleAiVoiceRecognitionEnabled;
            set
            {
                if (_config.BibleAiVoiceRecognitionEnabled != value)
                {
                    _config.BibleAiVoiceRecognitionEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 合成播放默认时长（秒）
        /// </summary>
        public double CompositePlaybackDefaultDuration
        {
            get => _config.CompositePlaybackDefaultDuration;
            set
            {
                if (Math.Abs(_config.CompositePlaybackDefaultDuration - value) > 0.001)
                {
                    _config.CompositePlaybackDefaultDuration = value;
                    SaveConfig();
                }
            }
        }

        #endregion

        #region 颜色预设管理

        public Services.ColorPaletteStore ColorPalette { get; private set; }
        public void BindColorPalette(Services.Interfaces.IUiSettingsStore store)
        {
            if (ColorPalette == null) ColorPalette = new Services.ColorPaletteStore(store, GetLegacyCustomColorPresets());
        }
        public List<ColorPreset> GetLegacyCustomColorPresets() => (_config.CustomColorPresets ?? new List<ColorPreset>())
            .Select(p => new ColorPreset { Name = p.Name, R = p.R, G = p.G, B = p.B }).ToList();
        public List<ColorPreset> GetBuiltInColorPresets() => BuiltInPresets.Select(p => new ColorPreset { Name = p.Name, R = p.R, G = p.G, B = p.B })
            .Concat(new[] { new ColorPreset { Name = "黑色", R = 0, G = 0, B = 0 } }).ToList();

        /// <summary>
        /// 获取所有颜色预设（内置 + 自定义）
        /// </summary>
        public List<ColorPreset> GetAllColorPresets()
        {
            var allPresets = new List<ColorPreset>(BuiltInPresets);

            if (ColorPalette != null)
            {
                allPresets.AddRange(ColorPalette.SavedColors.Select(p => {
                    var c = Services.OnlineScores.StructuredScoreDocument.ParseTextColor(p.Hex);
                    return new ColorPreset { Name = p.Name, R = c.Red, G = c.Green, B = c.Blue };
                }));
                return allPresets;
            }
            
            if (_config.CustomColorPresets != null && _config.CustomColorPresets.Count > 0)
            {
                allPresets.AddRange(_config.CustomColorPresets);
            }
            
            return allPresets;
        }

        /// <summary>码谱复用图片的内置及自定义色盘，并保留谱面黑色。</summary>
        public List<ColorPreset> GetStructuredScoreColorPresets()
        {
            var presets = GetAllColorPresets();
            if (!presets.Any(p => p.R == 0 && p.G == 0 && p.B == 0))
                presets.Add(new ColorPreset { Name = "黑色", R = 0, G = 0, B = 0 });
            return presets;
        }

        /// <summary>
        /// 添加自定义颜色预设
        /// </summary>
        public bool AddCustomColorPreset(string name, byte r, byte g, byte b)
        {
            try
            {
                if (ColorPalette != null) { ColorPalette.SaveColor(name, $"#{r:X2}{g:X2}{b:X2}"); return true; }
                // 检查是否已存在同名预设
                var allPresets = GetAllColorPresets();
                if (allPresets.Any(p => p.Name == name))
                {
                    // Debug.WriteLine($" 颜色预设已存在: {name}");
                    return false;
                }

                // 检查是否已存在相同颜色
                if (allPresets.Any(p => p.R == r && p.G == g && p.B == b))
                {
                    // Debug.WriteLine($" 该颜色已在预设中: RGB({r}, {g}, {b})");
                    return false;
                }

                if (_config.CustomColorPresets == null)
                {
                    _config.CustomColorPresets = new List<ColorPreset>();
                }

                _config.CustomColorPresets.Add(new ColorPreset 
                { 
                    Name = name, 
                    R = r, 
                    G = g, 
                    B = b 
                });
                
                SaveConfig();
                // Debug.WriteLine($" 已添加自定义颜色预设: {name} RGB({r}, {g}, {b})");
                return true;
            }
            catch (Exception)
            {
                // Debug.WriteLine($" 添加自定义颜色预设失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 删除自定义颜色预设
        /// </summary>
        public bool RemoveCustomColorPreset(string name)
        {
            try
            {
                if (ColorPalette != null) return ColorPalette.RemoveColor(ColorPalette.SavedColors.FirstOrDefault(p => p.Name == name)?.Id);
                if (_config.CustomColorPresets == null)
                    return false;

                var preset = _config.CustomColorPresets.FirstOrDefault(p => p.Name == name);
                if (preset != null)
                {
                    _config.CustomColorPresets.Remove(preset);
                    SaveConfig();
                    // Debug.WriteLine($" 已删除自定义颜色预设: {name}");
                    return true;
                }
                
                return false;
            }
            catch (Exception)
            {
                // Debug.WriteLine($" 删除自定义颜色预设失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 根据颜色值查找预设名称
        /// </summary>
        public string FindPresetName(byte r, byte g, byte b)
        {
            var preset = GetAllColorPresets()
                .FirstOrDefault(p => p.R == r && p.G == g && p.B == b);
            
            return preset?.Name;
        }

        /// <summary>
        /// 设置当前颜色（会自动匹配预设名称）
        /// </summary>
        public void SetCurrentColor(byte r, byte g, byte b, string customName = null)
        {
            TargetColorR = r;
            TargetColorG = g;
            TargetColorB = b;
            
            // 查找预设名称
            var presetName = FindPresetName(r, g, b);
            TargetColorName = presetName ?? customName ?? "自定义";
        }

        /// <summary>连续图片选色一次原子保存，失败恢复所有通道，不产生半更新颜色。</summary>
        public void SetImageTargetColor(string hex)
        {
            var c = Services.OnlineScores.StructuredScoreDocument.ParseTextColor(hex);
            var previous = (_config.TargetColorR, _config.TargetColorG, _config.TargetColorB, _config.TargetColorName);
            _config.TargetColorR = c.Red; _config.TargetColorG = c.Green; _config.TargetColorB = c.Blue;
            _config.TargetColorName = FindPresetName(c.Red, c.Green, c.Blue) ?? "自定义";
            try { SaveScoreRenderConfig(); }
            catch
            {
                (_config.TargetColorR, _config.TargetColorG, _config.TargetColorB, _config.TargetColorName) = previous;
                throw;
            }
        }


        #endregion

        #region 歌词主题预设管理

        public List<LyricsThemePreset> GetAllLyricsThemePresets()
        {
            var allPresets = new List<LyricsThemePreset>(BuiltInLyricsThemePresets);

            if (_config.LyricsThemeCustomPresets != null && _config.LyricsThemeCustomPresets.Count > 0)
            {
                foreach (var preset in _config.LyricsThemeCustomPresets)
                {
                    if (preset == null || string.IsNullOrWhiteSpace(preset.Name) || string.IsNullOrWhiteSpace(preset.BackgroundHex))
                    {
                        continue;
                    }

                    if (!allPresets.Any(p => p.Name == preset.Name))
                    {
                        allPresets.Add(new LyricsThemePreset
                        {
                            Name = preset.Name,
                            BackgroundHex = preset.BackgroundHex
                        });
                    }
                }
            }

            return allPresets;
        }

        public bool AddCustomLyricsThemePreset(string name, string backgroundHex)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(backgroundHex))
                {
                    return false;
                }

                string normalizedName = name.Trim();
                string normalizedHex = backgroundHex.Trim().ToUpperInvariant();

                var allPresets = GetAllLyricsThemePresets();
                if (allPresets.Any(p => p.Name.Equals(normalizedName, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }

                if (_config.LyricsThemeCustomPresets == null)
                {
                    _config.LyricsThemeCustomPresets = new List<LyricsThemePreset>();
                }

                _config.LyricsThemeCustomPresets.Add(new LyricsThemePreset
                {
                    Name = normalizedName,
                    BackgroundHex = normalizedHex
                });

                SaveConfig();
                return true;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region 文件夹颜色管理

        /// <summary>
        /// 获取文件夹的标记颜色（优先使用自定义颜色，否则使用默认颜色池）
        /// </summary>
        /// <param name="folderId">文件夹ID</param>
        /// <param name="customColor">自定义颜色（如果为null或空，则使用默认颜色池）</param>
        public string GetFolderColor(int folderId, string customColor = null)
        {
            // 如果有自定义颜色，优先使用
            if (!string.IsNullOrEmpty(customColor))
            {
                return customColor;
            }
            
            // 否则使用文件夹ID对颜色池取模，确保相同文件夹总是相同颜色
            int colorIndex = (folderId - 1) % FolderColorPool.Length;
            return FolderColorPool[colorIndex];
        }

        /// <summary>
        /// 获取所有文件夹颜色池
        /// </summary>
        public static string[] GetFolderColorPool()
        {
            return FolderColorPool;
        }

        #endregion

        private bool MigrateLegacyNdiConfig()
        {
            if (_config == null)
            {
                return false;
            }

            bool changed = false;
            bool projectionSenderIsLegacyDefault =
                string.IsNullOrWhiteSpace(_config.ProjectionNdiSenderName) ||
                string.Equals(_config.ProjectionNdiSenderName, LegacyProjectionNdiSenderName, StringComparison.Ordinal) ||
                string.Equals(_config.ProjectionNdiSenderName, StaticProjectionNdiSenderName, StringComparison.Ordinal);
            bool projectionLooksDefault =
                !_config.ProjectionNdiEnabled &&
                projectionSenderIsLegacyDefault &&
                _config.ProjectionNdiWidth == 1920 &&
                _config.ProjectionNdiHeight == 1080 &&
                _config.ProjectionNdiFps == 30 &&
                _config.ProjectionNdiPreferAlpha &&
                _config.ProjectionNdiLyricsTransparentEnabled &&
                _config.ProjectionNdiBibleTransparentEnabled;

            if (projectionLooksDefault && _config.LyricsNdiEnabled)
            {
                _config.ProjectionNdiEnabled = true;
                changed = true;
            }

            if (projectionLooksDefault && !string.IsNullOrWhiteSpace(_config.LyricsNdiSenderName) &&
                !string.Equals(_config.LyricsNdiSenderName, "CanvasCast-Lyrics", StringComparison.Ordinal))
            {
                _config.ProjectionNdiSenderName = _config.LyricsNdiSenderName;
                changed = true;
            }

            if (projectionLooksDefault && _config.LyricsNdiWidth > 0 && _config.LyricsNdiWidth != 1920)
            {
                _config.ProjectionNdiWidth = _config.LyricsNdiWidth;
                changed = true;
            }

            if (projectionLooksDefault && _config.LyricsNdiHeight > 0 && _config.LyricsNdiHeight != 1080)
            {
                _config.ProjectionNdiHeight = _config.LyricsNdiHeight;
                changed = true;
            }

            if (projectionLooksDefault && _config.LyricsNdiFps > 0 && _config.LyricsNdiFps != 30)
            {
                _config.ProjectionNdiFps = _config.LyricsNdiFps;
                changed = true;
            }

            if (projectionLooksDefault && !_config.LyricsNdiPreferAlpha)
            {
                _config.ProjectionNdiPreferAlpha = false;
                changed = true;
            }

            string normalizedProjectionSender = NormalizeProjectionNdiSenderName(_config.ProjectionNdiSenderName);
            if (!string.Equals(_config.ProjectionNdiSenderName, normalizedProjectionSender, StringComparison.Ordinal))
            {
                _config.ProjectionNdiSenderName = normalizedProjectionSender;
                changed = true;
            }

            return changed;
        }

        private static string GetDefaultProjectionNdiSenderName()
        {
            string machineName = (Environment.MachineName ?? string.Empty).Trim();
            if (machineName.Length == 0)
            {
                return StaticProjectionNdiSenderName;
            }

            return $"{StaticProjectionNdiSenderName}-{machineName}";
        }

        private static string NormalizeProjectionNdiSenderName(string senderName)
        {
            if (string.IsNullOrWhiteSpace(senderName))
            {
                return GetDefaultProjectionNdiSenderName();
            }

            string trimmed = senderName.Trim();
            if (string.Equals(trimmed, LegacyProjectionNdiSenderName, StringComparison.Ordinal) ||
                string.Equals(trimmed, StaticProjectionNdiSenderName, StringComparison.Ordinal))
            {
                return GetDefaultProjectionNdiSenderName();
            }

            return trimmed;
        }

        private static string NormalizeProjectionNdiDeviceCode(string deviceCode)
        {
            if (string.IsNullOrWhiteSpace(deviceCode))
            {
                return string.Empty;
            }

            string normalized = new string(deviceCode
                .Trim()
                .ToUpperInvariant()
                .Where(char.IsLetterOrDigit)
                .ToArray());

            return normalized.Length == ProjectionNdiDeviceCodeLength ? normalized : string.Empty;
        }

        private static string CreateProjectionNdiDeviceCode()
        {
            var chars = new char[ProjectionNdiDeviceCodeLength];
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = ProjectionNdiDeviceCodeAlphabet[
                    RandomNumberGenerator.GetInt32(ProjectionNdiDeviceCodeAlphabet.Length)];
            }

            return new string(chars);
        }
    }

    /// <summary>
    /// 应用程序配置模型
    /// </summary>
    public partial class AppConfig
    {
        // 圣经默认值统一供配置初始化和界面回退使用；已保存的 JSON 字段仍优先。
        public const bool DefaultBibleFixedTitle = false;
        public const double DefaultBibleVerseSpacing = 30.0;
        public const int DefaultBiblePreviewFontSize = 39;
        /// <summary>
        /// 原图显示模式（默认：适中）
        /// </summary>
        public OriginalDisplayMode OriginalDisplayMode { get; set; } = OriginalDisplayMode.Fit;

        /// <summary>结构化逐页原图子模式（默认：置顶；普通图片偏好不变）。</summary>
        public OriginalDisplayMode StructuredScoreOriginalDisplayMode { get; set; } = OriginalDisplayMode.FitTop;

        public int StructuredScoreOriginalTopScalePercent { get; set; } = 100;

        public bool StructuredScoreToolbarPinned { get; set; } = true;

        /// <summary>默认以分页打开的结构谱文件夹；使用规范化绝对路径并随config.json持久化。</summary>
        public List<string> StructuredScorePaginatedFolders { get; set; } = new();

        /// <summary>
        /// 原图置顶模式缩放百分比（默认：80）
        /// </summary>
        public int OriginalTopScalePercent { get; set; } = 80;

        /// <summary>
        /// 分割图片显示模式（默认：适中置顶）
        /// </summary>
        [JsonPropertyName("SplitStretchMode")]
        [JsonConverter(typeof(LegacySplitImageDisplayModeJsonConverter))]
        public SplitImageDisplayMode SplitImageDisplayMode { get; set; } = SplitImageDisplayMode.FitTop;

        /// <summary>
        /// 窗口状态（默认：最大化）
        /// </summary>
        public string WindowState { get; set; } = "Maximized";

        /// <summary>
        /// 最后打开的文件夹
        /// </summary>
        public string LastOpenedFolder { get; set; }

        /// <summary>
        /// 缩放比例（默认：1.0）
        /// </summary>
        public double ZoomRatio { get; set; } = 1.0;

        /// <summary>
        /// 原图模式滚轮缩放比例（默认：1.0）
        /// </summary>
        public double OriginalModeZoomRatio { get; set; } = 1.0;

        /// <summary>
        /// 是否启用自动保存
        /// </summary>
        public bool AutoSaveEnabled { get; set; } = false;

        /// <summary>
        /// 目标颜色 - 红色分量（默认：218，秋麒麟）
        /// </summary>
        // 仅保留旧配置字段以兼容往返保存；应用不再使用自动变色开关。
        public bool StructuredScoreAutoColorEffect { get; set; } = true;

        /// <summary>全局码谱字色；缺少此字段的旧配置默认使用纯黄。</summary>
        public string StructuredScoreTextColor { get; set; } = ConfigManager.DefaultStructuredScoreTextColor;

        /// <summary>缺字段或null时歌词随音符，不改变旧配置的统一字色。</summary>
        public string StructuredScoreLyricColor { get; set; }

        /// <summary>全局和弦显示，首次初始化及旧配置缺字段均默认关闭。</summary>
        public bool StructuredScoreRenderChords { get; set; } = false;

        public byte TargetColorR { get; set; } = 218;

        /// <summary>
        /// 目标颜色 - 绿色分量（默认：165，秋麒麟）
        /// </summary>
        public byte TargetColorG { get; set; } = 165;

        /// <summary>
        /// 目标颜色 - 蓝色分量（默认：32，秋麒麟）
        /// </summary>
        public byte TargetColorB { get; set; } = 32;

        /// <summary>
        /// 目标颜色名称（默认：秋麒麟）
        /// </summary>
        public string TargetColorName { get; set; } = "秋麒麟";

        /// <summary>
        /// 自定义颜色预设列表
        /// </summary>
        public List<ColorPreset> CustomColorPresets { get; set; } = new List<ColorPreset>();

        /// <summary>
        /// 歌词主题自定义预设列表
        /// </summary>
        public List<LyricsThemePreset> LyricsThemeCustomPresets { get; set; } = new List<LyricsThemePreset>();

        /// <summary>
        /// 边框设置面板最近使用颜色（最多6个）
        /// </summary>

        /// <summary>
        /// 文本颜色设置面板最近使用颜色（最多6个）
        /// </summary>

        /// <summary>
        /// 背景设置面板最近使用颜色（最多6个）
        /// </summary>

        /// <summary>
        /// 文件夹字号（默认：26）
        /// </summary>
        public double FolderFontSize { get; set; } = 26.0;

        /// <summary>
        /// 文件字号（默认：26）
        /// </summary>
        public double FileFontSize { get; set; } = 26.0;

        /// <summary>
        /// 导航栏宽度（默认：370，圣经模式5列表格需要370宽度）
        /// </summary>
        public double NavigationPanelWidth { get; set; } = 370.0;

        /// <summary>
        /// 圣经历史记录区域高度（默认：0，表示使用比例布局）
        /// </summary>
        public double BibleHistoryRowHeight { get; set; } = 0.0;

        /// <summary>
        /// 文件夹标签字号（搜索结果显示，默认：18）
        /// </summary>
        public double FolderTagFontSize { get; set; } = 18.0;
        
        /// <summary>
        /// 菜单栏字号（默认：22，范围12-40，扩展以适配小型笔记本）
        /// </summary>
        public double MenuFontSize { get; set; } = 22.0;

        /// <summary>
        /// 顶部菜单字号（默认：22，未设置时回退到 MenuFontSize）
        /// </summary>
        public double TopMenuFontSize { get; set; } = 0.0;

        /// <summary>
        /// 幻灯片菜单按钮大小（默认22，兼容旧配置中的0，不再跟随顶部菜单）
        /// </summary>
        public double EditorToolbarFontSize { get; set; } = 22.0;

        /// <summary>
        /// 投影动画是否启用（默认：true）
        /// </summary>
        public bool ProjectionAnimationEnabled { get; set; } = true;

        /// <summary>
        /// 投影动画透明度（默认：0.1）
        /// </summary>
        public double ProjectionAnimationOpacity { get; set; } = 0.1;

        /// <summary>
        /// 投影动画时长（毫秒，默认：800）
        /// </summary>
        public int ProjectionAnimationDuration { get; set; } = 800;

        /// <summary>
        /// 圣经弹窗动画是否启用（默认：true）
        /// </summary>
        public bool BiblePopupAnimationEnabled { get; set; } = true;

        /// <summary>
        /// 圣经弹窗动画透明度（默认：0.1）
        /// </summary>
        public double BiblePopupAnimationOpacity { get; set; } = 0.1;

        /// <summary>
        /// 圣经弹窗动画时长（毫秒，默认：800）
        /// </summary>
        public int BiblePopupAnimationDuration { get; set; } = 800;

        /// <summary>
        /// 圣经弹窗动画类型（FadeOnly|TopPush|BottomPush|TopReveal|BottomReveal|ZoomIn）
        /// </summary>
        public string BiblePopupAnimationType { get; set; } = "TopReveal";

        /// <summary>
        /// 是否启用歌词 NDI 输出（默认：关闭）
        /// </summary>
        public bool LyricsNdiEnabled { get; set; } = false;

        /// <summary>
        /// 歌词 NDI 发送端名称
        /// </summary>
        public string LyricsNdiSenderName { get; set; } = "CanvasCast-Lyrics";

        /// <summary>
        /// 歌词 NDI 输出宽度
        /// </summary>
        public int LyricsNdiWidth { get; set; } = 1920;

        /// <summary>
        /// 歌词 NDI 输出高度
        /// </summary>
        public int LyricsNdiHeight { get; set; } = 1080;

        /// <summary>
        /// 歌词 NDI 输出帧率
        /// </summary>
        public int LyricsNdiFps { get; set; } = 30;

        /// <summary>
        /// 歌词 NDI 是否优先 alpha 输出
        /// </summary>
        public bool LyricsNdiPreferAlpha { get; set; } = true;

        /// <summary>
        /// 是否启用全投影 NDI 输出（默认关闭）
        /// </summary>
        public bool ProjectionNdiEnabled { get; set; } = false;

        /// <summary>
        /// 程序启动时是否自动开启 NDI 网络流（默认关闭）
        /// </summary>
        public bool ProjectionNdiAutoStartEnabled { get; set; } = false;

        /// <summary>
        /// 全投影 NDI 发送端名称
        /// </summary>
        public string ProjectionNdiSenderName { get; set; } = "YongMu-NDI";

        /// <summary>
        /// 本机 NDI 稳定短标识，用于区分同名电脑
        /// </summary>
        public string ProjectionNdiDeviceCode { get; set; } = "";

        /// <summary>
        /// 全投影 NDI 输出宽度
        /// </summary>
        public int ProjectionNdiWidth { get; set; } = 1920;

        /// <summary>
        /// 全投影 NDI 输出高度
        /// </summary>
        public int ProjectionNdiHeight { get; set; } = 1080;

        /// <summary>
        /// 全投影 NDI 输出帧率
        /// </summary>
        public int ProjectionNdiFps { get; set; } = 30;

        /// <summary>
        /// 全投影 NDI 是否优先 alpha 输出
        /// </summary>
        public bool ProjectionNdiPreferAlpha { get; set; } = true;

        /// <summary>
        /// 歌词投影是否允许透明输出（可选）
        /// </summary>
        public bool ProjectionNdiLyricsTransparentEnabled { get; set; } = true;

        /// <summary>
        /// 是否启用幻灯片 NDI 通道（默认：关闭）
        /// </summary>
        public bool ProjectionNdiSlideEnabled { get; set; } = false;

        /// <summary>
        /// 是否启用圣经 NDI 通道（默认：关闭）
        /// </summary>
        public bool ProjectionNdiBibleEnabled { get; set; } = false;

        /// <summary>
        /// 是否启用图片 NDI 通道（默认：关闭）
        /// </summary>
        public bool ProjectionNdiImageEnabled { get; set; } = false;

        /// <summary>
        /// 圣经投影是否允许透明输出（可选）
        /// </summary>
        public bool ProjectionNdiBibleTransparentEnabled { get; set; } = true;

        /// <summary>
        /// 全投影 NDI 空气帧文字水印（默认：空）
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkText { get; set; } = "";

        /// <summary>
        /// 全投影 NDI 空气帧文字水印位置（LeftTop|RightTop|LeftBottom|RightBottom|Center）
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkPosition { get; set; } = "RightBottom";

        /// <summary>
        /// 全投影 NDI 空气帧文字水印字号（默认：48）
        /// </summary>
        public double ProjectionNdiIdleFrameWatermarkFontSize { get; set; } = 48.0;

        /// <summary>
        /// 全投影 NDI 空气帧文字水印字体（默认：Microsoft YaHei UI）
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkFontFamily { get; set; } = "Microsoft YaHei UI";

        /// <summary>
        /// 全投影 NDI 空气帧文字水印透明度（0-100，默认：43）
        /// </summary>
        public double ProjectionNdiIdleFrameWatermarkOpacity { get; set; } = 43.0;

        /// <summary>
        /// NDI 音频传输是否启用（默认：false）
        /// </summary>
        public bool ProjectionNdiAudioEnabled { get; set; } = false;

        /// <summary>
        /// NDI 音频来源模式（默认：system）
        /// </summary>
        public string ProjectionNdiAudioSourceMode { get; set; } = "system";

        /// <summary>
        /// NDI 音频输入设备 ID（默认：空）
        /// </summary>
        public string ProjectionNdiAudioInputDeviceId { get; set; } = "";

        /// <summary>
        /// NDI 系统音频输出设备 ID（默认：空）
        /// </summary>
        public string ProjectionNdiAudioSystemDeviceId { get; set; } = "";

        /// <summary>
        /// 画布宽高比（默认：16:9）
        /// 可选值："16:9" 或 "4:3"
        /// </summary>
        public string CanvasAspectRatio { get; set; } = "16:9";
    }

    /// <summary>
    /// ConfigManager 类 - 配置管理器（属性访问器部分）
    /// </summary>
    public partial class ConfigManager
    {
        /// <summary>
        /// 投影动画是否启用
        /// </summary>
        public bool ProjectionAnimationEnabled
        {
            get => _config.ProjectionAnimationEnabled;
            set
            {
                if (_config.ProjectionAnimationEnabled != value)
                {
                    _config.ProjectionAnimationEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 投影动画透明度
        /// </summary>
        public double ProjectionAnimationOpacity
        {
            get => _config.ProjectionAnimationOpacity;
            set
            {
                if (Math.Abs(_config.ProjectionAnimationOpacity - value) > 0.001)
                {
                    _config.ProjectionAnimationOpacity = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 投影动画时长（毫秒）
        /// </summary>
        public int ProjectionAnimationDuration
        {
            get => _config.ProjectionAnimationDuration;
            set
            {
                if (_config.ProjectionAnimationDuration != value)
                {
                    _config.ProjectionAnimationDuration = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经弹窗动画是否启用
        /// </summary>
        public bool BiblePopupAnimationEnabled
        {
            get => _config.BiblePopupAnimationEnabled;
            set
            {
                if (_config.BiblePopupAnimationEnabled != value)
                {
                    _config.BiblePopupAnimationEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经弹窗动画透明度
        /// </summary>
        public double BiblePopupAnimationOpacity
        {
            get => _config.BiblePopupAnimationOpacity;
            set
            {
                if (Math.Abs(_config.BiblePopupAnimationOpacity - value) > 0.001)
                {
                    _config.BiblePopupAnimationOpacity = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经弹窗动画时长（毫秒）
        /// </summary>
        public int BiblePopupAnimationDuration
        {
            get => _config.BiblePopupAnimationDuration;
            set
            {
                if (_config.BiblePopupAnimationDuration != value)
                {
                    _config.BiblePopupAnimationDuration = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经弹窗动画类型（FadeOnly|TopPush|BottomPush|TopReveal|BottomReveal|ZoomIn）
        /// </summary>
        public string BiblePopupAnimationType
        {
            get => string.IsNullOrWhiteSpace(_config.BiblePopupAnimationType) ? "TopReveal" : _config.BiblePopupAnimationType;
            set
            {
                string normalized = value switch
                {
                    "FadeOnly" => "FadeOnly",
                    "TopPush" => "TopPush",
                    "BottomPush" => "BottomPush",
                    "BottomReveal" => "BottomReveal",
                    "CenterFade" => "ZoomIn",
                    "ZoomIn" => "ZoomIn",
                    _ => "TopReveal"
                };
                if (!string.Equals(_config.BiblePopupAnimationType, normalized, StringComparison.Ordinal))
                {
                    _config.BiblePopupAnimationType = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否启用歌词 NDI 输出
        /// </summary>
        public bool LyricsNdiEnabled
        {
            get => _config.LyricsNdiEnabled;
            set
            {
                if (_config.LyricsNdiEnabled != value)
                {
                    _config.LyricsNdiEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词 NDI 发送端名称
        /// </summary>
        public string LyricsNdiSenderName
        {
            get => _config.LyricsNdiSenderName ?? "CanvasCast-Lyrics";
            set
            {
                var next = string.IsNullOrWhiteSpace(value) ? "CanvasCast-Lyrics" : value.Trim();
                if (!string.Equals(_config.LyricsNdiSenderName, next, StringComparison.Ordinal))
                {
                    _config.LyricsNdiSenderName = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词 NDI 输出宽度
        /// </summary>
        public int LyricsNdiWidth
        {
            get => _config.LyricsNdiWidth;
            set
            {
                int normalized = Math.Max(320, value);
                if (_config.LyricsNdiWidth != normalized)
                {
                    _config.LyricsNdiWidth = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词 NDI 输出高度
        /// </summary>
        public int LyricsNdiHeight
        {
            get => _config.LyricsNdiHeight;
            set
            {
                int normalized = Math.Max(180, value);
                if (_config.LyricsNdiHeight != normalized)
                {
                    _config.LyricsNdiHeight = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词 NDI 输出帧率
        /// </summary>
        public int LyricsNdiFps
        {
            get => _config.LyricsNdiFps;
            set
            {
                int normalized = Math.Clamp(value, 1, 120);
                if (_config.LyricsNdiFps != normalized)
                {
                    _config.LyricsNdiFps = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词 NDI 是否优先 alpha 输出
        /// </summary>
        public bool LyricsNdiPreferAlpha
        {
            get => _config.LyricsNdiPreferAlpha;
            set
            {
                if (_config.LyricsNdiPreferAlpha != value)
                {
                    _config.LyricsNdiPreferAlpha = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否启用全投影 NDI 输出
        /// </summary>
        public bool ProjectionNdiEnabled
        {
            get => _config.ProjectionNdiEnabled;
            set
            {
                if (_config.ProjectionNdiEnabled != value)
                {
                    _config.ProjectionNdiEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经下一节是否使用平滑滚动动画（默认：true；上一节始终不使用动画）
        /// </summary>
        public bool BibleVerseScrollAnimationEnabled
        {
            get => _config.BibleVerseScrollAnimationEnabled;
            set
            {
                if (_config.BibleVerseScrollAnimationEnabled != value)
                {
                    _config.BibleVerseScrollAnimationEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经经文滚动速度：0=慢，1=中，2=快（默认：中）
        /// </summary>
        public int BibleVerseScrollSpeed
        {
            get
            {
                return _config.BibleVerseScrollSpeed >= 0 && _config.BibleVerseScrollSpeed <= 2
                    ? _config.BibleVerseScrollSpeed
                    : 1;
            }
            set
            {
                int normalized = Math.Max(0, Math.Min(2, value));
                if (_config.BibleVerseScrollSpeed != normalized)
                {
                    _config.BibleVerseScrollSpeed = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 普通图片显示区域背景色（默认：黑色）
        /// </summary>
        public event Action<string> ImageBackgroundColorChanged;
        public event Action<string> StructuredScoreFolderRenderStyleChanged;

        /// <summary>只读取歌谱所在直接文件夹的版式；未设置时统一使用智能版。</summary>
        public Services.OnlineScores.StructuredScoreRenderStyle GetStructuredScoreFolderRenderStyle(string scorePath)
            => GetSavedStructuredScoreFolderRenderStyle(scorePath)
                ?? Services.OnlineScores.StructuredScoreRenderStyle.CreatePreset(Services.OnlineScores.StructuredScoreRenderStyle.DefaultPresetId);

        /// <summary>只返回显式保存的文件夹配置；无配置时保留单曲内嵌样式的兼容入口。</summary>
        internal Services.OnlineScores.StructuredScoreRenderStyle GetSavedStructuredScoreFolderRenderStyle(string scorePath)
        {
            string key = StructuredScoreFolderKey(scorePath);
            var style = key == null ? null : _config.StructuredScoreFolderRenderStyles?.FirstOrDefault(
                pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
            return Services.OnlineScores.StructuredScoreRenderStyle.ForCurrentEngine(style);
        }

        public void SetStructuredScoreFolderRenderStyle(string scorePath, Services.OnlineScores.StructuredScoreRenderStyle style)
        {
            string key = StructuredScoreFolderKey(scorePath);
            if (key == null) throw new ArgumentException("歌谱文件夹路径无效。", nameof(scorePath));
            ArgumentNullException.ThrowIfNull(style);
            style.Validate();
            var saved = GetSavedStructuredScoreFolderRenderStyle(scorePath);
            if (saved != null && JsonSerializer.Serialize(saved) == JsonSerializer.Serialize(style)) return;
            var next = new Dictionary<string, Services.OnlineScores.StructuredScoreRenderStyle>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _config.StructuredScoreFolderRenderStyles ?? new()) next[pair.Key] = pair.Value;
            next[key] = style.Clone();
            var previous = _config.StructuredScoreFolderRenderStyles;
            _config.StructuredScoreFolderRenderStyles = next;
            try { SaveScoreRenderConfig(); }
            catch { _config.StructuredScoreFolderRenderStyles = previous; throw; }
            StructuredScoreFolderRenderStyleChanged?.Invoke(key);
        }

        // 旧全局快照仅保留往返兼容，不再决定当前文件夹的版式。
        public event Action DefaultScoreRenderStyleChanged;
        public Services.OnlineScores.StructuredScoreRenderStyle DefaultScoreRenderStyle
        {
            get => _config.DefaultScoreRenderStyle?.Clone();
            set
            {
                value?.Validate();
                var old = _config.DefaultScoreRenderStyle;
                _config.DefaultScoreRenderStyle = value?.Clone();
                try { SaveScoreRenderConfig(); }
                catch { _config.DefaultScoreRenderStyle = old; throw; }
                DefaultScoreRenderStyleChanged?.Invoke();
            }
        }
        public Dictionary<string, Services.OnlineScores.StructuredScoreRenderStyle> ScoreRenderPresets
        {
            get => (_config.ScoreRenderPresets ?? new()).ToDictionary(p=>p.Key,p=>p.Value.Clone());
            set { foreach(var p in value) {if(string.IsNullOrWhiteSpace(p.Key)||p.Key.Length>60)throw new ArgumentException("方案名称无效。");p.Value.Validate();}var old=_config.ScoreRenderPresets; _config.ScoreRenderPresets=value.ToDictionary(p=>p.Key,p=>p.Value.Clone());try{SaveScoreRenderConfig();}catch{_config.ScoreRenderPresets=old;throw;} }
        }
        private void SaveScoreRenderConfig()
        {
            lock(_lock)
            {
                string pending=_configFilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{File.WriteAllText(pending,JsonSerializer.Serialize(_config,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));File.Move(pending,_configFilePath,true);}
                finally{if(File.Exists(pending))File.Delete(pending);}
            }
        }
        public string ImageBackgroundColor
        {
            get => ImageBackgroundColorCatalog.Normalize(_config.ImageBackgroundColor);
            set
            {
                string normalized = ImageBackgroundColorCatalog.Normalize(value);
                if (_config.ImageBackgroundColor != normalized)
                {
                    _config.ImageBackgroundColor = normalized;
                    SaveConfig();
                    ImageBackgroundColorChanged?.Invoke(normalized);
                }
            }
        }

        /// <summary>
        /// 程序启动时是否自动开启 NDI 网络流
        /// </summary>
        public bool ProjectionNdiAutoStartEnabled
        {
            get => _config.ProjectionNdiAutoStartEnabled;
            set
            {
                if (_config.ProjectionNdiAutoStartEnabled != value)
                {
                    _config.ProjectionNdiAutoStartEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 发送端名称
        /// </summary>
        public string ProjectionNdiSenderName
        {
            get => NormalizeProjectionNdiSenderName(_config.ProjectionNdiSenderName);
            set
            {
                var next = NormalizeProjectionNdiSenderName(value);
                if (!string.Equals(_config.ProjectionNdiSenderName, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiSenderName = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 本机 NDI 稳定短标识，用于区分同名电脑。
        /// </summary>
        public string ProjectionNdiDeviceCode
        {
            get => NormalizeProjectionNdiDeviceCode(_config.ProjectionNdiDeviceCode);
            set
            {
                string next = NormalizeProjectionNdiDeviceCode(value);
                if (!string.Equals(_config.ProjectionNdiDeviceCode ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiDeviceCode = next;
                    SaveConfig();
                }
            }
        }

        public string GetOrCreateProjectionNdiDeviceCode()
        {
            string existing = NormalizeProjectionNdiDeviceCode(_config.ProjectionNdiDeviceCode);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                if (!string.Equals(_config.ProjectionNdiDeviceCode, existing, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiDeviceCode = existing;
                    SaveConfig();
                }

                return existing;
            }

            string created = CreateProjectionNdiDeviceCode();
            _config.ProjectionNdiDeviceCode = created;
            SaveConfig();
            return created;
        }

        /// <summary>
        /// 全投影 NDI 输出宽度
        /// </summary>
        public int ProjectionNdiWidth
        {
            get => _config.ProjectionNdiWidth > 0 ? _config.ProjectionNdiWidth : 1920;
            set
            {
                int normalized = Math.Max(320, value);
                if (_config.ProjectionNdiWidth != normalized)
                {
                    _config.ProjectionNdiWidth = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 输出高度
        /// </summary>
        public int ProjectionNdiHeight
        {
            get => _config.ProjectionNdiHeight > 0 ? _config.ProjectionNdiHeight : 1080;
            set
            {
                int normalized = Math.Max(180, value);
                if (_config.ProjectionNdiHeight != normalized)
                {
                    _config.ProjectionNdiHeight = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 输出帧率
        /// </summary>
        public int ProjectionNdiFps
        {
            get => _config.ProjectionNdiFps > 0 ? _config.ProjectionNdiFps : 30;
            set
            {
                int normalized = Math.Clamp(value, 1, 120);
                if (_config.ProjectionNdiFps != normalized)
                {
                    _config.ProjectionNdiFps = normalized;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 是否优先 alpha 输出
        /// </summary>
        public bool ProjectionNdiPreferAlpha
        {
            get => _config.ProjectionNdiPreferAlpha;
            set
            {
                if (_config.ProjectionNdiPreferAlpha != value)
                {
                    _config.ProjectionNdiPreferAlpha = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 歌词透明投影开关（可选透明）
        /// </summary>
        public bool ProjectionNdiLyricsTransparentEnabled
        {
            get => _config.ProjectionNdiLyricsTransparentEnabled;
            set
            {
                if (_config.ProjectionNdiLyricsTransparentEnabled != value)
                {
                    _config.ProjectionNdiLyricsTransparentEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 幻灯片 NDI 通道开关
        /// </summary>
        public bool ProjectionNdiSlideEnabled
        {
            get => _config.ProjectionNdiSlideEnabled;
            set
            {
                if (_config.ProjectionNdiSlideEnabled != value)
                {
                    _config.ProjectionNdiSlideEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经 NDI 通道开关
        /// </summary>
        public bool ProjectionNdiBibleEnabled
        {
            get => _config.ProjectionNdiBibleEnabled;
            set
            {
                if (_config.ProjectionNdiBibleEnabled != value)
                {
                    _config.ProjectionNdiBibleEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 图片 NDI 通道开关
        /// </summary>
        public bool ProjectionNdiImageEnabled
        {
            get => _config.ProjectionNdiImageEnabled;
            set
            {
                if (_config.ProjectionNdiImageEnabled != value)
                {
                    _config.ProjectionNdiImageEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 圣经透明投影开关（可选透明）
        /// </summary>
        public bool ProjectionNdiBibleTransparentEnabled
        {
            get => _config.ProjectionNdiBibleTransparentEnabled;
            set
            {
                if (_config.ProjectionNdiBibleTransparentEnabled != value)
                {
                    _config.ProjectionNdiBibleTransparentEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 空气帧文字水印
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkText
        {
            get => _config.ProjectionNdiIdleFrameWatermarkText ?? string.Empty;
            set
            {
                string next = value?.Trim() ?? string.Empty;
                if (!string.Equals(_config.ProjectionNdiIdleFrameWatermarkText ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiIdleFrameWatermarkText = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 空气帧文字水印位置
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkPosition
        {
            get
            {
                string value = (_config.ProjectionNdiIdleFrameWatermarkPosition ?? string.Empty).Trim();
                return value switch
                {
                    "LeftTop" => "LeftTop",
                    "RightTop" => "RightTop",
                    "LeftBottom" => "LeftBottom",
                    "Center" => "Center",
                    _ => "RightBottom"
                };
            }
            set
            {
                string next = (value ?? string.Empty).Trim() switch
                {
                    "LeftTop" => "LeftTop",
                    "RightTop" => "RightTop",
                    "LeftBottom" => "LeftBottom",
                    "Center" => "Center",
                    _ => "RightBottom"
                };
                if (!string.Equals(_config.ProjectionNdiIdleFrameWatermarkPosition ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiIdleFrameWatermarkPosition = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 空气帧文字水印字号
        /// </summary>
        public double ProjectionNdiIdleFrameWatermarkFontSize
        {
            get
            {
                double configured = _config.ProjectionNdiIdleFrameWatermarkFontSize;
                if (configured <= 0.001)
                {
                    configured = 48;
                }

                return Math.Clamp(configured, 10, 220);
            }
            set
            {
                double next = Math.Clamp(value, 10, 220);
                if (Math.Abs((_config.ProjectionNdiIdleFrameWatermarkFontSize <= 0.001 ? 48 : _config.ProjectionNdiIdleFrameWatermarkFontSize) - next) > 0.001)
                {
                    _config.ProjectionNdiIdleFrameWatermarkFontSize = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 空气帧文字水印字体
        /// </summary>
        public string ProjectionNdiIdleFrameWatermarkFontFamily
        {
            get
            {
                string value = (_config.ProjectionNdiIdleFrameWatermarkFontFamily ?? string.Empty).Trim();
                return string.IsNullOrWhiteSpace(value) ? "Microsoft YaHei UI" : value;
            }
            set
            {
                string next = (value ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(next))
                {
                    next = "Microsoft YaHei UI";
                }

                if (!string.Equals(_config.ProjectionNdiIdleFrameWatermarkFontFamily ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiIdleFrameWatermarkFontFamily = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 全投影 NDI 空气帧文字水印透明度
        /// </summary>
        public double ProjectionNdiIdleFrameWatermarkOpacity
        {
            get => Math.Clamp(_config.ProjectionNdiIdleFrameWatermarkOpacity, 0, 100);
            set
            {
                double next = Math.Clamp(value, 0, 100);
                if (Math.Abs(_config.ProjectionNdiIdleFrameWatermarkOpacity - next) > 0.001)
                {
                    _config.ProjectionNdiIdleFrameWatermarkOpacity = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 是否启用 NDI 音频传输
        /// </summary>
        public bool ProjectionNdiAudioEnabled
        {
            get => _config.ProjectionNdiAudioEnabled;
            set
            {
                if (_config.ProjectionNdiAudioEnabled != value)
                {
                    _config.ProjectionNdiAudioEnabled = value;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// NDI 音频来源模式（system|input|none）
        /// </summary>
        public string ProjectionNdiAudioSourceMode
        {
            get => string.IsNullOrWhiteSpace(_config.ProjectionNdiAudioSourceMode) ? "system" : _config.ProjectionNdiAudioSourceMode;
            set
            {
                string next = (value ?? string.Empty).Trim().ToLowerInvariant() switch
                {
                    "input" => "input",
                    "none" => "none",
                    _ => "system"
                };
                if (!string.Equals(_config.ProjectionNdiAudioSourceMode ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiAudioSourceMode = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// NDI 音频输入设备 ID
        /// </summary>
        public string ProjectionNdiAudioInputDeviceId
        {
            get => _config.ProjectionNdiAudioInputDeviceId ?? string.Empty;
            set
            {
                string next = value ?? string.Empty;
                if (!string.Equals(_config.ProjectionNdiAudioInputDeviceId ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiAudioInputDeviceId = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// NDI 系统音频输出设备 ID
        /// </summary>
        public string ProjectionNdiAudioSystemDeviceId
        {
            get => _config.ProjectionNdiAudioSystemDeviceId ?? string.Empty;
            set
            {
                string next = value ?? string.Empty;
                if (!string.Equals(_config.ProjectionNdiAudioSystemDeviceId ?? string.Empty, next, StringComparison.Ordinal))
                {
                    _config.ProjectionNdiAudioSystemDeviceId = next;
                    SaveConfig();
                }
            }
        }

        /// <summary>
        /// 画布宽高比
        /// </summary>
        public string CanvasAspectRatio
        {
            get => _config.CanvasAspectRatio;
            set
            {
                if (_config.CanvasAspectRatio != value)
                {
                    _config.CanvasAspectRatio = value;
                    SaveConfig();
                }
            }
        }
    }

    /// <summary>
    /// AppConfig 类 - 继续定义（其他属性）
    /// </summary>
    public partial class AppConfig
    {
        /// <summary>
        /// 全局默认歌词颜色（默认：#FFFFFF 白色）
        /// </summary>
        public string DefaultLyricsColor { get; set; } = "#FFFFFF";

        /// <summary>
        /// 歌词投影字号（默认：60）
        /// </summary>
        public double LyricsProjectionFontSize { get; set; } = 60.0;

        /// <summary>
        /// 歌词投影纵向位置（0..1）；null兼容既有布局。
        /// </summary>
        public double? LyricsProjectionVerticalPosition { get; set; }

        /// <summary>
        /// 歌词主屏字号（默认：40）
        /// </summary>
        public double LyricsMainScreenFontSize { get; set; } = 40.0;

        /// <summary>
        /// 歌词文字水印字号（默认：60）
        /// </summary>
        public double LyricsTextWatermarkFontSize { get; set; } = 60.0;

        /// <summary>
        /// 歌词文字水印颜色（默认：空，表示跟随歌词颜色）
        /// </summary>
        public string LyricsTextWatermarkColorHex { get; set; } = "";

        /// <summary>
        /// 应用最后一次运行版本（默认：空）
        /// </summary>
        public string LastRunAppVersion { get; set; } = "";

        /// <summary>
        /// 圣经译本（默认：和合本）
        /// </summary>
        public string BibleVersion { get; set; } = "和合本";

        /// <summary>
        /// 圣经数据库文件名（默认：bible.db）
        /// </summary>
        public string BibleDatabaseFileName { get; set; } = "bible.db";

        /// <summary>
        /// 圣经字体（默认：等线）
        /// </summary>
        public string BibleFontFamily { get; set; } = "DengXian";

        /// <summary>
        /// 圣经字体大小（经文和节号，默认：46）
        /// </summary>
        public double BibleFontSize { get; set; } = 46.0;

        /// <summary>
        /// 圣经行距（默认：15.0 = 30 × 1.0 × 0.5，对应显示值1.0）
        /// </summary>
        public double BibleLineHeight { get; set; } = 15.0;

        /// <summary>
        /// 圣经背景色（默认：#000000 黑色）
        /// </summary>
        public string BibleBackgroundColor { get; set; } = "#000000";

        /// <summary>
        /// 普通图片显示区域背景色（默认：黑色）
        /// </summary>
        public string ImageBackgroundColor { get; set; } = ImageBackgroundColorCatalog.DefaultColor;
        public Services.OnlineScores.StructuredScoreRenderStyle DefaultScoreRenderStyle { get; set; }
        public Dictionary<string, Services.OnlineScores.StructuredScoreRenderStyle> StructuredScoreFolderRenderStyles { get; set; } = new();
        public Dictionary<string, Services.OnlineScores.StructuredScoreRenderStyle> ScoreRenderPresets { get; set; } = new();

        /// <summary>
        /// 圣经经文文字颜色（默认：#FF9A35 橙色 RGB(255, 154, 53)）
        /// </summary>
        public string BibleTextColor { get; set; } = "#FF9A35";

        /// <summary>
        /// 圣经标题颜色（默认：#FF0000 红色）
        /// </summary>
        public string BibleTitleColor { get; set; } = "#FF0000";

        /// <summary>
        /// 圣经节号颜色（默认：#FFFF00 黄色）
        /// </summary>
        public string BibleVerseNumberColor { get; set; } = "#FFFF00";

        /// <summary>
        /// 圣经选中高亮颜色（默认：#FFFF00 黄色）
        /// </summary>
        public string BibleHighlightColor { get; set; } = "#FFFF00";

        /// <summary>
        /// 圣经标题字体大小（默认：61.3 = 46 * 1.333）
        /// </summary>
        public double BibleTitleFontSize { get; set; } = 61.3;

        /// <summary>
        /// 圣经标题是否固定（默认：false，随经文滚动）
        /// </summary>
        public bool BibleFixedTitle { get; set; } = DefaultBibleFixedTitle;

        /// <summary>
        /// 圣经下一节是否使用平滑滚动动画（默认：true）
        /// </summary>
        public bool BibleVerseScrollAnimationEnabled { get; set; } = true;

        /// <summary>
        /// 圣经经文滚动速度：0=慢，1=中，2=快（默认：中）
        /// </summary>
        public int BibleVerseScrollSpeed { get; set; } = 1;

        /// <summary>
        /// 圣经滚动置顶偏移（默认：1，目标节显示在第2行）
        /// </summary>
        public int BibleScrollTopOffset { get; set; } = 1;

        /// <summary>
        /// 圣经节号字体大小（默认：46，与经文相同）
        /// </summary>
        public double BibleVerseNumberFontSize { get; set; } = 46.0;

        /// <summary>
        /// 圣经左右边距（默认：15）
        /// </summary>
        public double BibleMargin { get; set; } = 15.0;

        /// <summary>
        /// 圣经节间距（内部默认：30，界面节距显示为3）
        /// </summary>
        public double BibleVerseSpacing { get; set; } = DefaultBibleVerseSpacing;

        /// <summary>
        /// 圣经搜索结果悬浮模式字号（默认：15）
        /// </summary>
        public double BibleSearchFloatingFontSize { get; set; } = 15.0;

        /// <summary>
        /// 圣经搜索结果内嵌模式字号（默认：15）
        /// </summary>
        public double BibleSearchEmbeddedFontSize { get; set; } = 15.0;

        /// <summary>
        /// 圣经拼音预览字号（默认：39）
        /// </summary>
        public double BiblePreviewFontSize { get; set; } = DefaultBiblePreviewFontSize;

        /// <summary>
        /// 圣经设置窗口X坐标（默认：null，使用自动计算位置）
        /// </summary>
        public double? BibleSettingsWindowLeft { get; set; } = null;

        /// <summary>
        /// 圣经设置窗口Y坐标（默认：null，使用自动计算位置）
        /// </summary>
        public double? BibleSettingsWindowTop { get; set; } = null;

        /// <summary>
        /// 是否在退出程序时保存圣经投影记录（默认：false）
        /// </summary>
        public bool SaveBibleHistory { get; set; } = false;

        /// <summary>
        /// 是否启用圣经历史记录悬浮预览（默认：true）
        /// </summary>
        public bool BibleHistoryHoverPreviewEnabled { get; set; } = true;

        /// <summary>
        /// 是否启用圣经 AI 语音识别（默认：true）
        /// </summary>
        public bool BibleAiVoiceRecognitionEnabled { get; set; } = true;

        /// <summary>
        /// 合成播放默认时长（秒，默认：105）
        /// </summary>
        public double CompositePlaybackDefaultDuration { get; set; } = 105.0;
    }

    /// <summary>
    /// 颜色预设模型
    /// </summary>
    public class ColorPreset
    {
        public string Name { get; set; }
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }

        /// <summary>
        /// 转换为 SKColor
        /// </summary>
        public SKColor ToSKColor() => new SKColor(R, G, B);

        /// <summary>
        /// 是否为内置预设（只读）
        /// </summary>
        public bool IsBuiltIn { get; set; } = false;
    }

    public class LyricsThemePreset
    {
        public string Name { get; set; } = "";
        public string BackgroundHex { get; set; } = "#000000";
    }
}


