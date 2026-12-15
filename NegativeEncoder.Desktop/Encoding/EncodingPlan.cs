using NegativeEncoder.Desktop.Models;
using NegativeEncoder.Desktop.ToolLibrary;

namespace NegativeEncoder.Desktop.EncodingTasks;

public sealed record EncoderCommand(string Executable, IReadOnlyList<string> Arguments, IDictionary<string, string>? Environment = null)
{
    public string Preview => string.Join(" ", new[] { Executable }.Concat(Arguments).Select(a => System.Text.Json.JsonSerializer.Serialize(a)));
}
public sealed record EncodingStep(string Name, EncoderCommand Command, EncoderCommand? Producer = null, string? IntermediateVideo = null,
    StillVideoInput? StillInput = null);
public sealed record EncodingPlan(string WorkDirectory, string StagedOutput, List<EncodingStep> Steps, string? ScriptPath = null, string? Script = null);

public sealed class EncodingPlanBuilder(ToolLibraryService library)
{
    private static bool IsPipe(TaskOperation operation) => operation is TaskOperation.VapourSynth or TaskOperation.PipeSilent
        or TaskOperation.PipeCopyAudio or TaskOperation.PipeEncodeAudio;

    public string? SourceColorProbe(TaskDraft task) =>
        task.Preset.IsVtEnc && !task.Preset.IsUseCustomParameters && (task.Operation == TaskOperation.Subtitles || IsPipe(task.Operation))
            ? library.FindFfprobe() : null;

    public static string WorkDirectoryFor(TaskDraft task) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(task.OutputPath))!, ".negativeencoder-" + Guid.NewGuid().ToString("N"));

    public EncodingPlan Build(TaskDraft task, string work, VtSourceColor? sourceColor)
    {
        var p = task.Preset;
        var output = Path.Combine(work, "output" + Path.GetExtension(task.OutputPath));
        var steps = new List<EncodingStep>();
        var plan = new EncodingPlan(work, output, steps);
        EncoderCommand Command(string id, IEnumerable<string> args, IDictionary<string, string>? environment = null)
        {
            var executable = library.FindExecutable(ToolDefinition.All.Single(t => t.Id == id))
                ?? throw new FileNotFoundException(Loc.Format("EncodingPlan.MissingTool", id));
            var arguments = args.ToList();
            if (id == "vtenc" && !arguments.Contains("--json-status")) arguments.Add("--json-status");
            return new(executable, arguments, environment);
        }
        EncoderCommand Ffmpeg(IEnumerable<string> args) => Command("ffmpeg", new[] { "-hide_banner", "-nostdin", "-n" }.Concat(args));
        void Audio(string destination)
        {
            if (library.Host.Os == "osx")
            {
                var extension = Path.GetExtension(destination).ToLowerInvariant();
                // VTEnc defaults to MP4 regardless of extension. Keep FFmpeg's
                // filename-based muxer selection for other user-chosen containers.
                var direct = extension is ".m4a" or ".mp4" or ".aac";
                var audio = direct ? destination : Path.Combine(work, "encoded-audio.m4a");
                var args = new List<string> { "--audio-only", "-i", task.InputPath, "-o", audio, "--audio-bitrate", p.AudioBitrate };
                if (extension == ".aac") args.AddRange(["-f", "adts"]);
                steps.Add(new("VTEnc AAC", Command("vtenc", args)));
                if (!direct)
                    steps.Add(new(Loc.Text("EncodingPlan.ExtractAac"), Ffmpeg(["-i", audio, "-map", "0:a:0", "-vn", "-c:a", "copy", destination])));
            }
            else steps.Add(new("FFmpeg AAC", Ffmpeg(["-i", task.InputPath, "-map", "0:a:0", "-vn", "-c:a", "aac", "-b:a", p.AudioBitrate + "k", destination])));
        }
        void Mux(string video, string audio, OutputFormat format)
        {
            var args = new List<string> { "-i", video, "-i", audio, "-map", "0:v:0", "-map", task.IsStillVideo ? "1:a:0" : "1:a", "-c", "copy" };
            if (format == OutputFormat.MP4) args.AddRange(["-movflags", "+faststart"]);
            args.AddRange(["-f", Format(format), output]);
            steps.Add(new(Loc.Text("Operation.Mux"), Ffmpeg(args), IntermediateVideo: video == task.InputPath ? null : video));
        }
        if (task.Operation == TaskOperation.Audio) { Audio(output); return plan; }
        if (task.Operation == TaskOperation.ExtractAudio)
        {
            steps.Add(new(Loc.Text("Operation.ExtractAudio"), Ffmpeg(["-i", task.InputPath, "-map", "0:a", "-vn", "-sn", "-c:a", "copy", output])));
            return plan;
        }
        if (task.Operation == TaskOperation.Mux) { Mux(task.InputPath, task.AudioInputPath, p.MuxFormat); return plan; }
        if (task.Operation is TaskOperation.TagSdr or TaskOperation.TagHdr10 or TaskOperation.TagHlg)
        {
            // Matches the original Windows operation: HEVC bitstream metadata only.
            var (prim, transfer, matrix) = task.Operation switch
            {
                TaskOperation.TagSdr => (1, 1, 1),
                TaskOperation.TagHdr10 => (9, 16, 9),
                TaskOperation.TagHlg => (9, 18, 9),
                _ => throw new InvalidOperationException(Loc.Text("EncodingPlan.UnknownColorTag"))
            };
            steps.Add(new(Loc.Text("EncodingPlan.HevcColorTags"), Ffmpeg(["-i", task.InputPath, "-map", "0", "-c", "copy", "-bsf:v", $"hevc_metadata=colour_primaries={prim}:transfer_characteristics={transfer}:matrix_coefficients={matrix}", "-f", Format(p.OutputFormat), output])));
            return plan;
        }
        var pipe = task.IsStillVideo || IsPipe(task.Operation);
        if (!pipe && task.Operation is not (TaskOperation.Video or TaskOperation.HdrVideo or TaskOperation.Subtitles or TaskOperation.HdrSubtitles))
            throw new InvalidOperationException(Loc.Format("EncodingPlan.UnknownOperation", task.Operation));
        var audioMode = task.Operation switch
        {
            TaskOperation.PipeSilent => AudioEncode.None,
            TaskOperation.PipeCopyAudio => AudioEncode.Copy,
            TaskOperation.PipeEncodeAudio => AudioEncode.Encode,
            _ => p.AudioEncode
        };
        // Windows/Linux audio always goes through the managed FFmpeg, not a bundled
        // encoder's potentially different AAC backend. VTEnc handles direct macOS audio.
        var separateAudio = audioMode != AudioEncode.None && (pipe || !p.IsUseCustomParameters && audioMode == AudioEncode.Encode && library.Host.Os != "osx");
        var videoOutput = separateAudio ? Path.Combine(work, "video.mkv") : output;
        var args = VideoArguments.Build(p, library.Host, task.Operation is TaskOperation.HdrVideo or TaskOperation.HdrSubtitles, pipe,
            resizeInEncoder: !task.IsStillVideo);
        if (task.IsStillVideo && !p.IsUseCustomParameters)
        {
            if (p.IsVtEnc) sourceColor = new("bt709", "bt709", "bt709", "limited", "center");
            else args.AddRange(["--colormatrix", "bt709", "--colorprim", "bt709", "--transfer", "bt709", "--colorrange", "limited"]);
        }
        if (sourceColor is not null)
            args.AddRange(["--vpp-colorspace", sourceColor.Colorspace, "--input-chroma-loc", sourceColor.VtChromaLocation]);
        args.AddRange(["-i", pipe ? "-" : task.InputPath, "-o", videoOutput, "-f", separateAudio ? "matroska" : Format(p.OutputFormat)]);
        args.Add(pipe ? p.IsVtEnc ? "--avsw" : "--y4m" : p.Decoder == Decoder.AVHW ? "--avhw" : "--avsw");
        if (p.IsVtEnc && (pipe || separateAudio || !p.IsUseCustomParameters && audioMode == AudioEncode.None)) args.Add("--no-audio");
        else if (!pipe && !separateAudio && !p.IsUseCustomParameters)
        {
            if (audioMode == AudioEncode.Copy) args.Add("--audio-copy");
            if (audioMode == AudioEncode.Encode) args.AddRange(["--audio-codec", "aac", "--audio-bitrate", p.AudioBitrate]);
        }
        if (task.Operation is TaskOperation.Subtitles or TaskOperation.HdrSubtitles)
        {
            if (task.SubtitlePath.Contains('"')) throw new ArgumentException(Loc.Text("EncodingPlan.InvalidSubtitlePath"));
            args.AddRange(["--vpp-subburn", "filename=\"" + task.SubtitlePath + "\""]);
        }
        EncoderCommand? producer = null;
        StillVideoInput? stillInput = null;
        if (task.IsStillVideo)
        {
            if (audioMode == AudioEncode.None) throw new InvalidOperationException(Loc.Text("StillVideo.AudioRequired"));
            _ = StillVideo.TargetSize(task);
            var scan = Ffmpeg(["-v", "error", "-progress", "pipe:1", "-i", task.InputPath, "-map", "0:a:0", "-c:a", "copy", "-f", "null", "-"]);
            stillInput = new(new(library.FindFfprobe(), ["-v", "error", "-select_streams", "a:0", "-show_entries",
                "stream=duration:stream_tags=DURATION", "-of", "json", "-i", task.InputPath]), scan);
        }
        else if (task.Operation == TaskOperation.VapourSynth)
        {
            if (string.IsNullOrWhiteSpace(task.Script)) throw new InvalidOperationException(Loc.Text("EncodingPlan.EmptyScript"));
            var runtime = library.ActiveRuntime() ?? throw new InvalidOperationException(Loc.Text("EncodingPlan.MissingRuntime"));
            var scriptPath = Path.Combine(work, "input.vpy");
            plan = plan with { ScriptPath = scriptPath, Script = task.Script };
            producer = Command("vapoursynth", ["--progress", "-c", "y4m", scriptPath, "-"], library.RuntimeEnvironment(runtime));
        }
        else if (pipe)
        {
            var ffmpegArgs = new List<string> { "-i", task.InputPath, "-map", "0:v:0", "-an", "-sn" };
            if (sourceColor is not null) ffmpegArgs.AddRange(["-vf", sourceColor.FfmpegScale]);
            if (sourceColor is not null && p.ColorDepth == ColorDepth.C10Bit)
                ffmpegArgs.AddRange(["-pix_fmt", "yuv420p10le", "-strict", "-1"]);
            else ffmpegArgs.AddRange(["-pix_fmt", "yuv420p"]);
            ffmpegArgs.AddRange(["-f", "yuv4mpegpipe", "-"]);
            producer = Ffmpeg(ffmpegArgs);
        }
        steps.Add(new(Loc.Text("Operation.Video"), Command(EncoderCapabilities.ToolId(p.Encoder), args), producer, StillInput: stillInput));
        if (separateAudio)
        {
            var audio = task.InputPath;
            if (audioMode == AudioEncode.Encode) { audio = Path.Combine(work, "audio.m4a"); Audio(audio); }
            Mux(videoOutput, audio, p.OutputFormat);
        }
        return plan;
    }

    public static string Format(OutputFormat format) => format switch
    {
        OutputFormat.MP4 => "mp4",
        OutputFormat.MKV => "matroska",
        OutputFormat.MPEGTS => "mpegts",
        OutputFormat.FLV => "flv",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
