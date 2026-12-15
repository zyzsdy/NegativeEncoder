using System.Globalization;
using System.Text.Json;
using NegativeEncoder.Desktop.ToolLibrary;

namespace NegativeEncoder.Desktop.EncodingTasks;

// Probe and mux the same track. Container duration can include a longer video.
public sealed record StillVideoInput(EncoderCommand Probe, EncoderCommand Scan)
{
    public async Task<decimal> DurationAsync(Action<string> log, CancellationToken token)
    {
        async Task<string> Run(EncoderCommand command, int timeout)
        {
            log(command.Preview + "\n");
            var result = await new ProcessRunner().RunAsync(command.Executable, command.Arguments, token, timeoutSeconds: timeout);
            log(result.Combined + "\n");
            result.EnsureSuccess(Loc.Text("StillVideo.Probe"));
            return result.Output;
        }

        if (AudioDuration(await Run(Probe, 45)) is { } duration) return duration;

        // Unfinalized containers may have no duration metadata. Stream-copy just
        // the audio packets to the null muxer and read the final timestamp.
        var progress = await Run(Scan, 600);
        const string prefix = "out_time_us=";
        var last = progress.Split('\n').LastOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (last is null || !long.TryParse(last.AsSpan(prefix.Length), out var us) || us <= 0)
            throw new InvalidDataException(Loc.Text("StillVideo.NoDuration"));
        return us / 1_000_000m;
    }

    public static decimal? AudioDuration(string json)
    {
        using var data = JsonDocument.Parse(json);
        var streams = data.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0) throw new InvalidDataException(Loc.Text("StillVideo.NoAudio"));
        var audio = streams[0];
        if (audio.TryGetProperty("duration", out var duration) &&
            decimal.TryParse(duration.GetString(), CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
            return seconds;
        // Matroska often stores only a per-track HH:MM:SS.nnnnnnnnn tag.
        if (audio.TryGetProperty("tags", out var tags) && tags.TryGetProperty("DURATION", out var tag) &&
            tag.GetString()?.Split(':') is [var h, var m, var s] &&
            int.TryParse(h, out var hours) && int.TryParse(m, out var minutes) &&
            decimal.TryParse(s, CultureInfo.InvariantCulture, out seconds))
        {
            var total = hours * 3600m + minutes * 60m + seconds;
            if (total > 0) return total;
        }
        return null;
    }
}
