using System;
using System.Collections.Generic;
using System.Linq;
using ImageColorChanger.Core;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.UI.Controls.Common
{
    /// <summary>配色窗口只操作目标接口；图片变色、背景与码谱各自实现，不由UI猜测状态。</summary>
    public abstract class ColorSettingsTarget : IDisposable
    {
        protected readonly ConfigManager Config;
        private readonly Func<bool> _available;
        protected ColorSettingsTarget(ConfigManager config, Func<bool> available)
        { Config = config ?? throw new ArgumentNullException(nameof(config)); _available = available ?? (() => true); }
        public abstract string Title { get; }
        public abstract bool SupportsSplit { get; }
        public virtual string InitialStatus => SupportsSplit ? "颜色对全部码谱生效" : "选色立即应用到当前图片";
        public virtual string AppliedStatus => SupportsSplit ? "已保存，全部码谱同步更新" : "已保存，当前图片已变色";
        public abstract string PrimaryColor { get; }
        public virtual string SecondaryColor => PrimaryColor;
        public virtual bool SameColor => true;
        public bool IsAvailable => _available();
        public event Action Changed;
        protected void NotifyChanged() => Changed?.Invoke();
        protected void EnsureAvailable()
        { if (!IsAvailable) throw new InvalidOperationException("当前画面已切换，请为当前图片或码谱重新打开配色窗口"); }
        public virtual List<ColorPreset> GetPresets() => Config.GetStructuredScoreColorPresets();
        public virtual List<ColorPreset> GetCommonPresets() => Config.GetBuiltInColorPresets();
        private readonly List<string> _recent = new();
        public IReadOnlyList<string> GetRecentColors() => Config.ColorPalette?.RecentColors ?? _recent;
        public IReadOnlyList<ImageColorChanger.Services.SavedPaletteColor> GetSavedColors() => Config.ColorPalette?.SavedColors ??
            Config.GetLegacyCustomColorPresets().Select(p => new ImageColorChanger.Services.SavedPaletteColor {
                Id = p.Name, Name = p.Name, Hex = $"#{p.R:X2}{p.G:X2}{p.B:X2}" }).ToArray();
        public string ColorName(string hex) => GetSavedColors().FirstOrDefault(p => p.Hex == hex)?.Name ??
            GetPresets().FirstOrDefault(p => $"#{p.R:X2}{p.G:X2}{p.B:X2}" == hex)?.Name ?? hex;
        public void RecordRecent(string hex)
        {
            if (Config.ColorPalette != null) Config.ColorPalette.RecordRecent(hex);
            else { _recent.Remove(hex); _recent.Insert(0, hex); if (_recent.Count > 12) _recent.RemoveAt(12); }
        }
        public bool SavePreset(string hex, string name = null)
        {
            name ??= "自定义 " + hex;
            if (Config.ColorPalette != null) { Config.ColorPalette.SaveColor(name, hex); return true; }
            var c = StructuredScoreDocument.ParseTextColor(hex);
            return Config.AddCustomColorPreset(name, c.Red, c.Green, c.Blue);
        }
        public bool RemoveSavedColor(string id) => Config.ColorPalette != null ? Config.ColorPalette.RemoveColor(id) : Config.RemoveCustomColorPreset(id);
        public abstract void ApplyColor(string hex, bool secondary);
        public virtual void SetSameColor(bool same) { }
        public virtual void Dispose() { }
    }

    public sealed class ScoreColorSettingsTarget : ColorSettingsTarget
    {
        public ScoreColorSettingsTarget(ConfigManager config, Func<bool> available = null) : base(config, available)
        { Config.StructuredScoreTextColorChanged += OnChanged; }
        public override string Title => "码谱颜色";
        public override bool SupportsSplit => true;
        public override string PrimaryColor => Config.StructuredScoreTextColor;
        public override string SecondaryColor => Config.StructuredScoreLyricColor ?? PrimaryColor;
        public override bool SameColor => Config.StructuredScoreLyricColor == null;
        public override void ApplyColor(string hex, bool secondary)
        {
            EnsureAvailable(); StructuredScoreDocument.ParseTextColor(hex);
            if (secondary && !SameColor) Config.StructuredScoreLyricColor = hex;
            else Config.StructuredScoreTextColor = hex;
        }
        public override void SetSameColor(bool same)
        {
            EnsureAvailable();
            if (SameColor != same) Config.StructuredScoreLyricColor = same ? null : PrimaryColor;
        }
        private void OnChanged() => NotifyChanged();
        public override void Dispose() => Config.StructuredScoreTextColorChanged -= OnChanged;
    }

    public sealed class ImageColorSettingsTarget : ColorSettingsTarget
    {
        private readonly Action<string> _apply;
        public ImageColorSettingsTarget(ConfigManager config, Func<bool> available, Action<string> apply) : base(config, available)
        { _apply = apply ?? throw new ArgumentNullException(nameof(apply)); }
        public override string Title => "图片变色";
        public override bool SupportsSplit => false;
        public override string PrimaryColor => $"#{Config.TargetColorR:X2}{Config.TargetColorG:X2}{Config.TargetColorB:X2}";
        public override void ApplyColor(string hex, bool secondary)
        { EnsureAvailable(); StructuredScoreDocument.ParseTextColor(hex); _apply(hex); NotifyChanged(); }
    }

    public sealed class ImageBackgroundColorSettingsTarget : ColorSettingsTarget
    {
        private readonly Action<string> _apply;
        public ImageBackgroundColorSettingsTarget(ConfigManager config, Func<bool> available, Action<string> apply) : base(config, available)
        {
            _apply = apply ?? throw new ArgumentNullException(nameof(apply));
            Config.ImageBackgroundColorChanged += OnChanged;
        }
        public override string Title => "图片背景";
        public override bool SupportsSplit => false;
        public override string InitialStatus => "用于图片显示区域";
        public override string AppliedStatus => "已保存，图片背景已更新";
        public override string PrimaryColor => ImageBackgroundColorCatalog.Normalize(Config.ImageBackgroundColor);
        public override List<ColorPreset> GetCommonPresets() => ImageBackgroundColorCatalog.Presets.Select(p =>
        {
            var color = StructuredScoreDocument.ParseTextColor(p.Hex);
            return new ColorPreset { Name = p.Name, R = color.Red, G = color.Green, B = color.Blue, IsBuiltIn = true };
        }).ToList();
        public override List<ColorPreset> GetPresets() => GetCommonPresets();
        public override void ApplyColor(string hex, bool secondary)
        { EnsureAvailable(); StructuredScoreDocument.ParseTextColor(hex); _apply(hex); }
        private void OnChanged(string hex) => NotifyChanged();
        public override void Dispose() => Config.ImageBackgroundColorChanged -= OnChanged;
    }
}
