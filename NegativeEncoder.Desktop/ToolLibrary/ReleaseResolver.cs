using System.Text.Json;
using System.Text.RegularExpressions;

namespace NegativeEncoder.Desktop.ToolLibrary;

// One snapshot per online refresh. A null entry means the publisher found no matching build.
public sealed class ReleaseResolver
{
    private const string CatalogUrl = "https://raw.githubusercontent.com/zyzsdy/NegativeEncoder/updates/tools.json";
    private sealed record Catalog(int SchemaVersion, DateTimeOffset GeneratedAt, Dictionary<string, Entry?> Tools);
    private sealed record Entry(string Version, bool Prerelease, Dictionary<string, Build?> Platforms);
    private sealed record Build(string Source, DownloadAsset[] Assets);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HostPlatform _host;
    private readonly Catalog _catalog;

    private ReleaseResolver(HostPlatform host, Catalog catalog)
    {
        _host = host;
        _catalog = catalog;
    }

    public static string? Unsupported(ToolDefinition tool, HostPlatform host) => tool.Id switch
    {
        "vtenc" when host.Os != "osx" || host.Architecture != "arm64" => Loc.Text("ReleaseResolver.VtPlatform"),
        "nvenc" or "qsvenc" or "vceenc" when host.Os == "osx" || host.Architecture != "x64" => Loc.Text("ReleaseResolver.PlatformUnavailable"),
        "ffmpeg" when host.Os == "win" && host.Architecture != "x64" => Loc.Text("ReleaseResolver.WindowsArmUnavailable"),
        "ffmpeg" when host.Architecture is not ("x64" or "arm64") => Loc.Text("ReleaseResolver.UnsupportedCpu"),
        _ => null
    };

    public static async Task<ReleaseResolver> LoadAsync(DistributionClient client, HostPlatform host, CancellationToken token)
    {
        var json = await client.TextAsync(CatalogUrl, token);
        var catalog = JsonSerializer.Deserialize<Catalog>(json, Options)
            ?? throw new InvalidDataException(Loc.Format("LibraryModels.EmptyJson", CatalogUrl));
        if (catalog.SchemaVersion != 1)
            throw new InvalidDataException(Loc.Format("ReleaseResolver.UnknownSchema", catalog.SchemaVersion));
        var age = DateTimeOffset.UtcNow - catalog.GeneratedAt;
        if (age > TimeSpan.FromDays(1) || age < -TimeSpan.FromHours(1))
            throw new InvalidDataException(Loc.Format("ReleaseResolver.InvalidTime", catalog.GeneratedAt));
        return new(host, catalog);
    }

    public ToolRelease Resolve(ToolDefinition tool)
    {
        if (Unsupported(tool, _host) is { } reason) throw new NotSupportedException(reason);
        if (!_catalog.Tools.TryGetValue(tool.Id, out var entry)) throw InvalidBuild();
        if (entry is null) throw new NotSupportedException(Loc.Text("ReleaseResolver.NoRelease"));
        if (string.IsNullOrWhiteSpace(entry.Version)) throw InvalidBuild();
        if (tool.Id == "ffmpeg" && (entry.Prerelease || !Regex.IsMatch(entry.Version, @"^\d+\.\d+(?:\.\d+)?\z")))
            throw new InvalidDataException(Loc.Text("ReleaseResolver.UnstableRelease"));
        if (!entry.Platforms.TryGetValue(_host.Rid, out var build)) throw InvalidBuild();
        if (build is null) throw new NotSupportedException(tool.Id == "ffmpeg"
            ? Loc.Format("ReleaseResolver.FfmpegBuildUnavailable", entry.Version)
            : Loc.Text("ReleaseResolver.PlatformUnavailable"));

        var separateArchives = tool.Id == "ffmpeg" && _host.Os != "win";
        var prefix = separateArchives ? "https://ffmpeg.martin-riedl.de/download/" :
            $"https://github.com/{tool.Repository}/releases/download/";
        DistributionClient.ValidateUrl(build.Source);
        if (build.Assets.Length != (separateArchives ? 2 : 1)) throw InvalidBuild();
        foreach (var asset in build.Assets)
        {
            if (asset is null || string.IsNullOrWhiteSpace(asset.FileName) || asset.FileName.IndexOfAny(['/', '\\', ':']) >= 0)
                throw InvalidBuild();
            var uri = DistributionClient.ValidateUrl(asset.Url);
            if (!uri.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) || uri.Segments[^1] != asset.FileName)
                throw InvalidBuild();
            DistributionClient.ValidateHash(asset);
        }
        if (separateArchives && !build.Assets.Select(a => a.FileName).Order().SequenceEqual(["ffmpeg.zip", "ffprobe.zip"]))
            throw InvalidBuild();
        return new(entry.Version, build.Source, build.Assets, entry.Prerelease);

        InvalidDataException InvalidBuild() => new(Loc.Format("ReleaseResolver.InvalidBuild", tool.Name, _host.Rid));
    }
}
