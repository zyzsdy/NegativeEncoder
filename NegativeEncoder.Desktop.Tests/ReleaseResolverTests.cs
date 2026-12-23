using System.Net;
using System.Net.Http;
using System.Text.Json;
using NegativeEncoder.Desktop.ToolLibrary;
using NegativeEncoder.Desktop.ViewModels;
using Xunit;

namespace NegativeEncoder.Desktop.Tests;

public sealed class ReleaseResolverTests
{
    private static readonly HostPlatform Windows = new("win", "x64", new(10, 0));
    private static readonly string Hash = new('a', 64);
    private static ToolDefinition Tool(string id) => ToolDefinition.All.Single(t => t.Id == id);

    private static string Catalog(object tools, int schemaVersion = 1, int hoursAgo = 0) =>
        JsonSerializer.Serialize(new { schemaVersion, generatedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo), tools }, LibraryJson.Options);

    private static object Encoder(string id, string rid, string file, bool prerelease = false)
    {
        var root = $"https://github.com/{Tool(id).Repository}/releases";
        var build = new
        {
            source = root + "/tag/v9.41",
            assets = new[] { new DownloadAsset(root + "/download/v9.41/" + file, Hash, file) }
        };
        return new { version = "9.41", prerelease, platforms = new Dictionary<string, object> { [rid] = build } };
    }

    [Theory]
    [InlineData("nvenc", "win", "NVEncC_9.41_x64.7z", true)]
    [InlineData("qsvenc", "win", "QSVEncC_9.41_x64.7z", false)]
    [InlineData("vceenc", "win", "VCEEncC_9.41_x64.7z", true)]
    [InlineData("vtenc", "osx", "vtenc-9.41-macos-arm64.zip", true)]
    [InlineData("nvenc", "linux", "nvencc_9.41_amd64.deb", false)]
    [InlineData("qsvenc", "linux", "qsvencc_9.41_amd64.deb", true)]
    [InlineData("vceenc", "linux", "vceencc_9.41_amd64.deb", true)]
    public async Task SelectsHostBuildAndPreservesPrereleaseStatus(string id, string os, string file, bool prerelease)
    {
        var host = new HostPlatform(os, os == "osx" ? "arm64" : "x64", new(15, 0));
        var tools = new Dictionary<string, object> { [id] = Encoder(id, host.Rid, file, prerelease) };
        using var client = new DistributionClient(new CatalogHandler(Catalog(tools)));
        var releases = await ReleaseResolver.LoadAsync(client, host, default);
        var release = releases.Resolve(Tool(id));
        Assert.Equal("9.41", release.Version);
        Assert.Equal(prerelease, release.IsPrerelease);
        var root = $"https://github.com/{Tool(id).Repository}/releases";
        Assert.Equal(root + "/tag/v9.41", release.Source);
        Assert.Equal(new DownloadAsset(root + "/download/v9.41/" + file, Hash, file), Assert.Single(release.Assets));
    }

    [Fact]
    public async Task FfmpegUsesBothMatchingUnixArchivesAndReportsMissingWindowsBuild()
    {
        const string source = "https://ffmpeg.martin-riedl.de/";
        var assets = new[] { "ffmpeg.zip", "ffprobe.zip" }
            .Select(name => new DownloadAsset(source + "download/linux/arm64/1234_9.1/" + name, Hash, name)).ToArray();
        var platforms = new Dictionary<string, object?> { ["linux-arm64"] = new { source, assets }, ["win-x64"] = null };
        var json = Catalog(new { ffmpeg = new { version = "9.1", prerelease = false, platforms } });
        using var client = new DistributionClient(new CatalogHandler(json));
        var linux = await ReleaseResolver.LoadAsync(client, new("linux", "arm64", new(6, 0)), default);
        Assert.Equal(assets, linux.Resolve(Tool("ffmpeg")).Assets);
        var windows = await ReleaseResolver.LoadAsync(client, Windows, default);
        Assert.Throws<NotSupportedException>(() => windows.Resolve(Tool("ffmpeg")));
        Assert.Throws<NotSupportedException>(() => windows.Resolve(Tool("vtenc")));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 25)]
    [InlineData(1, -2)]
    public async Task InvalidSchemaOrTimeFailsExplicitly(int schema, int hoursAgo)
    {
        using var client = new DistributionClient(new CatalogHandler(Catalog(new { }, schema, hoursAgo)));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseResolver.LoadAsync(client, Windows, default));
    }

    [Fact]
    public async Task MissingPrereleaseFlagIsNotTreatedAsStable()
    {
        var json = Catalog(new { nvenc = new { version = "9.42", platforms = new { } } });
        using var client = new DistributionClient(new CatalogHandler(json));
        await Assert.ThrowsAsync<JsonException>(() => ReleaseResolver.LoadAsync(client, Windows, default));
    }

    [Theory]
    [InlineData("https://github.com/GyanD/codexffmpeg/releases/download/9.1/", "ffmpeg.zip", true, true)]
    [InlineData("https://github.com/GyanD/codexffmpeg/releases/download/9.1/", "ffmpeg.zip", false, false)]
    [InlineData("https://github.com/other/repo/releases/download/9.1/", "ffmpeg.zip", true, false)]
    [InlineData("https://example.com/", "ffmpeg.zip", true, false)]
    [InlineData("https://github.com/GyanD/codexffmpeg/releases/download/9.1/", "../ffmpeg.zip", true, false)]
    public async Task RejectsUnstableOrInvalidBuilds(string root, string name, bool validHash, bool prerelease)
    {
        var assets = new[] { new DownloadAsset(root + name, validHash ? Hash : "bad", name) };
        var platforms = new Dictionary<string, object> { ["win-x64"] = new { source = "https://github.com/GyanD/codexffmpeg", assets } };
        var json = Catalog(new { ffmpeg = new { version = "9.1", prerelease, platforms } });
        using var client = new DistributionClient(new CatalogHandler(json));
        var resolver = await ReleaseResolver.LoadAsync(client, Windows, default);
        Assert.Throws<InvalidDataException>(() => resolver.Resolve(Tool("ffmpeg")));
    }

    [Fact]
    public async Task RefreshSharesOneRequestAndClearsOldOffersWhenTheCatalogIsUnavailable()
    {
        var json = Catalog(new
        {
            ffmpeg = new { version = "9.1", prerelease = false, platforms = new Dictionary<string, object?> { ["win-x64"] = null } },
            nvenc = Encoder("nvenc", "win-x64", "NVEncC_9.41_x64.7z", true),
            qsvenc = Encoder("qsvenc", "win-x64", "QSVEncC_9.41_x64.7z"),
            vceenc = (object?)null
        });
        var handler = new CatalogHandler(json);
        using var client = new DistributionClient(handler);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new LibraryPaths(Path.Combine(root.FullName, "settings.json"), Path.Combine(root.FullName, "Libs"));
            var runner = new TestRunner();
            var model = new ToolLibraryViewModel(new(paths, Windows, client, runner), runner);
            ToolRowViewModel Row(string id) => model.Tools.Single(t => t.Id == id);
            await model.RefreshAsync(true);
            Assert.Equal(1, handler.Requests);
            Assert.True(Row("nvenc").CanInstall);
            Assert.True(Row("nvenc").Release!.IsPrerelease);
            Assert.True(Row("qsvenc").CanInstall);
            Assert.Contains("尚未发布", Row("vceenc").State);
            Assert.False(Row("ffmpeg").CanInstall);
            handler.Status = HttpStatusCode.NotFound;
            await model.RefreshAsync(true);
            Assert.Equal(2, handler.Requests);
            Assert.Contains("404", model.Log);
            Assert.Contains("404", Row("ffmpeg").State);
            Assert.False(Row("nvenc").CanInstall);
            Assert.Null(Row("nvenc").Release);
            Assert.Equal(Loc.Text("ToolLibrary.PartialFailure"), model.Status);
        }
        finally { root.Delete(true); }
    }

    private sealed class CatalogHandler(string json) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            Assert.Equal("https://raw.githubusercontent.com/zyzsdy/NegativeEncoder/updates/tools.json", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(json) });
        }
    }

    private sealed class TestRunner : ProcessRunner
    {
        public override Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken cancellationToken,
            IDictionary<string, string>? environment = null, int timeoutSeconds = 45) =>
            Task.FromResult(new ProcessResult(0, """{"SPDisplaysDataType":[]}""", ""));
    }
}
