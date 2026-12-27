using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>便携、版本化排版快照。字色与场景背景不是排版方案。</summary>
    [System.Reflection.Obfuscation(Exclude=true,ApplyToMembers=true)]
    public sealed class StructuredScoreRenderStyle
    {
        // 新会话首选；旧文件缺失字段时仍沿用原标准版快照默认值。
        public const string DefaultPresetId = "adaptive-4x3-v1";
        // 长页不做智能字号搜索或大字重排，不修改分页/合页的持久方案。
        internal static StructuredScoreRenderStyle ForLayout(StructuredScoreRenderStyle style, StructuredScoreLayout layout) =>
            layout == StructuredScoreLayout.LongPage && style?.BasePresetId != "standard-4x3-v1"
                ? CreatePreset("standard-4x3-v1") : style;
        public int SchemaVersion { get; set; } = 1;
        public string BasePresetId { get; set; } = "standard-4x3-v1";
        public int BasePresetVersion { get; set; } = 1;
        public StructuredScoreRenderSnapshot Snapshot { get; set; } = new();
        [JsonIgnore] internal bool AdaptiveResolved { get; set; }
        [JsonIgnore] internal int AdaptiveLineVariant { get; set; }
        [JsonIgnore] internal bool AdaptiveLegacyRepeatLabels { get; set; }
        [JsonIgnore] internal bool AdaptiveLegacyAnnotationLayout { get; set; }
        [JsonIgnore] internal bool AdaptiveLegacyAnnotationSpace { get; set; }
        [JsonIgnore] internal bool AdaptiveLegacyLeadingLayout { get; set; }
        [JsonIgnore] internal bool IsAdaptive => BasePresetId == "adaptive-4x3-v1";
        public StructuredScoreRenderStyle Clone()
        {
            var copy = JsonSerializer.Deserialize<StructuredScoreRenderStyle>(JsonSerializer.Serialize(this));
            copy.AdaptiveResolved = AdaptiveResolved; copy.AdaptiveLineVariant = AdaptiveLineVariant;
            copy.AdaptiveLegacyRepeatLabels = AdaptiveLegacyRepeatLabels;
            copy.AdaptiveLegacyAnnotationLayout = AdaptiveLegacyAnnotationLayout;
            copy.AdaptiveLegacyAnnotationSpace = AdaptiveLegacyAnnotationSpace;
            copy.AdaptiveLegacyLeadingLayout = AdaptiveLegacyLeadingLayout; return copy;
        }
        public sealed record PresetDefinition(string Id,string Name,int Width,int Height);
        // 已移除的比例仍可读取旧文件，但不再列为可选方案。
        private static readonly PresetDefinition[] CompatiblePresets = new[]
        {
            new PresetDefinition("adaptive-4x3-v1","智能版",1280,960),
            new PresetDefinition("standard-4x3-v1","标准版",1920,1440),
            new PresetDefinition("medium-print-4x3-v1","旧中字版（兼容）",1280,960),
            new PresetDefinition("standard-4x3-1600-v1","4:3 常规投影 · 1600×1200",1600,1200),
            new PresetDefinition("standard-4x3-1280-v1","4:3 PPT 图片 · 1280×960",1280,960),
            new PresetDefinition("large-print-4x3-v1","大字版",1280,960),
            new PresetDefinition("large-print-4x3-v2","大字版",1280,960),
            new PresetDefinition("wide-16x9-v1","16:9 宽屏投影 · 1920×1080",1920,1080),
            new PresetDefinition("wide-16x9-1600-v1","16:9 宽屏投影 · 1600×900",1600,900),
            new PresetDefinition("wide-16x9-1280-v1","16:9 宽屏投影 · 1280×720",1280,720),
            new PresetDefinition("desktop-16x10-v1","16:10 电脑屏 · 1920×1200",1920,1200),
            new PresetDefinition("desktop-16x10-1600-v1","16:10 电脑屏 · 1600×1000",1600,1000),
            new PresetDefinition("desktop-16x10-1280-v1","16:10 电脑屏 · 1280×800",1280,800)
        };
        public static System.Collections.Generic.IReadOnlyList<PresetDefinition> Presets { get; } = Array.AsReadOnly(System.Linq.Enumerable.Where(CompatiblePresets,p=>p.Id is "standard-4x3-v1" or "adaptive-4x3-v1" or "large-print-4x3-v2").ToArray());
        // 旧大字实现已撤下。原文件字节保留，使用时换成重设计的布局，不复用旧几何。
        internal static StructuredScoreRenderStyle ForCurrentEngine(StructuredScoreRenderStyle style)
        {
            if (style == null) return null;
            style.Validate();
            return style.BasePresetId == "large-print-4x3-v1" ? CreatePreset("large-print-4x3-v2") : style.Clone();
        }
        internal static bool IsCompatibleCanvas(int width,int height) => System.Linq.Enumerable.Any(CompatiblePresets,p=>p.Width==width&&p.Height==height);
        public static StructuredScoreRenderStyle CreatePreset(string id)
        {
            if (id == "large-print-4x3-v1") return CreatePreset("large-print-4x3-v2");
            var definition=System.Linq.Enumerable.FirstOrDefault(CompatiblePresets,p=>p.Id==id)
                ?? throw new ScoreIntegrationException("不支持的排版方案。");
            var snapshot=new StructuredScoreRenderSnapshot();snapshot.ScalePixels(definition.Width/1920f);
            snapshot.PageWidth=definition.Width;snapshot.PageHeight=definition.Height;
            if (id == "standard-4x3-v1")
            {
                snapshot.BandGapPx = 19.466667f;
                snapshot.LyricLineGapPx = 72.8f;
                snapshot.NoteLyricGapPx = 88.8f;
                snapshot.FontRoles.Lyrics.Weight = "Bold";
            }
            if (id == "large-print-4x3-v2")
            {
                // 字号和间距分开设计：字放大，列间隙及纵向留白缩小，普通页目标4～5行。
                snapshot = new StructuredScoreRenderSnapshot
                {
                    PageWidth=1280, PageHeight=960, TitleSizePx=76, HeaderTextSizePx=34,
                    NoteSizePx=54.912f, LyricSizePx=54.912f,
                    MarginLeftPx=44, MarginRightPx=44, MarginTopPx=18, MarginBottomPx=18,
                    HeaderGapPx=0, BandGapPx=6, LyricLineGapPx=58, NoteLyricGapPx=56,
                    MaximumBandsPerPage=5, UniformNoteSpacing=true,
                    CompactNoteLayout=true, NoteColumnGapPx=1,
                    FontRoles=new() { Lyrics=new() {Weight="SemiBold"} }
                };
            }
            if (id == "medium-print-4x3-v1")
            {
                // 1218白底歌谱参考画布；同宽显示时的正文介于标准版42.24px和大字版54.912px之间。
                // 大字清晰优先；收紧无效空白并按真实高度容纳更多完整谱行，不缩字换页数。
                snapshot = new StructuredScoreRenderSnapshot
                {
                    PageWidth=1280, PageHeight=960, TitleSizePx=68, HeaderTextSizePx=36,
                    NoteSizePx=48, LyricSizePx=48,
                    MarginLeftPx=44, MarginRightPx=44, MarginTopPx=18, MarginBottomPx=18,
                    HeaderGapPx=0, BandGapPx=4, LyricLineGapPx=50, NoteLyricGapPx=48,
                    MaximumBandsPerPage=8, MaximumHorizontalExpansion=1.12f, UniformNoteSpacing=true,
                    CompactNoteLayout=true, NoteColumnGapPx=1,
                    FontRoles=new() { Lyrics=new() {Weight="SemiBold"} }
                };
            }
            if (id == "adaptive-4x3-v1")
            {
                snapshot = new StructuredScoreRenderSnapshot
                {
                    PageWidth=1280, PageHeight=960, TitleSizePx=68, HeaderTextSizePx=34,
                    NoteSizePx=58, LyricSizePx=58, MarginLeftPx=44, MarginRightPx=44,
                    MarginTopPx=18, MarginBottomPx=18, HeaderGapPx=0, BandGapPx=6,
                    LyricLineGapPx=60, NoteLyricGapPx=60, MaximumBandsPerPage=12,
                    MaximumHorizontalExpansion=1.25f, CompactNoteLayout=true, NoteColumnGapPx=3,
                    FontRoles=new() { Lyrics=new() {Weight="SemiBold"} }
                };
            }
            return new(){BasePresetId=id,Snapshot=snapshot};
        }
        public void Validate()
        {
            if (SchemaVersion != 1 || BasePresetVersion != 1 || string.IsNullOrWhiteSpace(BasePresetId) || BasePresetId.Length > 100 || Snapshot == null)
                throw new ScoreIntegrationException("排版方案版本或快照无效。未知版本保留原文件，不降级覆盖。");
            Snapshot.Validate();
            if (!IsAdaptive && Snapshot.MaximumBandsPerPage > 8 || IsAdaptive && (Snapshot.PageWidth != 1280 || Snapshot.PageHeight != 960))
                throw new ScoreIntegrationException("智能版使用1280×960画布；旧中字版上限8行。");
            if (BasePresetId != "medium-print-4x3-v1" && !IsAdaptive && Snapshot.MaximumBandsPerPage > 5)
                throw new ScoreIntegrationException("标准版、大字版及旧方案每页上限仍为1～5行。");
        }
    }
    [System.Reflection.Obfuscation(Exclude=true,ApplyToMembers=true)]
    public sealed class StructuredScoreRenderSnapshot
    {
        public int PageWidth { get; set; } = 1920;
        public int PageHeight { get; set; } = 1440;
        public int MaximumBandsPerPage { get; set; } = 5;
        /// <summary>0兼容旧谱的横向撑满；正值只限制伸展，不压缩字形或自然音符/歌词间距。</summary>
        public float MaximumHorizontalExpansion { get; set; }
        /// <summary>使用全曲共享音符列宽，禁止逐行伸展；缺省false保留旧快照。</summary>
        public bool UniformNoteSpacing { get; set; }
        /// <summary>新版大字：实占位、紧凑装饰和实际行高；缺省false保留常规布局。</summary>
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
        public bool CompactNoteLayout { get; set; }
        /// <summary>等宽列的额外空隙，与字号独立；null兼容旧快照。</summary>
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public float? NoteColumnGapPx { get; set; }
        public float TitleSizePx { get; set; } = 95.04f;
        public float LyricSizePx { get; set; } = 63.36f;
        public float NoteSizePx { get; set; } = 63.36f;
        public float HeaderTextSizePx { get; set; } = 57.6f;
        public float MarginLeftPx { get; set; } = 112;
        public float MarginRightPx { get; set; } = 112;
        public float MarginTopPx { get; set; } = 34.133333f;
        public float MarginBottomPx { get; set; } = 44.8f;
        public float HeaderGapPx { get; set; } = 0;
        public float BandGapPx { get; set; } = 23.466667f;
        public float LyricLineGapPx { get; set; } = 76.8f;
        public float NoteLyricGapPx { get; set; } = 92.8f;
        public string TitleAlignment { get; set; } = "Center";
        public StructuredScoreFontRoles FontRoles { get; set; } = new();
        internal void ScalePixels(float factor)
        {
            TitleSizePx*=factor;LyricSizePx*=factor;NoteSizePx*=factor;HeaderTextSizePx*=factor;
            MarginLeftPx*=factor;MarginRightPx*=factor;MarginTopPx*=factor;MarginBottomPx*=factor;
            HeaderGapPx*=factor;BandGapPx*=factor;LyricLineGapPx*=factor;NoteLyricGapPx*=factor;
            NoteColumnGapPx*=factor;
        }
        internal StructuredScoreRenderSnapshot ForLogicalCanvas()
        {
            var copy=JsonSerializer.Deserialize<StructuredScoreRenderSnapshot>(JsonSerializer.Serialize(this));
            copy.ScalePixels(1920f/PageWidth);return copy;
        }
        public void Validate()
        {
            if (!StructuredScoreRenderStyle.IsCompatibleCanvas(PageWidth,PageHeight) || MaximumBandsPerPage is < 1 or > 12)
                throw new ScoreIntegrationException("画布须为已登记的4:3、16:9、16:10分辨率，智能版候选上限1～12行；仍须完整放入实际页高。");
            float unit=PageWidth/1920f;
            if (NoteColumnGapPx.HasValue) Range(NoteColumnGapPx.Value,0,50*unit,"音符列间隙");
            if (MaximumHorizontalExpansion != 0)
                Range(MaximumHorizontalExpansion,1,4,"横向伸展上限");
            Range(TitleSizePx, 43.2f*unit,155.52f*unit,"标题字号"); Range(LyricSizePx,31.68f*unit,114.048f*unit,"歌词字号");
            Range(NoteSizePx,31.68f*unit,114.048f*unit,"简谱字号"); Range(HeaderTextSizePx,28.8f*unit,103.68f*unit,"页头字号");
            Range(MarginLeftPx,0,PageWidth*.2f,"左边距"); Range(MarginRightPx,0,PageWidth*.2f,"右边距");
            Range(MarginTopPx,0,PageHeight*.2f,"上边距"); Range(MarginBottomPx,0,PageHeight*.2f,"下边距");
            Range(HeaderGapPx,0,200*unit,"页头间距"); Range(BandGapPx,0,200*unit,"谱行间距");
            Range(LyricLineGapPx,LyricSizePx,220*unit,"歌词行距"); Range(NoteLyricGapPx,NoteSizePx,240*unit,"音符到歌词距离");
            if(TitleAlignment is not ("Center" or "Left" or "Right")) throw new ScoreIntegrationException("标题对齐方式无效。");
            if(FontRoles == null || FontRoles.Title==null || FontRoles.Lyrics==null || FontRoles.Notes==null) throw new ScoreIntegrationException("字体角色缺失。");
            FontRoles.Title.Validate();FontRoles.Lyrics.Validate();FontRoles.Notes.Validate();
        }
        private static void Range(float value,float min,float max,string name)
        { if(!float.IsFinite(value)||value<min||value>max)throw new ScoreIntegrationException($"{name}须为{min:0.##}～{max:0.##} px。"); }
    }
    [System.Reflection.Obfuscation(Exclude=true,ApplyToMembers=true)]
    public sealed class StructuredScoreFontRoles
    {
        public StructuredScoreFontRole Title { get; set; } = new() { Weight = "Bold" };
        public StructuredScoreFontRole Lyrics { get; set; } = new();
        public StructuredScoreFontRole Notes { get; set; } = new() { Family="Arial",Weight="Bold" };
    }
    [System.Reflection.Obfuscation(Exclude=true,ApplyToMembers=true)]
    public sealed class StructuredScoreFontRole
    {
        public string Source { get; set; } = "system";
        public string Family { get; set; } = "Microsoft YaHei";
        public string Weight { get; set; } = "Regular";
        public string File { get; set; } = "system";
        public int FaceIndex { get; set; }
        public void Validate()
        {
            if(Source is not ("system" or "catalog")||string.IsNullOrWhiteSpace(Family)||Family.Length>120||
                Weight is not ("Regular" or "Bold" or "SemiBold" or "Light")||FaceIndex is <0 or >32||
                File==null||File.Length>160||File.Contains("..")||System.IO.Path.IsPathRooted(File))
                throw new ScoreIntegrationException("字体标识无效；仅允许登记目录字体和系统字体。");
        }
    }
}
