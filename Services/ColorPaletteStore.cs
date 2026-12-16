using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImageColorChanger.Core;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.Services
{
    public sealed class SavedPaletteColor
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Hex { get; set; }
    }

    public sealed class ColorPaletteDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public List<SavedPaletteColor> Saved { get; set; } = new();
        public List<string> Recent { get; set; } = new();
    }

    /// <summary>颜色库以 ui_settings 为唯一持久化源；旧config仅在首次建库时导入。</summary>
    public sealed class ColorPaletteStore
    {
        public const string SettingsKey = "ColorPalette.Library.v1";
        public const int MaximumRecent = 12;
        public const int MaximumSaved = 256;
        public const int MaximumNameLength = 32;
        private readonly IUiSettingsStore _store;
        private ColorPaletteDocument _state;
        public event Action Changed;

        public ColorPaletteStore(IUiSettingsStore store, IEnumerable<ColorPreset> legacy = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            string json = store.GetValue(SettingsKey);
            if (json != null) _state = Read(json);
            else
            {
                var state = new ColorPaletteDocument();
                foreach (var color in legacy ?? Enumerable.Empty<ColorPreset>())
                {
                    if (color == null) continue;
                    string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
                    if (state.Saved.Any(c => c.Hex == hex)) continue;
                    state.Saved.Add(new SavedPaletteColor { Id = Guid.NewGuid().ToString("N"), Name = NormalizeName(color.Name), Hex = hex });
                }
                Validate(state); store.SaveValue(SettingsKey, JsonSerializer.Serialize(state)); _state = state;
            }
        }

        public IReadOnlyList<SavedPaletteColor> SavedColors => _state.Saved.Select(Clone).ToArray();
        public IReadOnlyList<string> RecentColors => _state.Recent.ToArray();
        private static SavedPaletteColor Clone(SavedPaletteColor color) => new() { Id = color.Id, Name = color.Name, Hex = color.Hex };
        private ColorPaletteDocument Copy() => new() { Saved = _state.Saved.Select(Clone).ToList(), Recent = _state.Recent.ToList() };
        private void Commit(ColorPaletteDocument next)
        {
            Validate(next);
            _store.SaveValue(SettingsKey, JsonSerializer.Serialize(next)); // Do not publish state on a failed write.
            _state = next; Changed?.Invoke();
        }

        private static string NormalizeName(string name)
        {
            name = name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameLength || name.Any(char.IsControl))
                throw new ArgumentException("请输入1～32个字的颜色名称");
            return name;
        }
        private static string NormalizeHex(string hex)
        {
            if (!Regex.IsMatch(hex ?? "", @"\A#[0-9a-fA-F]{6}\z")) throw new ArgumentException("颜色值无效");
            return hex.ToUpperInvariant();
        }
        public SavedPaletteColor SaveColor(string name, string hex)
        {
            name = NormalizeName(name); hex = NormalizeHex(hex);
            var next = Copy(); var same = next.Saved.FirstOrDefault(c => c.Hex == hex);
            if (next.Saved.Any(c => c.Id != same?.Id && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("已有同名颜色，请换一个名称");
            if (same != null) { if (same.Name == name) return Clone(same); same.Name = name; }
            else
            {
                if (next.Saved.Count >= MaximumSaved) throw new InvalidOperationException("已保存256种颜色，请先移除不用的颜色");
                same = new SavedPaletteColor { Id = Guid.NewGuid().ToString("N"), Name = name, Hex = hex }; next.Saved.Add(same);
            }
            Commit(next); return Clone(same);
        }
        public bool RemoveColor(string id)
        {
            var next = Copy(); if (next.Saved.RemoveAll(c => c.Id == id) == 0) return false;
            Commit(next); return true;
        }
        public bool RecordRecent(string hex)
        {
            hex = NormalizeHex(hex); if (_state.Recent.FirstOrDefault() == hex) return false;
            var next = Copy(); next.Recent.RemoveAll(c => c == hex); next.Recent.Insert(0, hex);
            next.Recent = next.Recent.Take(MaximumRecent).ToList(); Commit(next); return true;
        }
        private static ColorPaletteDocument Read(string json)
        {
            if (json == null || json.Length > 131072) throw new InvalidDataException("颜色库数据无效");
            var state = JsonSerializer.Deserialize<ColorPaletteDocument>(json); Validate(state); return state;
        }
        private static void Validate(ColorPaletteDocument state)
        {
            if (state == null || state.SchemaVersion != 1 || state.Saved == null || state.Recent == null ||
                state.Saved.Count > MaximumSaved || state.Recent.Count > MaximumRecent) throw new InvalidDataException("不支持的颜色库数据");
            var ids = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var colors = new HashSet<string>();
            foreach (var color in state.Saved)
            {
                if (color == null || !Guid.TryParseExact(color.Id, "N", out _) || !ids.Add(color.Id) ||
                    color.Name != NormalizeName(color.Name) || color.Hex != NormalizeHex(color.Hex) ||
                    !names.Add(color.Name) || !colors.Add(color.Hex)) throw new InvalidDataException("颜色库记录重复或无效");
            }
            if (state.Recent.Any(c => c != NormalizeHex(c)) || state.Recent.Distinct().Count() != state.Recent.Count)
                throw new InvalidDataException("最近颜色记录无效");
        }

        /// <summary>增量数据库迁移：本机颜色优先，导入新色；同名异色自动添加导入后缀。</summary>
        public static string MergeJson(string localJson, string incomingJson)
        {
            var local = Read(localJson); var incoming = Read(incomingJson);
            foreach (var color in incoming.Saved)
            {
                if (local.Saved.Any(c => c.Hex == color.Hex)) continue;
                if (local.Saved.Count >= MaximumSaved) throw new InvalidDataException("合并后的颜色库超过256种颜色");
                var added = Clone(color); int suffix = 0;
                while (local.Saved.Any(c => c.Name.Equals(added.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    string end = suffix++ == 0 ? "（导入）" : $"（导入{suffix}）";
                    added.Name = color.Name.Substring(0, Math.Min(color.Name.Length, MaximumNameLength - end.Length)) + end;
                }
                if (local.Saved.Any(c => c.Id == added.Id)) added.Id = Guid.NewGuid().ToString("N");
                local.Saved.Add(added);
            }
            local.Recent = local.Recent.Concat(incoming.Recent).Distinct().Take(MaximumRecent).ToList();
            Validate(local); return JsonSerializer.Serialize(local);
        }
    }
}
