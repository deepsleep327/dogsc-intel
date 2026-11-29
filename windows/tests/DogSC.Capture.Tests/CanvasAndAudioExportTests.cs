using DogSC.Capture.Editor;
using DogSC.Capture.Export;
using DogSC.Core.Editor;
using DogSC.Core.Project;
using DogSC.Core.Styling;
using NAudio.Wave;
using Xunit;

namespace DogSC.Capture.Tests;

public class CanvasComposerTests
{
    // 2:1 源（64×32）在正方形画布下：画布 = 32×32（预设短边），
    // 内容信箱化为 32×16，位于 y=8..24。
    private static (CanvasComposer Composer, CanvasLayout Layout) CreateComposer(
        CanvasAppearance appearance)
    {
        CanvasLayout layout = CanvasLayoutSolver.Solve(appearance, 64, 32, 64, 32);
        return (new CanvasComposer(layout, appearance), layout);
    }

    [Fact]
    public void 内容按圆角覆盖合成到背景上()
    {
        var appearance = new CanvasAppearance(
            ratio: CanvasAspectRatio.Square,
            background: new HexColor(0x11_22_33));
        (CanvasComposer composer, _) = CreateComposer(appearance);
        byte[] content = NewSolid(32, 16, 0, 0, 255);

        byte[] canvas = composer.Compose(content, 32, 16);

        Assert.Equal(32, composer.CanvasWidth);
        Assert.Equal(32, composer.CanvasHeight);
        // 中心是内容（红色）。
        int center = (16 * 32 + 16) * 4;
        Assert.Equal(255, canvas[center + 2]);
        Assert.Equal(0, canvas[center]);
        // 顶部信箱区是背景色 #112233（BGRA: 0x33,0x22,0x11）。
        int topBackground = (2 * 32 + 16) * 4;
        Assert.Equal(0x33, canvas[topBackground]);
        Assert.Equal(0x22, canvas[topBackground + 1]);
        Assert.Equal(0x11, canvas[topBackground + 2]);
        Assert.Equal(255, canvas[topBackground + 3]);
    }

    [Fact]
    public void 圆角外的角落显示背景()
    {
        var appearance = new CanvasAppearance(
            ratio: CanvasAspectRatio.Square,
            cornerRadius: CanvasAppearance.MaximumCornerRadiusFraction,
            background: new HexColor(0x11_22_33));
        (CanvasComposer composer, CanvasLayout layout) = CreateComposer(appearance);
        // 圆角 = 0.12×画布短边 32 = 3.84px。
        Assert.Equal(3.84, layout.CornerRadius, precision: 2);
        byte[] content = NewSolid(32, 16, 0, 0, 255);

        byte[] canvas = composer.Compose(content, 32, 16);

        // 内容区左上角像素 (0,8) 在圆角外，应为背景。
        int corner = (8 * 32 + 0) * 4;
        Assert.Equal(0x33, canvas[corner]);
        Assert.Equal(0x22, canvas[corner + 1]);
        Assert.Equal(0x11, canvas[corner + 2]);
        // 左边缘中点 (0,16) 在圆角内，应为内容红色。
        int midLeft = (16 * 32 + 0) * 4;
        Assert.Equal(255, canvas[midLeft + 2]);
    }

    [Fact]
    public void 描边画在内容之外()
    {
        var appearance = new CanvasAppearance(
            ratio: CanvasAspectRatio.Square,
            borderWidth: 0.05,
            borderColor: new HexColor(0xFF_00_00),
            background: new HexColor(0x11_22_33));
        (CanvasComposer composer, _) = CreateComposer(appearance);
        byte[] content = NewSolid(32, 16, 0, 0, 255);

        byte[] canvas = composer.Compose(content, 32, 16);

        // 描边宽度被钳制到 0.03×32 = 0.96 → 至少 1px：内容上缘之外 1px 处为描边中心，全红。
        int borderPixel = (7 * 32 + 16) * 4;
        Assert.Equal(255, canvas[borderPixel + 2]);
        Assert.Equal(0, canvas[borderPixel + 1]);
        // 再往外 3px 已超出描边宽度，回到纯背景。
        int outsidePixel = (4 * 32 + 16) * 4;
        Assert.Equal(0x33, canvas[outsidePixel]);
        Assert.Equal(0x11, canvas[outsidePixel + 2]);
    }

    [Fact]
    public void 阴影使内容边缘外的背景变暗()
    {
        var appearance = new CanvasAppearance(
            ratio: CanvasAspectRatio.Square,
            shadowStrength: 1,
            background: HexColor.White);
        (CanvasComposer composer, _) = CreateComposer(appearance);
        byte[] content = NewSolid(32, 16, 255, 255, 255);

        byte[] canvas = composer.Compose(content, 32, 16);

        // 紧贴内容上缘 1px 的像素应有阴影（比纯白暗）。
        int nearEdge = (7 * 32 + 16) * 4;
        Assert.True(canvas[nearEdge] < 250, "内容边缘外应有阴影衰减。");
        // 远离内容的左上角不受阴影影响。
        int farCorner = (1 * 32 + 1) * 4;
        Assert.Equal(255, canvas[farCorner]);
    }

    [Fact]
    public void ComposeInto可复用画布缓冲()
    {
        var appearance = new CanvasAppearance(ratio: CanvasAspectRatio.Square);
        (CanvasComposer composer, CanvasLayout layout) = CreateComposer(appearance);
        byte[] canvas = new byte[layout.CanvasWidth * layout.CanvasHeight * 4];
        byte[] content = NewSolid(32, 16, 10, 20, 30);

        composer.ComposeInto(content, 32, 16, canvas);
        byte[] first = composer.Compose(content, 32, 16);

        Assert.Equal(first, canvas);
    }

    [Fact]
    public void 有向距离场符号正确()
    {
        Assert.True(CanvasComposer.RoundedRectSignedDistance(32, 32, 0, 0, 64, 64, 0) < 0);
        Assert.True(CanvasComposer.RoundedRectSignedDistance(-1, 32, 0, 0, 64, 64, 0) > 0);
        Assert.True(CanvasComposer.RoundedRectSignedDistance(32, 32, 0, 0, 64, 64, 16) < 0);
        Assert.True(CanvasComposer.RoundedRectSignedDistance(0, 0, 0, 0, 64, 64, 16) > 0);
        Assert.Equal(0, CanvasComposer.RoundedRectSignedDistance(32, -0, 0, 0, 64, 64, 0), 5);
    }

    private static byte[] NewSolid(int width, int height, byte b, byte g, byte r)
    {
        var buffer = new byte[width * height * 4];
        for (int offset = 0; offset < buffer.Length; offset += 4)
        {
            buffer[offset] = b;
            buffer[offset + 1] = g;
            buffer[offset + 2] = r;
            buffer[offset + 3] = 255;
        }

        return buffer;
    }
}

public class CanvasExportTests
{
    [Fact]
    public void 固定比例改变导出尺寸()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path)
            .WithCanvas(new CanvasAppearance(ratio: CanvasAspectRatio.Square));
        string output = Path.Combine(session.Path, "exports", "square.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        Assert.True(File.Exists(output));
        // 短边沿用预设：120×120 正方形画布，内容上下信箱化。
        Assert.Equal(120, result.Width);
        Assert.Equal(120, result.Height);
        Assert.Equal(30, result.FrameCount);
    }

    [Fact]
    public void 留白扩展自适应画布()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 160, height: 120, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path)
            .WithCanvas(new CanvasAppearance(padding: 0.05));
        string output = Path.Combine(session.Path, "exports", "padding.mp4");
        ExportResult result = TimelineExporter.Export(project, session.Path, output);

        // 自适应 + 留白：内容保持 160×120，画布四周各扩 6px 留白。
        Assert.Equal(172, result.Width);
        Assert.Equal(132, result.Height);
        Assert.Equal(30, result.FrameCount);
    }

    [Fact]
    public void 区间导出只包含选定范围()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 2, width: 96, height: 64, fps: 30);
        session.WriteSineWav("media/system-audio.wav", seconds: 2);
        session.WriteManifest(duration: 2, systemAudio: "media/system-audio.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "range.mp4");
        ExportResult result = TimelineExporter.Export(
            project,
            session.Path,
            output,
            range: new ExportTimeRange(0.5, 1.5));

        Assert.True(File.Exists(output));
        Assert.Equal(30, result.FrameCount);
        Assert.Equal(1, result.Duration, precision: 3);
        using var audio = new MediaFoundationReader(output);
        Assert.InRange(audio.TotalTime.TotalSeconds, 0.9, 1.1);
        Assert.True(MaxAmplitude(audio) > 1_000, "区间内应有声音。");
    }

    [Fact]
    public void 仅音频导出M4A()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 2, width: 96, height: 64, fps: 30);
        session.WriteSineWav("media/system-audio.wav", seconds: 2);
        session.WriteManifest(duration: 2, systemAudio: "media/system-audio.wav");

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "audio-only");
        AudioExportResult result = AudioExporter.Export(project, session.Path, output);

        Assert.True(File.Exists(result.OutputPath));
        Assert.EndsWith(".m4a", result.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, result.Duration, precision: 2);
        Assert.True(result.FileSize > 0);
        using var audio = new MediaFoundationReader(result.OutputPath);
        Assert.InRange(audio.TotalTime.TotalSeconds, 1.9, 2.1);
        Assert.True(MaxAmplitude(audio) > 1_000, "M4A 不应为静音。");
    }

    [Fact]
    public void 没有音轨时仅音频导出被拒绝()
    {
        using var session = new ExportTestSession();
        session.WriteVideo(seconds: 1, width: 96, height: 64, fps: 30);
        session.WriteManifest(duration: 1);

        EditorProject project = SessionProjectStore.LoadOrCreate(session.Path);
        string output = Path.Combine(session.Path, "exports", "no-audio.m4a");

        Assert.Throws<InvalidOperationException>(
            () => AudioExporter.Export(project, session.Path, output));
        Assert.False(File.Exists(output));
    }

    private static double MaxAmplitude(MediaFoundationReader reader)
    {
        WaveFormat format = reader.WaveFormat;
        byte[] buffer = new byte[Math.Max(format.AverageBytesPerSecond, 4096)];
        double max = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (format.BitsPerSample == 16)
            {
                for (int index = 0; index + 2 <= read; index += 2)
                {
                    max = Math.Max(max, Math.Abs((double)BitConverter.ToInt16(buffer, index)));
                }
            }
            else if (format.BitsPerSample == 32)
            {
                for (int index = 0; index + 4 <= read; index += 4)
                {
                    max = Math.Max(
                        max,
                        Math.Abs((double)BitConverter.ToInt32(buffer, index)) / 65_536);
                }
            }
        }

        return max;
    }

    [Fact]
    public void 画布壁纸背景与窗口拟物合成()
    {
        // 生成 64x48 纯蓝测试壁纸（PNG，WIC 编码）
        string wallpaperPath = Path.Combine(Path.GetTempPath(), $"dogsc-wallpaper-{Guid.NewGuid():N}.png");
        int w = 64, h = 48;
        byte[] bgra = new byte[w * h * 4];
        for (int offset = 0; offset < bgra.Length; offset += 4)
        {
            bgra[offset] = 250;       // B
            bgra[offset + 1] = 120;   // G
            bgra[offset + 2] = 30;    // R
            bgra[offset + 3] = 255;
        }

        WritePng(bgra, w, h, wallpaperPath);
        try
        {
            var appearance = new CanvasAppearance(
                ratio: CanvasAspectRatio.Adaptive,
                padding: 0.06,
                cornerRadius: 0.05,
                backgroundKind: CanvasBackgroundKind.Image,
                backgroundImagePath: wallpaperPath,
                backgroundBlur: 0,
                mockup: CanvasMockupKind.Window);
            var layout = CanvasLayoutSolver.Solve(appearance, w, h, w, h);
            var composer = new CanvasComposer(layout, appearance);

            // 内容帧：纯红
            int cw = w, ch = h;
            byte[] content = new byte[cw * ch * 4];
            for (int offset = 0; offset < content.Length; offset += 4)
            {
                content[offset] = 30;    // B
                content[offset + 1] = 30; // G
                content[offset + 2] = 220; // R
                content[offset + 3] = 255;
            }

            byte[] canvas = composer.Compose(content, cw, ch, CanvasMockupKind.Window);

            // 内容中心：红色（内容覆盖）
            int centerX = ((int)layout.ContentX + (int)layout.ContentWidth / 2) * 4
                + (int)layout.ContentY * layout.CanvasWidth * 4
                + (int)layout.ContentHeight / 2 * layout.CanvasWidth * 4;
            Assert.True(canvas[centerX + 2] > 180, "内容中心应为内容红色");
            // 左上角（留白区）：壁纸蓝色（cover 后占满）
            int corner = 1 * 4 + 1 * layout.CanvasWidth * 4;
            Assert.True(canvas[corner + 2] < 120, "留白角落应为壁纸色而非内容色");
            // 拟物标题带：内容顶部一条带内有亮白像素
            bool foundWhite = false;
            int bandRow = (int)(layout.ContentY + layout.ContentHeight * 0.02) * layout.CanvasWidth * 4;
            for (int x = (int)layout.ContentX; x < (int)(layout.ContentX + layout.ContentWidth); x++)
            {
                int offset = bandRow + x * 4;
                if (canvas[offset] > 230 && canvas[offset + 1] > 230 && canvas[offset + 2] > 230)
                {
                    foundWhite = true;
                    break;
                }
            }

            Assert.True(foundWhite, "拟物标题带应存在亮白像素");
        }
        finally
        {
            File.Delete(wallpaperPath);
        }
    }

    private static void WritePng(byte[] bgra, int width, int height, string path)
    {
        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoderTask = Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
            stream).AsTask();
        var encoder = encoderTask.GetAwaiter().GetResult();
        encoder.SetPixelData(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)width,
            (uint)height,
            96,
            96,
            bgra);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        var size = (int)stream.Size;
        var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        _ = reader.LoadAsync((uint)size).AsTask().GetAwaiter().GetResult();
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        reader.DetachStream();
        File.WriteAllBytes(path, bytes);
    }
}