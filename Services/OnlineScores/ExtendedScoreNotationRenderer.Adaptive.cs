using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    internal static partial class ExtendedScoreNotationRenderer
    {
        private static void NormalizeAdaptiveSingleVerseLabels(Score score, CancellationToken ct)
        {
            // A single verse with unnumbered lyrics from the start and isolated automatic C1
            // labels is one lyric stream, not evidence of a shared multi-verse chorus.
            // Keep explicit sections, multiple verses, custom labels and complex voices intact.
            if (VerseNumbers(score).Length != 1) return;
            foreach (var section in score.Sections)
            {
                ct.ThrowIfCancellationRequested();
                var rows = section.Blocks.OfType<SystemRow>().Where(row => row.Voices.Any(v => v.Lyrics.Count > 0)).ToArray();
                if (rows.Length == 0 || rows.Any(row => row.Voices.Count != 1 || row.Segments.Count > 0) ||
                    rows.SelectMany(row => row.Voices).SelectMany(v => v.Notes).Any(n => n.Comment.Contains("主歌") || n.Comment.Contains("副歌"))) continue;
                var lyrics = rows.SelectMany(row => row.Voices).SelectMany(v => v.Lyrics).ToArray();
                if (rows[0].Voices[0].Lyrics.Any(v => v.No.HasValue) || !lyrics.Any(v => v.No.HasValue) ||
                    rows.Any(row => row.Voices[0].Lyrics.Count != 1) ||
                    lyrics.Any(v => v.LabelGap != 0 || v.No.HasValue && v.Label != v.No + "." || !v.No.HasValue && v.Label.Length != 0)) continue;
                foreach (var verse in lyrics.Where(v => v.No.HasValue))
                { verse.No = verse.ToNo = null; verse.Label = ""; }
            }
        }

        private static bool CompletesAdaptiveMeasure(Voice previous, Voice incoming)
        {
            if (previous.Notes[^1].Bar) return true;
            // Reflow a single lyric stream only. Existing multi-verse systems retain their
            // source-row ownership until cross-row verse planning has separate acceptance.
            if (previous.Lyrics.Count > 1 || incoming.Lyrics.Count > 1) return false;
            int lastBar = previous.Notes.FindLastIndex(n => n.Bar && !n.NoSplit);
            var tail = previous.Notes.Skip(lastBar + 1).ToArray();
            int firstBar = incoming.Notes.FindIndex(n => n.Bar && !n.NoSplit);
            if (tail.Length == 0 || firstBar < 0) return false;
            var first = tail[0];
            if (incoming.Notes.Take(firstBar + 1).Any(n => n.BeatCount != first.BeatCount || n.BeatUnit != first.BeatUnit)) return false;
            Time duration = tail.Concat(incoming.Notes.Take(firstBar + 1)).Aggregate(Time.Zero, (sum, note) => sum + note.Duration);
            return duration == Time.Make(first.BeatCount * 4, first.BeatUnit);
        }

        // Work on the deep parsed copy only. Notes/cells/arcs retain their object references;
        // source Q boundaries are preferences, not discarded musical data.
        private static void PrepareAdaptiveParagraphs(Score score, CancellationToken ct)
        {
            int sourceSystem = 0;
            foreach (var section in score.Sections)
            {
                var result = new List<object>(); SystemRow paragraph = null;
                foreach (var block in section.Blocks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (block is not SystemRow row) { paragraph = null; result.Add(block); continue; }
                    foreach (var voice in row.Voices.Concat(row.Segments.Select(s => s.Voice)))
                        for (int n = 0; n < voice.Notes.Count; n++)
                        { voice.Notes[n].SourceSystemIndex = sourceSystem; voice.Notes[n].SourceNoteIndex = n; }
                    sourceSystem++;
                    bool Eligible(SystemRow r) => r.Voices.Count == 1 && r.Segments.Count == 0 &&
                        !r.Voices[0].Hidden && r.Voices[0].WidthTag.Length == 0 && r.Voices[0].Header.Length == 0 &&
                        r.Voices[0].Anchor == null && r.Voices[0].SharedStart < 0 && r.Voices[0].Notes.Count > 0 &&
                        !r.Voices[0].Notes.Any(n => n.Key.Length > 0 || n.Beat.Length > 0 || n.NoSplit);
                    bool SameLyrics(Voice a, Voice b) => a.Id == b.Id && a.Lyrics.Count == b.Lyrics.Count &&
                        a.Lyrics.Zip(b.Lyrics).All(p => p.First.No == p.Second.No && p.First.ToNo == p.Second.ToNo &&
                            p.First.Label == p.Second.Label && p.First.LabelGap == p.Second.LabelGap);
                    if (!Eligible(row)) { paragraph = null; result.Add(row); continue; }
                    if (paragraph == null || paragraph.IsChorus != row.IsChorus || !SameLyrics(paragraph.Voices[0], row.Voices[0]) ||
                        !CompletesAdaptiveMeasure(paragraph.Voices[0], row.Voices[0]))
                    { paragraph = row; result.Add(row); continue; }
                    var target = paragraph.Voices[0]; var incoming = row.Voices[0];
                    // A source Q boundary inside a measure is not a legal break point.
                    if (target.Notes[^1].Bar) paragraph.AdaptiveSoftEnds.Add(target.Notes[^1]);
                    int offset = target.Lyrics.Select(l => l.Cells.Count).DefaultIfEmpty(0).Max();
                    int length = incoming.Lyrics.Select(l => l.Cells.Count).DefaultIfEmpty(0).Max();
                    // A source voice can have more lyric-capable notes than authored cells.
                    // Those previously unpainted indices must not bind to the next Q's cells.
                    foreach (var note in target.Notes) if (note.LyricIndex >= offset) note.LyricIndex = -1;
                    for (int v = 0; v < target.Lyrics.Count; v++)
                    {
                        while (target.Lyrics[v].Cells.Count < offset) target.Lyrics[v].Cells.Add(new Cell());
                        target.Lyrics[v].Cells.AddRange(incoming.Lyrics[v].Cells);
                        while (target.Lyrics[v].Cells.Count < offset + length) target.Lyrics[v].Cells.Add(new Cell());
                    }
                    foreach (var note in incoming.Notes)
                        if (note.LyricIndex >= length) note.LyricIndex = -1;
                        else if (note.LyricIndex >= 0) note.LyricIndex += offset;
                    target.Notes.AddRange(incoming.Notes);
                }
                section.Blocks = result;
            }
        }

        private sealed class AdaptiveSpringMeasure
        {
            public float MinimumWidth, IdealWidth;
            public int LeadingSlot = -1;
            public float LeadingCenter => LeadingSlot < 0 ? 0 : MinimumCells.Take(LeadingSlot).Sum() + LeftInk[LeadingSlot];
            public List<(Time Start, int Order, float X, float Width)> IdealSlots = new();
            public List<float> MinimumCells = new(), IdealCells = new(), Weights = new(), LeftInk = new();
            public List<bool> BarSlots = new();
        }

        private static AdaptiveSpringMeasure MeasureAdaptiveSprings(List<Note> notes, Dictionary<int, Voice> voices,
            Section section, TextMetrics metrics, SKFont numbers, StructuredScoreRenderSnapshot config, CancellationToken ct)
        {
            const float scale = 1920f / 1800f;
            float size = config.NoteSizePx / scale * section.Ratio("q", 1.1f);
            float lyricSize = config.LyricSizePx / scale * section.Ratio("c", 1.1f);
            float gap = Math.Max(3, config.NoteColumnGapPx / scale ?? 4);
            var result = new AdaptiveSpringMeasure();
            var slots = notes.GroupBy(n => (n.Start, Order: SlotOrder(n))).OrderBy(g => g.Key.Start).ThenBy(g => g.Key.Order).ToArray();
            foreach (var slot in slots)
            {
                ct.ThrowIfCancellationRequested(); float left = 0, right = 0;
                if (result.LeadingSlot < 0 && slot.Any(n => !n.Bar && !n.Invisible)) result.LeadingSlot = result.IdealSlots.Count;
                bool bar = slot.All(n => n.Bar), anchor = slot.All(n => IsEmptyPositionAnchor(n, section));
                foreach (var note in slot)
                {
                    var ink = NoteHorizontalExtent(note, numbers, size / Size, true);
                    left = Math.Max(left, ink.Left); right = Math.Max(right, ink.Right);
                    if (!section.HideChords && note.Chord.Length > 0)
                    {
                        float chord = AnnotationMeasure(note.Chord, metrics.Font(43.2f * section.Ratio("hx")), true);
                        left = Math.Max(left, chord / 2); right = Math.Max(right, chord / 2);
                    }
                    foreach (var verse in voices[note.Voice].Lyrics)
                    {
                        if (note.LyricIndex < 0 || note.LyricIndex >= verse.Cells.Count) continue;
                        var cell = verse.Cells[note.LyricIndex];
                        foreach (string text in metrics.Wrap(cell, lyricSize * cell.Scale, 360))
                        {
                            var word = LyricHorizontalExtent(cell, text, lyricSize * cell.Scale, metrics, config.CompactNoteLayout && !section.StandardLyricPunctuation);
                            left = Math.Max(left, word.Left); right = Math.Max(right, word.Right);
                        }
                    }
                }
                double duration = slot.Where(n => !n.Bar).Select(n => n.Duration.Value).DefaultIfEmpty(.125).Max();
                // Heuristic, not LilyPond's original formula. Bar springs are deliberately weak.
                float weight = bar || anchor ? .12f : (float)Math.Pow(Math.Clamp(duration, .125, 2), .35);
                float minimum = left + right + gap;
                float ideal = minimum + (bar || anchor ? gap : size * .16f * weight);
                result.MinimumCells.Add(minimum); result.IdealCells.Add(ideal); result.Weights.Add(weight);
                result.BarSlots.Add(bar);
                result.LeftInk.Add(left + gap / 2);
                result.IdealSlots.Add((slot.Key.Start, slot.Key.Order, result.IdealWidth + left + gap / 2, ideal));
                result.MinimumWidth += minimum; result.IdealWidth += ideal;
            }
            return result;
        }

        private static float MeasureAdaptiveLeadingInset(Section section, TextMetrics metrics, SKFont numbers,
            StructuredScoreRenderSnapshot config, CancellationToken ct)
        {
            if (section.Blocks.OfType<SystemRow>().Any(row => row.Voices.Count != 1 || row.Segments.Count > 0 || row.Voices[0].Anchor != null)) return 0;
            // Reserve a shared gutter only when a leading repeat actually needs it.
            // Ordinary phrases must not lose capacity to an unused margin.
            if (!section.Blocks.OfType<SystemRow>().Any(row => row.Voices[0].Notes.GroupBy(n => n.SourceSystemIndex)
                .Any(source => source.TakeWhile(n => n.Bar || n.Invisible).Any(n => n.Bar && n.Symbol.Contains(":"))))) return 0;
            float inset = 0;
            foreach (var row in section.Blocks.OfType<SystemRow>())
            {
                // Complex/anchored voices keep their authored common timeline.
                if (row.Voices.Count != 1 || row.Segments.Count > 0 || row.Voices[0].Anchor != null || row.Voices[0].WidthTag.Length > 0) continue;
                var voice = row.Voices[0]; var voices = new Dictionary<int, Voice> { [voice.Id] = voice };
                for (int from = 0; from < voice.Notes.Count;)
                {
                    int first = from;
                    while (first < voice.Notes.Count && (voice.Notes[first].Bar || voice.Notes[first].Invisible)) first++;
                    if (first == voice.Notes.Count) break;
                    var prefix = voice.Notes.Skip(from).Take(first - from + 1).Select(n => n.Copy()).ToList();
                    for (int i = 0; i < prefix.Count; i++) prefix[i].Start = Time.Make(i, 1);
                    inset = Math.Max(inset, MeasureAdaptiveSprings(prefix, voices, section, metrics, numbers, config, ct).LeadingCenter);
                    int bar = first + 1;
                    while (bar < voice.Notes.Count && (!voice.Notes[bar].Bar || voice.Notes[bar].NoSplit)) bar++;
                    from = bar + 1;
                }
            }
            return inset;
        }

        private static bool IsAdaptiveSustainContinuation(IEnumerable<Note> measure, IEnumerable<Arc> arcs,
            IReadOnlyDictionary<int, Voice> voices)
        {
            var notes = measure.Where(n => !n.Bar && !n.Invisible).ToArray();
            var pitched = notes.Where(n => n.Symbol is not ("-" or "0")).ToArray();
            if (pitched.Length != 1 || notes.Any(n => n.Symbol == "0")) return false;
            var end = pitched[0];
            if (notes.Any(n => n.LyricIndex >= 0 && voices[n.Voice].Lyrics.Any(v => n.LyricIndex < v.Cells.Count &&
                v.Cells[n.LyricIndex].Text is not ("/" or "@" or "") &&
                (!string.IsNullOrWhiteSpace(v.Cells[n.LyricIndex].Text) || !string.IsNullOrWhiteSpace(v.Cells[n.LyricIndex].Head))))) return false;
            return arcs.Any(a => a.Tuplet == 0 && ReferenceEquals(a.End, end) && a.Start.Measure < end.Measure &&
                a.Start.Voice == end.Voice && a.Start.Symbol == end.Symbol && a.Start.Octave == end.Octave &&
                a.Start.Accidental == end.Accidental);
        }

        private static Arc[] AdaptiveSemanticArcs(Voice voice, IEnumerable<Arc> arcs)
        {
            var owned = voice.Notes.ToHashSet();
            var voices = new Dictionary<int, Voice> { [voice.Id] = voice };
            // Restrict both endpoints to this timeline. Measure numbers restart in another
            // paragraph, and a matching voice id alone does not prove ownership.
            return arcs.Where(a => owned.Contains(a.Start) && owned.Contains(a.End) &&
                (a.Tuplet > 0 || IsAdaptiveSustainContinuation(voice.Notes.Where(n => n.Measure == a.End.Measure),
                    new[] { a }, voices))).ToArray();
        }

        private static int AdaptiveSemanticBreaks(Layout layout, Score score) => layout.Lines.Select(row => row.Voice)
            .Distinct().Sum(voice => AdaptiveSemanticArcs(voice, score.Arcs)
                .Sum(arc => Math.Max(0, arc.End.RowIndex - arc.Start.RowIndex)));

        private static int[] BalanceAdaptiveMeasures(AdaptiveSpringMeasure[] measures, float capacity, SystemRow system,
            IEnumerable<Arc> arcs, int variant, CancellationToken ct, float leadingInset = 0)
        {
            int count = measures.Length; var ends = new int[count];
            var cost = Enumerable.Repeat(double.PositiveInfinity, count + 1).ToArray(); cost[count] = 0;
            var semanticCost = Enumerable.Repeat(int.MaxValue, count + 1).ToArray(); semanticCost[count] = 0;
            var soft = system.Voices.SelectMany(v => v.Notes).Where(n => system.AdaptiveSoftEnds.Contains(n)).Select(n => n.Measure).ToHashSet();
            var semanticArcs = system.Voices.SelectMany(voice => AdaptiveSemanticArcs(voice, arcs)).ToArray();
            var boundaryCuts = new int[count + 1];
            foreach (var arc in semanticArcs)
                for (int boundary = Math.Max(1, arc.Start.Measure + 1); boundary <= arc.End.Measure && boundary < count; boundary++)
                    boundaryCuts[boundary]++;
            for (int from = count - 1; from >= 0; from--)
            {
                ct.ThrowIfCancellationRequested(); float minimum = 0, ideal = 0;
                float rowCapacity = capacity - (leadingInset > 0 && measures[from].LeadingSlot >= 0 ? Math.Max(0, leadingInset - measures[from].LeadingCenter) : 0);
                for (int end = from + 1; end <= count; end++)
                {
                    minimum += measures[end - 1].MinimumWidth; ideal += measures[end - 1].IdealWidth;
                    if (minimum > rowCapacity + .01f) break;
                    double fill = ideal / rowCapacity;
                    // Keep a dense legal candidate as well as the visually balanced candidate.
                    // Page-first selection must not be limited to two similarly sparse solutions.
                    double badness = (variant == 0 ? 100 : .35) + 12 * Math.Pow(fill - .9, 2);
                    if (fill < .65) badness += 18 * Math.Pow(.65 - fill, 2);
                    if (fill > 1) badness += 20 * Math.Pow(fill - 1, 2);
                    if (end - from == 1 && count > 1) badness += .65;
                    if ((end - from) % 2 != 0) badness += .08;
                    if (soft.Contains(end - 1)) badness -= .12;
                    var last = system.Voices[0].Notes.LastOrDefault(n => n.Measure == end - 1 && !n.Bar);
                    if (last != null && (last.Symbol is "0" or "-" || last.Duration.Value >= 1)) badness -= .06;
                    if (last?.LyricIndex >= 0 && system.Voices[0].Lyrics.Any(v => last.LyricIndex < v.Cells.Count &&
                        v.Cells[last.LyricIndex].Text.TrimEnd().EndsWith('。'))) badness -= .08;
                    double candidate = badness + cost[end];
                    if (semanticCost[end] == int.MaxValue) continue;
                    int cuts = boundaryCuts[end] + semanticCost[end];
                    // A boundary graph, not another song-specific weight: avoid cutting a
                    // tuplet or lyric-free same-pitch sustain whenever a legal path can retain
                    // it. An overwide group still has a minimum-cut path; it is not forbidden.
                    if (cuts < semanticCost[from] || cuts == semanticCost[from] && candidate < cost[from])
                    { semanticCost[from] = cuts; cost[from] = candidate; ends[from] = end; }
                }
                if (ends[from] == 0) throw Error(1, "智能断行没有可容纳的完整小节组合");
            }
            return ends;
        }

        private static void ApplyAdaptiveSprings(AdaptiveSpringMeasure[] measures, int from, int end, float capacity,
            float expansion, bool final, float[] widths, Dictionary<int, List<(Time Start, int Order, float X, float Width)>> slots, float leadingInset = 0)
        {
            float minimum = 0, ideal = 0, weight = 0;
            for (int m = from; m < end; m++) { minimum += measures[m].MinimumWidth; ideal += measures[m].IdealWidth; weight += measures[m].Weights.Sum(); }
            int rigidLeading = leadingInset > 0 ? measures[from].LeadingSlot : -1;
            float leadingPadding = leadingInset > 0 && measures[from].LeadingSlot >= 0 ? Math.Max(0, leadingInset - measures[from].LeadingCenter) : 0;
            capacity -= leadingPadding;
            for (int i = 0; i <= rigidLeading; i++)
            { ideal -= measures[from].IdealCells[i] - measures[from].MinimumCells[i]; weight -= measures[from].Weights[i]; }
            // Ordinary continuation rows justify to the common right boundary. A natural-width
            // expansion cap belongs to short final phrases, not to continuation rows.
            // Only a genuinely short final phrase retains natural, bounded expansion.
            bool justify = !final || ideal / capacity >= .8f;
            float target = justify ? capacity : Math.Min(capacity, ideal * Math.Min(1.25f, expansion));
            var tail = measures[end - 1]; int lastSlot = tail.IdealSlots.Count - 1;
            bool rigidTailBar = justify && lastSlot >= 0 && tail.BarSlots[lastSlot];
            if (rigidTailBar) weight -= tail.Weights[lastSlot];
            float compression = ideal > target ? (target - minimum) / Math.Max(.001f, ideal - minimum) : 1;
            float extra = Math.Max(0, target - ideal);
            for (int m = from; m < end; m++)
            {
                var measure = measures[m]; var values = new List<(Time, int, float, float)>(); float x = m == from ? leadingPadding : 0;
                for (int i = 0; i < measure.IdealSlots.Count; i++)
                {
                    var original = measure.IdealSlots[i];
                    float cell = measure.MinimumCells[i] + (measure.IdealCells[i] - measure.MinimumCells[i]) * Math.Max(0, compression) +
                        extra * (rigidTailBar && m == end - 1 && i == lastSlot ? 0 : measure.Weights[i]) / Math.Max(.001f, weight);
                    if (m == from && i <= rigidLeading) cell = measure.MinimumCells[i];
                    float center = x + measure.LeftInk[i] + (m == from && i <= rigidLeading ? 0 : Math.Max(0, cell - measure.MinimumCells[i]) / 2);
                    values.Add((original.Start, original.Order, center, cell)); x += cell;
                }
                widths[m] = x; slots[m] = values;
            }
        }

        private static double AdaptiveLayoutBadness(Layout layout, bool adaptive)
        {
            if (layout.BandInkBounds.Count == 0) return 0;
            var widths = layout.BandInkBounds.Select(b => Math.Max(0, b.Right - b.Left) / Width).ToArray();
            double badness = widths.Sum(w => 8 * Math.Pow(w - .86, 2)) / widths.Length;
            if (!adaptive) return badness;
            // Compare the final source-to-display mapping, not just page fill and font size.
            // A small font gain must not split every authored phrase across adjacent rows.
            // This is a soft cost: wide Qs may still wrap, and fewer pages remain first.
            int phraseBreaks = layout.Lines.SelectMany(row => row.Notes)
                .Where(note => note.SourceSystemIndex >= 0)
                .GroupBy(note => (note.SourceSystemIndex, note.Voice))
                .Sum(phrase => phrase.Select(note => note.RowIndex).Distinct().Count() - 1);
            return badness + phraseBreaks * .20;
        }
    }
}
