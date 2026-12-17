using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TapTapCat;

internal static class CustomAvatarImage
{
    internal static BitmapSource Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 20 * 1024 * 1024)
            throw new InvalidDataException("PNG должен весить не больше 20 МБ.");

        try
        {
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            if (width > 4096 || height > 4096)
                throw new InvalidDataException("Ширина и высота PNG должны быть не больше 4096 пикселей.");

            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);
            var bounds = FindVisibleBounds(pixels, width, height, stride);
            if (bounds.IsEmpty)
                throw new InvalidDataException("Изображение полностью прозрачное. Выбери PNG с видимым персонажем.");

            BitmapSource avatar = new CroppedBitmap(converted, bounds);
            double scale = 512.0 / Math.Max(bounds.Width, bounds.Height);
            if (scale < 1)
            {
                double scaleX = Math.Max(scale, 1.0 / bounds.Width);
                double scaleY = Math.Max(scale, 1.0 / bounds.Height);
                avatar = new TransformedBitmap(avatar, new ScaleTransform(scaleX, scaleY));
            }
            if (avatar.Format != PixelFormats.Bgra32)
                avatar = new FormatConvertedBitmap(avatar, PixelFormats.Bgra32, null, 0);

            // Copy the result so the source file can be closed and the original bitmap released.
            stride = avatar.PixelWidth * 4;
            var thumbnail = new byte[stride * avatar.PixelHeight];
            avatar.CopyPixels(thumbnail, stride, 0);
            var result = BitmapSource.Create(avatar.PixelWidth, avatar.PixelHeight, 96, 96,
                PixelFormats.Bgra32, null, thumbnail, stride);
            result.Freeze();
            return result;
        }
        catch (Exception error) when (error is FileFormatException or NotSupportedException or COMException)
        {
            throw new InvalidDataException("Не удалось прочитать изображение. Выбери исправный PNG-файл.", error);
        }
    }

    private static Int32Rect FindVisibleBounds(byte[] pixels, int width, int height, int stride)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0, alpha = y * stride + 3; x < width; x++, alpha += 4)
            {
                if (pixels[alpha] == 0)
                    continue;

                left = Math.Min(x, left);
                right = Math.Max(x, right);
                top = Math.Min(y, top);
                bottom = y;
            }
        }

        return right < 0 ? Int32Rect.Empty : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    internal static void SavePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
