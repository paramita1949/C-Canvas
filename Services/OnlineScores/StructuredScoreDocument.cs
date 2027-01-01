using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>原始诗歌本谱文是数据源；PNG 内的私有辅助块只是便携副本，不依赖旁文件。</summary>
    public sealed class StructuredScoreDocument
    {
        public const string Extension = ".cscore";
        public string Format { get; set; } = "CanvasCast.StructuredScore";
        public int Version { get; set; } = 1;
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string,JsonElement> ExtensionData { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string ExpectedNotation { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string OriginPath { get; set; }
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "新歌谱";
        public string NotationFormat { get; set; } = "shigeben";
        public string Notation { get; set; } = "";
        /// <summary>随实体文件携带的完整歌词编辑文档；null兼容旧谱，空正文代表用户主动清空。</summary>
        public Services.Lyrics.LyricsDocument Lyrics { get; set; }
        /// <summary>自动从谱文提取的初始歌词可由在线全文补齐；用户编辑后的正文不自动覆盖。</summary>
        public bool LyricsFromNotation { get; set; }
        public int? ShigebenId { get; set; }
        public int NotationType { get; set; }
        // 旧PNG中没有此字段，导入时必须刷新像素，不能沿用旧解析器生成的预览。
        public string RenderRevision { get; set; }
        internal const string CurrentRenderRevision = "native-score-v2.69-adaptive-leading-compact-marks";
        /// <summary>按原谱与实际版式严格匹配的人工画布编辑；旧谱缺省保持自动排版。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public StructuredScoreCanvasEdits CanvasEdits { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public StructuredScoreRenderStyle RenderStyle { get; set; }
        /// <summary>未设置文件夹配置时使用显式单曲后台排版；已保存的文件夹配置优先。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool UseEmbeddedRenderStyle { get; set; }
        public string PageLinesGeometryKey { get; set; }
        public string CombinedPageLinesGeometryKey { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public StructuredScoreRenderStyle EffectiveRenderStyle => StructuredScoreRenderStyleResolver.Resolve(this, RenderStyleOverride).Snapshot;
        [System.Text.Json.Serialization.JsonIgnore]
        internal StructuredScorePortableCanvas MatchingPortable => CanvasEdits?.GetMatchingPortable(this, EffectiveRenderStyle);
        /// <summary>编辑预览及单次作业冻结，不序列化，不成为第二份用户配置。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal StructuredScoreRenderStyle RenderStyleOverride { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool PaginationWasUpdated { get; private set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public string PaginationNotice { get; private set; }
        /// <summary>旧文件携带的谱字颜色，仅往返保留；当前显示、预览和默认导出统一使用全局码谱字色。</summary>
        public string TextColor { get; set; }
        /// <summary>旧歌谱的和弦选项仅往返保留，不覆盖全局开关，也不改动原始谱码。</summary>
        public bool RenderChords { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool EffectiveRenderChords => RenderChordsOverride ?? Core.ConfigManager.Instance.StructuredScoreRenderChords;
        /// <summary>后台作业冻结全局值，不序列化、不作为歌谱设置。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal bool? RenderChordsOverride { get; set; }
        internal StructuredScoreDocument RenderSnapshot()
        {
            var snapshot = (StructuredScoreDocument)MemberwiseClone();
            snapshot.RenderChordsOverride = EffectiveRenderChords;
            snapshot.RenderStyleOverride = EffectiveRenderStyle;
            return snapshot;
        }
        public static SKColor ParseTextColor(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#' ||
                !uint.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint rgb))
                throw new ScoreIntegrationException("文字颜色必须为#RRGGBB。");
            return new SKColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        public static SKColor TextBackground(SKColor color) => color.Red == 0 && color.Green == 0 && color.Blue == 0 ? SKColors.White : SKColors.Black;
        public StructuredScoreLayout Layout { get; set; } = StructuredScoreLayout.Paginated;
        /// <summary>null保留旧人工长页身份；新自动长页仍默认演唱展开，显式选择随本谱保存。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public StructuredScoreLongPageMode? LongPageMode { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public StructuredScoreLongPageMode EffectiveLongPageMode => LongPageMode ?? StructuredScoreLongPageMode.Performance;
        public void SetLongPageMode(StructuredScoreLongPageMode mode)
        {
            if (!Enum.IsDefined(mode)) throw new ScoreIntegrationException("未知长页显示方式。");
            CanvasEdits?.SwitchLongPagePortable(this, LongPageMode, mode);
            LongPageMode = mode;
        }
        /// <summary>歌本显式指定的打开首选；旧文件null保持原来的自动选择，不覆盖当前会话手动切换。</summary>
        public StructuredScoreLayout? PreferredOpeningLayout { get; set; }
        public int Page { get; set; }
        /// <summary>每节各页的完整谱行数；如[[4],[4],[4],[4]]、单节长谱[[3,3,4,3]]。</summary>
        public int[][] PageLines { get; set; }
        /// <summary>同旋律合谱各页完整谱行数；长页不需要切分。</summary>
        public int[] CombinedPageLines { get; set; }
        /// <summary>true为手动数字覆盖，false为原谱/自动分页，null兼容未记录来源的旧文件。</summary>
        public bool? PageLinesManual { get; set; }
        public bool? CombinedPageLinesManual { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, StructuredScoreManualCuts> ManualPaginationProfiles { get; set; }

        internal string PaginationGeometry(StructuredScoreRenderStyle style) =>
            StructuredScoreRenderStyleResolver.GeometryKey(style) + "|chords=" + EffectiveRenderChords;

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        // ancillary/private/reserved-correct/safe-to-copy PNG chunk, CRC verified on read.
        private const string ChunkType = "csCo";
        private static readonly ConcurrentDictionary<string, object> CacheGates = new();
        private static readonly ConcurrentDictionary<string, object> FileGates = new(StringComparer.OrdinalIgnoreCase);

        public Services.Lyrics.LyricsDocument GetLyrics()
        {
            if (Lyrics != null) return CopyLyrics(Lyrics);
            try { return new Services.Lyrics.LyricsDocument { Content = ExtendedScoreNotationRenderer.ExtractLyrics(Notation) }; }
            catch (ScoreIntegrationException) { return new Services.Lyrics.LyricsDocument(); } // Preserve unsupported notation for editing/image fallback.
        }
        private static Services.Lyrics.LyricsDocument CopyLyrics(Services.Lyrics.LyricsDocument value) => new()
        { Content = value.Content, FontSize = value.FontSize, TextAlign = value.TextAlign, ViewMode = value.ViewMode, ProjectionWatermarkPath = value.ProjectionWatermarkPath };
        private void EnsureLyrics()
        {
            if (Lyrics != null) return;
            var extracted = GetLyrics();
            if (!string.IsNullOrWhiteSpace(extracted.Content)) { Lyrics = extracted; LyricsFromNotation = true; }
        }

        public void Validate()
        {
            RenderStyle?.Validate();
            CanvasEdits?.Validate();
            if (Lyrics != null && (Lyrics.Content == null || Encoding.UTF8.GetByteCount(Lyrics.Content) > ScoreNotationRenderer.MaxSourceBytes * 4L ||
                !double.IsFinite(Lyrics.FontSize) || Lyrics.FontSize <= 0))
                throw new ScoreIntegrationException("内嵌歌词内容或字号无效，未保存。");
            if (TextColor != null) ParseTextColor(TextColor);
            if (Format != "CanvasCast.StructuredScore" || Version != 1 || NotationFormat != "shigeben")
                throw new ScoreIntegrationException("不支持的结构化歌谱格式或版本。");
            if (string.IsNullOrWhiteSpace(Id) || Id.Length > 100 || string.IsNullOrWhiteSpace(Title) || Title.Length > 180 ||
                string.IsNullOrWhiteSpace(Notation) || Encoding.UTF8.GetByteCount(Notation) > ScoreNotationRenderer.MaxSourceBytes ||
                !Enum.IsDefined(Layout) || LongPageMode.HasValue && !Enum.IsDefined(LongPageMode.Value) || Page < 0 || NotationType is not (0 or 1))
                throw new ScoreIntegrationException("结构化歌谱字段无效，未保存。");
            if (PageLines != null && (PageLines.Length == 0 || PageLines.Length > 16 || PageLines.Any(p => p == null || p.Length == 0 || p.Length > 6000 || p.Any(n => n <= 0 || n > 6000))) ||
                CombinedPageLines != null && (CombinedPageLines.Length == 0 || CombinedPageLines.Length > 6000 || CombinedPageLines.Any(n => n <= 0 || n > 6000)))
                throw new ScoreIntegrationException("分页数据无效：每页谱行数必须是正整数。");
            if (PageLinesManual == true && PageLines == null || CombinedPageLinesManual == true && CombinedPageLines == null)
                throw new ScoreIntegrationException("手动分页缺少行数，请调整脚本或清空恢复默认分页。");
            if (PreferredOpeningLayout.HasValue && PreferredOpeningLayout is not (StructuredScoreLayout.Paginated or StructuredScoreLayout.Combined))
                throw new ScoreIntegrationException("打开首选必须为分页或合页。");
        }

        public static StructuredScoreDocument Read(string path)
        {
            if (new FileInfo(path).Length > StructuredScorePortableCanvas.MaxBytes)
                throw new ScoreIntegrationException("结构化歌谱文件过大。");
            var result=Decode(File.ReadAllBytes(path));result.OriginPath=Path.GetFullPath(path);return result;
        }

        public static bool IsScoreFile(string path) => string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

        public static StructuredScoreDocument ReadFromFile(string path) => IsScoreFile(path) ? Read(path) : TryReadPng(path);

        /// <summary>文件有结构数据就优先本地合成；正式文件路径不变，渲染只写应用缓存。</summary>
        public static string ResolveImagePath(string path, CancellationToken ct = default)
        {
            var score = ReadFromFile(path);
            if (score == null) return path;
            bool needsPlan = score.Layout == StructuredScoreLayout.Paginated ? score.PageLines == null : score.Layout == StructuredScoreLayout.Combined && score.CombinedPageLines == null;
            var pages = score.Render(ct);
            // 旧文件首次成功排版后记录方案；之后只执行文件数据，不再逐次猜分页。
            if ((needsPlan || score.PaginationWasUpdated) && IsScoreFile(path)) score.Save(path);
            return pages[Math.Min(score.Page, pages.Count - 1)];
        }

        private static StructuredScoreDocument Decode(byte[] bytes)
        {
            try
            {
                var document = JsonSerializer.Deserialize<StructuredScoreDocument>(bytes, JsonOptions);
                if (document == null) throw new ScoreIntegrationException("结构化歌谱为空。");
                document.Validate(); document.CanvasEdits?.BindLegacyOwners(document);
                document.ExpectedNotation=document.Notation;return document;
            }
            catch (JsonException) { throw new ScoreIntegrationException("结构化歌谱 JSON 无效。"); }
        }

        public void Save(string path) => SaveCore(path, null);

        public void SaveChecked(string path, string expectedFileSha256)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedFileSha256);
            SaveCore(path, expectedFileSha256);
        }

        private static void CheckFileHash(string path, string expected)
        {
            if (expected != null && (!File.Exists(path) || !string.Equals(expected,
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparison.OrdinalIgnoreCase)))
                throw new ScoreIntegrationException("文件已变化，请重新读取并预览，未覆盖。");
        }

        private void SaveCore(string path, string expectedFileSha256)
        {
            lock (FileGates.GetOrAdd(Path.GetFullPath(path), _ => new object()))
            {
                CheckFileHash(path, expectedFileSha256);
                // Navigation/layout snapshots can predate a lyrics edit; only explicit SaveLyrics may replace carried lyrics.
                StructuredScoreDocument current = null;
                if (File.Exists(path))
                {
                    current = Read(path);
                    if(current.Id!=Id||ExpectedNotation!=null&&current.Notation!=ExpectedNotation)
                        throw new ScoreIntegrationException("歌谱身份或内容已变化，未覆盖新的文件内容，请重新打开编辑器。");
                    if (current.Id == Id && current.Lyrics != null) { Lyrics = CopyLyrics(current.Lyrics); LyricsFromNotation = current.LyricsFromNotation; }
                }
                StructuredScorePaginationProfiles.Collect(this, current);
                EnsureLyrics(); Validate(); AtomicWrite(path, stream => stream.Write(PortableBytes()));ExpectedNotation=Notation;
            }
        }

        public void SaveLyrics(string path, Services.Lyrics.LyricsDocument lyrics)
        {
            ArgumentNullException.ThrowIfNull(lyrics);
            lock (FileGates.GetOrAdd(Path.GetFullPath(path), _ => new object()))
            {
                var current = ReadFromFile(path) ?? throw new ScoreIntegrationException("文件没有结构化歌谱数据。");
                if (current.Id != Id) throw new ScoreIntegrationException("歌谱文件已被替换，未写入歌词。");
                current.Lyrics = CopyLyrics(lyrics); current.LyricsFromNotation = false; current.Validate();
                if (IsScoreFile(path)) AtomicWrite(path, stream => stream.Write(current.PortableBytes()));
                else current.WritePngCore(path, path, CancellationToken.None);
                Lyrics = CopyLyrics(lyrics); LyricsFromNotation = false;
            }
        }

        public string CreateInFolder(string folderPath)
        {
            EnsureLyrics(); Validate();
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                throw new ScoreIntegrationException("文件夹不存在，请先导入一个本地文件夹。");
            folderPath = Path.GetFullPath(folderPath);
            string name = new string((Title ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (name.Length == 0) name = "新歌谱";
            if (name.Length > 120) name = name[..120];
            string stem = name.Split('.')[0].ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL" }.Contains(stem) ||
                stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] >= '1' && stem[3] <= '9') name = "_" + name;
            StructuredScorePaginationProfiles.Collect(this);
            byte[] bytes = PortableBytes();
            for (int number = 1; number <= 9999; number++)
            {
                string path = Path.Combine(folderPath, name + (number == 1 ? "" : $" ({number})") + Extension);
                try { AtomicWrite(path, stream => stream.Write(bytes), false); return path; }
                catch (IOException) when (File.Exists(path)) { } // 同名不覆盖，包含并发创建。
            }
            throw new ScoreIntegrationException("同名歌谱过多，请换一个标题。");
        }

        public string CacheKey()
        {
            var text = ParseTextColor(Core.ConfigManager.Instance.StructuredScoreTextColor);
            return CacheKey(text, TextBackground(text));
        }

        private string CacheKey(SKColor text, SKColor background, StructuredScoreRenderStyle renderStyle=null,bool transparentSurface=false, bool? chords=null, SKColor? lyricColor=null)
        {
            Validate();
            // 页面不参与排版缓存；字体/排版实现变更必须提升此版本。
            renderStyle ??= EffectiveRenderStyle;
            var geometry=StructuredScoreRenderStyleResolver.GeometryKey(renderStyle);
            if (renderStyle?.IsAdaptive == true)
                geometry += "|" + AdaptiveScoreLayoutPlanner.CreatePlan(Notation, Layout, CancellationToken.None, chords ?? EffectiveRenderChords, renderStyle).Identity;
            if(renderStyle!=null||transparentSurface)background=SKColors.Transparent;
            var plan = Layout == StructuredScoreLayout.Paginated ? PageLines : Layout == StructuredScoreLayout.Combined && CombinedPageLines != null ? new[] { CombinedPageLines } : null;
            bool manual = Layout == StructuredScoreLayout.Paginated ? PageLinesManual == true : Layout == StructuredScoreLayout.Combined && CombinedPageLinesManual == true;
            string revision = CurrentRenderRevision + (Layout == StructuredScoreLayout.LongPage ? "|" + StructuredScoreCanvasEdits.LongPageGeometryRevision + "|mode=" + LongPageMode : "");
            if (CanvasEdits?.Portable != null || CanvasEdits?.PresetPortableCanvases?.Count > 0 || CanvasEdits?.LongPagePortableCanvases?.Count > 0)
                revision += "|canvas-template-scope-v1";
            if (transparentSurface && MatchingPortable != null) revision += "|portable-display-palette-v1";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revision + "|" + geometry + "|" + (renderStyle==null&&!transparentSurface?"opaque":"premul-transparent") + "|" + text + "|lyrics=" + (lyricColor ?? ResolveLyricColor(text)) + "|" + background + "|" + (chords ?? EffectiveRenderChords) + "|" + Layout + "|" + manual + "|" + JsonSerializer.Serialize(plan) + "|" + Notation + "|canvas=" + JsonSerializer.Serialize(CanvasEdits))));
        }

        /// <summary>未单独设置歌词颜色时，跟随本次渲染的音符颜色。</summary>
        public static SKColor ResolveLyricColor(SKColor noteColor)
        {
            string lyric = Core.ConfigManager.Instance.StructuredScoreLyricColor;
            return lyric == null ? noteColor : ParseTextColor(lyric);
        }

        public string CanvasProfileKey() => StructuredScoreCanvasEdits.Key(this, EffectiveRenderStyle);
        public IReadOnlyList<StructuredScoreCanvasPage> CreateCanvas(SKColor color, CancellationToken ct, SKColor? lyricColor = null)
        {
            Validate();
            var portable = MatchingPortable;
            if (portable != null)
            {
                var pages = portable.Open(CanvasEdits, ct);
                try { StructuredScoreChorusLink.AttachLegacy(this, pages, ct); return pages; }
                catch { foreach (var page in pages) page.Dispose(); throw; }
            }
            return StructuredScoreLayoutRenderer.CreateCanvas(this, color, ct, lyricColor ?? ResolveLyricColor(color));
        }

        public IReadOnlyList<string> Render(CancellationToken ct)
        {
            var text = ParseTextColor(Core.ConfigManager.Instance.StructuredScoreTextColor);
            return RenderWithColors(text, TextBackground(text), ct);
        }

        public IReadOnlyList<string> RenderWithColors(SKColor text, SKColor background, CancellationToken ct, SKColor? lyricColor = null)
        {
            Validate();
            var renderStyle=EffectiveRenderStyle;
            bool renderChords = EffectiveRenderChords;
            PreparePageLinesCore(ct,renderStyle,renderChords);
            lyricColor ??= ResolveLyricColor(text);
            string key = CacheKey(text, background,renderStyle,chords:renderChords,lyricColor:lyricColor);
            lock (CacheGates.GetOrAdd(key, _ => new object())) return RenderCore(ct, key, text, background, renderStyle:renderStyle,renderChords:renderChords,lyricColor:lyricColor);
        }
        internal IReadOnlyList<string> RenderForDisplay(SKColor text, SKColor background, CancellationToken ct, Action<IReadOnlyList<string>, int> pageReady, SKColor? lyricColor = null)
        {
            var renderStyle=EffectiveRenderStyle;
            bool renderChords = EffectiveRenderChords;
            PreparePageLinesCore(ct,renderStyle,renderChords);
            lyricColor ??= ResolveLyricColor(text);
            string key = CacheKey(text, background,renderStyle,true,renderChords,lyricColor);
            lock (CacheGates.GetOrAdd(key, _ => new object())) return RenderCore(ct, key, text, background, pageReady, renderStyle:renderStyle,transparentSurface:true,renderChords:renderChords,lyricColor:lyricColor);
        }
        internal IReadOnlyList<string> RenderForDisplayMemory(SKColor text, SKColor background, CancellationToken ct,
            Action<IReadOnlyList<string>, int> pageReady, Action<IReadOnlyList<string>, int, SKBitmap> firstBitmapReady, SKColor? lyricColor = null)
        {
            var renderStyle=EffectiveRenderStyle;
            bool renderChords = EffectiveRenderChords;
            PreparePageLinesCore(ct,renderStyle,renderChords);
            lyricColor ??= ResolveLyricColor(text);
            string key = CacheKey(text, background,renderStyle,true,renderChords,lyricColor);
            lock (CacheGates.GetOrAdd(key, _ => new object())) return RenderCore(ct, key, text, background, pageReady, firstBitmapReady, renderStyle, true,renderChords,lyricColor);
        }

        /// <summary>统一旧数字来源并迁移过期自动方案；人工覆盖保留，无效覆盖仍拒绝。</summary>
        public void PreparePageLines(CancellationToken ct) => PreparePageLinesCore(ct,EffectiveRenderStyle,EffectiveRenderChords);
        internal static string ManualPaginationGeometryKey(string bands, bool chords, StructuredScoreRenderStyle style)
            => "layout:"+StructuredScoreRenderStyleResolver.GeometryKey(style)+"|chords="+chords+"|bands:"+bands;
        internal static bool ManualPaginationMatches(string stored,string bands,bool chords,StructuredScoreRenderStyle style)
            => (style?.IsAdaptive != true && (stored==null || stored=="bands:"+bands)) || stored==ManualPaginationGeometryKey(bands,chords,style);
        internal void PreparePageLinesCore(CancellationToken ct,StructuredScoreRenderStyle renderStyle, bool renderChords)
        {
            Validate(); ct.ThrowIfCancellationRequested(); PaginationWasUpdated = false; PaginationNotice = null;
            if (MatchingPortable != null) return;
            object canvasPlan = Layout == StructuredScoreLayout.Paginated && PageLinesManual == true ? PageLines :
                Layout == StructuredScoreLayout.Combined && CombinedPageLinesManual == true ? CombinedPageLines : null;
            if (CanvasEdits?.UsesLegacyEndingGeometry(Notation, renderStyle, renderChords, Layout, canvasPlan, StructuredScoreCanvasEdits.Key(this, renderStyle, renderChords)) == true) return;
            if (CanvasEdits?.UsesLegacyLowDotGeometry(Notation, renderStyle, renderChords, Layout, canvasPlan, StructuredScoreCanvasEdits.Key(this, renderStyle, renderChords)) == true) return;
            if (CanvasEdits?.UsesLegacyArcGeometry(Notation, renderStyle, renderChords, Layout, canvasPlan, StructuredScoreCanvasEdits.Key(this, renderStyle, renderChords)) == true) return;
            string geometry = StructuredScoreRenderStyleResolver.GeometryKey(renderStyle) + "|chords=" + renderChords;
            StructuredScorePaginationProfiles.Restore(this, geometry);
            // 只有几何签名明确等于自动签名时，旧的null来源才可安全迁移为自动；其余仍保守保护人工切点。
            if (Layout == StructuredScoreLayout.Paginated && PageLinesManual == null && PageLines != null)
            {
                bool geometryProvesAutomatic = PageLinesGeometryKey != null && PageLinesGeometryKey == geometry;
                bool legacyAlgorithmProvesAutomatic = !geometryProvesAutomatic && RenderRevision != CurrentRenderRevision &&
                    StructuredScoreLayoutRenderer.MatchesLegacyAutomaticPageLines(Notation, PageLines, ct, renderChords, renderStyle, PageLinesGeometryKey == null ? RenderRevision : null);
                PageLinesManual = geometryProvesAutomatic || legacyAlgorithmProvesAutomatic ? false : true;
            }
            if (Layout == StructuredScoreLayout.Combined && CombinedPageLinesManual == null && CombinedPageLines != null)
                CombinedPageLinesManual = CombinedPageLinesGeometryKey != null && CombinedPageLinesGeometryKey == geometry ? false : true;
            string storedGeometry=Layout==StructuredScoreLayout.Paginated?PageLinesGeometryKey:CombinedPageLinesGeometryKey;
            bool manual=Layout==StructuredScoreLayout.Paginated?PageLinesManual==true:CombinedPageLinesManual==true;
            string bandIdentity=null;
            if(manual&&Layout!=StructuredScoreLayout.LongPage)
            {
                bandIdentity=StructuredScoreLayoutRenderer.BandIdentity(Notation,Layout,ct,renderChords,renderStyle);
                bool sameGeometry=ManualPaginationMatches(storedGeometry,bandIdentity,renderChords,renderStyle);
                // 先判归属，再验证数字；否则旧行数会在换方案时提前报错，阻止自动重排。
                PaginationNotice=sameGeometry ? StructuredScoreLayoutRenderer.ManualHeightNotice(Notation,Layout,Layout==StructuredScoreLayout.Paginated?PageLines:new[]{CombinedPageLines},ct,renderChords,renderStyle) : null;
                if(!sameGeometry || PaginationNotice==StructuredScoreLayoutRenderer.InvalidManualPlanNotice ||
                    storedGeometry?.StartsWith("bands:")==true && PaginationNotice!=null)
                {
                    // A newly selected adaptive template must not adopt unowned legacy numbers
                    // just because their sum happens to fit. Retain the old cuts under their
                    // recorded source-style profile before planning the new geometry.
                    if (renderStyle?.IsAdaptive == true) StructuredScorePaginationProfiles.Collect(this, RenderSnapshot());
                    // 外来/失效人工切点不能阻断显示；内存中回到自动切点，打开流程可再单独保存规范化结果。
                    manual=false;storedGeometry=null;
                    if(Layout==StructuredScoreLayout.Paginated){PageLines=null;PageLinesManual=false;}
                    else {CombinedPageLines=null;CombinedPageLinesManual=false;}
                    PaginationWasUpdated=true;
                    if(PaginationNotice!=StructuredScoreLayoutRenderer.InvalidManualPlanNotice)
                        PaginationNotice="排版方案已切换，分页脚本已按当前方案自动重排。";
                }
            }
            else if(renderStyle!=null&&storedGeometry!=geometry&&Layout!=StructuredScoreLayout.LongPage)
            {
                var canonical=StructuredScoreLayoutRenderer.CreatePageLines(Notation,Layout,ct,renderChords,renderStyle);
                if(Layout==StructuredScoreLayout.Paginated)PageLines=canonical;else CombinedPageLines=canonical[0];
                PaginationWasUpdated=true;PaginationNotice="当前排版方案已按实际高度重新分页。";
            }
            if (Layout == StructuredScoreLayout.Paginated && PageLines == null)
            {
                PageLines = StructuredScoreLayoutRenderer.CreatePageLines(Notation, Layout, ct, renderChords,renderStyle);
                PageLinesManual = false;
            }
            else if (Layout == StructuredScoreLayout.Combined && CombinedPageLines == null)
            {
                CombinedPageLines = StructuredScoreLayoutRenderer.CreatePageLines(Notation, Layout, ct, renderChords,renderStyle)[0];
                CombinedPageLinesManual = false;
            }
            // v2.12：五行内完整显示、副歌保护、最少页数、前页同量末页收余。
            // 无效数字仍由实际渲染拒绝，不能因刷新排版缓存覆盖有效手动编辑。
            else if (Layout != StructuredScoreLayout.LongPage && RenderRevision != CurrentRenderRevision && !manual)
            {
                var canonical = StructuredScoreLayoutRenderer.CreatePageLines(Notation, Layout, ct, renderChords,renderStyle);
                var stored = Layout == StructuredScoreLayout.Paginated ? PageLines : new[] { CombinedPageLines };
                bool covers = stored.Length == 1 && stored[0].Sum(n => (long)n) == canonical.Sum(p => p.Sum(n => (long)n)) ||
                    stored.Length == canonical.Length && stored.Select((p, i) => p.Sum(n => (long)n) == canonical[i].Sum(n => (long)n)).All(ok => ok);
                bool defaultMode = Layout == StructuredScoreLayout.Paginated ? PageLinesManual == false : CombinedPageLinesManual == false;
                if (defaultMode && JsonSerializer.Serialize(stored) != JsonSerializer.Serialize(canonical))
                {
                    if (Layout == StructuredScoreLayout.Paginated) PageLines = canonical; else CombinedPageLines = canonical[0];
                    PaginationWasUpdated = true; PaginationNotice = "默认分页已更新，按歌词节起页，节内按实际容量和副歌位置分配。";
                }
                else if (!covers)
                {
                    if (Layout == StructuredScoreLayout.Paginated ? PageLinesManual == true : CombinedPageLinesManual == true)
                        throw new ScoreIntegrationException("谱文行数已变化，请调整手动分页脚本或清空恢复默认分页。");
                    var migrated = canonical.Select((p, i) => i < stored.Length && stored[i].Sum(n => (long)n) == p.Sum(n => (long)n) ? stored[i] : p).ToArray();
                    if (Layout == StructuredScoreLayout.Paginated) PageLines = migrated; else CombinedPageLines = migrated[0];
                    PaginationWasUpdated = true; PaginationNotice = "旧分割脚本已按歌词节号与文字段落兼容，仍完整覆盖谱行。";
                }
            }
            if(Layout!=StructuredScoreLayout.LongPage)
            {
                string identity=manual ? ManualPaginationGeometryKey(bandIdentity,renderChords,renderStyle) : geometry;
                if(Layout==StructuredScoreLayout.Paginated)PageLinesGeometryKey=identity;else CombinedPageLinesGeometryKey=identity;
            }
            // Keep the provenance of valid legacy manual geometry. Advancing this marker
            // would select the new automatic annotation placement on the next reopen.
            if (!manual || renderStyle?.AdaptiveLegacyRepeatLabels != true && renderStyle?.AdaptiveLegacyAnnotationLayout != true &&
                renderStyle?.AdaptiveLegacyAnnotationSpace != true && renderStyle?.AdaptiveLegacyLeadingLayout != true)
                RenderRevision = CurrentRenderRevision;
        }

        /// <summary>主显示与编辑器共用：同旋律不同歌词，最多5个谱行且正常字号下完整放进标准单页。</summary>
        internal bool PrepareSinglePageCombinedAvailability(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Layout == StructuredScoreLayout.Combined && MatchingPortable != null) return true;
            if (!ExtendedScoreNotationRenderer.CanCombine(Notation, ct)) return false;
            // Prepare只替换字段，不写数组元素；浅快照不复制歌词，也不更新分页版本。
            var combined = RenderSnapshot();
            // 长页中的合页可用性检查也只测标准版，不触发原文件夹智能方案。
            if (Layout == StructuredScoreLayout.LongPage) combined.RenderStyleOverride = EffectiveRenderStyle;
            combined.Layout = StructuredScoreLayout.Combined;
            try
            {
                combined.PreparePageLines(ct);
                bool available = StructuredScoreLayoutRenderer.CanDisplayCombinedOnSinglePage(combined.Notation,
                    combined.CombinedPageLines, combined.CombinedPageLinesManual == true, ct, combined.EffectiveRenderChords,combined.EffectiveRenderStyle);
                CombinedPageLines = combined.CombinedPageLines;
                CombinedPageLinesManual = combined.CombinedPageLinesManual;
                CombinedPageLinesGeometryKey = combined.CombinedPageLinesGeometryKey;
                return available;
            }
            catch (ScoreIntegrationException ex)
            {
                System.Diagnostics.Debug.WriteLine("合页不可用，改用分页：" + ex.Message);
                return false; // 保留原数据供编辑；正常取消不在这里吞掉。
            }
        }

        private IReadOnlyList<string> RenderCore(CancellationToken ct, string key, SKColor text, SKColor background, Action<IReadOnlyList<string>, int> pageReady = null,
            Action<IReadOnlyList<string>, int, SKBitmap> firstBitmapReady = null, StructuredScoreRenderStyle renderStyle=null,bool transparentSurface=false, bool renderChords=false, SKColor? lyricColor=null)
        {
            Validate(); ct.ThrowIfCancellationRequested();
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "StructuredScores", key);
            string index = Path.Combine(directory, "pages.json");
            // 成功标记最后提交；取消/失败不能留下可接受的半套分页。
            if (File.Exists(index))
            {
                try
                {
                    var names = JsonSerializer.Deserialize<string[]>(File.ReadAllText(index));
                    if (names?.Length > 0 && names.All(n => Path.GetFileName(n) == n && File.Exists(Path.Combine(directory, n))))
                    {
                        var cached = names.Select(n => Path.Combine(directory, n)).ToArray();
                        for (int i = 0; i < cached.Length; i++) pageReady?.Invoke(cached, i);
                        return cached;
                    }
                }
                catch (JsonException) { }
            }
            string stage = directory + "." + Guid.NewGuid().ToString("N");
            try
            {
                var plan = Layout == StructuredScoreLayout.Paginated ? PageLines : Layout == StructuredScoreLayout.Combined ? new[] { CombinedPageLines } : null;
                bool manual = Layout == StructuredScoreLayout.Paginated ? PageLinesManual == true : Layout == StructuredScoreLayout.Combined && CombinedPageLinesManual == true;
                void PublishPage(IReadOnlyList<string> expected, int page)
                {
                    if (ct.IsCancellationRequested) return;
                    Directory.CreateDirectory(directory);
                    var committed = expected.Select(p => Path.Combine(directory, Path.GetFileName(p))).ToArray();
                    File.Move(expected[page], committed[page], true);
                    pageReady(committed, page);
                }
                void PublishBitmap(IReadOnlyList<string> expected, int page, SKBitmap bitmap)
                {
                    if (ct.IsCancellationRequested) return;
                    var committed = expected.Select(p => Path.Combine(directory, Path.GetFileName(p))).ToArray();
                    firstBitmapReady(committed, page, bitmap); // 借用位图，仅在回调期间有效；PNG尚未编码。
                }
                var portable = MatchingPortable;
                var paths = portable != null
                    ? portable.Render(CanvasEdits, stage, transparentSurface, ct, pageReady == null ? null : PublishPage, firstBitmapReady == null ? null : PublishBitmap,
                        displayTextColor: transparentSurface ? text : null, displayLyricColor: transparentSurface ? lyricColor ?? text : null)
                    : pageReady == null ? StructuredScoreLayoutRenderer.Render(Notation, Layout, stage, ct, plan, text, background, ignoreSourcePageBreaks: manual, renderChords: renderChords, renderStyle:renderStyle, transparentSurface:transparentSurface, canvasEdits:CanvasEdits, canvasProfile:StructuredScoreCanvasEdits.Key(this, renderStyle, renderChords), lyricColor:lyricColor, longPageMode:EffectiveLongPageMode)
                    : StructuredScoreLayoutRenderer.RenderProgressively(Notation, Layout, stage, ct, plan, text, background, manual, PublishPage,
                        firstBitmapReady == null ? null : PublishBitmap, renderChords: renderChords, renderStyle:renderStyle, transparentSurface:transparentSurface, preferredPage:firstBitmapReady==null?Page:0, canvasEdits:CanvasEdits, canvasProfile:StructuredScoreCanvasEdits.Key(this, renderStyle, renderChords), lyricColor:lyricColor, longPageMode:EffectiveLongPageMode);
                // 后台显示返回空结果表示主动停止；不写成功索引，不将半套分页当作完成。
                if (pageReady != null && ct.IsCancellationRequested) return Array.Empty<string>();
                ct.ThrowIfCancellationRequested(); Directory.CreateDirectory(directory);
                if (pageReady == null) foreach (string path in paths) File.Move(path, Path.Combine(directory, Path.GetFileName(path)), true);
                AtomicWrite(index, s => s.Write(JsonSerializer.SerializeToUtf8Bytes(paths.Select(Path.GetFileName).ToArray())));
                return paths.Select(p => Path.Combine(directory, Path.GetFileName(p))).ToArray();
            }
            finally
            {
                // stage 是本次创建的完整绝对路径，且只枚举本层生成文件，不递归清理用户目录。
                if (Directory.Exists(stage))
                {
                    foreach (string file in Directory.EnumerateFiles(stage)) File.Delete(file);
                    Directory.Delete(stage);
                }
            }
        }

        public string Materialize(string target, CancellationToken ct)
        {
            var pages = Render(ct); Page = Math.Min(Page, pages.Count - 1);
            WritePng(pages[Page], target, ct); return target;
        }

        public static string ImportPreview(string source, CancellationToken ct)
        {
            var document = Read(source); string legacyPreview = Path.ChangeExtension(source, ".png");
            // 已有在线结构预览沿用同一图片ID；绝不覆盖同名的普通用户图片。
            string target = File.Exists(legacyPreview) && TryReadPng(legacyPreview)?.Id == document.Id
                ? legacyPreview : source + ".png";
            if (File.Exists(target))
            {
                var preview = TryReadPng(target);
                if (preview?.Id != document.Id)
                    throw new ScoreIntegrationException("结构谱预览路径已有其他文件，未覆盖：" + target);
            }
            // 谱文未变时全局颜色仍可能改变；像素复用由包含实际字色的渲染缓存决定。
            return document.Materialize(target, ct);
        }

        public void WritePng(string raster, string target, CancellationToken ct) => WritePngCoreChecked(raster, target, ct, null);

        public void WritePngChecked(string raster, string target, CancellationToken ct, string expectedFileSha256)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(expectedFileSha256);
            WritePngCoreChecked(raster, target, ct, expectedFileSha256);
        }

        private void WritePngCoreChecked(string raster, string target, CancellationToken ct, string expectedFileSha256)
        {
            lock (FileGates.GetOrAdd(Path.GetFullPath(target), _ => new object()))
            {
                CheckFileHash(target, expectedFileSha256);
                var current = File.Exists(target) ? TryReadPng(target) : null;
                if(current!=null&&(current.Id!=Id||string.Equals(OriginPath,Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase)&&ExpectedNotation!=null&&current.Notation!=ExpectedNotation))
                    throw new ScoreIntegrationException("图片内嵌歌谱身份或内容已变化，未覆盖文件。");
                if (current?.Id == Id && current.Lyrics != null) { Lyrics = CopyLyrics(current.Lyrics); LyricsFromNotation = current.LyricsFromNotation; }
                StructuredScorePaginationProfiles.Collect(this, current);
                EnsureLyrics(); RenderRevision = CurrentRenderRevision; WritePngCore(raster, target, ct);
            }
        }
        private byte[] PortableBytes()
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);
            if (bytes.Length > StructuredScorePortableCanvas.MaxBytes)
                throw new ScoreIntegrationException("结构化歌谱超出文件容量，原文件已保留。");
            return bytes;
        }

        private void WritePngCore(string raster, string target, CancellationToken ct)
        {
            Validate(); byte[] metadata = PortableBytes();
            AtomicWrite(target, output =>
            {
                using var input = File.OpenRead(raster);
                byte[] signature = new byte[8]; input.ReadExactly(signature);
                if (!signature.SequenceEqual(Signature)) throw new ScoreIntegrationException("预览不是有效 PNG。");
                output.Write(signature);
                Span<byte> header = stackalloc byte[8];
                while (ReadChunk(input, out string type, out byte[] data, out byte[] crc))
                {
                    ct.ThrowIfCancellationRequested();
                    if (type == ChunkType) continue;
                    if (type == "IEND") WriteChunk(output, ChunkType, metadata);
                    BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
                    Encoding.ASCII.GetBytes(type, header[4..]); output.Write(header); output.Write(data); output.Write(crc);
                    if (type == "IEND") { ct.ThrowIfCancellationRequested(); return; }
                }
                throw new ScoreIntegrationException("预览 PNG 不完整。");
            });
        }

        public static StructuredScoreDocument TryReadPng(string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                using var input = File.OpenRead(path); byte[] signature = new byte[8];
                input.ReadExactly(signature); if (!signature.SequenceEqual(Signature)) return null;
                while (ReadChunk(input, out string type, out byte[] data, out byte[] crc, metadataOnly: true))
                {
                    if (type == ChunkType)
                    {
                        if (BinaryPrimitives.ReadUInt32BigEndian(crc) != Crc(type, data))
                            throw new ScoreIntegrationException("图片内嵌谱文校验失败；原画面不变。");
                        var result=Decode(data);result.OriginPath=Path.GetFullPath(path);return result;
                    }
                    if (type == "IEND") return null;
                }
                return null;
            }
            catch (EndOfStreamException) { return null; }
        }

        private static bool ReadChunk(Stream input, out string type, out byte[] data, out byte[] crc, bool metadataOnly = false)
        {
            type = null; data = crc = null;
            Span<byte> header = stackalloc byte[8]; int first = input.ReadByte(); if (first < 0) return false;
            header[0] = (byte)first; input.ReadExactly(header[1..]);
            int length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(header));
            type = Encoding.ASCII.GetString(header[4..]);
            if (length < 0 || length > ShigebenClient.MaxImageBytes) throw new ScoreIntegrationException("PNG 数据块无效。");
            if (type == ChunkType && length > StructuredScorePortableCanvas.MaxBytes)
                throw new ScoreIntegrationException("图片内嵌谱文过大。");
            // 读结构数据时跳过压缩像素；复制PNG时仍保留原块及CRC，不重算全部像素的CRC。
            if (metadataOnly && type != ChunkType)
            {
                if (input.Position + length + 4 > input.Length) throw new EndOfStreamException();
                input.Seek(length, SeekOrigin.Current); data = Array.Empty<byte>();
            }
            else { data = new byte[length]; input.ReadExactly(data); }
            crc = new byte[4]; input.ReadExactly(crc); return true;
        }

        private static void WriteChunk(Stream output, string type, byte[] data)
        {
            Span<byte> header = stackalloc byte[8]; BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
            Encoding.ASCII.GetBytes(type, header[4..]); output.Write(header); output.Write(data);
            Span<byte> crc = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(type, data)); output.Write(crc);
        }
        private static uint Crc(string type, byte[] data)
        {
            uint crc = 0xffffffff;
            foreach (byte b in Encoding.ASCII.GetBytes(type).Concat(data))
            { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0); }
            return crc ^ 0xffffffff;
        }
        private static void AtomicWrite(string path, Action<Stream> write, bool overwrite = true)
        {
            path = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(path));
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".part";
            try { using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(output); File.Move(pending, path, overwrite); }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
    }
}
