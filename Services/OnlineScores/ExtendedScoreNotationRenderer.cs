using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    // 扩展谱文解析器：不执行站点代码、不依赖 YouPu 字体。每个音乐标记均进入模型，
    // 已实测的上游旧谱非语义残留给出诊断；未知音乐标记仍拒绝，不把多声部串成单声部。
    internal static partial class ExtendedScoreNotationRenderer
    {
        private const int Width = 1800;
        private const float Left = 105, Right = 80, Size = 43, LyricSize = 31;
        // 页头突出标题/曲号；正文仍为1920投影图片的63.36px，旧单图入口保留原参数。
        internal const float ProjectionTitleSize = 89.1f, ProjectionBodySize = 59.4f, ProjectionTextSize = 54;
        private const float ProjectionLyricStep = 72, ProjectionLyricOffset = 87;
        private static readonly Regex Token = new(@"\G(?<open>(?:\(y\d*:|\(y|\()*)(?<note>:\|:|:\||\|:|\|\|\||\|\||\|/|\||[0-9X\-])(?<tail>(?:[^0-9:(|{\-X"" ]|\s|""[^""]*"")*)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private static readonly HashSet<string> Marks = new(StringComparer.Ordinal)
        { "yc", "bc", "zy", "dy", "hx", "shy", "xhy", "sby", "sby+", "xby", "xby+", "cy", "cy+", "pp", "p", "mp", "mf", "f", "ff", "fff", "ppp", "sf", "fp", "sfp", "sfz", "ds", "dc", "ty", "hs", "fine", "zkh", "ykh" };
        private static readonly string[] MarkNames = Marks.OrderByDescending(m => m.Length).ThenBy(m => m, StringComparer.Ordinal).ToArray();
        private readonly record struct Time(long N, long D) : IComparable<Time>
        {
            public static Time Zero => new(0, 1);
            public static Time Make(long n, long d) { long a = Math.Abs(n), b = d; while (b != 0) { long t = a % b; a = b; b = t; } return new(n / Math.Max(1, a), d / Math.Max(1, a)); }
            public static Time operator +(Time a, Time b) => Make(checked(a.N * b.D + b.N * a.D), checked(a.D * b.D));
            public static Time operator -(Time a, Time b) => Make(checked(a.N * b.D - b.N * a.D), checked(a.D * b.D));
            public static Time operator *(Time a, Time b) => Make(checked(a.N * b.N), checked(a.D * b.D));
            public int CompareTo(Time b) => checked(N * b.D).CompareTo(checked(b.N * D));
            public double Value => (double)N / D;
        }
        private sealed class Cell
        {
            public Cell Copy() => (Cell)MemberwiseClone();
            public string Text = "", Head = "";
            public bool Underline, LeftAligned, Grouped; public int HoldCells;
            // Runtime smart-head anchoring only; authored text and old styles stay unchanged.
            public bool AdaptiveInkHead;
            // 仅属本次布局的局部换行宽度；不改源词、不改变音符身份或源Q。
            public float HorizontalWrapWidth = 360;
            public float Scale = 1, HeadGap;
            public List<string> Lines => Text == "|" ? new List<string> { "|" } : Text.Replace('/', ' ').Replace('@', ' ').Split('|').ToList();
        }
        // 同一次排版/绘制共用字体和量字口径；不保存全局字体或谱文，避免切歌后累积缓存。
        private sealed class TextMetrics : IDisposable
        {
            private readonly SKTypeface face;
            private readonly Dictionary<float, SKFont> fonts = new();
            private readonly Dictionary<(string Text, float Size), float> widths = new();
            private readonly Dictionary<(Cell Cell, float Size, float Width), List<string>> wraps = new();
            public TextMetrics(SKTypeface face) => this.face = face;
            public SKFont Font(float size)
            {
                if (!fonts.TryGetValue(size, out var font)) fonts[size] = font = new SKFont(face, size);
                return font;
            }
            public float Measure(string text, float size)
            {
                var key = (text, size);
                if (!widths.TryGetValue(key, out float width)) widths[key] = width = Font(size).MeasureText(text);
                return width;
            }
            public List<string> Wrap(Cell cell, float size, float width)
            {
                width = Math.Min(width, cell.HorizontalWrapWidth);
                var key = (cell, size, width);
                if (!wraps.TryGetValue(key, out var lines))
                    wraps[key] = lines = WrapCell(cell, Font(size), width, this);
                return lines;
            }
            public void Dispose() { foreach (var font in fonts.Values) font.Dispose(); }
        }
        private sealed class Verse { public string Label = ""; public float LabelGap; public int? No, ToNo; public List<Cell> Cells = new(); public Verse Copy() => (Verse)MemberwiseClone(); }
        private sealed class Note
        {
            public Note Copy() => (Note)MemberwiseClone();
            public bool FloatingChorus => Comment == "〔副歌〕";
            public string Symbol, Accidental = "", Beat = "", Chord = "", Comment = "", Dynamics = "", Repeat = "", Key = "";
            public List<string> Marks = new(); public List<Note> Grace = new(); public bool GraceAfter;
            public List<string> JumpCommands = new(); public int? RepeatTimes;
            public int SourceSystemIndex = -1, SourceNoteIndex = -1;
            public int Octave, Dots, Beams, Height, HeightWithoutChords, Measure, Ordinal, Voice, BeatCount = 4, BeatUnit = 4, RowIndex = -1, LyricIndex = -1;
            public float X, Y, ChorusLabelClearance, AnnotationNoteTop, AnnotationNoteTopWithoutBars;
            public bool NoSplit, StopHairpin, HideBeat, PlayStart, Accompaniment;
            public char BeamTag, Hairpin;
            public Time Duration = Time.Zero, Start = Time.Zero;
            public bool Bar => Symbol.Contains('|');
            public bool Syllable => Symbol is "1" or "2" or "3" or "4" or "5" or "6" or "7" or "8" or "X" || ((Symbol is "0" or "-") && LyricIndex >= 0);
            public bool Invisible => Symbol is "8" or "9";
        }
        private sealed class Voice { public int Id, SharedStart = -1; public string Header = "", WidthTag = ""; public List<Note> Notes = new(); public List<Verse> Lyrics = new(); public Note Anchor; public bool Hidden; public Voice Copy() => (Voice)MemberwiseClone(); }
        private sealed class PageBreak { }
        private sealed class FreeText { public string Text; public float Offset; }
        private sealed class TemporarySegment { public Voice Voice; public Note Anchor; public bool Below, Accompaniment; public char Bracket; public int Height; }
        private sealed class SystemRow { public List<Voice> Voices = new(); public List<TemporarySegment> Segments = new(); public Note VoiceStart; public bool IsChorus; public HashSet<Note> AdaptiveSoftEnds = new(); }
        private sealed class Section
        {
            public Section Copy() => (Section)MemberwiseClone();
            // Runtime layout policy only; never written back to the authored notation or snapshot.
            public bool StandardLyricPunctuation;
            public bool SafeRepeatLabels;
            public bool SafeAnnotationLayout;
            public bool CompactAnnotationSpace;
            public bool TightAdaptiveLayout;
            public bool SafeHorizontalInk;
            public string Key = "", Beat = "", Tempo = ""; public int Beats = 4, BeatType = 4;
            public List<(string Tag, string Text)> Header = new(), Footer = new();
            public Dictionary<string, float> TextOffsets = new(StringComparer.Ordinal);
            public Dictionary<int, int?> Octaves = new();
            public List<object> Blocks = new(); public bool HideChords, HidePunctuation;
            public HashSet<string> ExplicitMargins = new();
            public StructuredScoreRenderSnapshot RenderConfig;
            public float UniformColumnWidth;
            public SKTypeface AnnotationFace, NoteFace;
            public float AllScale = 1, QuSpace = 30, LeftMargin = Left, RightMargin = Left, TopMargin = 30, BottomMargin = 30;
            public Dictionary<string, float> FontRatios = new(StringComparer.OrdinalIgnoreCase);
            public float Ratio(string tag, float defaultRatio = 1) => AllScale * (FontRatios.TryGetValue(tag, out float ratio) ? ratio / defaultRatio : 1);
        }
        private sealed record Arc(Note Start, Note End, int Depth, int Tuplet);
        private sealed record Ending(Note Start, Note End, string Label, bool Closed, int Height);
        private sealed class Score { public List<Section> Sections = new(); public List<Arc> Arcs = new(); public List<Ending> Endings = new(); public List<string> Diagnostics = new(); public List<LongPageRouteVisit> RouteVisits = new(); }
        private sealed class Line { public Voice Voice; public Section Section; public List<Note> Notes; public float Baseline, Bottom, ExtraBelow, LabelRight, ArcClearance, EndingLabelClearance, NoteScale = 1; public int From, To; public TemporarySegment Segment; public bool IsChorus; }
        private sealed class PositionedText
        {
            public string Tag, Text, SourceTag, SourceText; public float Y, XOffset, FontSize;
            public float? X; public int Alignment; public bool UseTitleFont;
            public Section Signature, Owner;
        }
        private sealed class Layout { public List<Line> Lines = new(); public List<PositionedText> Texts = new(); public List<(float Top, float Bottom)> Bands = new(); public List<int> PageBreaks = new(); public List<int> ChorusBands = new(); public List<(float Left, float Right)> BandInkBounds = new(); public int Height; public float NoteColumnWidth; public float? BodyCenter, BodyLeft, BodyRight; }
        private static ScoreIntegrationException Error(int line, string reason) => new($"结构化歌谱第 {line} 行：{reason}；原始谱文保留，未忽略音乐内容。");
        // 只保留最近使用的解析模板，不把整本谱或Skia资源常驻；模板从不参与排版和逐节裁选。
        // 所有显示/编辑工作副本都深复制可变节点，并维持弧线/反复框/临时声部的音符身份关系。
        private sealed class Analysis
        {
            public string Source;
            public Score Template;
            public int[] VerseNumbers;
            public bool CanCombine;
        }
        private static readonly object AnalysisGate = new();
        private static Analysis latestAnalysis;
        private static Analysis GetAnalysis(string source, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (AnalysisGate)
            {
                ct.ThrowIfCancellationRequested();
                if (latestAnalysis != null && string.Equals(latestAnalysis.Source, source, StringComparison.Ordinal)) return latestAnalysis;
                var score = ParseCore(source, ct, 0);
                ct.ThrowIfCancellationRequested();
                return latestAnalysis = new Analysis { Source = source, Template = score, VerseNumbers = VerseNumbers(score), CanCombine = CanCombineScore(score) };
            }
        }
        internal static bool HasEndings(string source) => GetAnalysis(source, CancellationToken.None).Template.Endings.Count > 0;
        internal static bool HasArcs(string source) => GetAnalysis(source, CancellationToken.None).Template.Arcs.Count > 0;
        internal static bool HasTrailingLyricPunctuation(string source) => GetAnalysis(source, CancellationToken.None).Template.Sections
            .SelectMany(s=>s.Blocks.OfType<SystemRow>()).SelectMany(r=>r.Voices.Concat(r.Segments.Select(s=>s.Voice)))
            .SelectMany(v=>v.Lyrics).SelectMany(v=>v.Cells).SelectMany(c=>c.Lines)
            .Any(text=>LyricCore(text).Length>0&&LyricCore(text).Length<text.Length);
        internal static bool HasLowDots(string source) => GetAnalysis(source, CancellationToken.None).Template.Sections
            .SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices.Concat(s.Segments.Select(t => t.Voice)))
            .Any(v => !v.Hidden && v.Notes.Any(n => !n.Invisible && n.Octave < 0));
        private static Score CopyScore(Score template, CancellationToken ct)
        {
            var notes = new Dictionary<Note, Note>();
            Note CopyNote(Note source)
            {
                if (source == null) return null;
                if (notes.TryGetValue(source, out var existing)) return existing;
                ct.ThrowIfCancellationRequested();
                var result = source.Copy(); notes.Add(source, result);
                result.Marks = new(source.Marks); result.JumpCommands = new(source.JumpCommands); result.Grace = source.Grace.Select(CopyNote).ToList();
                return result;
            }
            Voice CopyVoice(Voice source)
            {
                var result = source.Copy(); result.Anchor = CopyNote(source.Anchor); result.Notes = source.Notes.Select(CopyNote).ToList();
                result.Lyrics = source.Lyrics.Select(v => { var copy = v.Copy(); copy.Cells = v.Cells.Select(c => c.Copy()).ToList(); return copy; }).ToList();
                return result;
            }
            var score = new Score { Diagnostics = new(template.Diagnostics) };
            foreach (var section in template.Sections)
            {
                ct.ThrowIfCancellationRequested();
                var copy = section.Copy();
                copy.Header = new(section.Header); copy.Footer = new(section.Footer);
                copy.TextOffsets = new(section.TextOffsets, section.TextOffsets.Comparer); copy.ExplicitMargins = new(section.ExplicitMargins);
                copy.FontRatios = new(section.FontRatios, section.FontRatios.Comparer); copy.Octaves = new(section.Octaves);
                copy.Blocks = section.Blocks.Select(block => block is SystemRow row ? (object)new SystemRow
                {
                    VoiceStart = CopyNote(row.VoiceStart), Voices = row.Voices.Select(CopyVoice).ToList(),
                    Segments = row.Segments.Select(s => new TemporarySegment { Voice = CopyVoice(s.Voice), Anchor = CopyNote(s.Anchor),
                        Below = s.Below, Accompaniment = s.Accompaniment, Bracket = s.Bracket, Height = s.Height }).ToList()
                } : block is FreeText text ? new FreeText { Text = text.Text, Offset = text.Offset } : new PageBreak()).ToList();
                score.Sections.Add(copy);
            }
            score.Arcs = template.Arcs.Select(a => new Arc(CopyNote(a.Start), CopyNote(a.End), a.Depth, a.Tuplet)).ToList();
            score.Endings = template.Endings.Select(e => new Ending(CopyNote(e.Start), CopyNote(e.End), e.Label, e.Closed, e.Height)).ToList();
            return score;
        }
        public static bool CanRender(string source, out string reason)
        {
            try { GetAnalysis(source, CancellationToken.None); reason = null; return true; }
            catch (ScoreIntegrationException ex) { reason = ex.Message; return false; }
            catch (OverflowException) { reason = "谱文时值超出安全范围。"; return false; }
        }
        public static IReadOnlyList<string> GetDiagnostics(string source, CancellationToken ct) => GetAnalysis(source, ct).Template.Diagnostics.ToArray();
        private static Score Parse(string source, CancellationToken ct)
            => CopyScore(GetAnalysis(source, ct).Template, ct);
        private static Score ParseCore(string source, CancellationToken ct, int depth)
        {
            if (depth > 2) throw Error(1, "临时声部嵌套过多");
            if (string.IsNullOrWhiteSpace(source) || Encoding.UTF8.GetByteCount(source) > ScoreNotationRenderer.MaxSourceBytes) throw Error(1, "谱文为空或过大");
            var score = new Score(); var section = new Section(); score.Sections.Add(section);
            SystemRow system = null; Voice voice = null; int total = 0;
            var slurs = new Dictionary<int, Stack<(Note Note, int Depth, int Tuplet)>>();
            var endings = new Dictionary<int, (Note Note, string Label, int Height)>();
            void FinishSection(int line)
            {
                if (slurs.Values.Any(s => s.Any(a => a.Tuplet > 0))) throw Error(line, "多连音没有闭合，无法确定时值");
                if (slurs.Values.Any(s => s.Count != 0)) score.Diagnostics.Add($"第{line}行前有未闭合圆滑线：保留全部音符，仅绘制已有明确起止的连线，未补造终点。");
                foreach (var end in endings.Values)
                { var last = section.Blocks.OfType<SystemRow>().SelectMany(r => r.Voices).Where(v => v.Id == end.Note.Voice).SelectMany(v => v.Notes).LastOrDefault(); score.Endings.Add(new(end.Note, last, end.Label, false, end.Height)); }
                slurs.Clear(); endings.Clear();
            }
            var rawLines = source.Replace("\r", "").Split('\n');
            for (int index = 0; index < rawLines.Length; index++)
            {
                ct.ThrowIfCancellationRequested(); int line = index + 1; string value = rawLines[index].Trim();
                if (value.Length == 0 || value.StartsWith('#') || value.StartsWith("//")) continue;
                if (value.StartsWith('*'))
                {
                    // 上游标记放在下一条Q前才生效；放在C行之间不能拆开其所属旋律。
                    int next = index + 1; while (next < rawLines.Length && (string.IsNullOrWhiteSpace(rawLines[next]) || rawLines[next].TrimStart().StartsWith('#'))) next++;
                    if (next < rawLines.Length && Regex.IsMatch(rawLines[next].TrimStart(), @"^Q\d*(?:<[^>]*>)?[!+\-]*[:：]"))
                    { section.Blocks.Add(new PageBreak()); system = null; voice = null; }
                    continue;
                }
                if (value.StartsWith('-') || value.StartsWith('－') || value.StartsWith('—'))
                { FinishSection(line); section = new Section { Octaves = new Dictionary<int, int?>(section.Octaves) }; score.Sections.Add(section); system = null; voice = null; continue; }
                var signature = Regex.Match(value, @"^([16])=([#♯b♭]?[A-Ga-g][#♯b♭]?)(?:\s*(\d{1,2})/(\d{1,2}))?(.*)$");
                if (signature.Success)
                {
                    if (section.Key.Length != 0)
                    { score.Diagnostics.Add($"第{line}行重复调号 {value}：与诗歌本一致使用本曲段首个调号 {section.Key} {section.Beat}，原码保留。"); continue; }
                    section.Key = signature.Groups[1].Value + "=" + signature.Groups[2].Value.Replace("♭", "b").Replace("♯", "#");
                    if (signature.Groups[3].Success) { section.Beats = int.Parse(signature.Groups[3].Value); section.BeatType = int.Parse(signature.Groups[4].Value); ValidateBeat(section.Beats, section.BeatType, line); section.Beat = section.Beats + "/" + section.BeatType; }
                    section.Tempo = signature.Groups[5].Value.Trim(); continue;
                }
                int colon = value.IndexOfAny(new[] { ':', '：' });
                if (colon < 0)
                {
                    if (Regex.IsMatch(value, @"^[QC](?:\d|\s|<|$)")) throw Error(line, "音乐或歌词行缺少冒号");
                    score.Diagnostics.Add($"第{line}行谱外文字未进入谱面（诗歌本也不渲染）：{value}"); continue;
                }
                string tag = value[..colon].Trim(), content = value[(colon + 1)..].Trim();
                if (Regex.IsMatch(tag, @"^(T|Z|XL|XR|TL|TR)(?:<[^>]*>)?$"))
                { if (content.Length > 180) throw Error(line, "标题或说明过长"); var shift = Regex.Match(tag, @"<(-?\d+(?:\.\d+)?)>"); string baseTag = tag.Split('<')[0]; if (shift.Success) section.TextOffsets[baseTag + "|" + content] = float.Parse(shift.Groups[1].Value, CultureInfo.InvariantCulture); section.Header.Add((baseTag, content)); continue; }
                if (Regex.IsMatch(tag, @"^(BL|BC|BR)(?:<[^>]*>)?$")) { var shift = Regex.Match(tag, @"<(-?\d+(?:\.\d+)?)>"); if (shift.Success) section.TextOffsets[tag[..2] + "|" + content] = float.Parse(shift.Groups[1].Value, CultureInfo.InvariantCulture); section.Footer.Add((tag[..2], content)); continue; }
                if (Regex.IsMatch(tag, @"^J(?:16|[1248])?\.*$")) { section.Tempo = "速度 " + content; continue; }
                if (Regex.IsMatch(tag, @"^O\d*$")) { bool auto = content.Equals("auto", StringComparison.OrdinalIgnoreCase); if (!auto && !int.TryParse(content, out _)) throw Error(line, "无效音区定义"); int voiceId = tag.Length == 1 ? 0 : int.Parse(tag[1..]); if (auto && voiceId != 0) throw Error(line, "声部音区必须为整数"); section.Octaves.TryAdd(voiceId, auto ? null : int.Parse(content)); continue; }
                if (tag is "FontSize" or "Margin" or "Space")
                {
                    if (content.Length > 500) throw Error(line, "排版设置过长");
                    foreach (string setting in content.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var item = Regex.Match(setting, tag == "FontSize" ? @"^([A-Za-z][A-Za-z0-9]*)\s*=\s*(\d+(?:\.\d+)?)%$" : @"^([A-Za-z]+)\s*=\s*(-?\d+(?:\.\d+)?)$", RegexOptions.CultureInvariant);
                        if (!item.Success || !float.TryParse(item.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float amount) || !float.IsFinite(amount)) throw Error(line, "无效排版设置 " + setting);
                        string key = item.Groups[1].Value.ToLowerInvariant();
                        if (tag == "FontSize")
                        {
                            if (!new[] { "all", "t", "t2", "x", "z", "c", "q", "w", "hx", "zs", "pd", "tl", "tr", "bl", "bc", "br" }.Contains(key)) throw Error(line, "未知字号项 " + key);
                            float ratio = amount / 100; if (ratio <= 0 || ratio > 10) throw Error(line, "字号比例超出范围");
                            if (key == "all") section.AllScale *= ratio; else section.FontRatios[key] = ratio;
                        }
                        else if (tag == "Space") { if (key != "qu") throw Error(line, "未知间距项 " + key); section.QuSpace = amount; }
                        else
                        {
                            if (amount < 0 || amount > 1000) throw Error(line, "边距超出范围");
                            section.ExplicitMargins.Add(key);
                            switch (key) { case "left": section.LeftMargin = amount * 1.8f; break; case "right": section.RightMargin = amount * 1.8f; break; case "top": section.TopMargin = amount; break; case "bottom": section.BottomMargin = amount; break; default: throw Error(line, "未知边距项 " + key); }
                        }
                    }
                    if (section.LeftMargin + section.RightMargin > Width - 100 || section.AllScale > 10 || section.FontRatios.Values.Any(r => r * section.AllScale > 10) || Math.Abs(section.QuSpace) > 500) throw Error(line, "排版设置超出可显示范围");
                    continue;
                }
                if (tag == "Off")
                { foreach (var off in content.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) { if (off == "hx") section.HideChords = true; else if (off == "bd") section.HidePunctuation = true; else throw Error(line, "未知隐藏项 " + off); } continue; }
                if (Regex.IsMatch(tag, @"^W(?:<[^>]*>)?$"))
                {
                    float shift = 0; if (tag.Contains('<') && !float.TryParse(tag[(tag.IndexOf('<') + 1)..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out shift)) throw Error(line, "无效文字行偏移");
                    section.Blocks.Add(new FreeText { Text = content.Replace('/', ' ').Replace('@', ' '), Offset = shift }); system = null; voice = null; continue;
                }
                var q = Regex.Match(tag, @"^Q(\d*)(?:<([^>]*)>)?([!+\-]*)$");
                if (q.Success)
                {
                    int id = q.Groups[1].Value.Length == 0 ? 1 : int.Parse(q.Groups[1].Value); if (id < 1 || id > 16) throw Error(line, "声部编号超出范围");
                    if (id > 1 && system == null) throw Error(line, "附加声部没有对应的 Q1 主声部");
                    if (system == null || q.Groups[1].Value.Length == 0 || id == 1 || system.Voices.Any(v => v.Id == id)) { system = new SystemRow(); section.Blocks.Add(system); }
                    voice = new Voice { Id = id, Header = q.Groups[2].Value, WidthTag = q.Groups[3].Value, Hidden = q.Groups[3].Value.Contains('+') }; system.Voices.Add(voice);
                    if (!slurs.TryGetValue(id, out var stack)) slurs[id] = stack = new();
                    int offset = 0, lyricIndex = 0; bool accompaniment = false, middleStart = false;
                    var pendingSegments = new List<TemporarySegment>();
                    while (offset < content.Length)
                    {
                        while (offset < content.Length && char.IsWhiteSpace(content[offset])) offset++;
                        if (offset == content.Length) break;
                        // 网站全局 qPattern 会跳过旧谱多写的行前 Q:、冒号、单引号。
                        // 仅兼容实测残留，不全局跳过未知音符，以免掩盖损坏的音乐内容。
                        if (voice.Notes.Count == 0)
                        {
                            var residue = Regex.Match(content[offset..], @"^(?:Q[:：]|[:：']+)\s*");
                            if (residue.Success)
                            { score.Diagnostics.Add($"第{line}行多写的行前标记 {residue.Value.Trim()}：按诗歌本提取后续音符，原码保留。"); offset += residue.Length; continue; }
                        }
                        if (content[offset] == '{')
                        {
                            var head = Regex.Match(content[offset..], @"^\{(bz\.?|dsb[<>.]?)(\+\d+:|\+*)");
                            if (!head.Success) { middleStart = true; offset++; continue; }
                            int close = content.IndexOf('}', offset + head.Length); if (close < 0) throw Error(line, "临时声部未闭合");
                            string fragment = content.Substring(offset + head.Length, close - offset - head.Length).Trim();
                            Score inner;
                            try { inner = ParseCore("Q:" + fragment, ct, depth + 1); } catch (ScoreIntegrationException ex) { throw Error(line, "临时声部：" + ex.Message); }
                            var voices = inner.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices).ToList();
                            if (voices.Count != 1) throw Error(line, "临时声部不能包含独立曲段");
                            var tempVoice = voices[0]; int temporaryId = 1000 + system.Segments.Count + id * 100;
                            foreach (var n in tempVoice.Notes) n.Voice = temporaryId;
                            tempVoice.Id = temporaryId;
                            string kind = head.Groups[1].Value, spacing = head.Groups[2].Value;
                            var segment = new TemporarySegment { Voice = tempVoice, Below = kind == "bz.", Accompaniment = kind.StartsWith("bz"), Bracket = kind.EndsWith('<') ? '<' : kind.EndsWith('>') ? '>' : kind == "dsb" ? '=' : '\0', Height = spacing.EndsWith(':') ? int.Parse(spacing[1..^1]) : spacing.Length };
                            pendingSegments.Add(segment); system.Segments.Add(segment); score.Arcs.AddRange(inner.Arcs); score.Endings.AddRange(inner.Endings);
                            offset = close + 1; continue;
                        }
                        // 全局qPattern跳过行首孤立的强断线符；此处没有前音符可供连接。
                        if (voice.Notes.Count == 0 && content[offset] == '^')
                        { score.Diagnostics.Add($"第{line}行行首孤立强断线符：按诗歌本保留后续音符，原码保留。"); offset++; continue; }
                        // 实测旧谱把第二个hx写在引号外。网站只读取第一个有效注释；
                        // 不补造第二个和弦，不改原文，也不放宽对未知音乐语法的检查。
                        var brokenChord = Regex.Match(content[offset..], "^(?<before>[^\\\"\\r\\n]*\\\"hx:[^\\\"\\r\\n]*\\\")hx:[^\\\"\\r\\n]*\\\"\\\"");
                        if (brokenChord.Success)
                        {
                            content = content[..offset] + brokenChord.Groups["before"].Value + content[(offset + brokenChord.Length)..];
                            score.Diagnostics.Add($"第{line}行引号外重复和弦标签：按诗歌本仅使用有效引号内注释，完整原码保留。");
                        }
                        var token = Token.Match(content, offset);
                        if (!token.Success || token.Index != offset || token.Length == 0) throw Error(line, "无法识别的音符附近：" + content.Substring(offset, Math.Min(24, content.Length - offset)));
                        offset += token.Length; var note = new Note { Symbol = token.Groups["note"].Value, Voice = id };
                        string tail = token.Groups["tail"].Value.Trim().Replace('．', '.');
                        ParseTail(note, ref tail, line);
                        if (Regex.IsMatch(token.Groups["tail"].Value, "\"bz:\"")) accompaniment = true;
                        if (Regex.IsMatch(token.Groups["tail"].Value, "\"bz:!\"")) accompaniment = false;
                        note.Accompaniment = accompaniment;
                        foreach (var pending in pendingSegments) pending.Anchor = note;
                        pendingSegments.Clear();
                        if (middleStart) { system.VoiceStart = note; middleStart = false; }
                        if (id > 1 && voice.Anchor == null && system.VoiceStart != null) voice.Anchor = system.VoiceStart;
                        if (tail.Contains('@') || note.Symbol is "1" or "2" or "3" or "4" or "5" or "6" or "7" or "8" or "X") note.LyricIndex = lyricIndex++;
                        foreach (char close in tail.Where(c => c == ')'))
                            if (stack.Count > 0) { var start = stack.Pop(); score.Arcs.Add(new(start.Note, note, start.Depth, start.Tuplet)); }
                        foreach (Match open in Regex.Matches(token.Groups["open"].Value, @"\(y(\d*):|\(y|\("))
                        { if (stack.Count >= 6) throw Error(line, "连音嵌套过多"); int tuplet = open.Value.Contains('y') ? (open.Groups[1].Value.Length > 0 ? int.Parse(open.Groups[1].Value) : 1) : 0; stack.Push((note, stack.Count, tuplet)); }
                        if (note.Bar)
                        {
                            if (tail.Contains(']') && endings.Remove(id, out var end)) score.Endings.Add(new(end.Note, note, end.Label, !tail.Contains("]/"), end.Height));
                            var bracket = Regex.Match(tail, @"\[(\+*)(?:«([^»]*)»)?");
                            if (bracket.Success)
                            { if (endings.Remove(id, out var previous)) score.Endings.Add(new(previous.Note, note, previous.Label, false, previous.Height)); endings[id] = (note, bracket.Groups[2].Value, bracket.Groups[1].Length); }
                        }
                        note.PlayStart = tail.Contains('*');
                        tail = Regex.Replace(tail, @"[\[\]]/?|«[^»]*»", "").Replace("+", "").Replace(")", "").Replace("*", "");
                        var legacyResidue = Regex.Matches(tail, "[ay·…]+|s(?=d)|(?<=#)w");
                        if (legacyResidue.Count > 0)
                        { score.Diagnostics.Add($"第{line}行音符 {note.Symbol} 的旧谱残留 {string.Join("、", legacyResidue.Select(m => m.Value))}：网站没有赋予音乐语义，保持已识别音区、减时线和附点，原码保留。"); tail = Regex.Replace(tail, "[ay·…]+|s(?=d)|(?<=#)w", ""); }
                        if (tail.Any(c => !char.IsWhiteSpace(c) && !"dg./^~#b♯♭♮@<>!𝄪𝄫".Contains(c))) throw Error(line, "未知音符修饰 " + tail.Trim());
                        note.Octave = tail.Count(c => c == 'g') - tail.Count(c => c == 'd'); note.Dots = tail.Count(c => c == '.'); note.Beams = tail.Count(c => c == '/');
                        note.BeamTag = tail.Contains('~') ? '~' : tail.Contains('^') ? '^' : '\0'; note.Hairpin = tail.Contains('<') ? '<' : tail.Contains('>') ? '>' : '\0'; note.StopHairpin |= tail.Contains('!');
                        if (note.Accidental.Length == 0) note.Accidental = Regex.Match(tail, @"[#b♯♭♮]|𝄪|𝄫").Value.Replace("#", "♯").Replace("b", "♭");
                        if (tail.Contains('g') && tail.Contains('d') || Regex.Matches(tail, @"[#b♯♭♮]|𝄪|𝄫").Count > 1) throw Error(line, "互相矛盾的音区或变音记号");
                        if (Math.Abs(note.Octave) > 6 || note.Dots > 3 || note.Beams > 5 || note.Accidental.Length > 2) throw Error(line, "音符修饰超出范围");
                        if (note.Bar && (note.Beams > 0 || note.Octave != 0 || note.Dots != 0)) throw Error(line, "小节线不应带音符时值");
                        note.Duration = note.Bar || note.Invisible ? Time.Zero : Time.Make((1L << (note.Dots + 1)) - 1, 1L << (note.Dots + note.Beams));
                        voice.Notes.Add(note); if (++total > 6000) throw Error(line, "音符总数过多");
                    }
                    if (pendingSegments.Count > 0) throw Error(line, "临时声部后缺少主旋律锚点");
                    if (voice.Notes.Count == 0) throw Error(line, "空声部"); continue;
                }
                if (Regex.IsMatch(tag, @"^C\d*(?:-\d+)?$"))
                {
                    if (voice == null || voice.Lyrics.Count >= 16) throw Error(line, "歌词没有对应声部或过多");
                    var verse = ParseLyrics(content, line, section.HidePunctuation);
                    var range = Regex.Match(tag, @"^C(\d+)(?:-(\d+))?$");
                    if (range.Success)
                    {
                        verse.No = int.Parse(range.Groups[1].Value); verse.ToNo = range.Groups[2].Success ? int.Parse(range.Groups[2].Value) : verse.No;
                        if (verse.No < 1 || verse.ToNo < verse.No || verse.ToNo - verse.No > 128) throw Error(line, "歌词节号范围无效");
                        if (verse.Label.Length == 0) verse.Label = verse.No + ".";
                    }
                    int available = voice.Notes.Count(n => n.LyricIndex >= 0);
                    if (verse.Cells.Count > available)
                    {
                        // 网站按音符 indexInLine 对位，超出部分没有锚点，不画也不补造音符。
                        // Cells 完整保留；编辑器提示具体尾词，避免把“能渲染”误报成“谱文无误”。
                        string unmatched = string.Concat(verse.Cells.Skip(available).Select(c => c.Head + c.Text));
                        score.Diagnostics.Add($"第{line}行歌词 {verse.Cells.Count} 个音节，对应 {available} 个音符；尾部「{unmatched}」没有音符锚点，按诗歌本不绘制，完整原码及歌词单元保留供编辑。");
                    }
                    var chorus = voice.Notes.FirstOrDefault(n => n.Comment.Contains("副歌") && n.LyricIndex >= 0);
                    if (chorus != null && voice.Notes.IndexOf(chorus) > 0) voice.SharedStart = chorus.LyricIndex;
                    voice.Lyrics.Add(verse); continue;
                }
                if (Regex.IsMatch(tag, @"^[QC](?:\d|<|$)")) throw Error(line, "未知音乐行类型 " + tag);
                score.Diagnostics.Add($"第{line}行谱外标签 {tag} 未进入谱面（诗歌本也不渲染），原码保留。");
            }
            FinishSection(rawLines.Length);
            if (!score.Sections.Any(s => s.Blocks.OfType<SystemRow>().Any())) throw Error(1, "没有音符");
            foreach (var arc in score.Arcs.Where(a => a.Tuplet > 0))
            {
                var all = score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices.Concat(s.Segments.Select(t => t.Voice))).Where(v => v.Id == arc.Start.Voice).SelectMany(v => v.Notes).ToList();
                int start = all.IndexOf(arc.Start), end = all.IndexOf(arc.End); var notes = all.Skip(start).Take(end - start + 1).Where(n => !n.Bar && !n.Invisible).ToList();
                int count = arc.Tuplet == 1 ? notes.Count(n => n.Symbol != "-") : arc.Tuplet;
                int numerator = count switch { 2 => 3, 3 => 2, 4 => 3, >= 5 and <= 7 => 4, >= 9 and <= 15 => 8, _ => 0 };
                if (numerator == 0) throw Error(1, "未知连音时值组 " + count);
                foreach (var note in notes) note.Duration *= Time.Make(numerator, count);
            }
            foreach (var part in score.Sections)
                foreach (var group in part.Blocks.OfType<SystemRow>().SelectMany(r => r.Voices).GroupBy(v => v.Id))
                {
                    int beats = part.Beats, type = part.BeatType;
                    foreach (var n in group.SelectMany(v => v.Notes))
                    { if (n.Beat.Length > 0) { var b = n.Beat.Split('/'); beats = int.Parse(b[0]); type = int.Parse(b[1]); } n.BeatCount = beats; n.BeatUnit = type; }
                }
            return score;
        }
        private static void ValidateBeat(int beats, int type, int line)
        { if (beats < 1 || beats > 32 || !new[] { 1, 2, 4, 8, 16, 32 }.Contains(type)) throw Error(line, "无效拍号"); }
        private static void ParseTail(Note n, ref string tail, int line)
        {
            if (n.Bar && tail.StartsWith('/')) { n.NoSplit = true; tail = tail[1..]; }
            if (n.Symbol == "|/") n.NoSplit = true;
            string remaining = tail;
            foreach (Match m in Regex.Matches(tail, "\"([^\"]*)\""))
            {
                string annotation = m.Groups[1].Value;
                if (n.Bar && remaining.IndexOf(m.Value, StringComparison.Ordinal) > 0 && remaining[..remaining.IndexOf(m.Value, StringComparison.Ordinal)].Contains('['))
                { remaining = remaining.Replace(m.Value, "«" + annotation + "»"); continue; }
                remaining = remaining.Replace(m.Value, "");
                var a = Regex.Match(annotation, @"^([a-zA-Z/]*)(\+*|\+\d+):(.*)$");
                if (!a.Success) { n.Comment = annotation; continue; }
                string tag = a.Groups[1].Value, text = a.Groups[3].Value;
                string plus = a.Groups[2].Value; int height = plus.Length > 1 && char.IsDigit(plus[1]) ? int.Parse(plus[1..]) : plus.Length;
                n.Height = Math.Max(n.Height, Math.Min(24, height));
                if (tag != "hx") n.HeightWithoutChords = Math.Max(n.HeightWithoutChords, Math.Min(24, height));
                switch (tag)
                {
                    case "hx": n.Chord = NormalizeChord(text); break;
                    case "d": n.Key = (text == text.ToLowerInvariant() ? "6=" : "1=") + text; break;
                    case "p": case "p/":
                        var beat = Regex.Match(text, @"^(\d{1,2})/(\d{1,2})$"); if (!beat.Success) throw Error(line, "无效变拍号"); ValidateBeat(int.Parse(beat.Groups[1].Value), int.Parse(beat.Groups[2].Value), line); n.Beat = text; n.HideBeat = tag == "p/"; break;
                    case "yy": case "hyy":
                        if (text.Length > 100) throw Error(line, "倚音过长"); n.GraceAfter = tag == "hyy"; n.Grace = ParseGrace(text, line); break;
                    case "ld": case "sd": n.Dynamics = text.TrimEnd('!'); n.StopHairpin |= text.Contains('!'); if (text.Contains('<')) n.Hairpin = '<'; else if (text.Contains('>')) n.Hairpin = '>'; break;
                    case "ff": case "ffs": n.Repeat = text; n.JumpCommands.AddRange(text.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)); break;
                    case "ffcs":
                        if (!n.Bar || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int repeatTimes) || repeatTimes < 0 || repeatTimes > 24)
                            throw Error(line, "反复次数必须是0到24的整数并附着在小节线上");
                        n.RepeatTimes = repeatTimes; break;
                    case "yc": n.Marks.Add("yc"); break;
                    case "bz": n.Accompaniment = text != "!"; break;
                    case "": n.Comment = text; break;
                    default: throw Error(line, "未实现的音乐注释 " + tag);
                }
            }
            // 必须按已知标记最长匹配，不能把&zyg的g吞入mark；+只有sby+/xby+/cy+属于名字。
            var suffix = new StringBuilder();
            for (int i = 0; i < remaining.Length;)
            {
                if (remaining[i] != '&') { suffix.Append(remaining[i++]); continue; }
                int at = ++i;
                if (i < remaining.Length && remaining[i] == '+')
                { while (i < remaining.Length && remaining[i] == '+') i++; int height = Math.Min(24, i - at); n.Height += height; n.HeightWithoutChords += height; continue; }
                string mark = MarkNames.FirstOrDefault(m => remaining.AsSpan(i).StartsWith(m, StringComparison.Ordinal));
                if (mark == null) throw Error(line, "未知音乐符号 " + remaining[(at - 1)..]);
                n.Marks.Add(mark); i += mark.Length;
                while (i < remaining.Length && remaining[i] == '+') { n.Height = Math.Min(24, n.Height + 1); n.HeightWithoutChords = Math.Min(24, n.HeightWithoutChords + 1); i++; }
            }
            tail = suffix.ToString();
        }
        private static List<Note> ParseGrace(string text, int line)
        {
            var notes = new List<Note>(); int offset = 0;
            while (offset < text.Length)
            {
                var m = Regex.Match(text[offset..], @"^\s*([0-7])([dg./#b♯♭♮]*)\s*"); if (!m.Success) throw Error(line, "无法识别的倚音");
                string tail = m.Groups[2].Value; notes.Add(new Note { Symbol = m.Groups[1].Value, Octave = tail.Count(c => c == 'g') - tail.Count(c => c == 'd'), Beams = tail.Count(c => c == '/'), Dots = tail.Count(c => c == '.'), Accidental = string.Concat(tail.Where(c => "#b♯♭♮".Contains(c))).Replace("b", "♭").Replace("#", "♯") }); offset += m.Length;
            }
            if (notes.Count == 0) throw Error(line, "空倚音"); return notes;
        }
        private static Verse ParseLyrics(string text, int line, bool noPunctuation)
        {
            var verse = new Verse(); string head = ""; float headGap = 0; bool underline = false; float smallScale = 1; bool hy = false;
            for (int i = 0; i < text.Length;)
            {
                char ch = text[i]; if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (ch == '<')
                { int end = text.IndexOf('>', i + 1); if (end < 0) throw Error(line, "歌词标签未闭合"); string h = text[(i + 1)..end]; var gap = Regex.Match(h, @"%(-?\d+(?:\.\d+)?)$"); float spacing = gap.Success ? float.Parse(gap.Groups[1].Value, CultureInfo.InvariantCulture) / 100 : 0; if (gap.Success) h = h[..gap.Index]; if (verse.Cells.Count == 0) { verse.Label += h; verse.LabelGap = spacing; } else { head += h; headGap = spacing; } i = end + 1; continue; }
                if (ch == '[')
                {
                    int end = text.IndexOf(']', i + 1); if (end < 0) throw Error(line, "歌词设置未闭合");
                    foreach (string tag in text[(i + 1)..end].Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (tag == "ul") underline = true; else if (tag == "ul!") underline = false;
                        else if (tag == "hy") hy = true; else if (tag == "hy!") hy = false;
                        else if (tag == "small") smallScale = .8f; else if (tag == "small!") smallScale = 1;
                        else if (tag.StartsWith("small:") && float.TryParse(tag[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out float size)) smallScale = Math.Clamp(size, .2f, 1.5f);
                        else if (tag.Length > 0 && tag.All(c => c == '/') && verse.Cells.Count > 0) verse.Cells[^1].HoldCells += tag.Length;
                        else throw Error(line, "未知歌词设置 " + tag);
                    }
                    i = end + 1; continue;
                }
                string cell; bool grouped = false;
                if (ch == '{') { grouped = true; int end = text.IndexOf('}', i + 1); if (end < 0) throw Error(line, "歌词分组未闭合"); cell = text[(i + 1)..end]; if (cell.Contains('{')) throw Error(line, "歌词分组嵌套"); i = end + 1; }
                else if (char.IsAsciiLetterOrDigit(ch)) { int start = i; while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '\'')) i++; cell = text[start..i]; }
                else if (ch == '-' && text.Any(char.IsAsciiLetter)) { cell = "-"; i++; }
                else if (ch is '/' or '@' or '|' || ch >= '\u3400' && ch <= '\u9fff' || ch >= '\uf900' && ch <= '\ufaff') { cell = ch.ToString(); i++; }
                else if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { cell = text.Substring(i, 2); i += 2; }
                else if (char.IsPunctuation(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.OtherNumber)
                { if (!noPunctuation) { if (verse.Cells.Count == 0 || "“‘《（【([".Contains(ch)) head += ch; else verse.Cells[^1].Text += ch; } i++; continue; }
                else throw Error(line, "未知歌词字符 " + ch);
                if (cell.Length > 500) throw Error(line, "歌词分组过长"); verse.Cells.Add(new Cell { Text = cell, Head = head, HeadGap = headGap, Underline = underline, Scale = smallScale * (hy ? .8f : 1), Grouped = grouped, LeftAligned = grouped && cell.Split('|').Any(s => s.Length > (s.Any(char.IsAsciiLetter) ? 4 : 2)) }); head = ""; headGap = 0;
            }
            if (head.Length > 0 && verse.Cells.Count > 0) verse.Cells[^1].Text += head;
            return verse;
        }

        internal sealed class RecordedScore : IDisposable
        {
            internal readonly record struct VerseLabel(int Band, string Text, float Y, float Gap, float Size, float Right);
            public SKPicture Picture;
            public List<(float Top, float Bottom)> Bands;
            public List<VerseLabel> VerseLabels = new();
            public List<int> PageBreaks = new();
            public List<(int Start, int End)> ChorusRanges = new();
            public StructuredScoreFontRole LabelFontRole;
            public string BandIdentity;
            public double AdaptiveBadness;
            public int SemanticBreaks;
            public System.Collections.Generic.IReadOnlyList<AdaptiveScoreSourcePlacement> SourceMap = Array.Empty<AdaptiveScoreSourcePlacement>();
            public float HeaderHeight;
            public float NoteColumnWidth;
            public List<(float Left, float Right)> BandInkBounds = new();
            public float? BodyCenter, BodyLeft, BodyRight;
            public int Height;
            internal List<ScoreCanvasRecording> Elements;
            internal string CanvasPrefix;
            public void Dispose() { Picture?.Dispose(); if (Elements != null) foreach (var element in Elements) element.Dispose(); }
        }
        public static bool CanCombine(string source, CancellationToken ct)
            => GetAnalysis(source, ct).CanCombine;
        private static bool CanCombineScore(Score score)
        {
            // C行必须挂在同一个Q声部下；分段的歌词、不同声部和节号本身不算同旋律多节歌词。
            foreach (var voice in score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices))
            {
                int alignedCells = voice.Notes.Count(n => n.LyricIndex >= 0);
                if (voice.SharedStart >= 0) alignedCells = Math.Min(alignedCells, voice.SharedStart);
                var lyrics = voice.Lyrics.Select(v => string.Concat(v.Cells.Take(alignedCells).Select(c => c.Text))
                    .Replace("/", "").Replace("@", "").Trim()).Where(text => text.Length > 0);
                if (lyrics.Distinct(StringComparer.Ordinal).Take(2).Count() > 1) return true;
            }
            return false;
        }

        private static int[] VerseNumbers(Score score)
        {
            var voices = score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices).ToList();
            var numbers = voices.SelectMany(v => v.Lyrics).Where(v => v.No.HasValue)
                .SelectMany(v => Enumerable.Range(v.No.Value, v.ToNo.GetValueOrDefault(v.No.Value) - v.No.Value + 1)).Distinct().OrderBy(n => n).ToArray();
            // 不带节号的多条C仍按本地旧文件逐条展示；单条C是所有节共享。
            int unnumbered = voices.Select(v => v.Lyrics.Count(l => !l.No.HasValue)).DefaultIfEmpty().Max();
            return numbers.Length > 0 ? numbers : Enumerable.Range(1, Math.Max(1, unnumbered)).ToArray();
        }
        internal static int VerseCount(string source, CancellationToken ct) => GetAnalysis(source, ct).VerseNumbers.Length;
        // 源谱系统数与画布/字号无关；只按歌词节归属选择，不能用自动换行band冒充源码行数。
        internal static int[] SourceRowCounts(string source, CancellationToken ct)
        {
            var analysis = GetAnalysis(source, ct);
            var rows = analysis.Template.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).Where(r => !r.Voices.All(v => v.Hidden)).ToArray();
            return analysis.VerseNumbers.Select(number => rows.Count(row => !(row.Segments.Count == 0 && row.Voices.Count > 0 &&
                row.Voices.All(v => v.SharedStart < 0 && v.Lyrics.Count > 0 && v.Lyrics.All(l => l.No.HasValue && !(number >= l.No && number <= l.ToNo)))))).ToArray();
        }
        internal static string ExtractLyrics(string source)
        {
            var score = GetAnalysis(source, CancellationToken.None).Template;
            var rows = score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).ToArray();
            var numbers = VerseNumbers(score); var verses = new List<string>();
            for (int index = 0; index < numbers.Length; index++)
            {
                var lines = new List<string>(); string heading = null;
                foreach (var row in rows)
                {
                    var texts = new List<string>();
                    foreach (var voice in row.Voices)
                    {
                        var selected = voice.Lyrics.Any(v => v.No.HasValue)
                            ? voice.Lyrics.Where(v => !v.No.HasValue || numbers[index] >= v.No && numbers[index] <= v.ToNo)
                            : voice.Lyrics.Count > 1 ? voice.Lyrics.Skip(Math.Min(index, voice.Lyrics.Count - 1)).Take(1) : voice.Lyrics;
                        foreach (var verse in selected)
                        {
                            // Use parsed cells, including unanchored tail words; never extract via regex that drops grouping or English.
                            var body = new StringBuilder();
                            foreach (var cell in verse.Cells)
                            {
                                string word = cell.Head + (cell.Text is "/" or "@" or "|" ? "" : cell.Text.Replace("|", " "));
                                if (word.Length > 0 && body.Length > 0 && char.IsAsciiLetterOrDigit(body[^1]) && char.IsAsciiLetterOrDigit(word[0])) body.Append(' ');
                                body.Append(word);
                            }
                            string text = body.ToString();
                            if (string.IsNullOrWhiteSpace(text)) continue;
                            if (heading == null && verse.Label.Length > 0) heading = verse.Label;
                            if (!texts.Contains(text)) texts.Add(text); // Harmony voices may share the same lyric line.
                        }
                    }
                    if (texts.Count > 0) lines.Add(string.Join("\n", texts));
                }
                if (lines.Count > 0) verses.Add((heading ?? (numbers.Length > 1 ? numbers[index] + "." : "")) + string.Join("\n", lines));
            }
            return string.Join("\n\n", verses);
        }
        public static void RenderToPng(string source, string path, CancellationToken ct)
        {
            using var score = Record(source, null, ct, false);
            if ((long)score.Height * Width > 40_000_000) throw Error(1, "谱面超出图片尺寸限制");
            using var bitmap = new SKBitmap(Width, score.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.White); canvas.DrawPicture(score.Picture);
            using var image = SKImage.FromBitmap(bitmap); using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded == null) throw Error(1, "渲染文件失败");
            using var file = new FileStream(path, FileMode.CreateNew); encoded.SaveTo(file);
        }
        internal sealed record LongPageRouteVisit(int Section, int SourceNote, int? Verse, string Symbol, int Voice = 1, string Beat = "");
        internal static IReadOnlyList<LongPageRouteVisit> TraceLongPageRoute(string source, CancellationToken ct)
            => BuildLongPageFlowScore(Parse(source, ct), ct).RouteVisits;

        // Long-page scrolling is a forward-only performance path, not a stacked lyric sheet.
        private static Score BuildLongPageFlowScore(Score source, CancellationToken ct, bool legacySingleVoice = false)
        {
            var output = new Score { Diagnostics = new(source.Diagnostics) };
            int emitted = 0;
            for (int sectionIndex = 0; sectionIndex < source.Sections.Count; sectionIndex++)
            {
                var section = source.Sections[sectionIndex];
                var rows = section.Blocks.OfType<SystemRow>().ToArray();
                if (rows.Length == 0) { output.Sections.Add(section); continue; }
                bool numbered = rows.SelectMany(r => r.Voices).Any(v => v.Lyrics.Count > 1 || v.Lyrics.Any(l => l.No.HasValue));
                bool repeats = rows.SelectMany(r => r.Voices).SelectMany(v => v.Notes).Any(n =>
                    n.Bar && n.Symbol.StartsWith(':') || n.JumpCommands.Count > 0 || n.Marks.Any(m => m is "ds" or "dc" or "fine" or "ty"));
                if (!numbered && !repeats)
                {
                    output.Sections.Add(section);
                    output.RouteVisits.AddRange(rows.SelectMany(r => r.Voices.Concat(r.Segments.Select(s => s.Voice))).SelectMany(v => v.Notes).Select((n, i) => new LongPageRouteVisit(sectionIndex, i, null, n.Symbol, n.Voice)));
                    var owned = rows.SelectMany(r => r.Voices.Concat(r.Segments.Select(s => s.Voice))).SelectMany(v => v.Notes).ToHashSet();
                    output.Arcs.AddRange(source.Arcs.Where(a => owned.Contains(a.Start) && owned.Contains(a.End)));
                    output.Endings.AddRange(source.Endings.Where(e => owned.Contains(e.Start) && (e.End == null || owned.Contains(e.End))));
                    continue;
                }
                if (rows.Any(r => r.Voices.Count != 1 || r.Segments.Count > 0 || r.Voices[0].Anchor != null))
                {
                    if (legacySingleVoice) throw Error(1, "旧长页人工方案不支持带反复的复杂声部");
                    MaterializeSharedPerformance(source, sectionIndex, output, ct);
                    continue;
                }
                var notes = rows.SelectMany(r => r.Voices[0].Notes).ToArray();
                var index = notes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
                var legs = new List<(int From, int To, int? Verse)>();
                void Add(int from, int to, int? verse) { if (from <= to) legs.Add((from, to, verse)); }
                void Plain(int from, int to)
                {
                    int cursor = from;
                    foreach (var row in rows)
                    {
                        int a = index[row.Voices[0].Notes[0]], b = index[row.Voices[0].Notes[^1]];
                        if (b < cursor || a > to) continue;
                        var verses = row.Voices[0].Lyrics.Where(v => v.No.HasValue).ToArray();
                        if (verses.Length == 0 && row.Voices[0].Lyrics.Count < 2) continue;
                        Add(cursor, Math.Min(to, a - 1), null);
                        int end = b;
                        int rowIndex = Array.IndexOf(rows, row) + 1;
                        while (rowIndex < rows.Length && (rows[rowIndex].Voices[0].Lyrics.Count > 1 || rows[rowIndex].Voices[0].Lyrics.Any(v => v.No.HasValue)))
                            end = index[rows[rowIndex++].Voices[0].Notes[^1]];
                        end = Math.Min(end, to);
                        var numbers = rows.Where(r => index[r.Voices[0].Notes[0]] >= a && index[r.Voices[0].Notes[0]] <= end)
                            .SelectMany(r => r.Voices[0].Lyrics).Where(v => v.No.HasValue)
                            .SelectMany(v => Enumerable.Range(v.No.Value, v.ToNo.GetValueOrDefault(v.No.Value) - v.No.Value + 1)).Distinct().OrderBy(n => n);
                        var selectedNumbers = numbers.ToArray();
                        if (selectedNumbers.Length == 0) selectedNumbers = Enumerable.Range(1, row.Voices[0].Lyrics.Count).ToArray();
                        foreach (int verse in selectedNumbers) Add(Math.Max(a, cursor), end, verse);
                        cursor = end + 1;
                    }
                    Add(cursor, to, null);
                }
                // Execute parsed control events before materialising forward-only score fragments.
                // Repeat usage is scoped by the active left-repeat boundary, not by visual adjacency.
                var starts = notes.Select((n, i) => (n, i)).Where(p => p.n.Bar && p.n.Symbol.EndsWith(':')).Select(p => p.i).ToArray();
                var gates = source.Endings.Where(e => index.ContainsKey(e.Start) && e.End != null && index.ContainsKey(e.End))
                    .ToDictionary(e => index[e.Start]);
                var passes = new Dictionary<int, int>();
                var usedRepeats = new Dictionary<(int Scope, int End), int>();
                var consumedJumps = new HashSet<(int Note, int Command)>();
                var path = new List<(int Index, int? Verse)>();
                int? active = null; int intro = -1, skipRepeatAt = -1, lastSegno = -1;
                bool jumped = false, codaArmed = false;
                int Scope() => active ?? intro + 1;
                int Pass(int scope) => passes.GetValueOrDefault(scope, 1);
                void Advance(int scope) { passes[scope] = Pass(scope) + 1; if (passes[scope] > 64) throw Error(1, "长页反复访问超过64次安全预算"); }
                int? VerseAt(int scope)
                {
                    int limit = starts.FirstOrDefault(i => i > scope, notes.Length);
                    var numbers = rows.Where(r => r.Voices[0].Notes.Any(n => index[n] >= scope && index[n] < limit))
                        .SelectMany(r => r.Voices[0].Lyrics).Where(v => v.No.HasValue)
                        .SelectMany(v => Enumerable.Range(v.No.Value, v.ToNo.GetValueOrDefault(v.No.Value) - v.No.Value + 1)).Distinct().OrderBy(v => v).ToArray();
                    return numbers.Length == 0 ? Pass(scope) : numbers[Math.Min(Pass(scope) - 1, numbers.Length - 1)];
                }
                string Control(Note n) => string.Join("|", n.JumpCommands.Concat(n.Marks.Where(m => m is "ds" or "dc" or "fine")))
                    .Replace(".", "").Replace(" ", "").ToLowerInvariant();
                var codas = notes.Select((n, i) => (n, i)).Where(p => p.n.Marks.Contains("ty") || Control(p.n) == "coda").Select(p => p.i).ToArray();
                if (codas.Length > 2) throw Error(1, "多于两个Coda标记无法唯一确定跳转目标");
                bool hasControl = notes.Any(n => n.JumpCommands.Count > 0 || n.Marks.Any(m => m is "ds" or "dc" or "fine" or "ty"));
                bool hasRepeat = notes.Any(n => n.Bar && n.Symbol.StartsWith(':'));
                if (!hasControl && !hasRepeat)
                { Plain(0, notes.Length - 1); }
                else
                {
                    int transitions = 0;
                    for (int pc = 0; pc < notes.Length; pc++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (++transitions > 48000 || path.Count >= 12000) throw Error(1, "长页演唱路线超过节点/跳转安全预算");
                        var note = notes[pc];
                        int scope = Scope();
                        // A skipped ending still processes its end bar, but must not trigger that bar's repeat.
                        bool suppressRepeat = skipRepeatAt == pc; skipRepeatAt = -1;
                        if (note.Bar && note.Symbol.StartsWith(':') && !suppressRepeat)
                        {
                            int count = note.RepeatTimes ?? 1;
                            int used = usedRepeats.GetValueOrDefault((scope, pc));
                            if (used < count)
                            {
                                usedRepeats[(scope, pc)] = used + 1; Advance(scope);
                                pc = scope - 1; continue;
                            }
                        }
                        if (note.Bar && note.Symbol.EndsWith(':'))
                        {
                            if (active != pc) { passes.Clear(); usedRepeats.Clear(); }
                            active = pc; scope = Scope();
                        }
                        if (note.PlayStart) intro = pc;
                        if (note.Marks.Contains("hs")) lastSegno = pc;
                        if (gates.TryGetValue(pc, out var gate))
                        {
                            var labels = Regex.Matches(gate.Label, @"[0-9]+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
                            if (labels.Length == 0) labels = new[] { gate.Label.Contains("结束") || gate.Label.Contains("结尾") ? Pass(scope) : 1 };
                            if (!labels.Contains(Pass(scope)))
                            {
                                int end = index[gate.End];
                                if (end <= pc) throw Error(1, "房子终点没有向前推进");
                                skipRepeatAt = end; pc = end - 1; continue;
                            }
                        }
                        string control = Control(note);
                        if (jumped && control.Contains("fine")) break;
                        if (codaArmed && codas.Length == 2 && pc == codas[0])
                        { pc = codas[1] - 1; codaArmed = false; continue; }
                        var commands = note.JumpCommands.Concat(note.Marks.Where(m => m is "ds" or "dc")).ToArray();
                        bool redirect = false;
                        for (int command = 0; command < commands.Length; command++)
                        {
                            string text = commands[command].Replace(".", "").Replace(" ", "").ToLowerInvariant();
                            if (!text.Contains("ds") && !text.Contains("dc")) continue;
                            if (!consumedJumps.Add((pc, command))) continue;
                            int target;
                            if (text.Contains("dc")) target = 0;
                            else
                            {
                                if (lastSegno < 0) throw Error(1, "D.S.缺少已到达的Segno目标，不能猜测路线");
                                target = lastSegno;
                            }
                            Advance(scope); jumped = true;
                            if (text.Contains("coda") && codas.Length != 2) throw Error(1, "al Coda需要两个明确Coda标记");
                            codaArmed = codas.Length == 2;
                            if (active.HasValue && target < active.Value)
                            {
                                passes.Clear(); usedRepeats.Clear(); active = null;
                                foreach (int start in starts) if (start <= target) active = start;
                            }
                            pc = target - 1; redirect = true; break;
                        }
                        if (redirect) continue;
                        path.Add((pc, VerseAt(scope)));
                    }
                    // Group only consecutive source events with the same lyric selection. No cross-jump ties.
                    foreach (var item in path)
                    {
                        if (legs.Count > 0 && legs[^1].To + 1 == item.Index && legs[^1].Verse == item.Verse)
                        { var last = legs[^1]; legs[^1] = (last.From, item.Index, last.Verse); }
                        else Add(item.Index, item.Index, item.Verse);
                    }
                }
                var emittedTexts = new HashSet<int>();
                output.RouteVisits.AddRange(legs.SelectMany(leg => Enumerable.Range(leg.From, leg.To - leg.From + 1).Select(i => new LongPageRouteVisit(sectionIndex, i, leg.Verse, notes[i].Symbol))));
                var result = section.Copy(); result.Blocks = new(); output.Sections.Add(result);
                foreach (var leg in legs)
                {
                    var copy = CopyScore(source, ct);
                    var copySection = copy.Sections[sectionIndex];
                    var copyNotes = copySection.Blocks.OfType<SystemRow>().SelectMany(r => r.Voices[0].Notes).ToArray();
                    var keep = copyNotes.Skip(leg.From).Take(leg.To - leg.From + 1).ToHashSet();
                    for (int blockIndex = 0; blockIndex < copySection.Blocks.Count; blockIndex++)
                    {
                        var block = copySection.Blocks[blockIndex];
                        if (block is FreeText free)
                        {
                            var next = copySection.Blocks.Skip(blockIndex + 1).OfType<SystemRow>().FirstOrDefault();
                            int at = next == null ? notes.Length - 1 : Array.IndexOf(copyNotes, next.Voices[0].Notes[0]);
                            if (at >= leg.From && at <= leg.To && emittedTexts.Add(blockIndex)) result.Blocks.Add(free);
                            continue;
                        }
                        if (block is not SystemRow row) continue;
                        var voice = row.Voices[0]; voice.Notes = voice.Notes.Where(keep.Contains).ToList();
                        if (voice.Notes.Count == 0 || voice.Notes.All(n => n.Bar && n.Key.Length == 0 && n.Beat.Length == 0 && n.Comment.Length == 0 && n.Marks.Count == 0)) continue;
                        if ((emitted += voice.Notes.Count) > 12000) throw Error(1, "长页展开音符超出安全范围");
                        if (leg.Verse.HasValue && voice.Lyrics.Any(v => v.No.HasValue))
                            voice.Lyrics = voice.Lyrics.Where(v => !v.No.HasValue || leg.Verse >= v.No && leg.Verse <= v.ToNo.GetValueOrDefault(v.No.Value)).ToList();
                        else if (leg.Verse.HasValue && voice.Lyrics.Count > 1)
                            voice.Lyrics = new() { voice.Lyrics[Math.Min(leg.Verse.Value - 1, voice.Lyrics.Count - 1)] };
                        foreach (var n in voice.Notes)
                        {
                            if (n.Bar) n.Symbol = n.Symbol.Replace(":", "");
                            n.Repeat = ""; n.JumpCommands.Clear(); n.RepeatTimes = null;
                            n.Marks.RemoveAll(m => m is "ds" or "dc" or "fine" or "hs" or "ty");
                        }
                        row.VoiceStart = null; result.Blocks.Add(row);
                    }
                    output.Arcs.AddRange(copy.Arcs.Where(a => keep.Contains(a.Start) && keep.Contains(a.End)));
                }
            }
            return output;
        }

        private static Score BuildLegacyLongPageFlowScore(Score source, CancellationToken ct)
        {
            var output = new Score { Diagnostics = new(source.Diagnostics) };
            int emitted = 0;
            for (int sectionIndex = 0; sectionIndex < source.Sections.Count; sectionIndex++)
            {
                var section = source.Sections[sectionIndex];
                var rows = section.Blocks.OfType<SystemRow>().ToArray();
                if (rows.Length == 0) { output.Sections.Add(section); continue; }
                bool numbered = rows.SelectMany(r => r.Voices).Any(v => v.Lyrics.Count > 1 || v.Lyrics.Any(l => l.No.HasValue));
                bool repeats = rows.SelectMany(r => r.Voices).SelectMany(v => v.Notes).Any(n => n.Bar && n.Symbol.StartsWith(':'));
                if (!numbered && !repeats)
                {
                    output.Sections.Add(section);
                    var owned = rows.SelectMany(r => r.Voices.Concat(r.Segments.Select(s => s.Voice))).SelectMany(v => v.Notes).ToHashSet();
                    output.Arcs.AddRange(source.Arcs.Where(a => owned.Contains(a.Start) && owned.Contains(a.End)));
                    output.Endings.AddRange(source.Endings.Where(e => owned.Contains(e.Start) && (e.End == null || owned.Contains(e.End))));
                    continue;
                }
                if (section.Blocks.Any(b => b is FreeText) || rows.Any(r => r.Voices.Count != 1 || r.Segments.Count > 0 || r.Voices[0].Anchor != null))
                    throw Error(1, "长页连续演唱暂不支持带反复的复杂声部；原谱保留，不能猜测演唱顺序");
                if (rows.SelectMany(r => r.Voices).SelectMany(v => v.Notes).Any(n => n.Repeat.Length > 0))
                    throw Error(1, "长页连续演唱存在D.S./D.C./Fine等跳转，需明确演唱路线；不自动猜测");
                var notes = rows.SelectMany(r => r.Voices[0].Notes).ToArray();
                var index = notes.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
                var legs = new List<(int From, int To, int? Verse)>();
                void Add(int from, int to, int? verse) { if (from <= to) legs.Add((from, to, verse)); }
                void Plain(int from, int to)
                {
                    int cursor = from;
                    foreach (var row in rows)
                    {
                        int a = index[row.Voices[0].Notes[0]], b = index[row.Voices[0].Notes[^1]];
                        if (b < cursor || a > to) continue;
                        var verses = row.Voices[0].Lyrics.Where(v => v.No.HasValue).ToArray();
                        if (verses.Length == 0 && row.Voices[0].Lyrics.Count < 2) continue;
                        Add(cursor, Math.Min(to, a - 1), null);
                        int end = b;
                        int rowIndex = Array.IndexOf(rows, row) + 1;
                        while (rowIndex < rows.Length && (rows[rowIndex].Voices[0].Lyrics.Count > 1 || rows[rowIndex].Voices[0].Lyrics.Any(v => v.No.HasValue)))
                            end = index[rows[rowIndex++].Voices[0].Notes[^1]];
                        end = Math.Min(end, to);
                        var numbers = rows.Where(r => index[r.Voices[0].Notes[0]] >= a && index[r.Voices[0].Notes[0]] <= end)
                            .SelectMany(r => r.Voices[0].Lyrics).Where(v => v.No.HasValue)
                            .SelectMany(v => Enumerable.Range(v.No.Value, v.ToNo.GetValueOrDefault(v.No.Value) - v.No.Value + 1)).Distinct().OrderBy(n => n);
                        var selectedNumbers = numbers.ToArray();
                        if (selectedNumbers.Length == 0) selectedNumbers = Enumerable.Range(1, row.Voices[0].Lyrics.Count).ToArray();
                        foreach (int verse in selectedNumbers) Add(Math.Max(a, cursor), end, verse);
                        cursor = end + 1;
                    }
                    Add(cursor, to, null);
                }
                int from = 0, repeatStart = 0; bool explicitStart = false;
                for (int i = 0; i < notes.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (notes[i].Bar && notes[i].Symbol.EndsWith(':'))
                    {
                        if (explicitStart) throw Error(1, "嵌套反复尚不能可靠展开；不猜测演唱顺序");
                        explicitStart = true; repeatStart = i;
                    }
                    if (!notes[i].Bar || !notes[i].Symbol.StartsWith(':')) continue;
                    if (repeatStart < from) repeatStart = from;
                    Plain(from, repeatStart - 1);
                    var endings = source.Endings.Where(e => index.ContainsKey(e.Start) && e.End != null && index.ContainsKey(e.End)).ToArray();
                    var first = endings.FirstOrDefault(e => index[e.End] == i && index[e.Start] >= repeatStart);
                    var choices = new List<Ending>();
                    if (first != null)
                    {
                        choices.Add(first); int boundary = i;
                        while (true)
                        {
                            var next = endings.FirstOrDefault(e => index[e.Start] == boundary && index[e.End] > boundary);
                            if (next == null) break;
                            choices.Add(next); boundary = index[next.End];
                        }
                    }
                    int[] Labels(Ending e) => Regex.Matches(e.Label, @"[0-9]+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
                    var verseNumbers = rows.Where(r => r.Voices[0].Notes.Any(n => index[n] >= repeatStart && index[n] <= i))
                        .SelectMany(r => r.Voices[0].Lyrics).Where(v => v.No.HasValue)
                        .SelectMany(v => Enumerable.Range(v.No.Value, v.ToNo.GetValueOrDefault(v.No.Value) - v.No.Value + 1)).Distinct().OrderBy(n => n).ToArray();
                    int passes = Math.Max(2, Math.Max(verseNumbers.Length, choices.SelectMany(Labels).DefaultIfEmpty(0).Max()));
                    if (passes > 12) throw Error(1, "长页反复次数超出安全范围");
                    for (int pass = 1; pass <= passes; pass++)
                    {
                        int? verse = verseNumbers.Length > 0 ? verseNumbers[Math.Min(pass - 1, verseNumbers.Length - 1)] : null;
                        if (first == null) Add(repeatStart, i, verse);
                        else
                        {
                            var ending = choices.FirstOrDefault(e => Labels(e).Contains(pass));
                            if (ending == null) throw Error(1, "反复房子编号未完整覆盖演唱次数；不猜测路线");
                            Add(repeatStart, index[first.Start], verse);
                            Add(index[ending.Start] + 1, index[ending.End], verse);
                        }
                    }
                    from = choices.Count == 0 ? i + 1 : choices.Max(e => index[e.End]) + 1;
                    i = from - 1; repeatStart = from; explicitStart = false;
                }
                Plain(from, notes.Length - 1);
                var result = section.Copy(); result.Blocks = new(); output.Sections.Add(result);
                foreach (var leg in legs)
                {
                    var copy = CopyScore(source, ct);
                    var copySection = copy.Sections[sectionIndex];
                    var copyNotes = copySection.Blocks.OfType<SystemRow>().SelectMany(r => r.Voices[0].Notes).ToArray();
                    var keep = copyNotes.Skip(leg.From).Take(leg.To - leg.From + 1).ToHashSet();
                    foreach (var block in copySection.Blocks)
                    {
                        if (block is not SystemRow row) continue;
                        var voice = row.Voices[0]; voice.Notes = voice.Notes.Where(keep.Contains).ToList();
                        if (voice.Notes.Count == 0) continue;
                        if ((emitted += voice.Notes.Count) > 12000) throw Error(1, "长页展开音符超出安全范围");
                        if (leg.Verse.HasValue && voice.Lyrics.Any(v => v.No.HasValue))
                            voice.Lyrics = voice.Lyrics.Where(v => !v.No.HasValue || leg.Verse >= v.No && leg.Verse <= v.ToNo.GetValueOrDefault(v.No.Value)).ToList();
                        else if (leg.Verse.HasValue && voice.Lyrics.Count > 1)
                            voice.Lyrics = new() { voice.Lyrics[Math.Min(leg.Verse.Value - 1, voice.Lyrics.Count - 1)] };
                        foreach (var n in voice.Notes) if (n.Bar) n.Symbol = n.Symbol.Replace(":", "");
                        row.VoiceStart = null; result.Blocks.Add(row);
                    }
                    output.Arcs.AddRange(copy.Arcs.Where(a => keep.Contains(a.Start) && keep.Contains(a.End)));
                }
            }
            return output;
        }

        internal static RecordedScore Record(string source, int? verseIndex, CancellationToken ct, bool compact = true, SKColor? textColor = null, bool measureOnly = false, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null, bool captureElements = false, SKColor? lyricColor = null)
            => RecordCore(source, verseIndex, ct, compact, textColor, measureOnly, renderChords, renderStyle, captureElements, lyricColor: lyricColor);

        // Legacy manual profiles use this same renderer and pagination, with only the original ending
        // placement retained until saved into a portable snapshot. Automatic scores never select it.
        internal static RecordedScore RecordCore(string source, int? verseIndex, CancellationToken ct, bool compact = true, SKColor? textColor = null, bool measureOnly = false, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null, bool captureElements = false, bool legacyEndingLayout = false, bool legacyLowDotLayout = false, bool legacyLyricPunctuation = false, bool legacyArcLayout = false, bool legacyMeasureAlignment = false, bool legacyCompactGrid = false, SKColor? lyricColor = null, bool longPageFlow = false, bool legacyLongPageFlow = false, bool legacyControlStateFlow = false)
        {
            renderStyle = StructuredScoreRenderStyle.ForCurrentEngine(renderStyle); renderStyle?.Validate();
            if (renderStyle?.IsAdaptive == true && !renderStyle.AdaptiveResolved)
                renderStyle = AdaptiveScoreLayoutPlanner.CreatePlan(source, verseIndex.HasValue ? StructuredScoreLayout.Paginated : StructuredScoreLayout.Combined, ct, renderChords, renderStyle).EffectiveStyle;
            var config = compact ? renderStyle?.Snapshot.ForLogicalCanvas() : null;
            const float outputScale = 1920f / 1800f;
            float ProjectionBodySize = config?.LyricSizePx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionBodySize;
            float ProjectionNoteSize = config?.NoteSizePx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionBodySize;
            float ProjectionTitleSize = config?.TitleSizePx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionTitleSize;
            float ProjectionTextSize = config?.HeaderTextSizePx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionTextSize;
            float ProjectionLyricStep = config?.LyricLineGapPx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionLyricStep;
            float ProjectionLyricOffset = config?.NoteLyricGapPx / outputScale ?? ExtendedScoreNotationRenderer.ProjectionLyricOffset;
            var score = Parse(source, ct);
            if (longPageFlow) score = legacyLongPageFlow ? BuildLegacyLongPageFlowScore(score, ct) : BuildLongPageFlowScore(score, ct, legacyControlStateFlow);
            // 选歌词节前冻结完整谱文，所有页/节采用同一宽度；不让某一节短歌词改变其它节的列宽。
            Score uniformSource = null;
            // 与诗歌本普通浏览一致：默认隐藏和弦；显式Off:hx仍优先，调号/呼吸记号不受影响。
            foreach (var section in score.Sections)
            {
                section.SafeHorizontalInk = longPageFlow && !legacyLongPageFlow && !legacyControlStateFlow;
                section.StandardLyricPunctuation = renderStyle?.IsAdaptive == true || section.SafeHorizontalInk;
                section.SafeRepeatLabels = renderStyle?.IsAdaptive == true && !renderStyle.AdaptiveLegacyRepeatLabels || section.SafeHorizontalInk;
                section.SafeAnnotationLayout = section.SafeRepeatLabels && !renderStyle.AdaptiveLegacyAnnotationLayout;
                section.CompactAnnotationSpace = section.SafeAnnotationLayout && !renderStyle.AdaptiveLegacyAnnotationSpace;
                section.TightAdaptiveLayout = section.CompactAnnotationSpace && !renderStyle.AdaptiveLegacyLeadingLayout;
                foreach (var cell in section.Blocks.OfType<SystemRow>().SelectMany(row => row.Voices.Concat(row.Segments.Select(s => s.Voice)))
                    .SelectMany(voice => voice.Lyrics).SelectMany(verse => verse.Cells))
                    cell.AdaptiveInkHead = section.StandardLyricPunctuation;
                section.HideChords |= !renderChords;
                // 隐藏的hx+6等抬高标签也不占版面；保留普通注释和音乐符号自身的高度。
                if (section.HideChords)
                    foreach (var note in section.Blocks.OfType<SystemRow>().SelectMany(row => row.Voices.Concat(row.Segments.Select(s => s.Voice))).SelectMany(voice => voice.Notes))
                        note.Height = note.HeightWithoutChords;
            }
            if (config?.UniformNoteSpacing == true)
            {
                SetUniformLyricWrapWidths(score, config);
                uniformSource = CopyScore(score, ct);
            }
            // 在选节之前识别公共副歌，避免C1..C4被筛成单节后丢失段落身份。
            // 来源是解析节点而非原始字符串切割；副歌中的全部实际换行band共享保护范围。
            if (renderStyle?.IsAdaptive == true) NormalizeAdaptiveSingleVerseLabels(score, ct);
            foreach (var section in score.Sections)
            {
                bool numberedSeen = false, chorus = false, explicitChorusActive = false;
                foreach (var row in section.Blocks.OfType<SystemRow>())
                {
                    ct.ThrowIfCancellationRequested();
                    bool numbered = row.Voices.Any(v => v.Lyrics.Any(l => l.No.HasValue));
                    bool common = row.Voices.Any(v => v.Lyrics.Any(l => !l.No.HasValue && l.Cells.Any(c => c.Text.Length > 0)));
                    bool explicitChorus = row.Voices.Any(v => v.Notes.Any(n => n.Comment.Contains("副歌")));
                    if (row.Voices.Any(v => v.Notes.Any(n => n.Comment.Contains("主歌"))))
                    { chorus = false; explicitChorusActive = false; numberedSeen = false; }
                    if (numbered && !explicitChorusActive) chorus = false;
                    if (explicitChorus) { chorus = true; explicitChorusActive = true; }
                    if (numberedSeen && common && !numbered) chorus = true;
                    row.IsChorus = chorus;
                    numberedSeen |= numbered;
                }
            }
            if (renderStyle?.IsAdaptive == true) PrepareAdaptiveParagraphs(score, ct);
            if (verseIndex.HasValue)
            {
                var verseNumbers = VerseNumbers(score); if (verseIndex.Value < 0 || verseIndex.Value >= verseNumbers.Length) throw Error(1, "歌词节索引无效");
                int number = verseNumbers[verseIndex.Value];
                // 仅在整行明确限定其它歌词节时省略（如C4专属的阿们）。
                // 无词间奏、无节号公共段、多声部公共旋律及临时声部不属于此条件。
                foreach (var section in score.Sections)
                    section.Blocks.RemoveAll(block => block is SystemRow row && row.Segments.Count == 0 && row.Voices.Count > 0 &&
                        row.Voices.All(v => v.SharedStart < 0 && v.Lyrics.Count > 0 &&
                            v.Lyrics.All(l => l.No.HasValue && !(number >= l.No && number <= l.ToNo))));
                var retainedNotes = score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>())
                    .SelectMany(r => r.Voices.Concat(r.Segments.Select(t => t.Voice))).SelectMany(v => v.Notes).ToHashSet();
                // 连音线和反复框不能再指向本节未演唱的段落，保留其余完整音乐标记。
                score.Arcs.RemoveAll(a => !retainedNotes.Contains(a.Start) || !retainedNotes.Contains(a.End));
                score.Endings.RemoveAll(e => !retainedNotes.Contains(e.Start) || e.End != null && !retainedNotes.Contains(e.End));
                foreach (var voice in score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices))
                    if (voice.Lyrics.Any(v => v.No.HasValue))
                    {
                        var original = voice.Lyrics;
                        var selected = voice.Lyrics.Where(v => !v.No.HasValue || number >= v.No && number <= v.ToNo).ToList();
                        if (voice.SharedStart >= 0 && original.Count > 0)
                        {
                            if (selected.Count == 0) selected.Add(new Verse { Cells = Enumerable.Range(0, voice.SharedStart).Select(_ => new Cell()).ToList() });
                            foreach (var verse in selected)
                            {
                                while (verse.Cells.Count < voice.SharedStart) verse.Cells.Add(new Cell());
                                verse.Cells = verse.Cells.Take(voice.SharedStart).Concat(original[0].Cells.Skip(voice.SharedStart)).ToList();
                            }
                        }
                        foreach (var verse in selected.Where(v => v.ToNo > v.No && v.Label == v.No + ".")) verse.Label = number + ".";
                        voice.Lyrics = selected; // 该节无词保留空旋律，不能套用别节的词。
                    }
                    else if (voice.Lyrics.Count > 1)
                        voice.Lyrics = new() { voice.Lyrics[Math.Min(verseIndex.Value, voice.Lyrics.Count - 1)] };
            }
            else
                foreach (var voice in score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices).Where(v => v.SharedStart >= 0))
                    foreach (var verse in voice.Lyrics.Skip(1)) verse.Cells = verse.Cells.Take(voice.SharedStart).ToList();
            var lyricRole = config?.FontRoles.Lyrics ?? (compact ? new StructuredScoreFontRole { Weight = "Bold" } : null);
            using var lyricLease = StructuredScoreRenderFontResolver.Acquire(lyricRole, string.Concat((uniformSource ?? score).Sections.SelectMany(s=>s.Blocks.OfType<SystemRow>()).SelectMany(r=>r.Voices).SelectMany(v=>v.Lyrics).SelectMany(v=>v.Cells).Select(c=>c.Text)));
            using var titleLease = StructuredScoreRenderFontResolver.Acquire(config?.FontRoles.Title ?? new(){Weight="Bold"}, string.Concat(score.Sections.SelectMany(s=>s.Header).Where(h=>h.Tag is "T" or "XL" or "XR").Select(h=>h.Text)));
            using var numberLease = StructuredScoreRenderFontResolver.Acquire(config?.FontRoles.Notes ?? new(){Family="Arial",Weight="Bold"}, "01234567X");
            var face=lyricLease.Face; var titleFace=titleLease.Face; var numberFace=numberLease.Face;
            foreach(var section in score.Sections)
            {
                section.RenderConfig=config; section.AnnotationFace=face; section.NoteFace=numberFace;
                if(config!=null)
                {
                    if(!section.ExplicitMargins.Contains("left"))section.LeftMargin=config.MarginLeftPx/outputScale;
                    if(!section.ExplicitMargins.Contains("right"))section.RightMargin=config.MarginRightPx/outputScale;
                }
            }
            using var words = new SKFont(face, compact ? ProjectionBodySize : LyricSize); using var numbers = new SKFont(numberFace, Size);
            using var annotations = new SKFont(face, compact ? 43.2f : LyricSize);
            using var metrics = new TextMetrics(face);
            if (uniformSource != null)
            {
                float column = uniformSource.Sections.Select(section => MeasureUniformNoteColumn(section, words, numbers, metrics, config, renderChords, ct)).DefaultIfEmpty().Max();
                foreach (var section in score.Sections) section.UniformColumnWidth = column;
            }
            var verseLabels = new List<RecordedScore.VerseLabel>();
            using var paint = new SKPaint { Color = textColor ?? SKColors.Black, IsAntialias = true };
            using var stroke = new SKPaint { Color = textColor ?? SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f };
            using var lyricPaint = new SKPaint { Color = lyricColor ?? paint.Color, IsAntialias = true };
            using var lyricStroke = new SKPaint { Color = lyricPaint.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke.StrokeWidth };
            // Older medium snapshots only allowed up to five bands, including custom expansion caps.
            // Preserve their exact geometry; the new capacity explicitly selects compact page packing.
            bool compactPageLayout = renderStyle?.BasePresetId == "medium-print-4x3-v1" &&
                config?.MaximumBandsPerPage > 5 && config.MaximumHorizontalExpansion > 0;
            var layout = PositionCore(score, words, ct, compact, metrics, config, numbers, titleFace, legacyEndingLayout, legacyLowDotLayout, legacyLyricPunctuation, legacyArcLayout, compactPageLayout, renderStyle?.IsAdaptive == true, renderStyle?.AdaptiveLineVariant ?? 0);
            if (renderStyle?.IsAdaptive == true) MeasureBandInkBounds(layout, config, metrics, numbers, ct);
            if (config?.UniformNoteSpacing == true)
            {
                ConstrainBandInkToMargins(layout, config, metrics, numbers, ct);
                if (config.CompactNoteLayout && !legacyMeasureAlignment)
                    AlignCorrespondingMeasures(layout, config, metrics, numbers, ct);
                if (compactPageLayout && !legacyMeasureAlignment)
                {
                    if (legacyCompactGrid) AlignLegacyCompactRowEnds(layout, config, metrics, numbers, ct);
                    else AlignCompactRowEnds(layout, config, metrics, numbers, ct);
                }
                MeasureBandInkBounds(layout, config, metrics, numbers, ct);
            }
            // 分页分析仅需要完整谱行边界；复用相同量字/排版，不绘制不会显示的音符和歌词。
            if (measureOnly) return CompleteRecording(layout, null, verseLabels, ct, lyricRole, renderStyle?.IsAdaptive == true, score);
            var elements = captureElements ? new List<ScoreCanvasRecording>() : null;
            using var recorder = new SKPictureRecorder();
            var canvas = recorder.BeginRecording(new SKRect(0, 0, Width, layout.Height));
            void CaptureText(string text, float x, float y, SKFont font, int align)
            {
                float width = font.MeasureText(text, out var bounds);
                float start = x - (align == 0 ? width / 2 : align > 0 ? width : 0);
                bounds.Offset(start, y); bounds.Inflate(3, 3);
                ScoreCanvasRecording.Split(canvas, elements, "text", text, bounds, y, (target, parts) => CanvasText(target, parts, text, x, y, font, paint, align, y, "text"));
            }
            void CaptureSignature(Section section, float y, SKFont font, float? x = null)
            {
                float left = x ?? section.LeftMargin;
                var bounds = new SKRect(left - 4, y - font.Size * 1.3f, left + font.Size * 8, y + font.Size * .5f);
                if (renderStyle?.IsAdaptive == true)
                {
                    float advance = font.MeasureText(section.Key, out bounds); bounds.Offset(left, y);
                    float unit = font.Size / 54f, cursor = left + advance + 18 * unit;
                    void Include(SKRect b) { bounds.Left = Math.Min(bounds.Left, b.Left); bounds.Right = Math.Max(bounds.Right, b.Right); bounds.Top = Math.Min(bounds.Top, b.Top); bounds.Bottom = Math.Max(bounds.Bottom, b.Bottom); }
                    if (section.Beat.Length > 0)
                    {
                        using var beatFace = SKTypeface.FromFamilyName("Times New Roman", SKFontStyle.Bold) ?? SKTypeface.Default;
                        using var beat = new SKFont(beatFace, font.Size * .75f);
                        float width = Math.Max(beat.MeasureText(section.Beats.ToString()), beat.MeasureText(section.BeatType.ToString()));
                        float center = cursor + width / 2;
                        float topAdvance = beat.MeasureText(section.Beats.ToString(), out var top); top.Offset(center - topAdvance / 2, y - 20 * unit); Include(top);
                        float bottomAdvance = beat.MeasureText(section.BeatType.ToString(), out var bottom); bottom.Offset(center - bottomAdvance / 2, y + 23 * unit); Include(bottom);
                        Include(new SKRect(cursor - 3 * unit, y - 13 * unit, cursor + width + 3 * unit, y - 11 * unit));
                        cursor += width + 30 * unit;
                    }
                    if (!x.HasValue && section.Tempo.Length > 0) { font.MeasureText(section.Tempo, out var tempo); tempo.Offset(cursor, y); Include(tempo); }
                    bounds.Inflate(3, 3);
                }
                ScoreCanvasRecording.Draw(canvas, elements, "signature", "调拍号", bounds, y,
                    target => DrawSignature(target, section, y, font, paint, stroke, x));
            }
            try
            {
            foreach (var item in layout.Texts)
            {
                ct.ThrowIfCancellationRequested();
                if (item.X.HasValue)
                {
                    using var headerFont = new SKFont(item.UseTitleFont ? titleFace : face, item.FontSize);
                    if (item.Signature != null) CaptureSignature(item.Signature, item.Y, headerFont, item.X.Value);
                    else CaptureText(item.Text, item.X.Value, item.Y, headerFont, item.Alignment);
                    continue;
                }
                using var font = new SKFont(compact && item.Tag == "T" ? titleFace : face,
                    compact ? item.Tag is "T" or "XL" or "XR" ? ProjectionTitleSize : item.Tag is "BL" or "BC" or "BR" ? 43.2f : ProjectionTextSize
                        : item.Tag == "T" ? 63 : item.Tag == "W" ? 32 : 31);
                if (item.Owner != null)
                {
                    string sizeTag = item.Signature != null ? "pd" : item.Tag is "XL" or "XR" ? "x" : item.Tag.ToLowerInvariant();
                    font.Size *= item.Owner.Ratio(sizeTag, item.Tag is "T" or "XL" or "XR" ? 1.5f : item.Tag is "Z" or "BL" or "BC" or "BR" ? .8f : 1);
                }
                if (item.Signature != null) { CaptureSignature(item.Signature, item.Y, font); continue; }
                float x = item.Tag is "T" or "T2" or "Z" or "BC" ? Width / 2f : item.Tag.EndsWith('R') ? Width - (item.Owner?.RightMargin ?? (compact ? Left : Right)) : item.Owner?.LeftMargin ?? Left;
                if (item.Owner != null && item.Owner.TextOffsets.TryGetValue(item.Tag + "|" + item.Text, out float offset)) x += (item.Tag.EndsWith('R') ? -1 : 1) * offset * font.Size;
                if(item.Tag=="T"&&config?.TitleAlignment is "Left" or "Right")
                {float titleX=config.TitleAlignment=="Left"?item.Owner.LeftMargin:Width-item.Owner.RightMargin;CaptureText(item.Text,titleX,item.Y,font,config.TitleAlignment=="Left"?-1:1);continue;}
                CaptureText(item.Text, x + item.XOffset, item.Y, font, item.Tag is "T" or "T2" or "Z" or "BC" ? 0 : item.Tag.EndsWith('R') ? 1 : -1);
            }
            foreach (var row in layout.Lines)
            {
                ct.ThrowIfCancellationRequested();
                float noteFactor = (compact ? ProjectionNoteSize / Size : 1) * row.Section.Ratio("q", 1.1f) * (row.Segment?.Accompaniment == true ? .8f : 1);
                row.NoteScale = noteFactor;
                words.Size = (compact ? ProjectionBodySize : LyricSize) * row.Section.Ratio("c", 1.1f);
                annotations.Size = (compact ? 43.2f : LyricSize) * row.Section.Ratio("zs");
                int rowBeamDepth = row.Notes.Max(n => n.Beams);
                float repeatClearTop = row.Section.SafeRepeatLabels
                    ? TopSpace(row.Notes, row.Section, includeRepeatLabels: false) : 0;
                float repeatTopSpace = row.Section.SafeRepeatLabels ? TopSpace(row.Notes, row.Section) : 0;
                foreach (var n in row.Notes)
                {
                    float em = numbers.Size * noteFactor * (n.Accompaniment ? .8f : 1);
                    var noteBounds = new SKRect(n.X - em * (n.Accidental.Length > 0 ? 1.1f : .65f), n.Y - em * (1.35f + Math.Max(0, n.Octave) * .24f),
                        n.X + em * (.65f + n.Dots * .24f), n.Y + em * (.55f + Math.Max(0, -n.Octave) * .24f));
                    if (n.Bar && compact && !legacyArcLayout && row.ArcClearance > 0)
                        noteBounds = new SKRect(n.X - (n.Symbol.StartsWith(':') ? 16 : 4) * noteFactor,
                            n.Y - Size * noteFactor - 4, n.X + (n.Symbol.EndsWith(':') ? 24 : n.Symbol == "|" ? 4 : 14) * noteFactor,
                            n.Y + 20 * noteFactor + 4);
                    if (!n.Invisible && n.Symbol != "|/") ScoreCanvasRecording.Split(canvas, elements, n.Bar ? "bar" : "note", n.Symbol, noteBounds, row.Baseline, (target, parts) =>
                    {
                    if (noteFactor != 1 || n.Accompaniment)
                    {
                        target.Save(); target.Translate(n.X, n.Y); target.Scale(noteFactor * (n.Accompaniment ? .8f : 1)); target.Translate(-n.X, -n.Y);
                        DrawNote(target, n, numbers, words, paint, stroke, config?.CompactNoteLayout == true, rowBeamDepth, parts, legacyLowDotLayout); target.Restore();
                    }
                    else DrawNote(target, n, numbers, words, paint, stroke, config?.CompactNoteLayout == true, rowBeamDepth, parts, legacyLowDotLayout);
                    });
                    if (n.Marks.Any(m => m is not ("zkh" or "ykh")) || AnnotationTexts(n, row.Section).Any() || n.Repeat.Length > 0 || n.Grace.Count > 0 || n.Dynamics.Length > 0)
                    ScoreCanvasRecording.Split(canvas, elements, "annotation", "音符注释", new SKRect(n.X - AnnotationWidth(row.Section) / 2, n.Y - Math.Max(100, row.Section.SafeRepeatLabels && n.Repeat.Length > 0 ? repeatTopSpace : TopSpace(new List<Note> { n }, row.Section)), n.X + AnnotationWidth(row.Section) / 2, n.Y + (n.Repeat.Length > 0 ? 85 : -em)), row.Baseline,
                        (target, parts) => DrawAnnotations(target, n, row.Section, annotations, paint, stroke, parts, row.Baseline, repeatClearTop));
                    if (n.FloatingChorus)
                    {
                        using var cue = new SKFont(words.Typeface, em * .36f);
                        CaptureText("副歌", n.X - em * .40f, n.Y - em * .57f, cue, 1);
                    }
                }
                if (rowBeamDepth > 0 || row.Notes.Any(n => n.Hairpin != '\0'))
                ScoreCanvasRecording.Draw(canvas, elements, "beams", "减时线 / 渐强弱线", new SKRect(row.Notes.Min(n => n.X) - 20, row.Notes.Any(n => n.Hairpin != '\0') ? row.Baseline - 110 : row.Baseline + 2, row.Notes.Max(n => n.X) + 20, row.Baseline + rowBeamDepth * noteFactor * 8 + 8), row.Baseline,
                    target => Beams(target, row, stroke));
                float baseLyricStep = (compact ? ProjectionLyricStep : 40) * row.Section.Ratio("c", 1.1f);
                float lyricReserve = LyricReserve(row.Notes, rowBeamDepth, noteFactor, config?.CompactNoteLayout == true, row.Voice.Lyrics.Count > 0, legacyLowDotLayout);
                float lyricY = row.Baseline + (compact ? ProjectionLyricOffset : 72) + row.ExtraBelow + lyricReserve;
                foreach (var verse in row.Voice.Lyrics)
                {
                    float lyricStep = baseLyricStep * LyricLineScale(verse, row.Notes);
                    int maxLines = 1;
                    foreach (var n in row.Notes.Where(n => n.LyricIndex >= 0 && n.LyricIndex < verse.Cells.Count))
                    {
                        var cell = verse.Cells[n.LyricIndex]; if (cell.Text is "/" or "@" or "") continue;
                        var font = metrics.Font(words.Size * cell.Scale);
                        var lines = metrics.Wrap(cell, font.Size, 360); maxLines = Math.Max(maxLines, lines.Count);
                        float cellWidth = lines.Max(l => font.MeasureText(l)) + font.Size * .7f;
                        var lyricBounds = new SKRect(n.X - (cell.LeftAligned ? font.Size / 2 : cellWidth / 2), lyricY - font.Size * 1.15f,
                            n.X + (cell.LeftAligned ? cellWidth : cellWidth / 2), lyricY + (lines.Count - 1) * lyricStep + font.Size * .3f);
                        ScoreCanvasRecording.Split(canvas, elements, "lyric", cell.Text, lyricBounds, row.Baseline, (target, parts) =>
                        {
                        for (int i = 0; i < lines.Count; i++)
                        { float y = lyricY + i * lyricStep; if (cell.LeftAligned) CanvasText(target, parts, lines[i], n.X - font.Size / 2, y, font, lyricPaint, -1, row.Baseline); else if (compact) DrawProjectionLyric(target, lines[i], n.X, y, font, lyricPaint, UseCompactLyricPunctuation(renderStyle), parts, row.Baseline, legacyLyricPunctuation); else CanvasText(target, parts, lines[i], n.X, y, font, lyricPaint, 0, row.Baseline); if (cell.Underline) { float start = cell.LeftAligned ? n.X - font.Size / 2 : n.X - font.MeasureText(lines[i]) / 2; ScoreCanvasRecording.Draw(target, parts, "line", "歌词下划线", new(start, y + 5, start + font.MeasureText(lines[i]), y + 9), row.Baseline, child => child.DrawLine(start, y + 7, start + font.MeasureText(lines[i]), y + 7, lyricStroke)); } }
                        if (cell.HoldCells > 0)
                        { var end = row.Notes.LastOrDefault(e => e.LyricIndex >= n.LyricIndex && e.LyricIndex <= n.LyricIndex + cell.HoldCells) ?? n; float start=n.X+font.MeasureText(lines[^1])/2+5; ScoreCanvasRecording.Draw(target, parts, "line", "歌词延长线", new(start,lyricY+5,end.X+12,lyricY+9), row.Baseline, child=>child.DrawLine(start,lyricY+7,end.X+12,lyricY+7,lyricStroke)); }
                        if (cell.Head.Length > 0) DrawLyricHead(target, cell, lines[0], n.X, lyricY, font, lyricPaint, metrics, UseCompactLyricPunctuation(renderStyle), parts, row.Baseline);
                        });
                    }
                    if (compact)
                        verseLabels.Add(new(layout.Bands.FindIndex(b => row.Baseline >= b.Top && row.Baseline < b.Bottom), verse.Label, lyricY, verse.LabelGap, words.Size, row.LabelRight));
                    else CanvasText(canvas, elements, verse.Label, 22, lyricY, words, lyricPaint, -1, row.Baseline, "label");
                    lyricY += maxLines * lyricStep + (compact ? 0 : 8);
                }
                if (row.Segment != null && row.Segment.Bracket != '\0')
                {
                    float y1 = row.Baseline - 42 * noteFactor, y2 = row.Baseline + 18 * noteFactor;
                    foreach (float x in row.Segment.Bracket == '<' ? new[] { row.Notes[0].X - 30 } : row.Segment.Bracket == '>' ? new[] { row.Notes[^1].X + 30 } : new[] { row.Notes[0].X - 30, row.Notes[^1].X + 30 })
                    { using var bracket = new SKPath(); bracket.MoveTo(x + 10, y1); bracket.CubicTo(x - 12, y1, x + 10, (y1 + y2) / 2, x - 10, (y1 + y2) / 2); bracket.CubicTo(x + 10, (y1 + y2) / 2, x - 12, y2, x + 10, y2); ScoreCanvasRecording.Draw(canvas, elements, "bracket", "临时声部括号", new SKRect(x - 15, y1, x + 15, y2), row.Baseline, target => target.DrawPath(bracket, stroke)); }
                }
            }
            foreach (var arc in score.Arcs)
            {
                var lines = layout.Lines.Where(l => l.Voice.Id == arc.Start.Voice && l.Notes.Any(n => n.RowIndex >= arc.Start.RowIndex && n.RowIndex <= arc.End.RowIndex)).ToList();
                foreach (var row in lines)
                {
                    annotations.Size = (compact ? 43.2f : LyricSize) * row.Section.Ratio("zs");
                    float x1 = row.Notes.Contains(arc.Start) ? arc.Start.X : config?.UniformNoteSpacing == true ? row.Notes[0].X : Left,
                        x2 = row.Notes.Contains(arc.End) ? arc.End.X : config?.UniformNoteSpacing == true ? row.Notes[^1].X : Width - Right;
                    float clearance = row.ArcClearance > 0 ? row.ArcClearance : TopSpace(row.Notes, row.Section);
                    if (compact && !legacyArcLayout)
                    {
                        var covered = renderStyle?.IsAdaptive == true || row.Section.SafeHorizontalInk ? ArcCoveredNotes(row.Notes, arc, row.Section)
                            : row.Notes.Where(n => !n.Bar && n.X >= x1 && n.X <= x2).ToList();
                        if (covered.Count > 0) clearance = TopSpace(covered, row.Section, excludeChorusLabel: true, measureNoteInk: true);
                    }
                    float y = row.Baseline - clearance - 8 - ArcDepthOffset(arc);
                    using var curve = new SKPath(); curve.MoveTo(x1, y); curve.CubicTo(x1 + (x2 - x1) / 3, y - 25, x2 - (x2 - x1) / 3, y - 25, x2, y);
                    var bounds = curve.TightBounds; bounds.Inflate(4, 4);
                    int count = arc.Tuplet == 1 ? lines.SelectMany(l => l.Notes).Count(n => !n.Bar && !n.Invisible && n.Symbol != "-" && n.RowIndex >= arc.Start.RowIndex && n.RowIndex <= arc.End.RowIndex && (n.RowIndex != arc.Start.RowIndex || n.X >= arc.Start.X) && (n.RowIndex != arc.End.RowIndex || n.X <= arc.End.X)) : arc.Tuplet;
                    if (arc.Tuplet > 0 && row.Notes.Contains(arc.Start))
                    { annotations.MeasureText(count.ToString(), out var textBounds); bounds.Top = Math.Min(bounds.Top, y - 29 + textBounds.Top - 4); bounds.Left = Math.Min(bounds.Left, (x1 + x2) / 2 - textBounds.Width / 2 - 4); bounds.Right = Math.Max(bounds.Right, (x1 + x2) / 2 + textBounds.Width / 2 + 4); }
                    if (!compact || legacyArcLayout) bounds = new SKRect(x1 - 4, y - 65, x2 + 4, y + 4);
                    ScoreCanvasRecording.Draw(canvas, elements, "arc", "连音线 / 连音组", bounds, row.Baseline, target =>
                    {
                    target.DrawPath(curve, stroke);
                    if (arc.Tuplet > 0 && row.Notes.Contains(arc.Start))
                    Text(target, count.ToString(), (x1 + x2) / 2, y - 29, annotations, paint, 0);
                    });
                }
            }
            foreach (var end in score.Endings)
            {
                int last = end.End?.RowIndex ?? layout.Lines.FindLastIndex(l => l.Voice.Id == end.Start.Voice);
                foreach (var row in layout.Lines.Where(l => l.Voice.Id == end.Start.Voice && l.Notes.Any(n => n.RowIndex >= end.Start.RowIndex && n.RowIndex <= last)))
                {
                    words.Size = (compact ? ProjectionBodySize : LyricSize) * row.Section.Ratio("c", 1.1f);
                    float x1 = row.Notes.Contains(end.Start) ? end.Start.X : config?.UniformNoteSpacing == true ? row.Notes[0].X : Left,
                        x2 = end.End != null && row.Notes.Contains(end.End) ? end.End.X : config?.UniformNoteSpacing == true ? row.Notes[^1].X : Width - Right,
                        y = row.Baseline - TopSpace(row.Notes, row.Section) - Math.Max(65 + end.Height * 12, row.EndingLabelClearance);
                    var label = MeasureEndingLabel(end.Label, words);
                    ScoreCanvasRecording.Split(canvas, elements, "ending", "反复框 " + end.Label, new SKRect(x1 - 4, y - 4, x2 + 4, y + (legacyEndingLayout ? 45 : Math.Max(45, label.Bottom + 4))), row.Baseline, (target, parts) =>
                    {
                    ScoreCanvasRecording.Draw(target, parts, "line", "反复框横线", new(x1 - 3, y - 3, x2 + 3, y + 3), row.Baseline, child => child.DrawLine(x1, y, x2, y, stroke), inheritTransform: true);
                    if (row.Notes.Contains(end.Start))
                    {
                        ScoreCanvasRecording.Draw(target, parts, "line", "反复框左竖线", new(x1 - 3, y - 3, x1 + 3, y + 27), row.Baseline, child => child.DrawLine(x1, y, x1, y + 24, stroke), inheritTransform: true);
                        CanvasText(target, parts, end.Label, x1 + 10, y + (legacyEndingLayout ? 33 : label.Baseline), words, paint, -1, row.Baseline, "text");
                    }
                    if (end.Closed && end.End != null && row.Notes.Contains(end.End))
                        ScoreCanvasRecording.Draw(target, parts, "line", "反复框右竖线", new(x2 - 3, y - 3, x2 + 3, y + 27), row.Baseline, child => child.DrawLine(x2, y, x2, y + 24, stroke), inheritTransform: true);
                    });
                }
            }
            // 每个真正的多声部系统只绘一次括号；各声部已按相同小节时间坐标定位。
            foreach (var group in layout.Lines.Where(l => l.Segment == null).GroupBy(l => (l.Section, l.From, l.To, System: score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).First(s => s.Voices.Contains(l.Voice)))))
                if (group.Count() > 1)
                {
                    var first = group.First(); var last = group.Last(); float x = config?.UniformNoteSpacing == true ? first.LabelRight - 21 : Left - 28;
                    foreach (var row in group)
                    {
                        words.Size = (compact ? ProjectionBodySize : LyricSize) * row.Section.Ratio("c", 1.1f);
                        foreach (var verse in row.Voice.Lyrics.Where(v => v.Label.Length > 0))
                            x = Math.Min(x, row.LabelRight - words.MeasureText(verse.Label) - verse.LabelGap * words.Size - 14);
                    }
                    if (renderStyle?.IsAdaptive == true)
                    {
                        // The bracket includes a 13px horizontal arm. Reserve that arm against
                        // actual lyric/voice-label ink, not just the first note or a fixed Left.
                        float leftInk = float.PositiveInfinity;
                        foreach (var row in group)
                        {
                            float size = ProjectionBodySize * row.Section.Ratio("c", 1.1f);
                            float factor = ProjectionNoteSize / Size * row.Section.Ratio("q", 1.1f);
                            foreach (var note in row.Notes.Where(n => !n.Invisible))
                            {
                                leftInk = Math.Min(leftInk, note.X - NoteHorizontalExtent(note, numbers, factor, true).Left);
                                foreach (var verse in row.Voice.Lyrics)
                                    if (note.LyricIndex >= 0 && note.LyricIndex < verse.Cells.Count)
                                    {
                                        var cell = verse.Cells[note.LyricIndex];
                                        foreach (string text in metrics.Wrap(cell, size * cell.Scale, 360))
                                            leftInk = Math.Min(leftInk, note.X - LyricHorizontalExtent(cell, text, size * cell.Scale, metrics, false).Left);
                                    }
                            }
                            foreach (var verse in row.Voice.Lyrics.Where(v => v.Label.Length > 0))
                                leftInk = Math.Min(leftInk, row.LabelRight - metrics.Measure(verse.Label, size) - verse.LabelGap * size);
                            if (row.Voice.Header.Length > 0)
                            {
                                var header = metrics.Font(ProjectionTextSize * row.Section.Ratio("w"));
                                header.MeasureText(row.Voice.Header, out var headerBounds);
                                leftInk = Math.Min(leftInk, row.Section.LeftMargin + headerBounds.Left);
                            }
                        }
                        if (float.IsFinite(leftInk)) x = Math.Min(x, leftInk - 20);
                    }
                    x = Math.Max(8, x);
                    ScoreCanvasRecording.Draw(canvas, elements, "bracket", "多声部括号", new SKRect(x - 4, first.Baseline - 44, x + 17, last.Baseline + 22), first.Baseline, target =>
                    { target.DrawLine(x, first.Baseline - 40, x, last.Baseline + 18, stroke); target.DrawLine(x, first.Baseline - 40, x + 13, first.Baseline - 40, stroke); target.DrawLine(x, last.Baseline + 18, x + 13, last.Baseline + 18, stroke); });
                }
            var result = CompleteRecording(layout, recorder.EndRecording(), verseLabels, ct, lyricRole, renderStyle?.IsAdaptive == true, score);
            result.Elements = elements; result.CanvasPrefix = "v" + (verseIndex?.ToString(CultureInfo.InvariantCulture) ?? "combined") + ":";
            try
            {
            if (elements != null)
            {
                IEnumerable<ScoreCanvasRecording> Leaves(ScoreCanvasRecording e) => e.Children?.Count > 0 ? e.Children.SelectMany(Leaves) : new[] { e };
                int occurrence = 0;
                foreach (var range in result.ChorusRanges)
                {
                    ct.ThrowIfCancellationRequested();
                    var items = elements.Where(e => e.AnchorY >= result.Bands[range.Start].Top && e.AnchorY < result.Bands[range.End - 1].Bottom)
                        .SelectMany(Leaves).ToArray();
                    if (items.Length == 0) continue;
                    // Content, music symbols, line breaks and relative ink geometry must all agree.
                    // Identical words in a different tune or a different layout cannot share edits.
                    string group = StructuredScoreChorusLink.Fingerprint(items.Select(e => (e.Kind, e.Label, e.Bounds)),
                        "chorus-v1|" + string.Join("/", result.BandIdentity.Split('/').Skip(range.Start).Take(range.End - range.Start)));
                    string instance = result.CanvasPrefix + "chorus" + occurrence++;
                    for (int i = 0; i < items.Length; i++) items[i].ChorusLink = new() { Group = group, Occurrence = instance, Index = i };
                }
            }
            return result;
            }
            catch { result.Picture?.Dispose(); throw; }
            }
            catch { if (elements != null) foreach (var element in elements) element.Dispose(); throw; }
        }

        private static RecordedScore CompleteRecording(Layout layout, SKPicture picture, List<RecordedScore.VerseLabel> verseLabels, CancellationToken ct, StructuredScoreFontRole labelFontRole = null, bool adaptive = false, Score score = null)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var bands = layout.Bands;
                if (bands.Count == 0) throw Error(1, "没有可排版的谱行");
                for (int i = 0; i < bands.Count; i++)
                    bands[i] = (bands[i].Top, i + 1 < bands.Count ? bands[i + 1].Top : layout.Height);
                var chorusRanges = new List<(int Start, int End)>();
                foreach (int band in layout.ChorusBands)
                {
                    if (chorusRanges.Count > 0 && chorusRanges[^1].End == band)
                        chorusRanges[^1] = (chorusRanges[^1].Start, band + 1);
                    else chorusRanges.Add((band, band + 1));
                }
                string identity=string.Join("/",bands.Select(b=>string.Join(",",layout.Lines.Where(l=>l.Baseline>=b.Top&&l.Baseline<b.Bottom).Select(l=>$"{l.Voice.Id}:{l.From}:{l.To}"))));
                return new RecordedScore { Picture = picture, LabelFontRole = labelFontRole, BandIdentity=identity, AdaptiveBadness=AdaptiveLayoutBadness(layout, adaptive), SemanticBreaks=adaptive && score != null ? AdaptiveSemanticBreaks(layout, score) : 0, SourceMap=layout.Lines.SelectMany(row=>row.Notes.Select(note=>new AdaptiveScoreSourcePlacement(note.SourceSystemIndex, note.Voice, note.SourceNoteIndex, note.RowIndex, note.X, note.Y, note.Symbol))).ToArray(), Bands = bands, VerseLabels = verseLabels, PageBreaks = layout.PageBreaks.Where(i => i > 0 && i < bands.Count).Distinct().ToList(), ChorusRanges = chorusRanges, HeaderHeight = bands[0].Top, Height = layout.Height, NoteColumnWidth = layout.NoteColumnWidth, BandInkBounds = layout.BandInkBounds, BodyCenter = layout.BodyCenter, BodyLeft = layout.BodyLeft, BodyRight = layout.BodyRight };
            }
            catch { picture?.Dispose(); throw; }
        }
        private static void DrawSignature(SKCanvas canvas, Section section, float baseline, SKFont font, SKPaint ink, SKPaint stroke, float? startX = null)
        {
            float unit = font.Size / 54f;
            Text(canvas, section.Key, startX ?? section.LeftMargin, baseline, font, ink, -1);
            float x = (startX ?? section.LeftMargin) + font.MeasureText(section.Key) + 18 * unit;
            if (section.Beat.Length > 0)
            {
                using var face = SKTypeface.FromFamilyName("Times New Roman", SKFontStyle.Bold) ?? SKTypeface.Default;
                using var beat = new SKFont(face, font.Size * .75f);
                float center = x + Math.Max(beat.MeasureText(section.Beats.ToString()), beat.MeasureText(section.BeatType.ToString())) / 2;
                Text(canvas, section.Beats.ToString(), center, baseline - 20 * unit, beat, ink, 0);
                using var fractionStroke = new SKPaint { Color = ink.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, stroke.StrokeWidth * unit) };
                canvas.DrawLine(x - 2 * unit, baseline - 12 * unit, center * 2 - x + 2 * unit, baseline - 12 * unit, fractionStroke);
                Text(canvas, section.BeatType.ToString(), center, baseline + 23 * unit, beat, ink, 0);
                x = center * 2 - x + 30 * unit;
            }
            if (!startX.HasValue && section.Tempo.Length > 0) Text(canvas, section.Tempo, x, baseline, font, ink, -1);
        }

        // 测量和录制共用这份页头坐标。元信息在侧栏，不另建调拍号专用行。
        private static float PositionCompactHeader(Layout layout, Section section, float top, SKTypeface wordsFace, SKTypeface titleFace, StructuredScoreRenderSnapshot config, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f, gap = 24;
            float titleSize = config?.TitleSizePx / outputScale ?? ProjectionTitleSize;
            float smallSize = (config?.HeaderTextSizePx / outputScale ?? ProjectionTextSize) * .65f;
            float available = Width - section.LeftMargin - section.RightMargin;
            if (available < 100) throw Error(1, "页头左右边距过大");
            var left = new List<PositionedText>(); var right = new List<PositionedText>(); var middle = new List<PositionedText>();
            SKFont Font(PositionedText item) => new(item.UseTitleFont ? titleFace ?? wordsFace : wordsFace, item.FontSize);
            (float Width, float Top, float Bottom) Measure(PositionedText item)
            {
                using var font = Font(item); float width = font.MeasureText(item.Text, out var bounds);
                if (item.Signature != null && section.Beat.Length > 0)
                {
                    using var beatFace = SKTypeface.FromFamilyName("Times New Roman", SKFontStyle.Bold) ?? SKTypeface.Default;
                    using var beatFont = new SKFont(beatFace, font.Size * .75f);
                    float numerator = beatFont.MeasureText(section.Beats.ToString(), out var upper);
                    float denominator = beatFont.MeasureText(section.BeatType.ToString(), out var lower);
                    float unit = font.Size / 54f;
                    width += 18 * unit + Math.Max(numerator, denominator) + 2 * unit;
                    bounds.Top = Math.Min(bounds.Top, upper.Top - 20 * unit);
                    bounds.Bottom = Math.Max(bounds.Bottom, lower.Bottom + 23 * unit);
                }
                return (width, bounds.Top, bounds.Bottom);
            }
            IEnumerable<PositionedText> Wrap(PositionedText item, float width)
            {
                if (item.Signature != null) { if (Measure(item).Width > width) throw Error(1, "调拍号超出页头可用宽度"); yield return item; yield break; }
                using var font = Font(item); var elements = StringInfo.GetTextElementEnumerator(item.Text); var letters = new List<string>();
                while (elements.MoveNext())
                {
                    ct.ThrowIfCancellationRequested(); string element = elements.GetTextElement();
                    if (font.MeasureText(element) > width) throw Error(1, "页头单字超出可用宽度，请调整字号或边距");
                    letters.Add(element);
                }
                List<string> Fold(float limit)
                {
                    var result = new List<string>(); string line = "";
                    foreach (string element in letters)
                    {
                        if (line.Length > 0 && font.MeasureText(line + element) > limit) { result.Add(line); line = ""; }
                        line += element;
                    }
                    if (line.Length > 0) result.Add(line); return result;
                }
                var lines = Fold(width);
                if (item.Tag == "T" && lines.Count > 1)
                {
                    // 在最少行数内均衡标题，避免14字长标题变成13+1的孤字尾行。
                    int count = lines.Count; float low = letters.Select(s => font.MeasureText(s)).DefaultIfEmpty().Max(), high = width;
                    for (int i = 0; i < 12; i++)
                    {
                        ct.ThrowIfCancellationRequested(); float candidate = (low + high) / 2;
                        if (Fold(candidate).Count <= count) high = candidate; else low = candidate;
                    }
                    lines = Fold(high);
                }
                foreach (string line in lines) yield return new() { Tag = item.Tag, Text = line, SourceTag = item.SourceTag, SourceText = item.SourceText, FontSize = item.FontSize, UseTitleFont = item.UseTitleFont };
            }
            bool firstTitle = true;
            foreach (var header in section.Header)
            {
                string tag = header.Tag; if (tag == "T" && !firstTitle) tag = "T2";
                if (header.Tag == "T") firstTitle = false;
                bool primary = tag is "T" or "XL" or "XR";
                string ratioTag = tag is "XL" or "XR" ? "x" : tag.ToLowerInvariant();
                var item = new PositionedText { Tag = tag, Text = header.Text, SourceTag = header.Tag, SourceText = header.Text, UseTitleFont = primary,
                    FontSize = (primary ? titleSize : smallSize) * section.Ratio(ratioTag, primary ? 1.5f : tag == "Z" ? .8f : 1) };
                if (tag is "XL" or "TL") left.Add(item); else if (tag is "XR" or "TR") right.Add(item); else middle.Add(item);
            }
            if (section.Key.Length > 0) right.Insert(right.FindLastIndex(t => t.Tag == "XR") + 1,
                new() { Tag = "W", Text = section.Key, FontSize = smallSize * section.Ratio("pd"), Signature = section });
            if (section.Tempo.Length > 0) right.Add(new() { Tag = "W", Text = section.Tempo, FontSize = smallSize * section.Ratio("pd") });
            left = left.SelectMany(t => Wrap(t, available * .22f)).ToList();
            right = right.SelectMany(t => Wrap(t, available * .28f)).ToList();
            float leftWidth = left.Select(t => Measure(t).Width).DefaultIfEmpty().Max();
            // 小字尽量同行：调号、分数拍号和分类可组合；超宽时只在侧栏内换行。
            var rows = new List<List<PositionedText>>(); float rowWidth = 0;
            foreach (var item in right)
            {
                float width = Measure(item).Width;
                if (rows.Count == 0 || item.UseTitleFont || rows[^1].Any(t => t.UseTitleFont) || rowWidth + gap / 2 + width > available * .28f)
                { rows.Add(new()); rowWidth = 0; }
                if (rowWidth > 0) rowWidth += gap / 2;
                rows[^1].Add(item); rowWidth += width;
            }
            float rightWidth = rows.Select(row => row.Sum(t => Measure(t).Width) + (row.Count - 1) * gap / 2).DefaultIfEmpty().Max();
            float middleLeft = section.LeftMargin + (leftWidth > 0 ? leftWidth + gap : 0);
            float middleRight = Width - section.RightMargin - (rightWidth > 0 ? rightWidth + gap : 0);
            float middleWidth = middleRight - middleLeft;
            if (middleWidth < 60) throw Error(1, "曲号和元信息过宽，标题无可用空间");
            middle = middle.SelectMany(t => Wrap(t, middleWidth)).ToList();
            float LinesHeight(IEnumerable<PositionedText> items) => items.Sum(t => Math.Max(t.FontSize, Measure(t).Bottom - Measure(t).Top) + 8);
            float rightHeight = rows.Sum(row => Math.Max(row.Max(t => t.FontSize), row.Max(t => Measure(t).Bottom) - row.Min(t => Measure(t).Top)) + 8);
            float height = Math.Max(LinesHeight(middle), Math.Max(LinesHeight(left), rightHeight));
            void Place(PositionedText item, float x, float baseline, int align)
            {
                if (section.TextOffsets.TryGetValue((item.SourceTag ?? item.Tag) + "|" + (item.SourceText ?? item.Text), out float offset)) x += (align == 1 ? -1 : 1) * offset * item.FontSize;
                float width = Measure(item).Width, start = x - (align == 0 ? width / 2 : align == 1 ? width : 0);
                float minX = item.Tag is "XL" or "TL" ? section.LeftMargin : item.Tag is "XR" or "TR" || item.Signature != null || right.Contains(item) ? Width - section.RightMargin - rightWidth : middleLeft;
                float maxX = item.Tag is "XL" or "TL" ? section.LeftMargin + leftWidth : item.Tag is "XR" or "TR" || item.Signature != null || right.Contains(item) ? Width - section.RightMargin : middleRight;
                if (!float.IsFinite(x) || start < minX - 1 || start + width > maxX + 1)
                    throw Error(1, "页头文字偏移超出可用范围，未裁断内容");
                item.X = x; item.Alignment = align; item.Y = baseline; layout.Texts.Add(item);
            }
            void PlaceLines(List<PositionedText> items, float x, int align)
            {
                float y = top + (height - LinesHeight(items)) / 2;
                foreach (var item in items)
                {
                    var measure = Measure(item); float lineHeight = Math.Max(item.FontSize, measure.Bottom - measure.Top);
                    int itemAlign = middle.Contains(item) && item.Tag != "T" ? 0 : align;
                    float anchor = x;
                    if (itemAlign == 0) anchor = Math.Clamp(Width / 2f, middleLeft + measure.Width / 2, middleRight - measure.Width / 2);
                    Place(item, anchor, y - measure.Top, itemAlign); y += lineHeight + 8;
                }
            }
            PlaceLines(left, section.LeftMargin, -1);
            int titleAlign = config?.TitleAlignment == "Left" ? -1 : config?.TitleAlignment == "Right" ? 1 : 0;
            PlaceLines(middle, titleAlign == -1 ? middleLeft : middleRight, titleAlign);
            float rightY = top + (height - rightHeight) / 2;
            foreach (var row in rows)
            {
                float rowTop = row.Min(t => Measure(t).Top), rowBottom = row.Max(t => Measure(t).Bottom);
                float x = Width - section.RightMargin - row.Sum(t => Measure(t).Width) - (row.Count - 1) * gap / 2;
                foreach (var item in row) { Place(item, x, rightY - rowTop, -1); x += Measure(item).Width + gap / 2; }
                rightY += Math.Max(row.Max(t => t.FontSize), rowBottom - rowTop) + 8;
            }
            return top + height + 36;
        }
        private const string OpeningLyricPunctuationChars = "（(【[《〈“‘「『〔〖｛{";
        private const string TrailingLyricPunctuationChars = "，。！？、；：,.!?;:）)]｝}〉》”’」』】〕〗…—";
        private static string LyricCore(string text) => text.TrimEnd(TrailingLyricPunctuationChars.ToCharArray());
        private static string NormalizeLyricPunctuation(string text) => text
            .Replace('，', ',').Replace('、', ',').Replace('。', '.').Replace('！', '!').Replace('？', '?')
            .Replace('；', ';').Replace('：', ':').Replace('（', '(').Replace('）', ')').Replace('【', '[').Replace('】', ']')
            .Replace('｛', '{').Replace('｝', '}').Replace('〈', '<').Replace('〉', '>').Replace('《', '<').Replace('》', '>')
            .Replace("…", "...").Replace('—', '-');
        private static string LyricPunctuation(string text, string core) => NormalizeLyricPunctuation(text[core.Length..]);
        private static bool OpeningLyricPunctuation(string text) => text.Length > 0 && text.All(OpeningLyricPunctuationChars.Contains);
        private static string LyricHeadText(Cell cell, bool compact) => compact && OpeningLyricPunctuation(cell.Head) ? NormalizeLyricPunctuation(cell.Head) : cell.Head;
        private static float LyricHeadScale(Cell cell, bool compact) => compact && OpeningLyricPunctuation(cell.Head) ? .95f : 1;
        private static float LyricHeadWidthScale(Cell cell, bool compact) => compact && OpeningLyricPunctuation(cell.Head) ? .28f : 1;
        // Match the established closing-parenthesis clearance after a full-width lyric character.
        private static float RoundLyricGap(float size) => size * .53f;
        private static float LyricOpeningPunctuationGap(Cell cell, float size) =>
            cell.AdaptiveInkHead ? Math.Max(2, size * .06f) :
            cell.Head.EndsWith('（') || cell.Head.EndsWith('(') ? RoundLyricGap(size) : size * .06f;
        private static float ClosingRoundLeft(float coreRight, float size) => coreRight + RoundLyricGap(size);
        private static float LyricHeadRight(Cell cell, string firstLine, float size, TextMetrics metrics, bool compact)
        {
            if (!compact) return -25 - cell.HeadGap * size;
            float start = cell.LeftAligned ? size / 2 : metrics.Measure(LyricCore(firstLine), size) / 2;
            return -start - 2 - cell.HeadGap * size;
        }
        private static void DrawLyricHead(SKCanvas canvas, Cell cell, string firstLine, float x, float y, SKFont font, SKPaint ink, TextMetrics metrics, bool compact, List<ScoreCanvasRecording> parts=null,float anchor=0)
        {
            using var head = new SKFont(font.Typeface, font.Size * LyricHeadScale(cell, compact));
            void DrawHead(string value,float hx,float hy,int align)
            {float width=head.MeasureText(value,out var b);b.Offset(hx-(align==1?width:align==0?width/2:0),hy);b.Inflate(2,2);ScoreCanvasRecording.Split(canvas,parts,"label",value,b,anchor,(child, children)=>CanvasText(child,children,value,hx,hy,head,ink,align,anchor,"label"),inheritTransform:true);}
            if (cell.AdaptiveInkHead || compact && OpeningLyricPunctuation(cell.Head))
            {
                string text = LyricHeadText(cell, compact), core = LyricCore(firstLine);
                if (core.Length == 0) core = firstLine;
                float advance = font.MeasureText(core); font.MeasureText(core, out var coreBounds);
                head.MeasureText(text, out var headBounds);
                float coreLeft = x - (cell.LeftAligned ? font.Size / 2 : advance / 2) + coreBounds.Left;
                float right = coreLeft - LyricOpeningPunctuationGap(cell, font.Size) - cell.HeadGap * font.Size;
                float widthScale = LyricHeadWidthScale(cell, compact);
                canvas.Save(); canvas.Translate(right - headBounds.Right * widthScale, y); canvas.Scale(widthScale, 1);
                DrawHead(text, 0, 0, -1); canvas.Restore();
                return;
            }
            DrawHead(LyricHeadText(cell, compact), x + LyricHeadRight(cell, firstLine, font.Size, metrics, compact), y - (compact && OpeningLyricPunctuation(cell.Head) ? 0 : 3), 1);
        }
        private static float LyricPunctuationScale(string punctuation, bool compact) => compact ? .95f : 1;
        private static bool UseCompactLyricPunctuation(StructuredScoreRenderStyle style)
            => style?.Snapshot.CompactNoteLayout == true && !style.IsAdaptive;
        private static float LyricPunctuationWidthScale(bool compact) => compact ? .28f : 1;
        private static float LyricPunctuationGap(float size, bool compact) => compact ? size * .03f : 0;
        // 与实际绘制一致：正文对音符居中，标点悬挂但仍占右侧墨迹，不能漏量后与下一字碰撞。
        private static (float Left, float Right) LyricHorizontalExtent(Cell cell, string text, float size, TextMetrics metrics, bool compactPunctuation)
        {
            if (cell.Text is "/" or "@" or "") return (0, 0); // 源占位符不画字，也不参与歌词碰撞。
            var font = metrics.Font(size);
            if (cell.LeftAligned)
            {
                font.MeasureText(text, out var bounds);
                float headLeft = MeasureLyricHeadLeft(cell, text, size, metrics, compactPunctuation);
                return (Math.Max(headLeft, Math.Max(0, size / 2 - bounds.Left)), Math.Max(0, bounds.Right - size / 2));
            }
            string core = LyricCore(text);
            if (core.Length == 0) core = text;
            float width = font.MeasureText(core, out var coreBounds);
            float left = Math.Max(0, width / 2 - coreBounds.Left), right = Math.Max(0, coreBounds.Right - width / 2);
            string punctuation = LyricPunctuation(text, core);
            if (punctuation.Length > 0)
            {
                float widthScale = LyricPunctuationWidthScale(compactPunctuation);
                metrics.Font(size * LyricPunctuationScale(punctuation, compactPunctuation)).MeasureText(punctuation, out var bounds);
                float coreRight = coreBounds.Right - width / 2;
                float punctuationRight = compactPunctuation
                    ? (punctuation.StartsWith(')') ? ClosingRoundLeft(coreRight, size) : coreRight + LyricPunctuationGap(size, true)) + (bounds.Right - bounds.Left) * widthScale
                    : width / 2 + bounds.Right * widthScale;
                right = Math.Max(right, punctuationRight);
            }
            // Advance包含字面自带留白，碰撞检查必须用真实字形边界；否则标点安全量字又会把全曲撑宽。
            return (Math.Max(left, MeasureLyricHeadLeft(cell, text, size, metrics, compactPunctuation)), right);
        }
        private static float MeasureLyricHeadLeft(Cell cell, string text, float size, TextMetrics metrics, bool compact)
        {
            if (cell.Head.Length == 0) return 0;
            if (cell.AdaptiveInkHead || compact && OpeningLyricPunctuation(cell.Head))
            {
                string core = LyricCore(text); if (core.Length == 0) core = text;
                var coreFont = metrics.Font(size); float coreAdvance = coreFont.MeasureText(core); coreFont.MeasureText(core, out var coreBounds);
                metrics.Font(size * LyricHeadScale(cell, compact)).MeasureText(LyricHeadText(cell, compact), out var headBounds);
                float coreLeft = -(cell.LeftAligned ? size / 2 : coreAdvance / 2) + coreBounds.Left;
                float right = coreLeft - LyricOpeningPunctuationGap(cell, size) - cell.HeadGap * size;
                float left = right - (headBounds.Right - headBounds.Left) * LyricHeadWidthScale(cell, compact);
                return Math.Max(0, -left);
            }
            float advance = metrics.Font(size * LyricHeadScale(cell, compact)).MeasureText(LyricHeadText(cell, compact), out var bounds);
            return Math.Max(0, -LyricHeadRight(cell, text, size, metrics, compact) + advance - bounds.Left);
        }
        private static void DrawProjectionLyric(SKCanvas canvas, string text, float x, float y, SKFont font, SKPaint ink, bool compactPunctuation, List<ScoreCanvasRecording> parts = null, float anchorY = 0, bool legacyLyricPunctuation = false)
        {
            string core = LyricCore(text);
            if (core.Length == 0) { CanvasText(canvas, parts, text, x, y, font, ink, 0, anchorY); return; }
            // 字对音符居中，尾随标点挂在字右侧，不让“哉，”的整组宽度把“哉”挤偏。
            CanvasText(canvas, parts, core, x, y, font, ink, 0, anchorY);
            string punctuation = LyricPunctuation(text, core);
            if (punctuation.Length > 0)
            {
                // 尾随标点半角化并作为附属小字，不用一个正文全角格撑大全曲，也不压缩正文。
                using var punctuationFont = new SKFont(font.Typeface, font.Size * LyricPunctuationScale(punctuation, compactPunctuation));
                float originX = x + font.MeasureText(core) / 2;
                if (compactPunctuation)
                {
                    float advance = font.MeasureText(core, out var coreBounds);
                    punctuationFont.MeasureText(punctuation, out var punctuationBounds);
                    float left = punctuation.StartsWith(')') ? ClosingRoundLeft(coreBounds.Right - advance / 2, font.Size)
                        : coreBounds.Right - (legacyLyricPunctuation ? 0 : advance / 2) + LyricPunctuationGap(font.Size, true);
                    originX = x + left - punctuationBounds.Left * LyricPunctuationWidthScale(true);
                }
                canvas.Save(); canvas.Translate(originX, y);
                canvas.Scale(LyricPunctuationWidthScale(compactPunctuation), 1);
                CanvasText(canvas, parts, punctuation, 0, 0, punctuationFont, ink, -1, anchorY); canvas.Restore();
            }
        }
        private static List<string> WrapCell(Cell cell, SKFont font, float maxWidth, TextMetrics metrics = null)
        {
            var output = new List<string>();
            foreach (string input in cell.Lines)
            { string line = ""; foreach (var rune in input.EnumerateRunes()) { string next = rune.ToString(); if (line.Length > 0 && (metrics?.Measure(line + next, font.Size) ?? font.MeasureText(line + next)) > maxWidth) { output.Add(line); line = ""; } line += next; } output.Add(line); }
            return output;
        }
        // 和弦不是歌词单元：/是转位低音，不能按歌词空位处理；兼容bE与Eb两种写法。
        private static string NormalizeChord(string text) => Regex.Replace(text,
            @"(?<edge>^|[/|])(?<before>[b#♭♯]?)(?<root>[A-G])(?<after>[b#♭♯]?)",
            m => m.Groups["edge"].Value + m.Groups["root"].Value +
                (m.Groups["before"].Value + m.Groups["after"].Value).Replace("b", "♭").Replace("#", "♯"),
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private static IEnumerable<string> ChordRuns(string text)
        {
            int start = 0;
            for (int i = 0; i < text.Length; i++)
                if (text[i] is '♭' or '♯' or '♮')
                {
                    if (i > start) yield return text[start..i];
                    yield return text[i].ToString(); start = i + 1;
                }
            if (start < text.Length) yield return text[start..];
        }
        private static bool ChordAccidental(string run) => run is "♭" or "♯" or "♮";
        private static float AnnotationMeasure(string text, SKFont font, bool chord) => chord
            ? ChordRuns(text).Sum(run => ChordAccidental(run) ? font.Size * .45f : font.MeasureText(run))
            : font.MeasureText(text);
        private static List<string> WrapAnnotation(string text, SKFont font, float maxWidth, bool chord)
        {
            var output = new List<string>();
            foreach (string input in text.Split('|'))
            {
                string line = "";
                foreach (var rune in input.EnumerateRunes())
                {
                    string next = rune.ToString();
                    if (line.Length > 0 && AnnotationMeasure(line + next, font, chord) > maxWidth)
                    { output.Add(line); line = ""; }
                    line += next;
                }
                output.Add(line);
            }
            return output;
        }
        private static void DrawChord(SKCanvas canvas, string text, float x, float y, SKFont font, SKPaint ink, SKPaint line)
        {
            x -= AnnotationMeasure(text, font, true) / 2;
            foreach (string run in ChordRuns(text))
            {
                if (ChordAccidental(run))
                {
                    float width = font.Size * .45f;
                    canvas.Save(); canvas.Translate(x + width / 2, y - font.Size * .18f); canvas.Scale(font.Size / 43 * .8f);
                    Accidental(canvas, run, 0, 0, ink, line); canvas.Restore(); x += width;
                }
                else { canvas.DrawText(run, x, y, font, ink); x += font.MeasureText(run); }
            }
        }
        private static float LyricLineScale(Verse verse, List<Note> notes) => Math.Max(1, notes
            .Where(n => n.LyricIndex >= 0 && n.LyricIndex < verse.Cells.Count)
            .Select(n => verse.Cells[n.LyricIndex]).Where(c => c.Text is not "/" and not "@" and not "")
            .Select(c => c.Scale).DefaultIfEmpty(1).Max());
        private static Layout Position(Score score, SKFont words, CancellationToken ct, bool compact = false)
        {
            using var metrics = new TextMetrics(words.Typeface);
            return PositionCore(score, words, ct, compact, metrics);
        }
        private static bool IsEmptyPositionAnchor(Note note, Section section) => note.Invisible && note.LyricIndex < 0 &&
            !AnnotationTexts(note, section).Any() && note.Grace.Count == 0 && note.Marks.Count == 0 && note.Repeat.Length == 0 && note.Hairpin == '\0';
        private static void SetUniformLyricWrapWidths(Score score, StructuredScoreRenderSnapshot config)
        {
            const float outputScale = 1920f / 1800f;
            foreach (var section in score.Sections)
            foreach (var system in section.Blocks.OfType<SystemRow>())
            foreach (var voice in system.Voices.Concat(system.Segments.Select(s => s.Voice)))
            {
                var notes = voice.Notes.Where(n => !n.Bar && !IsEmptyPositionAnchor(n, section)).ToArray();
                float column = Math.Max(config.NoteSizePx * section.Ratio("q", 1.1f), config.LyricSizePx * section.Ratio("c", 1.1f)) / outputScale;
                foreach (var verse in voice.Lyrics)
                for (int i = 0; i < notes.Length; i++)
                {
                    int index = notes[i].LyricIndex;
                    if (index < 0 || index >= verse.Cells.Count) continue;
                    var cell = verse.Cells[index];
                    string core = LyricCore(cell.Text);
                    if (core.EnumerateRunes().Count() <= 1) continue;
                    int next = i + 1;
                    while (next < notes.Length && (notes[next].LyricIndex < 0 || notes[next].LyricIndex >= verse.Cells.Count || verse.Cells[notes[next].LyricIndex].Text is "/" or "@" or "")) next++;
                    // 英文长词/一音多字只在自己的歌词槽内续行。利用后续空歌词列，
                    // 不再用一个长词的宽度撑大全曲所有音符列；末尾可用的延音列同样计算。
                    // 附点音上的显式双字词共用一个音位。长词及手动分行继续按槽宽测量。
                    bool dottedPair = config.CompactNoteLayout && notes[i].Dots > 0 && cell.Grouped &&
                        core.Length == 2 && core.All(c => c >= '\u3400' && c <= '\u9fff');
                    cell.HorizontalWrapWidth = dottedPair
                        ? 360
                        : Math.Min(360, Math.Max(column, column * Math.Max(1, next - i)));
                }
            }
        }
        private static float MeasureUniformNoteColumn(Section section, SKFont words, SKFont numbers, TextMetrics metrics, StructuredScoreRenderSnapshot config, bool renderChords, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            float noteSize = config.NoteSizePx / outputScale * section.Ratio("q", 1.1f);
            float lyricSize = config.LyricSizePx / outputScale * section.Ratio("c", 1.1f);
            float gap = config.NoteColumnGapPx / outputScale ?? 8;
            float column = config.CompactNoteLayout ? 0 : Math.Max(noteSize, lyricSize) + 12;
            foreach (var system in section.Blocks.OfType<SystemRow>())
            foreach (var voice in system.Voices.Concat(system.Segments.Select(s => s.Voice)))
            {
                float previousNoteRight = 0;
                var previousLyricRights = new Dictionary<Verse, (float Right, int Column)>();
                int noteColumn = 0;
                foreach (var note in voice.Notes.Where(n => !n.Bar))
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsEmptyPositionAnchor(note, section)) continue;
                    noteColumn++;
                    var extent = NoteHorizontalExtent(note, numbers, noteSize / Size, config.CompactNoteLayout);
                    column = Math.Max(column, previousNoteRight + extent.Left + gap);
                    previousNoteRight = extent.Right;
                    if (renderChords && !section.HideChords && note.Chord.Length > 0)
                        column = Math.Max(column, AnnotationMeasure(note.Chord, metrics.Font(43.2f * section.Ratio("hx")), true) + gap);
                    foreach (var verse in voice.Lyrics)
                    {
                        float left = 0, right = 0;
                        if (note.LyricIndex >= 0 && note.LyricIndex < verse.Cells.Count)
                        {
                            var cell = verse.Cells[note.LyricIndex]; float size = lyricSize * cell.Scale;
                            foreach (string line in metrics.Wrap(cell, size, 360))
                            {
                                var ink = LyricHorizontalExtent(cell, line, size, metrics, config.CompactNoteLayout && !section.StandardLyricPunctuation);
                                left = Math.Max(left, ink.Left); right = Math.Max(right, ink.Right);
                            }
                        }
                        // 歌词与数字在不同的高度，分别校验相邻边界，再取全曲统一列距。
                        // 空歌词槽不画字。长尾词/标点不能因后面有无词延音就扩大整曲列距；
                        // 两个实际歌词之间按所跨列数分摊占位，首尾独立由小节边缘量字保证完整。
                        if (left > 0 || right > 0)
                        {
                            if (previousLyricRights.TryGetValue(verse, out var previous))
                                column = Math.Max(column, (previous.Right + left + gap) / (noteColumn - previous.Column));
                            previousLyricRights[verse] = (right, noteColumn);
                        }
                    }
                }
            }
            return (float)Math.Ceiling(column);
        }
        private static (float Left, float Right) NoteHorizontalExtent(Note note, SKFont numbers, float factor, bool compactLayout = false)
        {
            if (note.Symbol == "|/") return (0, 0);
            if (note.Bar)
                return ((note.Symbol.StartsWith(':') ? 16 : 2)*factor,
                    (note.Symbol.EndsWith(':') ? 24 : note.Symbol.Length>1 ? 14 : 2)*factor);
            if (note.Invisible) return (0, 0);
            float half = (numbers?.MeasureText(note.Symbol) ?? Size) * factor / 2;
            float left = half, right = half;
            if (note.Symbol == "-") left = right = 12 * factor;
            if (note.Accidental.Length > 0) left = Math.Max(left, compactLayout ? half + 18.4f * factor : 44 * factor);
            if (note.Dots > 0) right = Math.Max(right, (26 + (note.Dots - 1) * 10) * factor);
            if (note.Marks.Contains("zkh")) left = Math.Max(left, 33 * factor);
            if (note.Marks.Contains("ykh")) right = Math.Max(right, 33 * factor);
            // 倚音在DrawAnnotations中以25px绘制，不随主音字号再缩放。
            if (note.Grace.Count > 0)
            {
                if (note.GraceAfter) right = Math.Max(right, 32 + (note.Grace.Count - 1) * 30 + 16);
                else left = Math.Max(left, note.Grace.Count * 32 + 16);
            }
            return (left, right);
        }
        private static float ArcDepthOffset(Arc arc) => arc.Depth * 17;
        private static List<Note> ArcCoveredNotes(List<Note> notes, Arc arc, Section section = null)
        {
            int start = notes.IndexOf(arc.Start), end = notes.IndexOf(arc.End);
            start = start < 0 ? 0 : start; end = end < 0 ? notes.Count - 1 : end;
            bool Annotation(Note note) => section?.SafeAnnotationLayout == true &&
                !note.Comment.Contains("副歌") && (note.Marks.Any(m => m is not ("zkh" or "ykh")) || AnnotationTexts(note, section).Any());
            // A key/meter attached to the adjacent bar may extend over the arc's first/last
            // note even though that bar is outside the musical endpoints. It affects ink
            // clearance only, never the authored arc or its source mapping.
            if (start > 0 && Annotation(notes[start - 1])) start--;
            if (end + 1 < notes.Count && Annotation(notes[end + 1])) end++;
            return notes.Skip(start).Take(Math.Max(0, end - start + 1)).Where(note => !note.Bar || Annotation(note)).ToList();
        }
        private static Layout PositionCore(Score score, SKFont words, CancellationToken ct, bool compact, TextMetrics metrics, StructuredScoreRenderSnapshot config = null, SKFont noteFont = null,SKTypeface titleFace=null, bool legacyEndingLayout = false, bool legacyLowDotLayout = false, bool legacyLyricPunctuation = false, bool legacyArcLayout = false, bool compactPageLayout = false, bool adaptive = false, int adaptiveVariant = 0)
        {
            const float outputScale=1920f/1800f;
            float ProjectionBodySize=config?.LyricSizePx/outputScale ?? ExtendedScoreNotationRenderer.ProjectionBodySize;
            float ProjectionNoteSize=config?.NoteSizePx/outputScale ?? ExtendedScoreNotationRenderer.ProjectionBodySize;
            float ProjectionTextSize=config?.HeaderTextSizePx/outputScale ?? ExtendedScoreNotationRenderer.ProjectionTextSize;
            float ProjectionLyricStep=config?.LyricLineGapPx/outputScale ?? ExtendedScoreNotationRenderer.ProjectionLyricStep;
            float ProjectionLyricOffset=config?.NoteLyricGapPx/outputScale ?? ExtendedScoreNotationRenderer.ProjectionLyricOffset;
            // 页头和正文按同一快照测量；新版大字独立定义紧凑间距，不从字号推导空隙。
            var layout = new Layout(); float y = compact ? config?.MarginTopPx/outputScale ?? 32 : 80; float right = compact ? Left : Right;
            bool uniform = compact && config?.UniformNoteSpacing == true;
            if (uniform)
            {
                float column = score.Sections.Select(section => section.UniformColumnWidth > 0 ? section.UniformColumnWidth : MeasureUniformNoteColumn(section, words, noteFont, metrics, config, !section.HideChords, ct)).DefaultIfEmpty().Max();
                foreach (var section in score.Sections) section.UniformColumnWidth = column;
                layout.NoteColumnWidth = column;
            }
            var noteOrder = score.Sections.SelectMany(s => s.Blocks.OfType<SystemRow>()).SelectMany(s => s.Voices.Concat(s.Segments.Select(t => t.Voice))).SelectMany(v => v.Notes)
                .Select((n, index) => (n, index)).ToDictionary(p => p.n, p => p.index);
            foreach (var section in score.Sections)
            {
                bool firstSection = ReferenceEquals(section, score.Sections[0]);
                float sectionStart = y;
                int firstText = layout.Texts.Count;
                float left = section.LeftMargin; right = compact ? section.RightMargin : Right;
                words.Size = (compact ? ProjectionBodySize : LyricSize) * section.Ratio("c", 1.1f);
                float labelWidth = section.Blocks.OfType<SystemRow>().SelectMany(s => s.Voices).SelectMany(v => v.Lyrics)
                    .Select(v => metrics.Measure(v.Label, words.Size) + Math.Max(0, v.LabelGap) * words.Size).DefaultIfEmpty().Max();
                // 节号宽度只参与既有行首容量，不改变当前分行；最终安全边距由统一墨迹约束处理。
                left = Math.Max(left, labelWidth + (uniform ? 7 : 32));
                float voiceHeaderSize = (compact ? ProjectionTextSize : 32) * section.Ratio("w");
                float voiceHeaderInset = section.SafeHorizontalInk ? section.Blocks.OfType<SystemRow>()
                    .SelectMany(r => r.Voices).Where(v => v.Header.Length > 0)
                    .Select(v => metrics.Measure(v.Header, voiceHeaderSize) + 16).DefaultIfEmpty().Max() : 0;
                float voiceHeaderLeft = left;
                left += voiceHeaderInset;
                if (left + right > Width - 100) throw Error(1, "歌词节号或注释过宽，无法完整显示");
                y += (section.TopMargin - 30) * 1.8f;
                if (compact)
                {
                    y = PositionCompactHeader(layout, section, y, words.Typeface, titleFace, config, ct);
                }
                else
                {
                    foreach (var header in section.Header) { layout.Texts.Add(new() { Tag = header.Tag, Text = header.Text, Y = y + (header.Tag == "T" ? 60 : 32) }); y += header.Tag == "T" ? 82 : 43; }
                    if (section.Key.Length > 0) { layout.Texts.Add(new() { Tag = "W", Text = section.Key + "    " + section.Beat + "    " + section.Tempo, Y = y + 32 }); y += 65; }
                }
                if(config!=null)y+=config.HeaderGapPx/outputScale;
                float adaptiveInset = adaptive && section.TightAdaptiveLayout
                    ? MeasureAdaptiveLeadingInset(section, metrics, noteFont, config, ct) : 0;
                bool firstBand = true;
                foreach (var block in section.Blocks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (block is PageBreak) { layout.PageBreaks.Add(layout.Bands.Count); continue; }
                    if (block is FreeText free)
                    {
                        using var freeFont = new SKFont(words.Typeface, (compact ? ProjectionTextSize : 32) * section.Ratio("w"));
                        float offset = free.Offset * freeFont.Size;
                        if (!float.IsFinite(offset) || Math.Abs(offset) > Width / 2) throw Error(1, "文字行偏移超出可显示范围");
                        foreach (var line in WrapCell(new Cell { Text = free.Text }, freeFont, Width - left - right - Math.Max(0, offset)))
                        {
                            float top = firstBand && !firstSection ? sectionStart : y;
                            layout.Texts.Add(compact && config != null
                                ? new() { Tag = "W", Text = line, Y = y + freeFont.Size, X = left + offset, FontSize = freeFont.Size, Alignment = -1 }
                                : new() { Tag = "W", Text = line, Y = y + freeFont.Size, XOffset = offset });
                            y += freeFont.Size * 1.35f;
                            layout.Bands.Add((top, y)); firstBand = false;
                        }
                        continue;
                    }
                    var system = (SystemRow)block;
                    if (system.Voices.All(v => v.Hidden)) continue;
                    foreach (var voice in system.Voices)
                    {
                        int measure = voice.Anchor?.Measure ?? 0, ordinal = 0; Time time = voice.Anchor?.Start ?? Time.Zero;
                        foreach (var n in voice.Notes)
                        { n.Measure = measure; n.Start = time; n.Ordinal = ordinal++; if (n.Bar && !n.NoSplit && (time.Value > 0 || ordinal > 1)) { measure++; time = Time.Zero; ordinal = 0; } else time += n.Duration; }
                        // 弱起小节靠齐完整小节尾部，各声部独立求缺拍；只用于本段第一小节。
                        if (voice.Anchor == null && ReferenceEquals(system, section.Blocks.OfType<SystemRow>().First()))
                        {
                            var first = voice.Notes.Where(n => n.Measure == 0).ToList(); var last = first.LastOrDefault();
                            if (last?.Bar == true && !last.NoSplit)
                            {
                                Time duration = first.Aggregate(Time.Zero, (sum, n) => sum + n.Duration);
                                Time full = Time.Make(first[0].BeatCount * 4, first[0].BeatUnit);
                                if (duration.CompareTo(Time.Zero) > 0 && duration.CompareTo(full) < 0)
                                    foreach (var n in first) n.Start += full - duration;
                            }
                        }
                    }
                    foreach (var segment in system.Segments)
                    {
                        int measure = segment.Anchor.Measure, ordinal = 0; Time time = segment.Anchor.Start;
                        foreach (var n in segment.Voice.Notes) { n.Measure = measure; n.Start = time; n.Ordinal = ordinal++; if (n.Bar && !n.NoSplit) { measure++; time = Time.Zero; ordinal = 0; } else time += n.Duration; }
                    }
                    var allVoices = system.Voices.Concat(system.Segments.Select(t => t.Voice)).ToList();
                    var voicesById = allVoices.ToDictionary(v => v.Id);
                    var notesByMeasure = allVoices.SelectMany(v => v.Notes).ToLookup(n => n.Measure);
                    int measures = allVoices.Max(v => v.Notes.Max(n => n.Measure)) + 1;
                    var widths = new float[measures]; var adaptiveMeasures = adaptive ? new AdaptiveSpringMeasure[measures] : null; var slots = new Dictionary<int, List<(Time Start, int Order, float X, float Width)>>();
                    for (int m = 0; m < measures; m++)
                    {
                        var notes = notesByMeasure[m].ToList();
                        if (adaptive)
                        {
                            adaptiveMeasures[m] = MeasureAdaptiveSprings(notes, voicesById, section, metrics, noteFont, config, ct);
                            widths[m] = adaptiveMeasures[m].IdealWidth; slots[m] = adaptiveMeasures[m].IdealSlots;
                            if (adaptiveMeasures[m].MinimumWidth > Width - left - right) throw Error(1, "单小节实际墨迹超过智能版可用宽度");
                            continue;
                        }
                        var notesBySlot = notes.ToLookup(n => (n.Start, Order: SlotOrder(n)));
                        var keys = notes.Select(n => (n.Start, Order: SlotOrder(n))).Distinct().OrderBy(k => k.Start).ThenBy(k => k.Order).ToList();
                        var values = new List<(Time, int, float, float)>();
                        var inkExtents = new List<(float Left, float Right)>();
                        var noteInkExtents = new List<(float Left, float Right, bool Bar)>(); float x = 0;
                        foreach (var key in keys)
                        {
                            float w = compact ? 12 : 58;
                            float lyricLeft = 0, lyricRight = 0;
                            foreach (var n in notesBySlot[key])
                            {
                                w = Math.Max(w, (compact ? n.Bar ? 12 : n.Beams > 0 || n.Symbol == "-" ? 34 : 40 : 58) + n.Dots * (compact ? 8 : 10) + n.Accidental.Length * 15 + n.Grace.Count * 24);
                                float glyphScale = (compact ? ProjectionNoteSize / Size : 1) * section.Ratio("q", 1.1f);
                                if (glyphScale > (compact ? ProjectionNoteSize / Size : 1))
                                    w = Math.Max(w, (n.Bar ? 18 : 40 + n.Dots * 10 + n.Accidental.Length * 20) * glyphScale);
                                if (n.Chord.Length > 0 && !section.HideChords)
                                    w = Math.Max(w, AnnotationMeasure(n.Chord, metrics.Font((compact ? 43.2f : LyricSize) * section.Ratio("hx")), true) + 18);
                                if (n.LyricIndex >= 0)
                                    foreach (var verse in voicesById[n.Voice].Lyrics.Where(v => v.Cells.Count > n.LyricIndex))
                                    {
                                        var cell = verse.Cells[n.LyricIndex];
                                        float size = words.Size * cell.Scale;
                                        foreach (string text in metrics.Wrap(cell, size, 360))
                                        {
                                            float padding = compact ? 4 : 18;
                                            // 长歌词组从音符左半字处起画，不是以整个组居中；左右占位必须跟绘制一致。
                                            if (uniform || section.SafeHorizontalInk)
                                            {
                                                var ink = LyricHorizontalExtent(cell, text, size, metrics, config.CompactNoteLayout && !section.StandardLyricPunctuation);
                                                lyricLeft = Math.Max(lyricLeft, ink.Left + padding / 2);
                                                lyricRight = Math.Max(lyricRight, ink.Right + padding / 2);
                                            }
                                            else if (cell.LeftAligned)
                                            {
                                                float width = metrics.Measure(text, size);
                                                lyricLeft = Math.Max(lyricLeft, size / 2 + padding / 2);
                                                lyricRight = Math.Max(lyricRight, width - size / 2 + padding / 2);
                                            }
                                            else if (compact && !legacyLyricPunctuation && LyricCore(text).Length < text.Length)
                                            {
                                                // 非等宽旧版同样给尾标点的真实墨迹留位，不能只量正文后让“主！祢”碰撞。
                                                var ink = LyricHorizontalExtent(cell, text, size, metrics, config?.CompactNoteLayout == true && !section.StandardLyricPunctuation);
                                                lyricLeft = Math.Max(lyricLeft, ink.Left + padding / 2);
                                                lyricRight = Math.Max(lyricRight, ink.Right + padding / 2);
                                            }
                                            else
                                            {
                                                float width = metrics.Measure(compact ? LyricCore(text) : text, size);
                                                lyricLeft = Math.Max(lyricLeft, (width + padding) / 2);
                                                lyricRight = Math.Max(lyricRight, (width + padding) / 2);
                                            }
                                        }
                                    }
                            }
                            if(config!=null && noteFont!=null) foreach(var n in notesBySlot[key].Where(n=>!n.Bar&&!n.Invisible)) w=Math.Max(w,noteFont.MeasureText(n.Symbol)*ProjectionNoteSize/Size*section.Ratio("q",1.1f)+12);
                            float slotLeft = Math.Max(w / 2, lyricLeft), slotRight = Math.Max(w / 2, lyricRight);
                            if (uniform)
                            {
                                // 一份谱文共用列宽；小节线独立固定占位，不把时长/无歌词/附点变成窄音符列。
                                bool barOnly = notesBySlot[key].All(n => n.Bar);
                                // 无时值、无歌词、无可见注释的隐藏定位符不是可读音符；
                                // 保留锚点身份与固定小间隙，不能让它占一整列并把源Q挤成额外显示行。
                                bool anchorOnly = notesBySlot[key].All(n => IsEmptyPositionAnchor(n, section));
                                slotLeft = slotRight = barOnly || anchorOnly ? 6 : section.UniformColumnWidth / 2;
                                if (compactPageLayout && notesBySlot[key].All(n => n.Symbol == "-" && n.LyricIndex < 0 &&
                                    n.Comment.Length == 0 && n.Grace.Count == 0 && n.Marks.Count == 0 &&
                                    n.Accidental.Length == 0 && (section.HideChords || n.Chord.Length == 0)))
                                {
                                    // 无词延音只收紧横向占位，仍保留每拍的独立音位和原时值。
                                    // 有词、显式@、注释或装饰继续完整列宽；量字与绘图共用这些坐标。
                                    float factor = ProjectionNoteSize / Size * section.Ratio("q", 1.1f);
                                    float sustainHalf = Math.Max(section.UniformColumnWidth * .25f,
                                        notesBySlot[key].Max(n => Math.Max(NoteHorizontalExtent(n, noteFont, factor, true).Left,
                                            NoteHorizontalExtent(n, noteFont, factor, true).Right)) + 2);
                                    slotLeft = slotRight = Math.Min(slotLeft, sustainHalf);
                                }
                                if (barOnly)
                                    foreach (var bar in notesBySlot[key])
                                    {
                                        var ink = NoteHorizontalExtent(bar, noteFont, ProjectionNoteSize / Size * section.Ratio("q", 1.1f), config.CompactNoteLayout);
                                        slotLeft = Math.Max(slotLeft, ink.Left + 2); slotRight = Math.Max(slotRight, ink.Right + 2);
                                    }
                            }
                            float inkLeft = lyricLeft, inkRight = lyricRight;
                            float noteInkLeft = 0, noteInkRight = 0;
                            if (uniform || section.SafeHorizontalInk) foreach (var n in notesBySlot[key])
                            {
                                var ink = NoteHorizontalExtent(n, noteFont, ProjectionNoteSize / Size * section.Ratio("q", 1.1f), config.CompactNoteLayout);
                                inkLeft = Math.Max(inkLeft, ink.Left); inkRight = Math.Max(inkRight, ink.Right);
                                noteInkLeft = Math.Max(noteInkLeft, ink.Left); noteInkRight = Math.Max(noteInkRight, ink.Right);
                            }
                            bool isBar = notesBySlot[key].All(n => n.Bar);
                            if (section.SafeHorizontalInk)
                            {
                                // Each slot owns asymmetric ink, not a symmetric digit half-cell.
                                slotLeft = Math.Max(slotLeft, noteInkLeft + 3);
                                slotRight = Math.Max(slotRight, noteInkRight + 3);
                            }
                            if ((uniform || section.SafeHorizontalInk) && values.Count > 0 && (section.SafeHorizontalInk || isBar || noteInkExtents[^1].Bar))
                            {
                                // 附点可能超出音符半列。只在小节线边缘补真实安全间隙，
                                // 不改相邻音符的共享列宽，不能让附点贴到下一条小节线。
                                float required = values[^1].Item3 + noteInkExtents[^1].Right + 2 - (x + slotLeft - noteInkLeft);
                                if (required > 0) slotLeft += required;
                            }
                            noteInkExtents.Add((noteInkLeft, noteInkRight, isBar));
                            inkExtents.Add((inkLeft, inkRight));
                            w = slotLeft + slotRight;
                            values.Add((key.Start, key.Order, x + slotLeft, w)); x += w;
                        }
                        if (uniform && values.Count > 0)
                        {
                            // 每个时间槽的实际墨迹都参与小节边缘测量，尤其末音后的长歌词组。
                            // 局部边缘留白不扩大整曲列距，也不以末尾小节线代替文字右界。
                            float leading = values.Select((slot,i)=>inkExtents[i].Left-slot.Item3+2).Max();
                            float trailing = values.Select((slot,i)=>slot.Item3+inkExtents[i].Right-x+2).Max();
                            if (leading > 0) { for (int i = 0; i < values.Count; i++) { var slot = values[i]; values[i] = (slot.Item1, slot.Item2, slot.Item3 + leading, slot.Item4); } x += leading; }
                            x += Math.Max(0, trailing);
                        }
                        // 等宽模式的小节线已有独立时间槽，音符列也已含安全间距。
                        // 再追加旧布局的12px尾空白会重复计宽，使本来完整的一条源Q多出续行。
                        // 实际末音/歌词/双小节线超出槽位时，由上方墨迹边界补足，不裁断。
                        widths[m] = x + (uniform ? 0 : compact ? 12 : 20); slots[m] = values;
                        if (x > Width - left - right) throw Error(1, "单小节含过宽歌词或过多音符，不能无损排版");
                    }
                    bool naturalWidth = system.Voices[0].WidthTag.Contains('!');
                    var balancedEnds = adaptive && !naturalWidth
                        ? BalanceAdaptiveMeasures(adaptiveMeasures, Width - left - right, system, score.Arcs, adaptiveVariant, ct, adaptiveInset)
                        : compact && !naturalWidth ? BalanceSystemMeasures(widths, Width - left - right) : null;
                    for (int from = 0; from < measures;)
                    {
                        if (adaptive && !naturalWidth)
                        {
                            int end = balancedEnds[from];
                            ApplyAdaptiveSprings(adaptiveMeasures, from, end, Width - left - right, config.MaximumHorizontalExpansion, end == measures, widths, slots, adaptiveInset);
                        }
                        int to = from; float total = 0;
                        // Adaptive springs already prove capacity for the complete planned row.
                        // Summing its rounded float cells a second time can exceed capacity by
                        // a fraction of a pixel and accidentally turn the last measure into a tail row.
                        while (to < measures && (adaptive && !naturalWidth ? to < balancedEnds[from] :
                            total + widths[to] <= Width - left - right && (balancedEnds == null || to < balancedEnds[from])))
                            total += widths[to++];
                        if (to == from) throw Error(1, "小节宽度超出限制");
                        // 大字版等宽列仍先按统一列宽测量；仅在整条显示行级别伸展，
                        // 让各行右边界对齐。普通非紧凑等宽快照继续保留自然宽度。
                        float expand = adaptive || naturalWidth || (uniform && !compact) ? 1 : (Width - left - right) / Math.Max(1, total);
                        if (config?.MaximumHorizontalExpansion > 0)
                            expand = Math.Min(expand, config.MaximumHorizontalExpansion);
                        float origin = left;
                        if (compact && !naturalWidth && !adaptive)
                        {
                            // 行首不能随整行伸展比例移动：不同和弦/附点曾把第二行推到右边。
                            // 仅固定第一个时间槽；弱起、多声部和临时声部仍共用完整时间线。
                            float firstSlot = slots[from][0].X;
                            float inset = Math.Max(words.Size, ProjectionNoteSize * section.Ratio("q", 1.1f)) / 2;
                            foreach (var n in notesByMeasure[from].Where(n => n.Start == slots[from][0].Start && SlotOrder(n) == slots[from][0].Order))
                            {
                                if (!n.GraceAfter && n.Grace.Count > 0) inset = Math.Max(inset, n.Grace.Count * 32 + 16);
                                if (n.Accidental.Length > 0) inset = Math.Max(inset, 55 * ProjectionNoteSize / Size * section.Ratio("q", 1.1f));
                            }
                            foreach (var n in notesByMeasure[from].Where(n => n.Start == slots[from][0].Start && SlotOrder(n) == slots[from][0].Order && n.LyricIndex >= 0))
                                foreach (var verse in voicesById[n.Voice].Lyrics.Where(v => v.Cells.Count > n.LyricIndex))
                                {
                                    var cell = verse.Cells[n.LyricIndex];
                                    float size = words.Size * cell.Scale;
                                    if (cell.LeftAligned) inset = Math.Max(inset, size / 2 + 2);
                                    else foreach (string text in metrics.Wrap(cell, size, 360))
                                        inset = Math.Max(inset, section.SafeHorizontalInk
                                            ? LyricHorizontalExtent(cell, text, size, metrics, config.CompactNoteLayout && !section.StandardLyricPunctuation).Left + 2
                                            : metrics.Measure(LyricCore(text), size) / 2 + 2);
                                }
                            expand = (Width - left - right - inset) / Math.Max(1, total - firstSlot);
                            if (config?.MaximumHorizontalExpansion > 0)
                                expand = Math.Min(expand, config.MaximumHorizontalExpansion);
                            origin = left + inset - firstSlot * expand;
                        }
                        float systemTop = firstBand && !firstSection ? sectionStart : y; firstBand = false;
                        foreach (var voice in system.Voices)
                        {
                            if (voice.Hidden) continue;
                            var notes = voice.Notes.Where(n => n.Measure >= from && n.Measure < to).ToList(); if (notes.Count == 0) continue;
                            if (section.SafeAnnotationLayout)
                            {
                                float noteTop = notes.Max(n => NoteAboveInk(n, section));
                                float markTop = notes.Where(n => !n.Bar).Select(n => NoteAboveInk(n, section)).DefaultIfEmpty().Max();
                                foreach (var note in notes)
                                { note.AnnotationNoteTop = noteTop; note.AnnotationNoteTopWithoutBars = markTop; }
                            }
                            var segments = system.Segments.Where(t => t.Anchor.Voice == voice.Id && t.Voice.Notes.Any(n => n.Measure >= from && n.Measure < to)).ToList();
                            float above = segments.Where(t => !t.Below).Sum(t => 135 + Math.Max(0, t.Height) * 8 + TopSpace(t.Voice.Notes, section) * .3f);
                            float below = segments.Where(t => t.Below).Sum(t => 135 + Math.Max(0, t.Height) * 8);
                            int firstNote = noteOrder[notes[0]], lastNote = noteOrder[notes[^1]];
                            var rowArcs = compact ? score.Arcs.Where(a => a.Start.Voice == voice.Id && noteOrder[a.Start] <= lastNote && noteOrder[a.End] >= firstNote).ToList() : score.Arcs;
                            float arcSpace = rowArcs.Select(a => 8 + a.Depth * 17 + (a.Tuplet > 0 ? compact ? 72 : 29 : 0)).DefaultIfEmpty(5).Max();
                            if (compact && rowArcs.Count > 0) arcSpace += 12; // 曲线的实际顶点也位于本系统band内。
                            float arcClearance = 0;
                            float adaptiveArcTop = 0;
                            if (compact && !legacyArcLayout && rowArcs.Count > 0)
                            {
                                // Measure the note ink, not the chorus caption or the taller barlines.
                                // The first slur is only 8 logical pixels above it; nested arcs retain 17px separation.
                                arcClearance = TopSpace(notes.Where(n => !n.Bar).ToList(), section, excludeChorusLabel: true, measureNoteInk: true);
                                using var arcFont = new SKFont(words.Typeface, 43.2f * section.Ratio("zs"));
                                arcFont.MeasureText("0123456789", out var tupletBounds);
                                arcSpace = rowArcs.Max(a => 8 + ArcDepthOffset(a) + Math.Max(22.75f,
                                    a.Tuplet > 0 && notes.Contains(a.Start) ? 33 - tupletBounds.Top : 0));
                                if (adaptive || section.SafeHorizontalInk)
                                    // Drawing uses each arc's covered notes. An unrelated fermata
                                    // must not be stacked below every arc's maximum nesting depth.
                                    adaptiveArcTop = rowArcs.Max(a =>
                                    {
                                        var covered = ArcCoveredNotes(notes, a, section);
                                        float clearance = covered.Count > 0
                                            ? TopSpace(covered, section, excludeChorusLabel: true, measureNoteInk: true) : arcClearance;
                                        return clearance + 8 + ArcDepthOffset(a) + Math.Max(22.75f,
                                            a.Tuplet > 0 && notes.Contains(a.Start) ? 33 - tupletBounds.Top : 0);
                                    });
                            }
                            if (compact && rowArcs.Count > 0 && notes.Any(n => !n.FloatingChorus && n.Comment.Contains("副歌")))
                            {
                                if (legacyArcLayout) arcClearance = TopSpace(notes, section, excludeChorusLabel: true);
                                float labelClearance = ((adaptive || section.SafeHorizontalInk) && !legacyArcLayout ? adaptiveArcTop : arcClearance + arcSpace) + 20;
                                if (!legacyArcLayout && notes.Any(n => n.Bar))
                                    labelClearance = Math.Max(labelClearance, TopSpace(notes.Where(n => n.Bar).ToList(), section, measureNoteInk: true) + 20);
                                foreach (var note in notes.Where(n => n.Comment.Contains("副歌")))
                                    note.ChorusLabelClearance = labelClearance;
                            }
                            var rowEndings = compact ? score.Endings.Where(e => e.Start.Voice == voice.Id && noteOrder[e.Start] <= lastNote && (e.End == null || noteOrder[e.End] >= firstNote)).ToList() : score.Endings;
                            float endingLabelClearance = 0;
                            if (rowEndings.Count > 0 && !legacyEndingLayout)
                            {
                                // The same measured glyph placement is used by rendering. Keep label ink below
                                // the bracket and above slurs/tuplet numbers, without shrinking the selected font.
                                using var tupletFont = new SKFont(words.Typeface, (compact ? 43.2f : LyricSize) * section.Ratio("zs"));
                                tupletFont.MeasureText("0123456789", out var tupletBounds);
                                float decoration = rowArcs.Select(a => 8 + a.Depth * 17 + Math.Max(22, a.Tuplet > 0 ? 29 - tupletBounds.Top : 0)).DefaultIfEmpty(0).Max();
                                var startingEndings = rowEndings.Where(e => notes.Contains(e.Start)).ToArray();
                                if (startingEndings.Length > 0)
                                    endingLabelClearance = startingEndings.Max(e => MeasureEndingLabel(e.Label, words).Bottom) + decoration + 8;
                                arcSpace = Math.Max(arcSpace, Math.Max(65 + rowEndings.Max(e => e.Height) * 12, endingLabelClearance));
                            }
                            else if (rowEndings.Count > 0) arcSpace = Math.Max(arcSpace, 65 + rowEndings.Max(e => e.Height) * 12);
                            y += compact && !legacyArcLayout && rowArcs.Count > 0 && rowEndings.Count == 0
                                ? Math.Max(TopSpace(notes, section, measureNoteInk: true), (adaptive || section.SafeHorizontalInk ? adaptiveArcTop : arcClearance + arcSpace) + 8) + above
                                : TopSpace(notes, section) + (compact ? arcSpace + 8 : legacyEndingLayout ? 95 : Math.Max(95, arcSpace + 8)) + above;
                            float x = origin; int rowIndex = layout.Lines.Count;
                            for (int m = from; m < to; m++)
                            { foreach (var n in notes.Where(n => n.Measure == m)) { int order = SlotOrder(n); var slot = slots[m].First(s => s.Start == n.Start && s.Order == order); n.X = x + slot.X * expand; n.Y = y; n.RowIndex = rowIndex; } x += widths[m] * expand; }
                            float lyricHeight = voice.Lyrics.Sum(v => Math.Max(1, notes.Where(n => n.LyricIndex >= 0 && n.LyricIndex < v.Cells.Count).Select(n => metrics.Wrap(v.Cells[n.LyricIndex], words.Size * v.Cells[n.LyricIndex].Scale, 360).Count).DefaultIfEmpty(1).Max()) * (compact ? ProjectionLyricStep : 40) * section.Ratio("c", 1.1f) * LyricLineScale(v, notes) + (compact ? 0 : 8));
                            float lyricDescent = 22;
                            if (compact && config != null)
                            {
                                lyricDescent = 4;
                                foreach (var verse in voice.Lyrics)
                                foreach (var note in notes.Where(n => n.LyricIndex >= 0 && n.LyricIndex < verse.Cells.Count))
                                {
                                    var cell = verse.Cells[note.LyricIndex]; var font = metrics.Font(words.Size * cell.Scale);
                                    foreach (string text in metrics.Wrap(cell, font.Size, 360))
                                    { font.MeasureText(text, out var bounds); lyricDescent = Math.Max(lyricDescent, bounds.Bottom + 2); }
                                    if (cell.Underline) lyricDescent = Math.Max(lyricDescent, 9);
                                }
                            }
                            int rowBeamDepth = notes.Max(n => n.Beams);
                            float lyricReserve = LyricReserve(notes, rowBeamDepth, ProjectionNoteSize / Size * section.Ratio("q", 1.1f), config?.CompactNoteLayout == true, voice.Lyrics.Count > 0, legacyLowDotLayout);
                            float bottom = y + (compact ? ProjectionLyricOffset - ProjectionLyricStep + lyricDescent : 86) + lyricReserve + lyricHeight + below;
                            if (compact && config != null)
                            {
                                // 无歌词的第二声部也必须覆盖音符、小节线和低八度点的实际下界。
                                // 不能用“歌词高度=0”把band底边拉回音符基线，造成分页裁掉音乐内容。
                                float factor = ProjectionNoteSize / Size * section.Ratio("q", 1.1f);
                                float noteBottom = notes.Max(n => n.Bar ? 20 * factor + 2 :
                                    Math.Max(20 * factor, NoteBelowExtent(n, rowBeamDepth, config.CompactNoteLayout, legacyLowDotLayout) * factor) + 2);
                                if (notes.Any(n => n.Repeat.Length > 0)) noteBottom = Math.Max(noteBottom, 68 + 43.2f * section.Ratio("zs"));
                                bottom = Math.Max(bottom, y + noteBottom + below);
                            }
                            layout.Lines.Add(new() { Voice = voice, Section = section, Notes = notes, Baseline = y, ArcClearance = arcClearance, EndingLabelClearance = endingLabelClearance, Bottom = bottom, From = from, To = to, ExtraBelow = below, LabelRight = left - 7, IsChorus = system.IsChorus });
                            float upperY = y - TopSpace(notes, section) - 35, lowerY = y + 115;
                            foreach (var segment in segments)
                            {
                                var segmentNotes = segment.Voice.Notes.Where(n => n.Measure >= from && n.Measure < to).ToList();
                                float sy = segment.Below ? lowerY + segment.Height * 8 : upperY - segment.Height * 8;
                                float sx = origin; int segmentRowIndex = layout.Lines.Count;
                                for (int m = from; m < to; m++) { foreach (var n in segmentNotes.Where(n => n.Measure == m)) { var slot = slots[m].First(s => s.Start == n.Start && s.Order == SlotOrder(n)); n.X = sx + slot.X * expand; n.Y = sy; n.RowIndex = segmentRowIndex; } sx += widths[m] * expand; }
                                layout.Lines.Add(new() { Voice = segment.Voice, Section = section, Notes = segmentNotes, Baseline = sy, Bottom = sy + 50, From = from, To = to, Segment = segment });
                                if (segment.Below) lowerY += 135 + segment.Height * 8; else upperY -= 135 + segment.Height * 8;
                            }
                            if (voice.Header.Length > 0) layout.Texts.Add(section.SafeHorizontalInk
                                ? new() { Tag = "W", Text = voice.Header, Y = y - 48, X = voiceHeaderLeft, Alignment = -1, FontSize = voiceHeaderSize }
                                : new() { Tag = "W", Text = voice.Header, Y = y - 48 });
                            y = bottom + (compact ? 12 : 32);
                        }
                        y += (compact ? config?.BandGapPx/outputScale-12 ?? 10 : 20) + Math.Max(-10, section.QuSpace - 30);
                        if (system.IsChorus) layout.ChorusBands.Add(layout.Bands.Count);
                        layout.Bands.Add((systemTop, y)); from = to;
                    }
                }
                var footerRows = new Dictionary<string, int>(); float footerBottom = y;
                foreach (var footer in section.Footer)
                {
                    int row = footerRows.GetValueOrDefault(footer.Tag); footerRows[footer.Tag] = row + 1;
                    float size = (compact ? 43.2f : 31) * section.Ratio(footer.Tag.ToLowerInvariant(), .8f);
                    float baseline = y + size * (1 + row * 1.2f);
                    layout.Texts.Add(new() { Tag = footer.Tag, Text = footer.Text, Y = baseline }); footerBottom = Math.Max(footerBottom, baseline + size * .5f);
                }
                y = footerBottom;
                foreach (var text in layout.Texts.Skip(firstText)) text.Owner = section;
                y += (compact ? 20 : 60) + (section.BottomMargin - 30) * 1.8f;
            }
            // 新方案的下边距由页面层提供；无页脚/源下边距时不重复追加旧版30px尾部留白。
            // 正文包围区与末行间距仍保留；legacy和明确源Margin不变。
            bool externalBottom=compact&&config!=null&&score.Sections[^1].Footer.Count==0&&!score.Sections[^1].ExplicitMargins.Contains("bottom");
            layout.Height = checked((int)Math.Ceiling(y + (compact ? 10 : 30) - (externalBottom?30:0)));
            if (uniform) CenterUniformBody(layout, config, metrics, noteFont, ct);
            return layout;
        }

        /// <summary>整体移动紧凑正文，不逐行撑满或逐行居中；各行音符列距、对位和共同左锚点保持不变。</summary>
        private static void CenterUniformBody(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            foreach (var row in layout.Lines)
            {
                ct.ThrowIfCancellationRequested();
                float lyricSize = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                float factor = config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
                foreach (var note in row.Notes)
                {
                    var ink = NoteHorizontalExtent(note, numbers, factor, config.CompactNoteLayout);
                    if (ink.Left > 0 || ink.Right > 0)
                    { min = Math.Min(min, note.X - ink.Left); max = Math.Max(max, note.X + ink.Right); }
                    foreach (var verse in row.Voice.Lyrics)
                    {
                        if (note.LyricIndex < 0 || note.LyricIndex >= verse.Cells.Count) continue;
                        var cell = verse.Cells[note.LyricIndex]; float size = lyricSize * cell.Scale;
                        foreach (string text in metrics.Wrap(cell, size, 360))
                        {
                            var extent = LyricHorizontalExtent(cell, text, size, metrics, config.CompactNoteLayout && !row.Section.StandardLyricPunctuation);
                            if (extent.Left > 0 || extent.Right > 0)
                            { min = Math.Min(min, note.X - extent.Left); max = Math.Max(max, note.X + extent.Right); }
                        }
                    }
                }
                foreach (var verse in row.Voice.Lyrics.Where(v => v.Label.Length > 0))
                    min = Math.Min(min, row.LabelRight - metrics.Measure(verse.Label, lyricSize) - verse.LabelGap * lyricSize);
            }
            if (!float.IsFinite(min) || !float.IsFinite(max) || max - min > Width) return;
            float center = (Width + config.MarginLeftPx / outputScale - config.MarginRightPx / outputScale) / 2;
            float offset = center - (min + max) / 2;
            // 越界时保持原有完整排版；不能为了居中裁断墨迹或改变音符列宽。
            offset = Math.Clamp(offset, -min, Width - max);
            foreach (var note in layout.Lines.SelectMany(r => r.Notes).Distinct()) note.X += offset;
            foreach (var row in layout.Lines) row.LabelRight += offset;
            foreach (var text in layout.Texts.Where(t => layout.Bands.Count > 0 && t.Y >= layout.Bands[0].Top))
            { if (text.X.HasValue) text.X += offset; else text.XOffset += offset; }
        }
        /// <summary>不改变小节分行和页数，只约束已排好谱行的首尾墨迹落在方案安全区。</summary>
        private static void ConstrainBandInkToMargins(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            float safeLeft = config.MarginLeftPx / outputScale, safeRight = Width - config.MarginRightPx / outputScale;
            float labelReserve = layout.Lines.SelectMany(row =>
            {
                float size = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                return row.Voice.Lyrics.Where(verse => verse.Label.Length > 0)
                    .Select(verse => metrics.Measure(verse.Label, size) + Math.Max(0, verse.LabelGap) * size);
            }).DefaultIfEmpty().Max();
            foreach (var band in layout.Bands)
            {
                var rows = layout.Lines.Where(row => row.Baseline >= band.Top && row.Baseline < band.Bottom).ToArray();
                if (rows.Length == 0) continue;
                foreach (var row in rows.Where(row => row.Voice.Lyrics.Any(v => v.Label.Length > 0)))
                    row.LabelRight = safeLeft + labelReserve;

                var anchors = new List<(Note Note, float Left, float Right)>();
                foreach (var row in rows)
                {
                    float lyricSize = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                    float factor = config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
                    foreach (var note in row.Notes)
                    {
                        ct.ThrowIfCancellationRequested();
                        var noteInk = NoteHorizontalExtent(note, numbers, factor, config.CompactNoteLayout);
                        float left = noteInk.Left, right = noteInk.Right;
                        foreach (var verse in row.Voice.Lyrics)
                        {
                            if (note.LyricIndex < 0 || note.LyricIndex >= verse.Cells.Count) continue;
                            var cell = verse.Cells[note.LyricIndex];
                            foreach (string text in metrics.Wrap(cell, lyricSize * cell.Scale, 360))
                            {
                                var lyricInk = LyricHorizontalExtent(cell, text, lyricSize * cell.Scale, metrics, config.CompactNoteLayout && !row.Section.StandardLyricPunctuation);
                                left = Math.Max(left, lyricInk.Left); right = Math.Max(right, lyricInk.Right);
                            }
                        }
                        if (left > 0 || right > 0) anchors.Add((note, left + 2, right + 2));
                    }
                }
                if (anchors.Count == 0) continue;
                var first = anchors.MinBy(anchor => anchor.Note.X - anchor.Left);
                var last = anchors.MaxBy(anchor => anchor.Note.X + anchor.Right);
                float targetLeft = safeLeft + (labelReserve > 0 ? labelReserve + 7 : 0);
                float currentLeft = first.Note.X - first.Left, currentRight = last.Note.X + last.Right;
                if (ReferenceEquals(first.Note, last.Note))
                {
                    float shift = Math.Clamp(0, targetLeft - currentLeft, safeRight - currentRight);
                    foreach (var note in rows.SelectMany(row => row.Notes).Distinct()) note.X += shift;
                    continue;
                }
                // first.Note 也是本次要移动的音符；读写坐标前冻结缩放基点。
                float sourceX = first.Note.X, origin = targetLeft + first.Left;
                // 以首音列定原点，行末的延音、终止线只影响剩余列的跨度。
                var rowStarts = rows.Select(row => row.Notes.FirstOrDefault(note => !note.Bar))
                    .Where(note => note != null).ToArray();
                bool alignFirst = config.CompactNoteLayout && !rows.Any(r => r.Voice.WidthTag.Contains('!')) &&
                    rowStarts.Any(note => ReferenceEquals(note, first.Note));
                if (alignFirst)
                {
                    // 先用所有谱行的首音中最宽的实际墨迹确定共同原点；不能让
                    // 主歌节号或某一行首字较宽，单独改变该行的首音位置。
                    float sharedFirstInset = rowStarts
                        .Select(note => anchors.FirstOrDefault(anchor => ReferenceEquals(anchor.Note, note)).Left)
                        .DefaultIfEmpty(first.Left).Max();
                    float lyricHalfCell = rows.Max(r => config.LyricSizePx / outputScale * r.Section.Ratio("c", 1.1f)) / 2 + 2;
                    origin = targetLeft + Math.Max(sharedFirstInset, lyricHalfCell);
                }
                float scale = 1;
                foreach (var anchor in anchors)
                {
                    float distance = anchor.Note.X - sourceX;
                    if (distance > 0)
                        scale = Math.Min(scale, (safeRight - anchor.Right - origin) / distance);
                }
                if (scale < 1 || alignFirst)
                {
                    foreach (var note in rows.SelectMany(row => row.Notes).Distinct())
                        note.X = origin + (note.X - sourceX) * scale;
                }
                else
                {
                    float shift = Math.Clamp(0, targetLeft - currentLeft, safeRight - currentRight);
                    foreach (var note in rows.SelectMany(row => row.Notes).Distinct()) note.X += shift;
                }
            }
        }
        /// <summary>仅旧非空人工profile保留此前行尾位置；自动中字版不再使用弹性间隙。</summary>
        private static void AlignLegacyCompactRowEnds(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            float safeRight = Width - config.MarginRightPx / outputScale;
            foreach (var band in layout.Bands)
            {
                ct.ThrowIfCancellationRequested();
                var rows = layout.Lines.Where(row => row.Baseline >= band.Top && row.Baseline < band.Bottom).ToArray();
                if (rows.Length == 0 || rows.Any(row => row.Segment != null || row.Voice.WidthTag.Contains('!'))) continue;
                var notes = rows.SelectMany(row => row.Notes).Distinct().OrderBy(note => note.X).ToArray();
                var slots = notes.GroupBy(note => note.X).ToArray();
                if (slots.Length == 0) continue;
                var ends = rows.Select(row => row.Notes.LastOrDefault(note => !note.Invisible && note.Symbol != "|/")).Where(note => note != null).ToArray();
                // Explicit natural-width rows retain their meaning. A trailing text-only band has
                // no musical terminator; do not manufacture a barline or move source text.
                if (ends.Length == 0) continue;
                float RightInk(Note note)
                {
                    var row = rows.First(row => row.Notes.Contains(note));
                    float factor = config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
                    if (note.Bar) return (note.Symbol.EndsWith(':') ? 23.4f : note.Symbol == "|||" ? 13 : note.Symbol == "|" ? 1.2f : 9.2f) * factor;
                    float right = NoteHorizontalExtent(note, numbers, factor, true).Right;
                    float lyricSize = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                    foreach (var verse in row.Voice.Lyrics)
                    {
                        if (note.LyricIndex < 0 || note.LyricIndex >= verse.Cells.Count) continue;
                        var cell = verse.Cells[note.LyricIndex];
                        foreach (string text in metrics.Wrap(cell, lyricSize * cell.Scale, 360))
                            right = Math.Max(right, LyricHorizontalExtent(cell, text, lyricSize * cell.Scale, metrics, !row.Section.StandardLyricPunctuation).Right);
                    }
                    return right;
                }
                float extra = safeRight - ends.Max(note => note.X + RightInk(note));
                if (extra <= 0) continue;
                if (slots.Length == 1)
                { foreach (var note in notes) note.X += extra; continue; }
                var weights = new float[slots.Length];
                bool Flexible(Note note) => note.Bar || note.Symbol == "-" && note.LyricIndex < 0 &&
                    note.Comment.Length == 0 && note.Grace.Count == 0 && note.Marks.Count == 0;
                for (int i = 1; i < slots.Length; i++)
                    if (slots[i].All(Flexible) || slots[i - 1].All(Flexible)) weights[i] = 1;
                float total = weights.Sum();
                // An unbarred final phrase still has a visible right edge. With no silent or
                // measure gaps available, distribute only the unavoidable residual across its gaps.
                if (total == 0)
                {
                    for (int i = 1; i < slots.Length; i++) weights[i] = slots[i].Key - slots[i - 1].Key;
                    total = weights.Sum();
                }
                if (total <= 0) continue;
                var positions = new Dictionary<Note, float>();
                float accumulated = 0;
                for (int i = 0; i < slots.Length; i++)
                {
                    accumulated += weights[i];
                    foreach (var note in slots[i]) positions[note] = note.X + extra * accumulated / total;
                }
                // Multi-character final lyrics can overhang their anchors. Retain the compact
                // body and extend only the final bar slot if distributing space would exceed ink margins.
                if (notes.Any(note => positions[note] + RightInk(note) > safeRight + .01f))
                {
                    positions.Clear();
                    foreach (var note in ends) positions[note] = safeRight - RightInk(note);
                    if (notes.Any(note => !positions.ContainsKey(note) && note.X + RightInk(note) > safeRight + .01f)) continue;
                }
                foreach (var position in positions) position.Key.X = position.Value;
            }
        }
        private sealed class CompactGridMeasure
        {
            public List<Note[]> Slots = new();
            public Note[] LeadingBars = Array.Empty<Note>(), TrailingBars = Array.Empty<Note>();
        }
        private sealed class CompactGridRow
        {
            public Line Row;
            public List<CompactGridMeasure> Measures = new();
        }
        /// <summary>中字版以固定音位列排小节，短小节补不绘制的尾列；不插入音符或摊拉每个间隙。</summary>
        private static void AlignCompactRowEnds(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            float safeLeft = config.MarginLeftPx / outputScale, safeRight = Width - config.MarginRightPx / outputScale;
            float BarRight(Note note, Line row) => (note.Symbol.EndsWith(':') ? 23.4f : note.Symbol == "|||" ? 13 : note.Symbol == "|" ? 1.2f : 9.2f) *
                config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
            (float Left, float Right) Ink(Note note, Line row)
            {
                float factor = config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
                var ink = NoteHorizontalExtent(note, numbers, factor, true);
                if (note.Bar) ink.Right = BarRight(note, row);
                float size = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                foreach (var verse in row.Voice.Lyrics)
                {
                    if (note.LyricIndex < 0 || note.LyricIndex >= verse.Cells.Count) continue;
                    var cell = verse.Cells[note.LyricIndex];
                    foreach (string text in metrics.Wrap(cell, size * cell.Scale, 360))
                    {
                        var word = LyricHorizontalExtent(cell, text, size * cell.Scale, metrics, !row.Section.StandardLyricPunctuation);
                        ink.Left = Math.Max(ink.Left, word.Left); ink.Right = Math.Max(ink.Right, word.Right);
                    }
                }
                return ink;
            }
            var group = new List<CompactGridRow>();
            bool Apply(IReadOnlyList<CompactGridRow> rows)
            {
                int count = rows[0].Measures.Count;
                float label = rows.SelectMany(item => item.Row.Voice.Lyrics.Select(verse =>
                    metrics.Measure(verse.Label, config.LyricSizePx / outputScale * item.Row.Section.Ratio("c", 1.1f)) +
                    Math.Max(0, verse.LabelGap) * config.LyricSizePx / outputScale)).DefaultIfEmpty().Max();
                float left = safeLeft + (label > 0 ? label + 7 : 0);
                float column = Math.Max(layout.NoteColumnWidth, config.LyricSizePx / outputScale);
                var widths = new float[count][]; var leading = new float[count]; var ending = new float[count];
                for (int m = 0; m < count; m++)
                {
                    int slots = rows.Max(item => item.Measures[m].Slots.Count);
                    widths[m] = new float[slots];
                    leading[m] = rows.Max(item => item.Measures[m].LeadingBars.Select(note =>
                        Ink(note, item.Row).Left + Ink(note, item.Row).Right + 4).DefaultIfEmpty(0).Max());
                    ending[m] = rows.Max(item => item.Measures[m].TrailingBars.Select(note =>
                        Ink(note, item.Row).Left + Ink(note, item.Row).Right + 4).DefaultIfEmpty(2).Max());
                    for (int c = 0; c < slots; c++)
                    {
                        var notes = rows.Where(item => item.Measures[m].Slots.Count > c)
                            .SelectMany(item => item.Measures[m].Slots[c].Select(note => (Note: note, Row: item.Row))).ToArray();
                        bool sustain = notes.All(item => item.Note.Symbol == "-" && item.Note.LyricIndex < 0 &&
                            item.Note.Comment.Length == 0 && item.Note.Grace.Count == 0 && item.Note.Marks.Count == 0);
                        widths[m][c] = Math.Max(column * (sustain ? .5f : 1),
                            notes.Max(item => 2 * Math.Max(Ink(item.Note, item.Row).Left, Ink(item.Note, item.Row).Right) + 2));
                    }
                }
                float natural = widths.Select((cells, m) => cells.Sum() + leading[m] + ending[m]).Sum();
                float capacity = safeRight - left;
                if (natural > capacity + .01f) return false;
                float expansion = Math.Min(config.MaximumHorizontalExpansion, capacity / Math.Max(1, natural));
                expansion = Math.Max(1, expansion);
                float padding = (capacity - natural * expansion) / count;
                var positions = new Dictionary<Note, float>(); float cellLeft = left;
                for (int m = 0; m < count; m++)
                {
                    float cellRight = cellLeft + (leading[m] + widths[m].Sum() + ending[m]) * expansion + padding;
                    float x = cellLeft + leading[m] * expansion;
                    foreach (var item in rows)
                    {
                        var measure = item.Measures[m];
                        foreach (var bar in measure.LeadingBars) positions[bar] = cellLeft + Ink(bar, item.Row).Left + 2;
                        float cursor = x;
                        for (int c = 0; c < measure.Slots.Count; c++)
                        {
                            float center = cursor + widths[m][c] * expansion / 2;
                            foreach (var note in measure.Slots[c]) positions[note] = center;
                            cursor += widths[m][c] * expansion;
                        }
                        // Empty remaining columns are layout only: never create a rest, lyric,
                        // parser node, source duration or canvas element for this padding.
                        foreach (var bar in measure.TrailingBars) positions[bar] = cellRight - Ink(bar, item.Row).Right;
                        if (measure.TrailingBars.Length == 0 && measure.Slots.Count > 0)
                        {
                            var last = measure.Slots[^1];
                            float shift = cellRight - last.Max(note => positions[note] + Ink(note, item.Row).Right);
                            foreach (var note in measure.Slots.SelectMany(slot => slot)) positions[note] += Math.Max(0, shift);
                        }
                    }
                    cellLeft = cellRight;
                }
                foreach (var item in rows)
                {
                    float previous = float.NegativeInfinity;
                    foreach (var slot in item.Row.Notes.GroupBy(note => (note.Measure, note.Start, Order: SlotOrder(note))))
                    {
                        float l = slot.Min(note => positions[note] - Ink(note, item.Row).Left);
                        float r = slot.Max(note => positions[note] + Ink(note, item.Row).Right);
                        if (l < previous + 1 - .01f || l < left - .01f || r > safeRight + .01f) return false;
                        previous = r;
                    }
                }
                foreach (var position in positions) position.Key.X = position.Value;
                return true;
            }
            void Finish()
            {
                if (group.Count == 0) return;
                if (!Apply(group)) foreach (var row in group) Apply(new[] { row });
                group.Clear();
            }
            foreach (var band in layout.Bands)
            {
                ct.ThrowIfCancellationRequested();
                var rows = layout.Lines.Where(row => row.Baseline >= band.Top && row.Baseline < band.Bottom).ToArray();
                if (rows.Length != 1 || rows[0].Segment != null || rows[0].Voice.WidthTag.Contains('!') ||
                    rows[0].Notes.Any(note => note.NoSplit || note.Invisible || note.Grace.Count > 0))
                { Finish(); continue; }
                var row = rows[0]; var item = new CompactGridRow { Row = row };
                foreach (var notes in row.Notes.GroupBy(note => note.Measure))
                {
                    var measure = new CompactGridMeasure();
                    var array = notes.ToArray(); int from = 0, to = array.Length;
                    while (from < to && array[from].Bar && array[from].Start.Value == 0) from++;
                    while (to > from && array[to - 1].Bar) to--;
                    measure.LeadingBars = array.Take(from).ToArray();
                    measure.TrailingBars = array.Skip(to).ToArray();
                    measure.Slots = array.Skip(from).Take(to - from).GroupBy(note => (note.Start, Order: SlotOrder(note)))
                        .Select(slot => slot.ToArray()).ToList();
                    item.Measures.Add(measure);
                }
                if (item.Measures.Count == 0 || item.Measures.Any(measure => measure.Slots.Count == 0)) { Finish(); continue; }
                if (group.Count > 0 && (!ReferenceEquals(group[0].Row.Section, row.Section) ||
                    group[0].Row.IsChorus != row.IsChorus || group[0].Measures.Count != item.Measures.Count)) Finish();
                group.Add(item);
            }
            Finish();
        }
        /// <summary>分行完成后统一相邻同结构谱行的小节边界；只移动音位，不缩字或改变分页。</summary>
        private static void AlignCorrespondingMeasures(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            if (config.MaximumHorizontalExpansion > 0) return; // Preserve an explicitly capped layout.
            const float outputScale = 1920f / 1800f;
            var group = new List<(Line Row, Note[] Ends)>();
            void Apply()
            {
                if (group.Count < 2) { group.Clear(); return; }
                int count = group[0].Ends.Length;
                var starts = new float[count];
                var targets = new float[count];
                for (int m = 0; m < count; m++)
                {
                    starts[m] = group.Max(item => item.Row.Notes.First(n => n.Measure == item.Ends[m].Measure && !n.Bar).X);
                    targets[m] = m == count - 1 ? group.Min(item => item.Ends[m].X) : group.Max(item => item.Ends[m].X);
                }
                var positions = new Dictionary<Note, float>();
                foreach (var item in group)
                {
                    ct.ThrowIfCancellationRequested();
                    for (int m = 0; m < count; m++)
                    {
                        float start = item.Row.Notes.First(n => n.Measure == item.Ends[m].Measure && !n.Bar).X;
                        float span = item.Ends[m].X - start, targetSpan = targets[m] - starts[m];
                        if (span <= 0 || targetSpan <= 0) { group.Clear(); return; }
                        foreach (var note in item.Row.Notes.Where(n => n.Measure == item.Ends[m].Measure))
                            positions[note] = starts[m] + (note.X - start) * targetSpan / span;
                    }
                    // Quantify the proposed positions with the same glyph extents as the renderer.
                    // If a denser measure cannot fit, keep the original complete layout for the group.
                    float factor = config.NoteSizePx / outputScale / Size * item.Row.Section.Ratio("q", 1.1f);
                    float gap = (config.NoteColumnGapPx ?? 1) / outputScale;
                    float previousRight = float.NegativeInfinity;
                    bool previousBar = false;
                    foreach (var note in item.Row.Notes)
                    {
                        var ink = NoteHorizontalExtent(note, numbers, factor, true);
                        float x = positions[note];
                        if (x - ink.Left < previousRight + (note.Bar || previousBar ? 2 : gap) - .01f ||
                            x - ink.Left < config.MarginLeftPx / outputScale - .01f ||
                            x + ink.Right > Width - config.MarginRightPx / outputScale + .01f)
                        { group.Clear(); return; }
                        previousRight = x + ink.Right; previousBar = note.Bar;
                    }
                    foreach (var verse in item.Row.Voice.Lyrics)
                    {
                        previousRight = float.NegativeInfinity;
                        foreach (var note in item.Row.Notes.Where(n => n.LyricIndex >= 0 && n.LyricIndex < verse.Cells.Count))
                        {
                            var cell = verse.Cells[note.LyricIndex];
                            float size = config.LyricSizePx / outputScale * item.Row.Section.Ratio("c", 1.1f) * cell.Scale;
                            float left = 0, right = 0;
                            foreach (string text in metrics.Wrap(cell, size, 360))
                            {
                                var ink = LyricHorizontalExtent(cell, text, size, metrics, !item.Row.Section.StandardLyricPunctuation);
                                left = Math.Max(left, ink.Left); right = Math.Max(right, ink.Right);
                            }
                            if (left == 0 && right == 0) continue;
                            float x = positions[note];
                            if (x - left < previousRight + gap - .01f ||
                                x - left < config.MarginLeftPx / outputScale - .01f ||
                                x + right > Width - config.MarginRightPx / outputScale + .01f)
                            { group.Clear(); return; }
                            previousRight = x + right;
                        }
                    }
                }
                foreach (var position in positions) position.Key.X = position.Value;
                group.Clear();
            }
            for (int band = 0; band < layout.Bands.Count; band++)
            {
                ct.ThrowIfCancellationRequested();
                var bounds = layout.Bands[band];
                var rows = layout.Lines.Where(row => row.Baseline >= bounds.Top && row.Baseline < bounds.Bottom).ToArray();
                // Natural-width rows, pickups/positioning anchors, temporary voices and explicit
                // inline barlines keep their existing geometry; do not infer structure from lyrics.
                if (layout.PageBreaks.Contains(band)) Apply();
                if (rows.Length != 1 || rows[0].Segment != null || rows[0].Voice.WidthTag.Contains('!') ||
                    rows[0].Notes.Count == 0 || rows[0].Notes[0].Bar || rows[0].Notes[0].Start.Value > 0 ||
                    rows[0].Notes.Any(n => n.Invisible || n.NoSplit || n.Grace.Count > 0 ||
                        !rows[0].Section.HideChords && n.Chord.Length > 0))
                { Apply(); continue; }
                var row = rows[0];
                var measures = row.Notes.GroupBy(note => note.Measure).ToArray();
                var ends = measures.Select(measure => measure.Last()).ToArray();
                if (ends.Length < 2 || ends.Any(n => !n.Bar || n.Start.Value <= 0) ||
                    measures.Any(measure => !measure.Any(n => !n.Bar))) { Apply(); continue; }
                if (group.Count > 0)
                {
                    var previous = group[^1];
                    if (!ReferenceEquals(previous.Row.Section, row.Section) || previous.Row.IsChorus != row.IsChorus ||
                        previous.Ends.Length != ends.Length || previous.Ends.Where((end, m) =>
                            end.Start.CompareTo(ends[m].Start) != 0 || end.BeatCount != ends[m].BeatCount || end.BeatUnit != ends[m].BeatUnit).Any())
                        Apply();
                }
                group.Add((row, ends));
            }
            Apply();
        }
        /// <summary>为选页记录每个band的真实横向内容边界；页头不参与正文居中。</summary>
        private static void MeasureBandInkBounds(Layout layout, StructuredScoreRenderSnapshot config, TextMetrics metrics, SKFont numbers, CancellationToken ct)
        {
            const float outputScale = 1920f / 1800f;
            layout.BodyLeft = config.MarginLeftPx / outputScale;
            layout.BodyRight = Width - config.MarginRightPx / outputScale;
            layout.BodyCenter = (layout.BodyLeft + layout.BodyRight) / 2;
            foreach (var band in layout.Bands)
            {
                float left = float.PositiveInfinity, right = float.NegativeInfinity;
                void Include(float l, float r) { if (r > l) { left = Math.Min(left, l); right = Math.Max(right, r); } }
                foreach (var row in layout.Lines.Where(r => r.Baseline >= band.Top && r.Baseline < band.Bottom))
                {
                    ct.ThrowIfCancellationRequested();
                    float size = config.LyricSizePx / outputScale * row.Section.Ratio("c", 1.1f);
                    float factor = config.NoteSizePx / outputScale / Size * row.Section.Ratio("q", 1.1f);
                    foreach (var n in row.Notes)
                    {
                        var ink = NoteHorizontalExtent(n, numbers, factor, config.CompactNoteLayout);
                        if (ink.Left > 0 || ink.Right > 0) Include(n.X - ink.Left - 2, n.X + ink.Right + 2);
                        foreach (var verse in row.Voice.Lyrics)
                        {
                            if (n.LyricIndex < 0 || n.LyricIndex >= verse.Cells.Count) continue;
                            var cell = verse.Cells[n.LyricIndex];
                            foreach (string line in metrics.Wrap(cell, size * cell.Scale, 360))
                            {
                                var word = LyricHorizontalExtent(cell, line, size * cell.Scale, metrics, config.CompactNoteLayout && !row.Section.StandardLyricPunctuation);
                                if (word.Left > 0 || word.Right > 0) Include(n.X - word.Left - 2, n.X + word.Right + 2);
                            }
                        }
                    }
                    foreach (var verse in row.Voice.Lyrics.Where(v => v.Label.Length > 0))
                        Include(row.LabelRight - metrics.Measure(verse.Label, size) - verse.LabelGap * size, row.LabelRight);
                }
                foreach (var text in layout.Texts.Where(t => t.Y >= band.Top && t.Y < band.Bottom))
                {
                    float size = text.FontSize > 0 ? text.FontSize : config.HeaderTextSizePx / outputScale;
                    float width = metrics.Measure(text.Text ?? "", size);
                    float x = text.X ?? (text.Tag is "T" or "T2" or "Z" or "BC" ? Width / 2f : text.Tag.EndsWith('R') ? Width - (text.Owner?.RightMargin ?? Left) : text.Owner?.LeftMargin ?? Left) + text.XOffset;
                    int alignment = text.X.HasValue ? text.Alignment : text.Tag is "T" or "T2" or "Z" or "BC" ? 0 : text.Tag.EndsWith('R') ? 1 : -1;
                    Include(x - (alignment == 0 ? width / 2 : alignment == 1 ? width : 0), x + (alignment == 0 ? width / 2 : alignment == 1 ? 0 : width));
                }
                layout.BandInkBounds.Add(float.IsFinite(left) && float.IsFinite(right) ? (left, right) : (0, 0));
            }
        }
        // 最少谱行优先，其次均衡各行自然宽度。小节不可拆，不改变Q!或显式分页。
        // 贪心会将四小节拆成3+1，最后一个小节的音符被横向拉开数倍。
        private static int[] BalanceSystemMeasures(float[] widths, float capacity)
        {
            int count = widths.Length;
            var ends = new int[count]; var rows = new int[count + 1]; var costs = new double[count + 1];
            for (int from = count - 1; from >= 0; from--)
            {
                rows[from] = int.MaxValue; costs[from] = double.PositiveInfinity;
                float total = 0;
                for (int to = from + 1; to <= count; to++)
                {
                    total += widths[to - 1];
                    if (total > capacity) break;
                    if (rows[to] == int.MaxValue) continue;
                    int candidateRows = rows[to] + 1;
                    double slack = capacity - total, cost = costs[to] + slack * slack;
                    if (candidateRows < rows[from] || (candidateRows == rows[from] && cost < costs[from]))
                    { rows[from] = candidateRows; costs[from] = cost; ends[from] = to; }
                }
                if (ends[from] == 0) throw Error(1, "小节宽度超出限制");
            }
            return ends;
        }
        private static void Text(SKCanvas c, string value, float x, float y, SKFont font, SKPaint ink, int align)
        { float w = font.MeasureText(value); c.DrawText(value, x - (align == 0 ? w / 2 : align == 1 ? w : 0), y, font, ink); }
        private static (float Baseline, float Bottom) MeasureEndingLabel(string value, SKFont font)
        {
            font.MeasureText(value, out var ink);
            const float gap = 10;
            return (gap - ink.Top, gap + ink.Height);
        }
        internal static void CanvasText(SKCanvas canvas, List<ScoreCanvasRecording> parts, string value, float x, float y, SKFont font, SKPaint ink, int align, float anchor, string kind = "lyric")
        {
            if (parts == null || value.Length == 0) { Text(canvas,value,x,y,font,ink,align); return; }
            float advance=font.MeasureText(value,out var inkBounds), left=x-(align==0?advance/2:align==1?advance:0);
            var starts=StringInfo.ParseCombiningCharacters(value);
            for(int i=0;i<starts.Length;i++)
            {
                int end=i+1<starts.Length?starts[i+1]:value.Length;
                float a=i==0?Math.Min(0,inkBounds.Left):font.MeasureText(value[..starts[i]]);
                float b=i+1==starts.Length?Math.Max(advance,inkBounds.Right):font.MeasureText(value[..end]);
                var clip=new SKRect(left+a,y+inkBounds.Top-2,left+b,y+inkBounds.Bottom+2);
                if(clip.Width<=0||clip.Height<=0)continue;
                // Partition the unchanged full glyph run. Kerning and punctuation geometry stay exact.
                ScoreCanvasRecording.Draw(canvas,parts,kind,value[starts[i]..end],clip,anchor,child=>{child.ClipRect(clip,SKClipOperation.Intersect,false);Text(child,value,x,y,font,ink,align);},inheritTransform:true);
            }
        }
        private static int SlotOrder(Note n) => n.Bar ? n.Ordinal == 0 ? -10000 : 10000 : n.Invisible ? n.Ordinal + 1 : 0;
        private static IEnumerable<(string Text, string Tag)> AnnotationTexts(Note n, Section section)
        {
            if (n.Dynamics.Length > 0) yield return (n.Dynamics, "zs");
            if (!section.HideChords && n.Chord.Length > 0) yield return (n.Chord, "hx");
            if (n.Key.Length > 0) yield return (n.Key, "pd");
            if (!n.HideBeat && n.Beat.Length > 0) yield return (n.Beat, "pd");
            if (n.Comment.Length > 0 && !n.FloatingChorus) yield return (n.Comment, "zs");
        }
        private static float AnnotationWidth(Section section) => Math.Min(520, Width - section.LeftMargin - section.RightMargin);
        private static float RepeatAnnotationBaseline(float noteY, float clearTop, float inkBottom)
            => noteY - clearTop - 10 - inkBottom;

        private static float AnnotationBaseDistance(float authoredDistance, float protectedTop, float inkBottom)
            => Math.Max(authoredDistance, protectedTop + 8 + inkBottom);

        private static float NoteAboveInk(Note note, Section section)
        {
            float scale = (section.RenderConfig?.NoteSizePx / (1920f / 1800f) ?? ProjectionBodySize) / Size *
                section.Ratio("q", 1.1f) * (note.Accompaniment ? .8f : 1);
            using var lease = section.NoteFace == null ? StructuredScoreRenderFontResolver.Acquire(new() { Family = "Arial", Weight = "Bold" }) : null;
            using var font = new SKFont(section.NoteFace ?? lease.Face, Size);
            font.MeasureText(note.Symbol, out var bounds);
            float top = note.Invisible ? 0 : Math.Max(0, -bounds.Top) * scale + 3;
            if (note.Bar) top = Size * scale + 3;
            if (note.Accidental.Length > 0) top = Math.Max(top, 35 * scale + 3);
            if (note.Marks.Any(m => m is "zkh" or "ykh")) top = Math.Max(top, 45 * scale + 3);
            if (note.Octave > 0) top = Math.Max(top, (55 + (note.Octave - 1) * 10) * scale + 3);
            if (note.Grace.Count > 0) top = Math.Max(top, section.SafeHorizontalInk ? GraceAboveInk(note, section) : 100);
            if (note.Hairpin != '\0' || note.StopHairpin) top = Math.Max(top, 110);
            return top;
        }

        private static float AnnotationDistance(Note note, Section section)
        {
            float authored = 72 + Math.Max(0, note.Octave) * 10 + note.Height * 8;
            if (!section.SafeAnnotationLayout) return authored;
            using var lease = section.AnnotationFace == null ? StructuredScoreRenderFontResolver.Acquire(null) : null;
            using var font = new SKFont(section.AnnotationFace ?? lease.Face, 43.2f * section.Ratio("zs"));
            float bottom = note.Marks.Any(m => m is not ("zkh" or "ykh")) ? 23.2f : 0;
            foreach (var mark in note.Marks.Where(m => m is not ("zkh" or "ykh")))
            {
                font.MeasureText(mark switch { "hx" => "’", "cy" or "cy+" => "tr" + (mark.EndsWith('+') ? "+" : ""),
                    "ds" => "D.S.", "dc" => "D.C.", "fine" => "Fine", _ => mark }, out var ink);
                bottom = Math.Max(bottom, ink.Bottom + 6);
            }
            foreach (var annotation in AnnotationTexts(note, section))
            {
                font.Size = 43.2f * section.Ratio(annotation.Tag);
                foreach (string text in WrapAnnotation(annotation.Text, font, AnnotationWidth(section), annotation.Tag == "hx"))
                { font.MeasureText(text, out var ink); bottom = Math.Max(bottom, ink.Bottom); }
            }
            if (section.TightAdaptiveLayout && !AnnotationTexts(note, section).Any())
            {
                // Use the actual mark bottom and protected note ink, not a fixed empty box.
                bottom = 0;
                foreach (var mark in note.Marks.Where(m => m is not ("zkh" or "ykh")))
                {
                    font.Size = 43.2f * section.Ratio("zs");
                    font.MeasureText(mark switch { "hx" => "’", "cy" or "cy+" => "tr" + (mark.EndsWith("+") ? "+" : ""),
                        "ds" => "D.S.", "dc" => "D.C.", "fine" => "Fine", _ => mark }, out var ink);
                    float graphical = mark switch
                    { "yc" => 7, "bc" => 0, "zy" => 8, "dy" => 8, "shy" or "xhy" => 10,
                      "sby" or "sby+" or "xby" or "xby+" => 17, "ty" => 22, "hs" => 24, _ => ink.Bottom + 6 };
                    bottom = Math.Max(bottom, graphical + 3);
                }
                foreach (var annotation in AnnotationTexts(note, section))
                {
                    font.Size = 43.2f * section.Ratio(annotation.Tag);
                    foreach (string text in WrapAnnotation(annotation.Text, font, AnnotationWidth(section), annotation.Tag == "hx"))
                    { font.MeasureText(text, out var ink); bottom = Math.Max(bottom, annotation.Tag == "hx" ? font.Size * .5f : ink.Bottom); }
                }
                return Math.Max(note.AnnotationNoteTopWithoutBars, NoteAboveInk(note, section)) + 8 + bottom + note.Height * 8;
            }
            return AnnotationBaseDistance(authored, Math.Max(note.AnnotationNoteTop, NoteAboveInk(note, section)), bottom);
        }

        private static float AnnotationMarkInkTop(string mark, SKFont font)
        {
            float graphicalTop = mark switch
            {
                "yc" => 18, "bc" => 0, "zy" => 8, "dy" => 10,
                "shy" or "xhy" => 10, "sby" or "sby+" or "xby" or "xby+" => 17,
                "ty" => 22, "hs" => 24, _ => -1
            };
            if (graphicalTop >= 0) return graphicalTop + 3;
            font.MeasureText(mark switch { "hx" => "’", "cy" or "cy+" => "tr" + (mark.EndsWith('+') ? "+" : ""),
                "ds" => "D.S.", "dc" => "D.C.", "fine" => "Fine", _ => mark }, out var ink);
            return Math.Max(0, -ink.Top - 6) + 3;
        }

        private static float AnnotationInkTop(Note note, Section section, SKFont font, bool excludeChorusLabel)
        {
            // Mirror DrawAnnotations' baselines and stack steps, not a whole unused
            // line after every last glyph. Placement and its 8px clearance stay unchanged.
            float distance = AnnotationDistance(note, section), top = 0;
            font.Size = 43.2f * section.Ratio("zs");
            foreach (var mark in note.Marks.Where(m => m is not ("zkh" or "ykh")))
            {
                top = Math.Max(top, distance + AnnotationMarkInkTop(mark, font));
                distance += 40;
            }
            foreach (var annotation in AnnotationTexts(note, section))
            {
                bool chorus = annotation.Text == note.Comment && note.Comment.Contains("副歌");
                font.Size = 43.2f * section.Ratio(annotation.Tag);
                var lines = WrapAnnotation(annotation.Text, font, AnnotationWidth(section), annotation.Tag == "hx");
                float step = Math.Max(39, font.Size * 1.2f);
                if (annotation.Text == note.Comment && note.ChorusLabelClearance > 0)
                    distance = Math.Max(distance, note.ChorusLabelClearance);
                for (int i = 0; i < lines.Count; i++)
                {
                    if (excludeChorusLabel && chorus) continue;
                    font.MeasureText(lines[i], out var ink);
                    float inkTop = annotation.Tag == "hx" ? Math.Max(-ink.Top, font.Size * 1.5f) : -ink.Top;
                    top = Math.Max(top, distance + (lines.Count - 1 - i) * step + inkTop + 3);
                }
                distance += lines.Count * step;
            }
            return top;
        }

        private static float TopSpace(List<Note> notes, Section section, bool excludeChorusLabel = false, bool measureNoteInk = false, bool includeRepeatLabels = true)
        {
            using var lease=section.AnnotationFace==null ? StructuredScoreRenderFontResolver.Acquire(null) : null;
            var face=section.AnnotationFace ?? lease.Face;
            using var font = new SKFont(face, 43.2f);
            float result = notes.Max(n =>
            {
                float factor=section.RenderConfig?.NoteSizePx/63.36f ?? 1;
                float height = 72*factor + Math.Max(0, n.Octave) * 10 + n.Height * 8 + n.Marks.Count(m => m is not ("zkh" or "ykh")) * 40;
                if (section.RenderConfig?.CompactNoteLayout == true || measureNoteInk)
                {
                    // measureNoteInk also serves old callers without a render snapshot.
                    // Match RecordCore/PositionCore's default note size before converting to glyph scale.
                    float scale = (section.RenderConfig?.NoteSizePx / (1920f/1800f) ?? ProjectionBodySize) / Size * section.Ratio("q", 1.1f);
                    using var digits = new SKFont(section.NoteFace ?? face, Size);
                    digits.MeasureText(n.Symbol, out var bounds);
                    height = n.Invisible ? 0 : Math.Max(0, -bounds.Top) * scale + 3;
                    if (n.Bar) height = Size * scale + 3;
                    if (n.Accidental.Length > 0) height = Math.Max(height, 35 * scale + 3);
                    if (n.Marks.Any(m => m is "zkh" or "ykh")) height = Math.Max(height, 45 * scale + 3);
                    if (n.Octave > 0) height = Math.Max(height, (55 + (n.Octave-1)*10) * scale + 3);
                    if (n.Grace.Count > 0) height = Math.Max(height, section.SafeHorizontalInk ? GraceAboveInk(n, section) : 100);
                    if (n.Hairpin != '\0' || n.StopHairpin) height = Math.Max(height, 110);
                    int marks = n.Marks.Count(m => m is not ("zkh" or "ykh"));
                    bool hasAnnotation = AnnotationTexts(n, section).Any(a => !measureNoteInk || !excludeChorusLabel || a.Text != n.Comment || !n.Comment.Contains("副歌"));
                    if (marks > 0 || hasAnnotation)
                        height = Math.Max(height, 72 + Math.Max(0,n.Octave)*10 + n.Height*8 + marks*40);
                    else if (!measureNoteInk || !excludeChorusLabel || !n.Comment.Contains("副歌")) height += n.Height * 8;
                }
                foreach (var annotation in AnnotationTexts(n, section))
                {
                    if (annotation.Text == n.Comment && n.Comment.Contains("副歌"))
                    {
                        if (excludeChorusLabel) continue;
                        height = Math.Max(height, n.ChorusLabelClearance);
                    }
                    font.Size = 43.2f * section.Ratio(annotation.Tag); height += WrapAnnotation(annotation.Text, font, AnnotationWidth(section), annotation.Tag == "hx").Count * Math.Max(39, font.Size * 1.2f); }
                if (section.SafeAnnotationLayout && (n.Marks.Any(m => m is not ("zkh" or "ykh")) ||
                    AnnotationTexts(n, section).Any(a => !excludeChorusLabel || a.Text != n.Comment || !n.Comment.Contains("副歌"))))
                    height = section.CompactAnnotationSpace
                        ? Math.Max(NoteAboveInk(n, section) + n.Height * 8, AnnotationInkTop(n, section, font, excludeChorusLabel))
                        : height + AnnotationDistance(n, section) - (72 + Math.Max(0, n.Octave) * 10 + n.Height * 8);
                if (section.SafeHorizontalInk && n.Grace.Count > 0)
                    height = Math.Max(height, GraceAboveInk(n, section));
                return height;
            });
            if (includeRepeatLabels && section.SafeRepeatLabels && notes.Any(n => n.Repeat.Length > 0))
            {
                // A repeat text sits above every decoration in the displayed row, not merely
                // above its own bar. Measuring and recording consume this same safe band.
                font.Size = 43.2f * section.Ratio("zs");
                result += 10 + notes.Where(n => n.Repeat.Length > 0).Max(n =>
                { font.MeasureText(n.Repeat, out var ink); return ink.Height; });
            }
            return result;
        }
        private static void DrawNote(SKCanvas c, Note n, SKFont font, SKFont text, SKPaint ink, SKPaint line, bool compactLayout = false, int rowBeamDepth = -1, List<ScoreCanvasRecording> parts = null, bool legacyLowDotLayout = false)
        {
            if (n.Bar)
            {
                if (n.Symbol == "|/") return;
                c.DrawLine(n.X, n.Y - Size, n.X, n.Y + 20, line);
                if (n.Symbol != "|") c.DrawLine(n.X + 8, n.Y - Size, n.X + 8, n.Y + 20, line);
                if (n.Symbol == "|||") { float width = line.StrokeWidth; line.StrokeWidth = 6; c.DrawLine(n.X + 10, n.Y - Size, n.X + 10, n.Y + 20, line); line.StrokeWidth = width; }
                if (n.Symbol.StartsWith(':')) { c.DrawCircle(n.X - 12, n.Y - 25, 3.4f, ink); c.DrawCircle(n.X - 12, n.Y - 7, 3.4f, ink); }
                if (n.Symbol.EndsWith(':')) { c.DrawCircle(n.X + 20, n.Y - 25, 3.4f, ink); c.DrawCircle(n.X + 20, n.Y - 7, 3.4f, ink); }
                return;
            }
            if (n.Invisible) return;
            void Part(string kind,string label,SKRect bounds,Action<SKCanvas> draw)=>ScoreCanvasRecording.Draw(c,parts,kind,label,bounds,n.Y,draw,inheritTransform:true);
            // &zkh/&ykh是音符两侧的括弧，不是音符上方的装饰音。
            foreach (bool left in new[] { true, false })
                if (n.Marks.Contains(left ? "zkh" : "ykh"))
                {
                    float x = n.X + (left ? -31 : 31), sign = left ? -1 : 1;
                    using var bracket = new SKPath(); bracket.MoveTo(x, n.Y - 45); bracket.CubicTo(x + sign * 12, n.Y - 32, x + sign * 12, n.Y + 2, x, n.Y + 12); Part("bracket","音符括弧",new(x-15,n.Y-47,x+15,n.Y+14),child=>child.DrawPath(bracket,line));
                }
            if (n.Symbol == "-") Part("note","延音线",new(n.X-14,n.Y-18,n.X+14,n.Y-14),child=>child.DrawLine(n.X-12,n.Y-16,n.X+12,n.Y-16,line));
            else {float w=font.MeasureText(n.Symbol,out var b);b.Offset(n.X-w/2,n.Y);b.Inflate(3,3);Part("note",n.Symbol,b,child=>Text(child,n.Symbol,n.X,n.Y,font,ink,0));}
            if (n.Accidental.Length > 0)
            {
                Part("accidental",n.Accidental,new(n.X-font.Size,n.Y-49,n.X-5,n.Y+7),child=> { if (compactLayout)
                {
                    // 升降号是附属符号，不占一个大字列；位置和量宽共用18.4的左边界。
                    child.Save(); child.Translate(n.X - font.MeasureText(n.Symbol) / 2 - 10, n.Y - 20);
                    child.Scale(.6f); Accidental(child, n.Accidental, 0, 0, ink, line); child.Restore();
                }
                else Accidental(child, n.Accidental, n.X - 30, n.Y - 20, ink, line); });
            }
            for (int i = 0; i < n.Dots; i++) {float x=n.X+23+i*10;Part("dot","附点",new(x-4,n.Y-19,x+4,n.Y-11),child=>child.DrawCircle(x,n.Y-15,3,ink));}
            float lowOctaveStart = LowDotOffset(n, rowBeamDepth, compactLayout, legacyLowDotLayout);
            for (int i = 0; i < Math.Abs(n.Octave); i++) {float y=n.Octave>0?n.Y-52-i*10:n.Y+lowOctaveStart+i*10;Part("octave",n.Octave>0?"高八度点":"低八度点",new(n.X-4,y-4,n.X+4,y+4),child=>child.DrawCircle(n.X,y,3,ink));}
        }

        private static float LowDotOffset(Note note, int rowBeamDepth, bool compactLayout, bool legacyLowDotLayout = false)
        {
            int depth = rowBeamDepth < 0 ? note.Beams : rowBeamDepth;
            // One baseline per rendered voice row, below its deepest duration line. Never lift a dot
            // into a beam to match a shallower note; further octave dots keep their existing 10px levels.
            return compactLayout ? (depth + 1) * 8 : 16 + (legacyLowDotLayout ? note.Beams : depth) * 8;
        }

        private static float NoteBelowExtent(Note note, int rowBeamDepth, bool compactLayout, bool legacyLowDotLayout = false) =>
            note.Octave < 0 ? LowDotOffset(note, rowBeamDepth, compactLayout, legacyLowDotLayout) + (-note.Octave - 1) * 10 + 3 : note.Beams * 8;

        private static float LyricReserve(List<Note> notes, int rowBeamDepth, float factor, bool compactLayout, bool hasLyrics, bool legacyLowDotLayout = false)
        {
            float original = notes.Max(n => n.Beams * 8 + Math.Max(0, -n.Octave) * 10) * Math.Max(1, factor);
            bool lowDots = notes.Any(n => n.Octave < 0);
            if (!compactLayout && (legacyLowDotLayout || !lowDots)) return original;
            float bottom = notes.Max(n => NoteBelowExtent(n, rowBeamDepth, compactLayout, legacyLowDotLayout)) * Math.Max(1, factor);
            // 在实际点底与歌词之间预留空白；与正文测量使用同一逻辑画布坐标。
            float reserve = hasLyrics && lowDots ? bottom + 10 / (1920f / 1800f) : bottom;
            return compactLayout ? reserve : Math.Max(original, reserve);
        }
        private static void Accidental(SKCanvas c, string value, float x, float y, SKPaint ink, SKPaint line)
        {
            // 音乐升降号不用普通中文字体，避免系统缺字显示方框。
            if (value == "𝄫") { Accidental(c, "♭", x - 6, y, ink, line); Accidental(c, "♭", x + 6, y, ink, line); }
            else if (value == "𝄪") { c.DrawLine(x - 9, y - 14, x + 9, y + 10, line); c.DrawLine(x + 9, y - 14, x - 9, y + 10, line); }
            else if (value.Contains('♭')) { c.DrawLine(x - 4, y - 25, x - 4, y + 12, line); using var p = new SKPath(); p.MoveTo(x - 4, y + 12); p.CubicTo(x + 19, y - 3, x + 8, y - 15, x - 4, y - 3); c.DrawPath(p, line); }
            else if (value.Contains('♮')) { c.DrawLine(x - 5, y - 23, x - 5, y + 6, line); c.DrawLine(x + 5, y - 9, x + 5, y + 22, line); c.DrawLine(x - 5, y - 7, x + 5, y - 11, line); c.DrawLine(x - 5, y + 8, x + 5, y + 4, line); }
            else { c.DrawLine(x - 6, y - 23, x - 8, y + 15, line); c.DrawLine(x + 6, y - 25, x + 4, y + 13, line); c.DrawLine(x - 13, y - 8, x + 13, y - 13, line); c.DrawLine(x - 13, y + 7, x + 13, y + 2, line); }
        }
        private static void DrawAnnotations(SKCanvas c, Note n, Section section, SKFont font, SKPaint ink, SKPaint line, List<ScoreCanvasRecording> parts = null, float anchor = 0, float repeatClearTop = 0)
        {
            float y = n.Y - AnnotationDistance(n, section);
            foreach (var mark in n.Marks)
            {
                if (mark is "zkh" or "ykh") continue;
                float halfWidth = Math.Max(36, font.MeasureText("Fine") / 2 + 3);
                ScoreCanvasRecording.Draw(c, parts, "annotation", mark, new(n.X - halfWidth, y - Math.Max(28, font.Size * 1.3f), n.X + halfWidth, y + Math.Max(36, font.Size * .4f)), anchor, target =>
                {
                if (mark == "yc") { target.DrawArc(new SKRect(n.X - 20, y - 18, n.X + 20, y + 17), 180, 180, false, line); target.DrawCircle(n.X, y + 4, 3, ink); }
                else if (mark == "bc") target.DrawLine(n.X - 16, y, n.X + 16, y, line);
                else if (mark == "zy") { target.DrawLine(n.X - 16, y - 8, n.X + 16, y, line); target.DrawLine(n.X - 16, y + 8, n.X + 16, y, line); }
                else if (mark == "dy") { using var p = new SKPath(); p.MoveTo(n.X - 5, y - 10); p.LineTo(n.X + 5, y - 10); p.LineTo(n.X, y + 8); p.Close(); target.DrawPath(p, ink); }
                else if (mark is "shy" or "xhy") target.DrawLine(n.X - 18, mark == "shy" ? y + 10 : y - 10, n.X + 18, mark == "shy" ? y - 10 : y + 10, line);
                else if (mark is "sby" or "sby+" or "xby" or "xby+")
                { using var wave = new SKPath(); wave.MoveTo(n.X - 24, y); for (int i = 0; i < 4; i++) wave.LineTo(n.X - 16 + i * 12, y + (i % 2 == 0 ? -8 : 8)); target.DrawPath(wave, line); if (mark.StartsWith("x") || mark.EndsWith('+')) target.DrawLine(n.X, y - 17, n.X, y + 17, line); }
                else if (mark == "ty") { target.DrawCircle(n.X, y, 14, line); target.DrawLine(n.X - 22, y, n.X + 22, y, line); target.DrawLine(n.X, y - 22, n.X, y + 22, line); }
                else if (mark == "hs") { using var s = new SKPath(); s.MoveTo(n.X + 11, y - 14); s.CubicTo(n.X - 17, y - 24, n.X - 18, y - 2, n.X, y); s.CubicTo(n.X + 18, y + 2, n.X + 17, y + 24, n.X - 11, y + 14); target.DrawPath(s, line); target.DrawLine(n.X - 18, y + 19, n.X + 18, y - 19, line); target.DrawCircle(n.X - 17, y - 8, 2.5f, ink); target.DrawCircle(n.X + 17, y + 8, 2.5f, ink); }
                else Text(section.SafeAnnotationLayout ? target : c, mark switch { "hx" => "’", "cy" or "cy+" => "tr" + (mark.EndsWith('+') ? "+" : ""), "ds" => "D.S.", "dc" => "D.C.", "fine" => "Fine", "zkh" => "(", "ykh" => ")", _ => mark }, n.X, y + 6, font, ink, 0);
                }, inheritTransform: true);
                y -= 40;
            }
            float baseSize = font.Size / section.Ratio("zs");
            foreach (var annotation in AnnotationTexts(n, section))
            {
                using var annotationFont = new SKFont(font.Typeface, baseSize * section.Ratio(annotation.Tag));
                if (annotation.Text == n.Comment && n.ChorusLabelClearance > 0)
                    y = Math.Min(y, n.Y - n.ChorusLabelClearance);
                bool chord = annotation.Tag == "hx";
                var lines = WrapAnnotation(annotation.Text, annotationFont, AnnotationWidth(section), chord);
                float step = Math.Max(39, annotationFont.Size * 1.2f);
                for (int i = 0; i < lines.Count; i++)
                {
                    float half = AnnotationMeasure(lines[i], annotationFont, chord) / 2;
                    float x = Math.Clamp(n.X, section.LeftMargin + half, Width - section.RightMargin - half);
                    float baseline = y - (lines.Count - 1 - i) * step;
                    if (chord) ScoreCanvasRecording.Draw(c, parts, "annotation", lines[i], new(x - half - 3, baseline - annotationFont.Size * 1.5f, x + half + 3, baseline + annotationFont.Size * .5f), anchor,
                        target => DrawChord(target, lines[i], x, baseline, annotationFont, ink, line), inheritTransform: true);
                    else CanvasText(c, parts, lines[i], x, baseline, annotationFont, ink, 0, anchor, "annotation");
                }
                y -= lines.Count * step;
            }
            if (n.Repeat.Length > 0)
            {
                float repeatY = n.Y + 68;
                if (section.SafeRepeatLabels)
                {
                    font.MeasureText(n.Repeat, out var repeatInk);
                    float clearTop = Math.Max(repeatClearTop, TopSpace(new List<Note> { n }, section, includeRepeatLabels: false));
                    repeatY = RepeatAnnotationBaseline(n.Y, clearTop, repeatInk.Bottom);
                }
                CanvasText(c, parts, n.Repeat, n.X, repeatY, font, ink, 0, anchor, "annotation");
            }
            if (n.Grace.Count > 0)
            {
                using var small = new SKFont(font.Typeface, 25); float x = n.GraceAfter ? n.X + 32 : n.X - n.Grace.Count * 32;
                foreach (var grace in n.Grace) { grace.X = x; grace.Y = n.Y - 68; float gx = x;
                    ScoreCanvasRecording.Draw(c, parts, "annotation", "倚音 " + grace.Symbol, new(gx - 30, grace.Y - 60, gx + 30, grace.Y + 70), anchor,
                        target => { DrawNote(target, grace, small, small, ink, line); for (int i = 0; i < Math.Max(1, grace.Beams); i++) target.DrawLine(gx - 9, grace.Y + 6 + i * 6, gx + 9, grace.Y + 6 + i * 6, line); }, inheritTransform: true); x += 30; }
            }
        }
        private static void Beams(SKCanvas c, Line row, SKPaint line)
        {
            int beats = row.Section.Beats, type = row.Section.BeatType; double elapsed = 0;
            for (int level = 1; level <= 5; level++)
            {
                Note start = null, previous = null; elapsed = 0;
                void Finish() { if (start != null) c.DrawLine(start.X - 12 * row.NoteScale, start.Y + level * 8 * row.NoteScale, previous.X + 12 * row.NoteScale, previous.Y + level * 8 * row.NoteScale, line); start = null; }
                foreach (var n in row.Notes)
                {
                    beats = n.BeatCount; type = n.BeatUnit;
                    double unit = type >= 8 && beats % 3 == 0 ? 12.0 / type : 4.0 / type;
                    if (n.Bar) { Finish(); if (!n.NoSplit) elapsed = 0; previous = null; continue; }
                    if (n.Beams < level || n.Invisible) { Finish(); previous = n; elapsed += n.Duration.Value; continue; }
                    if (start != null && previous?.BeamTag != '~' && (previous?.BeamTag == '^' || Math.Floor((elapsed + .000001) / unit) > Math.Floor((elapsed - previous.Duration.Value + .000001) / unit))) Finish();
                    start ??= n; previous = n; elapsed += n.Duration.Value; if (n.BeamTag == '^') Finish();
                }
                Finish();
            }
            Note hairpin = null;
            foreach (var n in row.Notes)
            {
                if ((n.StopHairpin || n.Bar || n == row.Notes[^1]) && hairpin != null)
                { float x1 = hairpin.X, x2 = Math.Max(x1 + 25, n.X), y = row.Baseline - 100; c.DrawLine(x1, y + (hairpin.Hairpin == '<' ? 0 : -8), x2, y + (hairpin.Hairpin == '<' ? -8 : 0), line); c.DrawLine(x1, y + (hairpin.Hairpin == '<' ? 0 : 8), x2, y + (hairpin.Hairpin == '<' ? 8 : 0), line); hairpin = null; }
                if (n.Hairpin != '\0') hairpin = n;
            }
        }
    }
}
