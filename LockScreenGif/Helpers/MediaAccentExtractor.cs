using System.IO;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace LockscreenGif.Helpers;

internal static class MediaAccentExtractor
{
    public static async Task<string?> TryExtractDominantHexAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform
            {
                ScaledWidth = 32,
                ScaledHeight = 32,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };

            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage
            );

            var bytes = pixelData.DetachPixelData();
            long sumR = 0,
                sumG = 0,
                sumB = 0,
                weightSum = 0;
            for (var i = 0; i + 3 < bytes.Length; i += 4)
            {
                var b = bytes[i];
                var g = bytes[i + 1];
                var r = bytes[i + 2];
                var a = bytes[i + 3];
                if (a < 64)
                {
                    continue;
                }

                var max = Math.Max(r, Math.Max(g, b));
                var min = Math.Min(r, Math.Min(g, b));
                var saturationWeight = 1 + (max - min) / 16;
                sumR += r * saturationWeight;
                sumG += g * saturationWeight;
                sumB += b * saturationWeight;
                weightSum += saturationWeight;
            }

            if (weightSum == 0)
            {
                return null;
            }

            var avgR = (byte)Math.Clamp(sumR / weightSum, 0, 255);
            var avgG = (byte)Math.Clamp(sumG / weightSum, 0, 255);
            var avgB = (byte)Math.Clamp(sumB / weightSum, 0, 255);
            return $"#{avgR:X2}{avgG:X2}{avgB:X2}";
        }
        catch
        {
            return null;
        }
    }
}
