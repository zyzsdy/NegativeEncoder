using NegativeEncoder.Desktop.EncodingTasks;
using NegativeEncoder.Desktop.Models;
using NegativeEncoder.Desktop.ToolLibrary;
using NegativeEncoder.Desktop.ViewModels;
using SkiaSharp;
using Xunit;

namespace NegativeEncoder.Desktop.Tests;

public sealed class StillVideoTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    public void Dispose() => _root.Delete(true);

    private string ImagePath => Path.Combine(_root.FullName, "图片 A.png");
    private void SaveImage(int width, int height, Action<SKCanvas> draw)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) draw(canvas);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(ImagePath);
        png.SaveTo(file);
    }

    private TaskDraft Draft(TaskOperation operation, Preset preset) =>
        new(operation, "input.mp4", "output.mp4", preset, "", "", "", ImagePath);

    [Fact]
    public void BatchCapturesImageAndResolutionWithoutSavingImageInPreset()
    {
        var model = new MainWindowViewModel();
        model.AddFiles(["track.mp3", "movie.mkv"]);
        Assert.False(model.AddTask(TaskOperation.AlbumCover));
        model.ImagePath = ImagePath;
        Assert.False(model.IsPresetDirty);
        model.ProcessAll = true;
        model.CurrentPreset.OutputResWidth = "1280";
        Assert.True(model.AddTask(TaskOperation.AlbumCover));
        model.CurrentPreset.OutputResWidth = "1920";
        model.ImagePath = "other.jpg";
        Assert.Equal(2, model.Tasks.Count);
        Assert.All(model.Tasks, t =>
        {
            Assert.Equal(ImagePath, t.ImagePath);
            Assert.Equal(t.InputPath, t.AudioInputPath);
            Assert.Contains(ImagePath, t.Details);
            Assert.Equal("1280", t.Preset.OutputResWidth);
        });
    }

    [Fact]
    public void UsesOnlyAudioStreamTiming()
    {
        Assert.Equal(1.25m, StillVideoInput.AudioDuration("""{"streams":[{"duration":"1.250000"}],"format":{"duration":"9"}}"""));
        Assert.Equal(62.345m, StillVideoInput.AudioDuration("""{"streams":[{"tags":{"DURATION":"00:01:02.345000000"}}]}"""));
        Assert.Throws<InvalidDataException>(() => StillVideoInput.AudioDuration("""{"streams":[],"format":{"duration":"9"}}"""));
        Assert.Null(StillVideoInput.AudioDuration("""{"streams":[{}],"format":{"duration":"9"}}"""));
    }

    [Fact]
    public async Task ImageIsCenterCroppedBeforeResizeAndRepeatedToCoverTheTrack()
    {
        SaveImage(11, 7, canvas =>
        {
            canvas.Clear(SKColors.Black);
            using var white = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(1, 1, 8, 4, white);
        });
        var task = Draft(TaskOperation.StillImage, new());
        var video = StillVideo.Create(task, .034m, default);
        Assert.Equal(2, video.Length.Frames);
        using var stream = new MemoryStream();
        await video.WriteAsync(stream, default);
        var bytes = stream.ToArray();
        Assert.StartsWith("YUV4MPEG2 W8 H4 F30:1 ", System.Text.Encoding.ASCII.GetString(bytes));
        var start = Array.IndexOf(bytes, (byte)'\n') + 1;
        Assert.Equal(start + 2 * (6 + 48), bytes.Length);
        Assert.Equal("FRAME\n"u8.ToArray(), bytes[start..(start + 6)]);
        Assert.All(bytes[(start + 6)..(start + 38)], y => Assert.Equal(235, y));
        Assert.All(bytes[(start + 38)..(start + 54)], c => Assert.Equal(128, c));
        Assert.Equal(bytes[start..(start + 54)], bytes[(start + 54)..]);

        var resized = Draft(TaskOperation.StillImage, new()
        {
            IsSetOutputRes = true, OutputResWidth = "16", OUtputResHeight = "8",
            Encoder = Encoder.VTEnc, IsSetAvSync = true, FrameRate = "24000/1001"
        });
        using var scaled = new MemoryStream();
        await StillVideo.Create(resized, .01m, default).WriteAsync(scaled, default);
        var output = scaled.ToArray();
        Assert.StartsWith("YUV4MPEG2 W16 H8 F24000:1001 ", System.Text.Encoding.ASCII.GetString(output));
        var luma = Array.IndexOf(output, (byte)'\n') + 7;
        Assert.All(output[luma..(luma + 16 * 8)], y => Assert.Equal(235, y));
    }

    [Fact]
    public async Task ExifRotationIsAppliedBeforeCropping()
    {
        using var image = new SKBitmap(33, 17);
        image.Erase(SKColors.Green);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        // JPEG APP1 with a single TIFF Orientation entry (6 = 90 degrees clockwise).
        var orientation = Convert.FromHexString("FFE100224578696600004D4D002A00000008000101120003000000010006000000000000");
        var bytes = jpeg.ToArray();
        File.WriteAllBytes(ImagePath, [.. bytes[..2], .. orientation, .. bytes[2..]]);
        using var output = new MemoryStream();
        await StillVideo.Create(Draft(TaskOperation.StillImage, new()), .01m, default).WriteAsync(output, default);
        Assert.StartsWith("YUV4MPEG2 W16 H32 ", System.Text.Encoding.ASCII.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData(400, 200)]
    [InlineData(200, 400)]
    public async Task CoverKeepsAspectRatioWithWhiteFrameShadowAndBlurredBackdrop(int width, int height)
    {
        SaveImage(200, 100, canvas =>
        {
            canvas.Clear(SKColors.Gray);
            using var white = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(100, 0, 100, 100, white);
        });
        var task = Draft(TaskOperation.AlbumCover, new() { OutputResWidth = width.ToString(), OUtputResHeight = height.ToString() });
        using var stream = new MemoryStream();
        await StillVideo.Create(task, .01m, default).WriteAsync(stream, default);
        var output = stream.ToArray();
        Assert.StartsWith($"YUV4MPEG2 W{width} H{height} ", System.Text.Encoding.ASCII.GetString(output));
        var start = Array.IndexOf(output, (byte)'\n') + 7;
        int Y(int x, int y) => output[start + (height / 2 + y) * width + width / 2 + x];
        // The 2:1 cover is 170 by 85, surrounded by a two-pixel border.
        Assert.Equal(126, Y(-84, 0));
        Assert.Equal(235, Y(-86, 0));
        Assert.Equal(235, Y(-40, -44));
        Assert.True(Y(-89, 0) < Y(-96, 0));
        Assert.Equal(126, Y(-2, 0));
        Assert.Equal(235, Y(2, 0));
        Assert.InRange(Y(0, -80), 150, 210);
    }

    [Fact]
    public void InvalidImageAndTooSmallCropFailExplicitly()
    {
        var task = Draft(TaskOperation.StillImage, new());
        File.WriteAllText(ImagePath, "invalid");
        Assert.Throws<InvalidDataException>(() => StillVideo.Create(task, 1, default));
        SaveImage(3, 8, c => c.Clear(SKColors.Red));
        Assert.Throws<InvalidDataException>(() => StillVideo.Create(task, 1, default));
    }

    [Fact]
    public void PlanUsesManagedFramesEncoderSettingsAndOnlyTheFirstAudioTrack()
    {
        foreach (var name in new[] { "nvencc", "ffmpeg", "ffprobe" }) File.WriteAllText(Path.Combine(_root.FullName, name), "");
        using var client = new DistributionClient();
        var library = new ToolLibraryService(new LibraryPaths(Path.Combine(_root.FullName, "settings.json"), _root.FullName),
            new("linux", "x64", new Version(6, 0)), client, new ProcessRunner());
        var builder = new EncodingPlanBuilder(library);
        var p = new Preset { Encoder = Encoder.NVENC, VbrParam = "4321", IsSetOutputRes = true };
        EncodingPlan Plan() => builder.Build(Draft(TaskOperation.StillImage, p), _root.FullName, null);
        var plan = Plan();
        Assert.Equal(2, plan.Steps.Count);
        Assert.Null(plan.Steps[0].Producer);
        var still = Assert.IsType<StillVideoInput>(plan.Steps[0].StillInput);
        Assert.Contains("a:0", still.Probe.Arguments);
        Assert.Contains("0:a:0", still.Scan.Arguments);
        var args = plan.Steps[0].Command.Arguments;
        Assert.Contains("--y4m", args);
        Assert.Contains("4321", args);
        Assert.DoesNotContain("--output-res", args);
        Assert.DoesNotContain("input.mp4", args);
        Assert.Contains("input.mp4", plan.Steps[1].Command.Arguments);
        Assert.Contains("1:a:0", plan.Steps[1].Command.Arguments);
        p.AudioEncode = AudioEncode.Encode;
        Assert.Contains("aac", Plan().Steps[1].Command.Arguments);
        p.OutputResWidth = "1922";
        Assert.Throws<InvalidOperationException>(Plan);
        p.IsSetOutputRes = false;
        Assert.Equal(3, Plan().Steps.Count);
        Assert.Throws<InvalidOperationException>(() => builder.Build(Draft(TaskOperation.AlbumCover, p), _root.FullName, null));
        p.AudioEncode = AudioEncode.None;
        Assert.Throws<InvalidOperationException>(Plan);
    }
}
