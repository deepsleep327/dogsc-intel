using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DogSC.Capture.Export;

/// <summary>
/// 把图片文件（jpg/png/bmp/webp 等 WIC 支持的格式）解码成自上而下的
/// BGRA 像素，供画布壁纸背景使用。走 WIC（BitmapDecoder），不挑容器；
/// 自动应用 EXIF 方向。
/// </summary>
public static class ImageFrameReader
{
    public static byte[] DecodeToBgra(
        string path,
        out int width,
        out int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("壁纸文件不存在。", path);
        }

        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(File.ReadAllBytes(path));
            _ = writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            _ = writer.FlushAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }

        stream.Seek(0);
        BitmapDecoder decoder = BitmapDecoder
            .CreateAsync(stream)
            .AsTask()
            .GetAwaiter()
            .GetResult();

        // OrientedPixelWidth/Height 已按 EXIF 方向校正。
        width = checked((int)decoder.OrientedPixelWidth);
        height = checked((int)decoder.OrientedPixelHeight);
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("壁纸像素尺寸无效。");
        }

        var pixelData = decoder
            .GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage)
            .AsTask()
            .GetAwaiter()
            .GetResult();

        byte[] bgra = pixelData.DetachPixelData();
        if (bgra.Length != width * height * 4)
        {
            throw new InvalidOperationException("壁纸像素数据尺寸与声明不符。");
        }

        return bgra;
    }
}
