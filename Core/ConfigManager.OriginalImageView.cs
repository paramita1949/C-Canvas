using ImageColorChanger.Services.Images;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.Core
{
    /// <summary>原图设置端口适配；沿用已有 JSON 字段，一次动作只保存一次配置。</summary>
    public partial class ConfigManager : IOriginalImageViewSettings
    {
        public OriginalImageViewPreferences ReadOriginalImageViewPreferences() => new(
            _config.OriginalDisplayMode, _config.OriginalTopScalePercent,
            _config.StructuredScoreOriginalDisplayMode, _config.StructuredScoreOriginalTopScalePercent,
            _config.OriginalModeZoomRatio);

        public void SaveOriginalImageViewPreferences(OriginalImageViewPreferences preferences)
        {
            _config.OriginalDisplayMode = preferences.ImageMode;
            _config.OriginalTopScalePercent = preferences.ImageTopPercent;
            _config.StructuredScoreOriginalDisplayMode = preferences.ScoreMode;
            _config.StructuredScoreOriginalTopScalePercent = preferences.ScoreTopPercent;
            _config.OriginalModeZoomRatio = preferences.ZoomRatio;
            SaveConfig();
        }
    }
}
