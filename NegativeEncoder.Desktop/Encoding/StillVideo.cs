using System.Text;
using NegativeEncoder.Desktop.Models;
using SkiaSharp;

namespace NegativeEncoder.Desktop.EncodingTasks;

// Render and convert once. Even a long track only needs one Y4M frame in memory.
public sealed class StillVideo
{
    private readonly byte[] _header;
    private readonly byte[] _frame;
    public VideoLength Length { get; }
    internal string Header => Encoding.ASCII.GetString(_header);

    private StillVideo(SKBitmap bitmap, decimal seconds, int numerator, int denominator, CancellationToken token)
    {
        var frames = checked((long)Math.Ceiling(seconds * numerator / denominator));
        Length = new(frames, (double)seconds);
        _header = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"YUV4MPEG2 W{bitmap.Width} H{bitmap.Height} F{numerator}:{denominator} Ip A1:1 C420jpeg XCOLORRANGE=LIMITED\n"));
        _frame = ToYuv420(bitmap, token);
    }

    public async Task WriteAsync(Stream stream, CancellationToken token)
    {
        await stream.WriteAsync(_header, token).ConfigureAwait(false);
        for (long i = 0; i < Length.Frames; i++)
            await stream.WriteAsync(_frame, token).ConfigureAwait(false);
    }

    internal static SKSizeI? TargetSize(TaskDraft task)
    {
        var p = task.Preset;
        if (task.Operation == TaskOperation.StillImage && !p.IsSetOutputRes) return null;
        if (!int.TryParse(p.OutputResWidth, out var width) || !int.TryParse(p.OUtputResHeight, out var height) ||
            width <= 0 || height <= 0 || width % 4 != 0 || height % 4 != 0)
            throw new InvalidOperationException(Loc.Format("StillVideo.InvalidSize", p.OutputResWidth, p.OUtputResHeight));
        return new(width, height);
    }

    public static StillVideo Create(TaskDraft task, decimal seconds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var p = task.Preset;
        var (numerator, denominator) = p.IsVtEnc && p.IsSetAvSync && p.AVSync != AVSync.Vfr && !p.IsUseCustomParameters
            ? VideoArguments.ParseFrameRate(p.FrameRate) : (30, 1);
        using var bitmap = Render(task);
        return new(bitmap, seconds, numerator, denominator, token);
    }

    private static SKBitmap Decode(string path)
    {
        using var codec = SKCodec.Create(path, out var result)
            ?? throw new InvalidDataException($"{Loc.Format("StillVideo.DecodeFailed", path)} ({result})");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var image = new SKBitmap(info);
        result = codec.GetPixels(info, image.GetPixels());
        if (result != SKCodecResult.Success)
        {
            image.Dispose();
            throw new InvalidDataException($"{Loc.Format("StillVideo.DecodeFailed", path)} ({result})");
        }

        // Apply EXIF orientation before computing the crop and cover aspect ratio.
        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft) return image;
        using var source = image;
        var degrees = origin switch
        {
            SKEncodedOrigin.TopRight => 0,
            SKEncodedOrigin.BottomLeft or SKEncodedOrigin.BottomRight => 180,
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom => -90,
            _ => throw new InvalidDataException(origin.ToString())
        };
        var oriented = Math.Abs(degrees) == 90 ? new SKBitmap(info.Height, info.Width) : new SKBitmap(info);
        using var canvas = new SKCanvas(oriented);
        canvas.Translate(oriented.Width / 2f, oriented.Height / 2f);
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom)
            canvas.Scale(-1, 1);
        canvas.RotateDegrees(degrees);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
        return oriented;
    }

    private static SKBitmap Render(TaskDraft task)
    {
        using var image = Decode(task.ImagePath);
        var crop = new SKSizeI(image.Width / 4 * 4, image.Height / 4 * 4);
        if (task.Operation == TaskOperation.StillImage && (crop.Width == 0 || crop.Height == 0))
            throw new InvalidDataException(Loc.Text("StillVideo.TooSmall"));
        var size = TargetSize(task) ?? crop;
        var frame = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(frame);
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        if (task.Operation == TaskOperation.StillImage)
        {
            var source = SKRect.Create((image.Width - crop.Width) / 2, (image.Height - crop.Height) / 2, crop.Width, crop.Height);
            canvas.DrawBitmap(image, source, SKRect.Create(size.Width, size.Height), paint);
        }
        else
        {
            var shortSide = Math.Min(size.Width, size.Height);
            var longSide = Math.Max(size.Width, size.Height);
            SKRect Center(float scale)
            {
                var w = image.Width * scale;
                var h = image.Height * scale;
                return SKRect.Create((size.Width - w) / 2, (size.Height - h) / 2, w, h);
            }

            var background = Center((float)longSide / Math.Min(image.Width, image.Height));
            using var blur = SKImageFilter.CreateBlur(longSide / 40f, longSide / 40f, SKShaderTileMode.Clamp);
            paint.ImageFilter = blur;
            canvas.DrawBitmap(image, background, paint);
            paint.ImageFilter = null;

            var cover = Center(shortSide * .85f / Math.Max(image.Width, image.Height));
            var border = SKRect.Inflate(cover, shortSide * .01f, shortSide * .01f);
            using var shadow = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shortSide * .02f);
            using var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 120), MaskFilter = shadow };
            var shadowRect = border;
            shadowRect.Offset(0, shortSide * .01f);
            canvas.DrawRect(shadowRect, shadowPaint);
            paint.IsAntialias = true;
            paint.Color = SKColors.White;
            canvas.DrawRect(border, paint);
            canvas.DrawBitmap(image, cover, paint);
        }
        return frame;
    }

    // Limited-range BT.709 coefficients scaled by 2^16. Average each 2x2
    // block for centered 4:2:0 chroma by shifting its sum two extra bits.
    private static byte[] ToYuv420(SKBitmap bitmap, CancellationToken token)
    {
        var width = bitmap.Width;
        var pixels = bitmap.GetPixelSpan();
        var count = checked(width * bitmap.Height);
        var frame = new byte[checked(6 + count + count / 2)];
        "FRAME\n"u8.CopyTo(frame);
        var u = 6 + count;
        var v = u + count / 4;
        for (var y = 0; y < bitmap.Height; y += 2)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (var i = 0; i < 4; i++)
                {
                    var pos = (y + i / 2) * width + x + i % 2;
                    var blue = pixels[pos * 4];
                    var green = pixels[pos * 4 + 1];
                    var red = pixels[pos * 4 + 2];
                    frame[6 + pos] = (byte)(16 + ((11966 * red + 40254 * green + 4064 * blue + 32768) >> 16));
                    r += red;
                    g += green;
                    b += blue;
                }
                frame[u++] = (byte)(128 + ((-6596 * r - 22189 * g + 28785 * b + 131072) >> 18));
                frame[v++] = (byte)(128 + ((28785 * r - 26145 * g - 2640 * b + 131072) >> 18));
            }
        }
        return frame;
    }
}
