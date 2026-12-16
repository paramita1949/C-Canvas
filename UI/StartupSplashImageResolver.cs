using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageColorChanger.Utils;
using ImageColorChanger.Services.RemoteConfiguration;

namespace ImageColorChanger.UI
{
    internal static class StartupSplashImageResolver
    {
        private const string SplashImageFileName = "SOM.png";
        private static readonly string[] SupportedExtensions =
        {
            ".png",
            ".jpg",
            ".jpeg",
            ".webp",
            ".bmp"
        };

        public static bool TryLoad(out ImageSource imageSource)
        {
            imageSource = null;
            string[] candidates = EnumerateCandidatePaths(Random.Shared);
            StartupPerfLogger.Mark("Splash.Load.Candidates", $"Count={candidates.Length}");
            foreach (string candidatePath in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidatePath) || !File.Exists(candidatePath))
                {
                    continue;
                }

                try
                {
                    imageSource = LoadBitmap(candidatePath);
                    if (imageSource != null) { StartupPerfLogger.Mark("Splash.Load.Selected", candidatePath); return true; }
                }
                catch (Exception ex)
                {
                    StartupPerfLogger.Error("Splash.Load.Failed", ex);
                    // 单张开屏图损坏时继续尝试其他图片，不能阻断应用启动。
                }
            }

            StartupPerfLogger.Mark("Splash.Load.NoImage", "No valid cache/local/fallback image; startup continues");
            return false;
        }

        internal static IReadOnlyList<string> GetSupportedSplashImagePaths(string splashDirectory)
        {
            if (string.IsNullOrWhiteSpace(splashDirectory) || !Directory.Exists(splashDirectory))
            {
                return Array.Empty<string>();
            }

            return Directory.EnumerateFiles(splashDirectory, "*.*", SearchOption.TopDirectoryOnly)
                .Where(path => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        internal static string SelectRandomSplashImagePath(string splashDirectory, Random random)
        {
            IReadOnlyList<string> images = GetSupportedSplashImagePaths(splashDirectory);
            if (images.Count == 0)
            {
                return null;
            }

            random ??= Random.Shared;
            return images[random.Next(images.Count)];
        }

        internal static string[] EnumerateCandidatePaths(Random random, string baseDirectory = null, IReadOnlyList<string> cachedImages = null)
        {
            random ??= Random.Shared;
            baseDirectory ??= AppDomain.CurrentDomain.BaseDirectory;
            string splashDirectory = Path.Combine(baseDirectory, "data", "splash");
            List<string> candidates = new();
            cachedImages ??= SplashAssetCache.GetDefaultImagePaths();
            if (cachedImages.Count > 0)
            {
                string selected = cachedImages[random.Next(cachedImages.Count)];
                candidates.Add(selected);
                candidates.AddRange(cachedImages.Where(path => !string.Equals(path, selected, StringComparison.OrdinalIgnoreCase)));
            }
            string selectedSplashImage = SelectRandomSplashImagePath(splashDirectory, random);

            if (!string.IsNullOrWhiteSpace(selectedSplashImage))
            {
                candidates.Add(selectedSplashImage);
                foreach (string imagePath in GetSupportedSplashImagePaths(splashDirectory))
                {
                    if (!string.Equals(imagePath, selectedSplashImage, StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add(imagePath);
                    }
                }
            }

            candidates.Add(Path.Combine(baseDirectory, SplashImageFileName));
            return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static ImageSource LoadBitmap(string path)
        {
            return SkiaWpfHelper.LoadBitmapSource(path);
        }
    }
}
