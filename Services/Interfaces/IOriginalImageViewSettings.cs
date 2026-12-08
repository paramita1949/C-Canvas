using ImageColorChanger.Services.Images;

namespace ImageColorChanger.Services.Interfaces
{
    /// <summary>原图显示模块的设置端口；不依赖窗口、数据库或歌曲文件。</summary>
    public interface IOriginalImageViewSettings
    {
        OriginalImageViewPreferences ReadOriginalImageViewPreferences();
        void SaveOriginalImageViewPreferences(OriginalImageViewPreferences preferences);
    }
}
