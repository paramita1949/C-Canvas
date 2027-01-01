using ImageColorChanger.Core;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.Services.Images
{
    public enum OriginalImageContent { Image, ScorePage, LongScore, ScoreReferenceImage }

    public sealed record OriginalImageViewPreferences(
        OriginalDisplayMode ImageMode = OriginalDisplayMode.Fit, int ImageTopPercent = 80,
        OriginalDisplayMode ScoreMode = OriginalDisplayMode.FitTop, int ScoreTopPercent = 100, double ZoomRatio = 1.0);

    public readonly record struct OriginalImageViewSnapshot(bool IsOriginal, OriginalDisplayMode Mode,
        int TopPercent, double ZoomRatio, bool IsScorePage);

    public readonly record struct OriginalImageViewNavigation(bool UsesScorePreferences, string ScoreAnchor,
        bool PreviousOriginal, double PreviousZoom, bool IsScorePage);

    /// <summary>
    /// 原图显示状态的唯一入口。模式/置顶比例按普通图片与码谱分开，滚轮缩放全局共享。
    /// 调用方只提交内容类型与用户动作；切歌、翻页、图片兜底不重置用户缩放。
    /// </summary>
    public sealed class OriginalImageViewController
    {
        private IOriginalImageViewSettings settings;
        private OriginalImageViewPreferences preferences = new();
        private OriginalImageViewNavigation navigation;
        private bool settingsDirty;
        public OriginalImageViewController(IOriginalImageViewSettings settings = null) => Attach(settings);
        public bool UsesScorePreferences => navigation.UsesScorePreferences;
        public bool IsScorePage => navigation.IsScorePage;
        public OriginalDisplayMode DisplayMode => UsesScorePreferences ? preferences.ScoreMode : preferences.ImageMode;
        public int TopPercent => UsesScorePreferences ? preferences.ScoreTopPercent : preferences.ImageTopPercent;
        public double ZoomRatio => preferences.ZoomRatio;

        public void Attach(IOriginalImageViewSettings store)
        {
            settings = store;
            preferences = Normalize(store?.ReadOriginalImageViewPreferences() ?? preferences);
            settingsDirty = false;
        }
        private static OriginalImageViewPreferences Normalize(OriginalImageViewPreferences value) => value with
        {
            ImageMode = OriginalImageLayoutPolicy.NormalizeMode(value.ImageMode),
            ScoreMode = OriginalImageLayoutPolicy.NormalizeMode(value.ScoreMode),
            ImageTopPercent = OriginalImageLayoutPolicy.NormalizeTopPercent(value.ImageTopPercent),
            ScoreTopPercent = OriginalImageLayoutPolicy.NormalizeTopPercent(value.ScoreTopPercent),
            ZoomRatio = OriginalImageLayoutPolicy.NormalizeZoom(value.ZoomRatio)
        };
        private void Update(OriginalImageViewPreferences value, bool persist)
        {
            value = Normalize(value);
            if (value != preferences) { preferences = value; settingsDirty = true; }
            if (persist) Save();
        }
        public void SetZoom(double zoom, bool persist = true) => Update(preferences with { ZoomRatio = zoom }, persist);
        public void SetDisplayMode(OriginalDisplayMode mode, bool persist = true) => Update(UsesScorePreferences
            ? preferences with { ScoreMode = mode } : preferences with { ImageMode = mode }, persist);
        public void SetTopPercent(int percent, bool persist = true) => Update(UsesScorePreferences
            ? preferences with { ScoreTopPercent = percent } : preferences with { ImageTopPercent = percent }, persist);
        public void Save()
        {
            if (!settingsDirty || settings == null) return;
            settings.SaveOriginalImageViewPreferences(preferences);
            settingsDirty = false;
        }
        public OriginalImageViewNavigation CaptureNavigation() => navigation;
        public void RestoreNavigation(OriginalImageViewNavigation value) => navigation = value;
        public OriginalImageViewSnapshot Snapshot(bool original, double currentZoom) =>
            new(original, DisplayMode, TopPercent, original ? ZoomRatio : currentZoom, IsScorePage);

        public OriginalImageViewSnapshot SelectContent(OriginalImageContent content, string path,
            bool markedOriginal, bool currentOriginal, double currentZoom)
        {
            if (content is OriginalImageContent.ScorePage or OriginalImageContent.ScoreReferenceImage)
            {
                bool page = content == OriginalImageContent.ScorePage;
                if (!UsesScorePreferences) navigation = new(true, path, currentOriginal, currentZoom, page);
                else navigation = navigation with { ScoreAnchor = path, IsScorePage = page };
                return Snapshot(true, currentZoom);
            }
            bool original = markedOriginal || currentOriginal;
            double zoom = currentZoom;
            if (UsesScorePreferences)
            {
                original = markedOriginal || (path == navigation.ScoreAnchor && navigation.PreviousOriginal);
                zoom = navigation.PreviousZoom;
                navigation = default;
            }
            if (content == OriginalImageContent.LongScore) original = false;
            return Snapshot(original, zoom);
        }
    }
}
