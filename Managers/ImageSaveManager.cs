using System;
using System.IO;
using SkiaSharp;
using ImageColorChanger.Core;
using ImageColorChanger.Services.OnlineScores;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace ImageColorChanger.Managers
{
    /// <summary>
    /// 图片保存管理器
    /// 负责处理图片保存功能（支持原图和效果图）
    /// </summary>
    public class ImageSaveManager
    {
        private readonly ImageProcessor _imageProcessor;
        public string LastError { get; private set; }

        /// <summary>
        /// 构造函数
        /// </summary>
        public ImageSaveManager(ImageProcessor imageProcessor)
        {
            _imageProcessor = imageProcessor ?? throw new ArgumentNullException(nameof(imageProcessor));
        }

        /// <summary>
        /// 保存当前显示的图片（根据效果状态）
        /// </summary>
        /// <param name="currentImagePath">当前图片路径（用于建议文件名）</param>
        /// <returns>保存是否成功</returns>
        public bool SaveEffectImage(string currentImagePath = null)
        {
            LastError = null;
            if (_imageProcessor.CurrentImage == null)
            {
                LastError = "请先打开一张图片";
                return false;
            }

            try
            {
                var structured = _imageProcessor.CurrentStructuredScore ??
                    (string.IsNullOrEmpty(currentImagePath) ? null : StructuredScoreDocument.ReadFromFile(currentImagePath));
                // 确定效果类型
                string effectName = _imageProcessor.IsInverted ? "变色" : "原图";

                // 准备保存对话框
                var saveDialog = new SaveFileDialog
                {
                    Title = $"另存{effectName}图",
                    Filter = "PNG 图片|*.png|JPEG 图片|*.jpg;*.jpeg|所有文件|*.*",
                    DefaultExt = ".png",
                    FilterIndex = 1
                };

                // 设置建议的文件名和初始目录
                if (!string.IsNullOrEmpty(currentImagePath) && File.Exists(currentImagePath))
                {
                    var fileInfo = new FileInfo(currentImagePath);
                    saveDialog.FileName = fileInfo.Name;
                    saveDialog.InitialDirectory = fileInfo.DirectoryName;
                }
                else
                {
                    saveDialog.FileName = $"{effectName}图片.png";
                    saveDialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                }

                // 显示对话框
                if (saveDialog.ShowDialog() != true)
                {
                    return false; // 用户取消
                }

                var savePath = saveDialog.FileName;

                // 根据效果状态准备要保存的图片
                SKBitmap imageToSave;
                
                if (_imageProcessor.IsInverted && structured==null)
                {
                    // 应用变色效果
                    imageToSave = _imageProcessor.ApplyYellowTextEffectForSave();
                }
                else
                {
                    imageToSave = _imageProcessor.CurrentImage.Copy();
                }

                if (imageToSave == null)
                {
                    LastError = "准备保存图片失败";
                    return false;
                }

                // 根据扩展名保存
                var extension = Path.GetExtension(savePath).ToLower();
                
                using var imageLease=imageToSave;
                using var flattened=structured!=null&&extension is ".jpg" or ".jpeg" ? FlattenForJpeg(imageToSave,StructuredScoreDocument.ParseTextColor(ConfigManager.Instance.ImageBackgroundColor)):null;
                var encoded=flattened??imageToSave;
                bool saveSuccess = false;
                using (var stream = File.Create(savePath))
                {
                    if (extension == ".jpg" || extension == ".jpeg")
                    {
                        saveSuccess = encoded.Encode(stream, SKEncodedImageFormat.Jpeg, 95);
                    }
                    else if (extension == ".png")
                    {
                        saveSuccess = encoded.Encode(stream, SKEncodedImageFormat.Png, 100);
                    }
                    else
                    {
                        // 默认保存为PNG
                        saveSuccess = encoded.Encode(stream, SKEncodedImageFormat.Png, 100);
                    }
                }

                // 释放临时图片
                if (_imageProcessor.IsInverted && structured==null)
                {
                    imageToSave.Dispose();
                }
                
                // 静默保存，不显示成功提示（与Python版本一致）
                if (saveSuccess && structured != null)
                {
                    if (extension is ".jpg" or ".jpeg") structured.Save(Path.ChangeExtension(savePath, StructuredScoreDocument.Extension));
                    else structured.WritePng(savePath, savePath, System.Threading.CancellationToken.None);
                }
                return saveSuccess;
            }
            catch (Exception ex)
            {
                LastError = $"保存图片失败: {ex.Message}";
                return false;
            }
        }

        internal static SKBitmap FlattenForJpeg(SKBitmap source,SKColor background)
        {
            var flattened=new SKBitmap(source.Width,source.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
            using var canvas=new SKCanvas(flattened);canvas.Clear(background);canvas.DrawBitmap(source,0,0);return flattened;
        }

        /// <summary>
        /// 快速导出原图（不弹对话框，直接保存到指定路径）
        /// </summary>
        public bool QuickSave(string targetPath)
        {
            if (_imageProcessor.CurrentImage == null)
            {
                return false;
            }

            try
            {
                var structured = _imageProcessor.CurrentStructuredScore ??
                    (string.IsNullOrEmpty(_imageProcessor.CurrentImagePath) ? null : StructuredScoreDocument.ReadFromFile(_imageProcessor.CurrentImagePath));
                var extension = Path.GetExtension(targetPath).ToLower();
                
                SKBitmap imageToSave;
                
                if (_imageProcessor.IsInverted && structured==null)
                {
                    imageToSave = _imageProcessor.ApplyYellowTextEffectForSave();
                }
                else
                {
                    imageToSave = _imageProcessor.CurrentImage.Copy();
                }

                if (imageToSave == null)
                    return false;

                using var imageLease=imageToSave;
                using var flattened=structured!=null&&extension is ".jpg" or ".jpeg" ? FlattenForJpeg(imageToSave,StructuredScoreDocument.ParseTextColor(ConfigManager.Instance.ImageBackgroundColor)):null;
                var encoded=flattened??imageToSave;
                bool saveSuccess = false;
                using (var stream = File.Create(targetPath))
                {
                    if (extension == ".jpg" || extension == ".jpeg")
                    {
                        saveSuccess = encoded.Encode(stream, SKEncodedImageFormat.Jpeg, 95);
                    }
                    else
                    {
                        saveSuccess = encoded.Encode(stream, SKEncodedImageFormat.Png, 100);
                    }
                }

                if (_imageProcessor.IsInverted && structured==null)
                {
                    imageToSave.Dispose();
                }
                
                if (saveSuccess && structured != null)
                {
                    if (extension is ".jpg" or ".jpeg") structured.Save(Path.ChangeExtension(targetPath, StructuredScoreDocument.Extension));
                    else structured.WritePng(targetPath, targetPath, System.Threading.CancellationToken.None);
                }
                return saveSuccess;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
