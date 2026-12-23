using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChineseView.Models;

/// <summary>
/// An OCR map paired with an independent, frozen copy of its original capture.
/// Recognition coordinates may use a different scale than the screenshot.
/// </summary>
public sealed record OcrVisualMap(
    CaptureBounds ScreenBounds,
    OcrRecognitionResult Recognition,
    BitmapSource Screenshot)
{
    public static OcrVisualMap Create(
        Bitmap originalCapture,
        CaptureBounds screenBounds,
        OcrRecognitionResult recognition)
    {
        ArgumentNullException.ThrowIfNull(originalCapture);
        ArgumentNullException.ThrowIfNull(recognition);
        if (originalCapture.Width != screenBounds.Width ||
            originalCapture.Height != screenBounds.Height)
        {
            throw new ArgumentException(
                "The capture must keep the original physical size of the map.",
                nameof(screenBounds));
        }
        if (recognition.ImageWidth <= 0 || recognition.ImageHeight <= 0)
        {
            throw new ArgumentException(
                "The recognized image must have a positive size.",
                nameof(recognition));
        }

        var width = originalCapture.Width;
        var height = originalCapture.Height;
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        var data = originalCapture.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            // Copy logical rows individually so padding and negative GDI
            // strides cannot invert the image. No HBITMAP or encoder is used.
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(
                    IntPtr.Add(data.Scan0, y * data.Stride),
                    pixels,
                    y * stride,
                    stride);
            }
        }
        finally
        {
            originalCapture.UnlockBits(data);
        }

        var screenshot = BitmapSource.Create(
            width, height, 96d, 96d, PixelFormats.Bgra32, null, pixels, stride);
        screenshot.Freeze();
        return new OcrVisualMap(screenBounds, recognition, screenshot);
    }
}
