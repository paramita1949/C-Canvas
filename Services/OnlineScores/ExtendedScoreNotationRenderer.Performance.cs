using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace ImageColorChanger.Services.OnlineScores
{
    internal static partial class ExtendedScoreNotationRenderer
    {
        private static float GraceAboveInk(Note note, Section section)
        {
            using var lease = section.AnnotationFace == null ? StructuredScoreRenderFontResolver.Acquire(null) : null;
            using var font = new SkiaSharp.SKFont(section.AnnotationFace ?? lease.Face, 25);
            return note.Grace.Select(grace =>
            {
                font.MeasureText(grace.Symbol, out var ink);
                float top = Math.Max(0, -ink.Top) + 3;
                if (grace.Octave > 0) top = Math.Max(top, 55 + (grace.Octave - 1) * 10);
                if (grace.Accidental.Length > 0) top = Math.Max(top, 52);
                return 68 + top;
            }).DefaultIfEmpty().Max();
        }
        // Runtime-only intermediate representation. No geometry, UI, persisted DTO or song identity.
        // Timeline -> shared control track -> existing route interpreter -> original voice projection.
        private sealed record PerformanceEvent(Note Note, int Row, Time At, int Lane, int Source);
        private sealed class PerformanceTimeline
        {
            public List<PerformanceEvent> Events = new();
            public List<List<PerformanceEvent>> Slots = new();
            public Dictionary<Note, int> SlotOf = new();
            public Dictionary<Note, PerformanceEvent> EventOf = new();
        }

        private static IEnumerable<Voice> PerformanceVoices(SystemRow row) =>
            row.Voices.Concat(row.Segments.Select(s => s.Voice));

        private static PerformanceTimeline BuildPerformanceTimeline(Section section, CancellationToken ct)
        {
            var timeline = new PerformanceTimeline();
            Time origin = Time.Zero;
            int source = 0, rowIndex = 0;
            foreach (var row in section.Blocks.OfType<SystemRow>())
            {
                ct.ThrowIfCancellationRequested();
                var local = new Dictionary<Note, Time>();
                Time rowEnd = Time.Zero;
                void Track(Voice voice, Time begin)
                {
                    Time time = begin;
                    var barLanes = new Dictionary<Time, int>();
                    foreach (var note in voice.Notes)
                    {
                        local.Add(note, time);
                        int lane = 10000;
                        if (note.Bar)
                        { lane = barLanes.GetValueOrDefault(time); barLanes[time] = lane + 1; }
                        var e = new PerformanceEvent(note, rowIndex, origin + time, lane, source++);
                        timeline.Events.Add(e); timeline.EventOf.Add(note, e);
                        time += note.Duration;
                    }
                    if (time.CompareTo(rowEnd) > 0) rowEnd = time;
                }
                foreach (var voice in row.Voices)
                {
                    Time start = Time.Zero;
                    if (voice.Anchor != null && !local.TryGetValue(voice.Anchor, out start))
                        throw Error(rowIndex + 1, $"声部{voice.Id}的共拍锚点不在当前系统");
                    Track(voice, start);
                }
                var fullVoices = row.Voices.Where(v => v.Anchor == null).ToArray();
                if (fullVoices.Length > 1 && fullVoices.Select(v => v.Notes.Aggregate(Time.Zero, (t, n) => t + n.Duration)).Distinct().Count() > 1)
                    throw Error(rowIndex + 1, "同一系统的完整声部总时值不一致，无法同步演唱");
                foreach (var segment in row.Segments)
                {
                    if (segment.Anchor == null || !local.TryGetValue(segment.Anchor, out var start))
                        throw Error(rowIndex + 1, "临时声部缺少可定位的共拍锚点");
                    Track(segment.Voice, start);
                }
                origin += rowEnd; rowIndex++;
            }
            timeline.Slots = timeline.Events.GroupBy(e => (e.At, e.Row, e.Lane))
                .OrderBy(g => g.Key.At).ThenBy(g => g.Key.Row).ThenBy(g => g.Key.Lane)
                .Select(g => g.OrderBy(e => e.Source).ToList()).ToList();
            for (int i = 0; i < timeline.Slots.Count; i++)
                foreach (var e in timeline.Slots[i]) timeline.SlotOf.Add(e.Note, i);
            return timeline;
        }

        private static string PerformanceCommand(string value) =>
            value.Replace(".", "").Replace(" ", "").ToLowerInvariant();

        private static Score BuildSharedControlTrack(Score source, Section section,
            PerformanceTimeline timeline, CancellationToken ct)
        {
            var track = new Score();
            var controlSection = section.Copy(); controlSection.Blocks = new();
            track.Sections.Add(controlSection);
            var controls = new List<Note>();
            var rows = section.Blocks.OfType<SystemRow>().ToArray();
            foreach (var rowGroup in timeline.Slots.Select((slot, i) => (slot, i)).GroupBy(p => p.slot[0].Row))
            {
                var original = rows[rowGroup.Key];
                var voice = new Voice { Id = 1 };
                // Lyric topology, not the textual syllables, drives the shared route interpreter.
                var numbered = PerformanceVoices(original).SelectMany(v => v.Lyrics).Where(v => v.No.HasValue)
                    .GroupBy(v => (v.No, v.ToNo)).Select(g => g.First()).ToList();
                voice.Lyrics = numbered.Count > 0 ? numbered : PerformanceVoices(original)
                    .OrderByDescending(v => v.Lyrics.Count).First().Lyrics.ToList();
                foreach (var (slot, index) in rowGroup)
                {
                    ct.ThrowIfCancellationRequested();
                    var notes = slot.Select(e => e.Note).ToArray();
                    bool bar = notes.All(n => n.Bar);
                    var note = new Note { Symbol = bar ? "|" : "1", Voice = 1 };
                    if (bar)
                    {
                        bool right = notes.Any(n => n.Symbol.StartsWith(':'));
                        bool left = notes.Any(n => n.Symbol.EndsWith(':'));
                        note.Symbol = (right ? ":" : "") + "|" + (left ? ":" : "");
                        var counts = notes.Where(n => n.RepeatTimes.HasValue).Select(n => n.RepeatTimes.Value).Distinct().ToArray();
                        if (counts.Length > 1) throw Error(rowGroup.Key + 1, "同拍声部的反复次数冲突");
                        note.RepeatTimes = counts.Length == 1 ? counts[0] : null;
                    }
                    // Duplicate marks from parallel voices are one global event. Different ordered
                    // jump sequences at the same beat are a real conflict, never last-writer-wins.
                    var sequences = notes.Select(n => n.JumpCommands.Select(PerformanceCommand).ToArray())
                        .Where(s => s.Length > 0).GroupBy(s => string.Join("|", s)).ToArray();
                    if (sequences.Length > 1) throw Error(rowGroup.Key + 1, "同拍声部的跳转指令冲突");
                    if (sequences.Length == 1) note.JumpCommands.AddRange(sequences[0].First());
                    note.Marks = notes.SelectMany(n => n.Marks).Where(m => m is "ds" or "dc" or "fine" or "hs" or "ty").Distinct().ToList();
                    var redirects = note.JumpCommands.Concat(note.Marks.Where(m => m is "ds" or "dc"))
                        .Select(PerformanceCommand).Distinct().ToArray();
                    if (redirects.Length > 1 && sequences.Length == 0)
                        throw Error(rowGroup.Key + 1, "同拍声部的跳转指令冲突");
                    note.PlayStart = notes.Any(n => n.PlayStart);
                    controls.Add(note); voice.Notes.Add(note);
                }
                controlSection.Blocks.Add(new SystemRow { Voices = new() { voice } });
            }
            var endings = source.Endings.Where(e => timeline.SlotOf.ContainsKey(e.Start)).ToArray();
            foreach (var group in endings.GroupBy(e => timeline.SlotOf[e.Start]))
            {
                var signatures = group.Select(e => (End: e.End != null && timeline.SlotOf.TryGetValue(e.End, out int end) ? end : -1,
                    Label: string.Join(",", System.Text.RegularExpressions.Regex.Matches(e.Label, "[0-9]+")
                        .Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).Distinct().OrderBy(n => n)))).Distinct().ToArray();
                if (signatures.Length != 1 || signatures[0].End < 0)
                    throw Error(timeline.Slots[group.Key][0].Row + 1, "同拍声部的房子范围或编号冲突/缺少终点");
                var e = group.First();
                track.Endings.Add(new Ending(controls[group.Key], controls[signatures[0].End], e.Label, e.Closed, e.Height));
            }
            return track;
        }

        private static void MaterializeSharedPerformance(Score source, int sectionIndex, Score output, CancellationToken ct)
        {
            var section = source.Sections[sectionIndex];
            var timeline = BuildPerformanceTimeline(section, ct);
            var track = BuildSharedControlTrack(source, section, timeline, ct);
            // The same repeat/ending/DS/DC/Fine/Coda interpreter serves every voice count.
            var route = BuildLongPageFlowScore(track, ct).RouteVisits;
            var legs = new List<(int From, int To, int? Verse)>();
            foreach (var visit in route)
            {
                if (legs.Count > 0 && legs[^1].To + 1 == visit.SourceNote && legs[^1].Verse == visit.Verse)
                { var last = legs[^1]; legs[^1] = (last.From, visit.SourceNote, last.Verse); }
                else legs.Add((visit.SourceNote, visit.SourceNote, visit.Verse));
            }
            var result = section.Copy(); result.Blocks = new(); output.Sections.Add(result);
            var emittedTexts = new HashSet<int>(); int emitted = 0;
            foreach (var leg in legs)
            {
                ct.ThrowIfCancellationRequested();
                Time at = timeline.Slots[leg.From][0].At;
                Time end = leg.To + 1 < timeline.Slots.Count ? timeline.Slots[leg.To + 1][0].At : timeline.Events
                    .Select(e => e.At + e.Note.Duration).Max();
                // Reject only a real cut through a sustained note; don't invent rests or split source notes.
                foreach (var e in timeline.Events.Where(e => e.Note.Duration.N > 0))
                    if (e.At.CompareTo(at) < 0 && (e.At + e.Note.Duration).CompareTo(at) > 0 ||
                        e.At.CompareTo(end) < 0 && (e.At + e.Note.Duration).CompareTo(end) > 0)
                        throw Error(e.Row + 1, $"演唱跳转切点穿过声部{e.Note.Voice}的持续音符");
                var copy = CopyScore(source, ct);
                var copySection = copy.Sections[sectionIndex];
                var copied = copySection.Blocks.OfType<SystemRow>().SelectMany(PerformanceVoices).SelectMany(v => v.Notes).ToArray();
                var keep = new HashSet<Note>();
                for (int slot = leg.From; slot <= leg.To; slot++)
                    foreach (var e in timeline.Slots[slot])
                    {
                        keep.Add(copied[e.Source]);
                        output.RouteVisits.Add(new LongPageRouteVisit(sectionIndex, e.Source, leg.Verse, e.Note.Symbol,
                            e.Note.Voice, $"{e.At.N}/{e.At.D}"));
                    }
                for (int blockIndex = 0; blockIndex < copySection.Blocks.Count; blockIndex++)
                {
                    var block = copySection.Blocks[blockIndex];
                    if (block is FreeText free)
                    {
                        var next = copySection.Blocks.Skip(blockIndex + 1).OfType<SystemRow>().FirstOrDefault();
                        if (next != null && PerformanceVoices(next).SelectMany(v => v.Notes).Any(keep.Contains) && emittedTexts.Add(blockIndex))
                            result.Blocks.Add(free);
                        continue;
                    }
                    if (block is not SystemRow row) continue;
                    foreach (var voice in PerformanceVoices(row))
                    {
                        voice.Notes = voice.Notes.Where(keep.Contains).ToList();
                        if (voice.Anchor != null && !keep.Contains(voice.Anchor) && voice.Notes.Count > 0)
                            throw Error(1, "展开区间缺少声部共拍锚点");
                        if (leg.Verse.HasValue && voice.Lyrics.Any(v => v.No.HasValue))
                            voice.Lyrics = voice.Lyrics.Where(v => !v.No.HasValue || leg.Verse >= v.No && leg.Verse <= v.ToNo.GetValueOrDefault(v.No.Value)).ToList();
                        else if (leg.Verse.HasValue && voice.Lyrics.Count > 1)
                            voice.Lyrics = new() { voice.Lyrics[Math.Min(leg.Verse.Value - 1, voice.Lyrics.Count - 1)] };
                        foreach (var note in voice.Notes)
                        {
                            if (note.Bar) note.Symbol = note.Symbol.Replace(":", "");
                            note.Repeat = ""; note.RepeatTimes = null; note.JumpCommands.Clear();
                            note.Marks.RemoveAll(m => m is "ds" or "dc" or "fine" or "hs" or "ty");
                        }
                        if ((emitted += voice.Notes.Count) > 12000) throw Error(1, "多声部长页展开超过12000节点预算");
                    }
                    row.Voices.RemoveAll(v => v.Notes.Count == 0);
                    row.Segments.RemoveAll(s => s.Voice.Notes.Count == 0);
                    if (row.Voices.Count == 0) continue;
                    if (PerformanceVoices(row).SelectMany(v => v.Notes).All(n => n.Bar && n.Key.Length == 0 && n.Beat.Length == 0 && n.Comment.Length == 0 && n.Marks.Count == 0)) continue;
                    if (row.VoiceStart != null && !keep.Contains(row.VoiceStart)) row.VoiceStart = null;
                    result.Blocks.Add(row);
                }
                output.Arcs.AddRange(copy.Arcs.Where(a => keep.Contains(a.Start) && keep.Contains(a.End)));
            }
        }
    }
}
