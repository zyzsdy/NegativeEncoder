using NegativeEncoder.Desktop.ToolLibrary;
using Semver;

namespace NegativeEncoder.Desktop.ViewModels;

public sealed record AppRelease(string Tag)
{
    public const string ReleasesUrl = "https://github.com/zyzsdy/NegativeEncoder/releases/";
    private const string TagPrefix = ReleasesUrl + "tag/";
    public string MenuLabel => Loc.Format("AppUpdate.Available", Tag);
    public Uri Page => new(TagPrefix + Uri.EscapeDataString(Tag));

    public static AppRelease? FromRedirect(Uri target, string current)
    {
        if (!target.AbsoluteUri.StartsWith(TagPrefix, StringComparison.Ordinal) ||
            target.Query.Length != 0 || target.Fragment.Length != 0)
            throw new InvalidDataException(Loc.Format("AppUpdate.InvalidRedirect", target));
        var tag = Uri.UnescapeDataString(target.AbsoluteUri[TagPrefix.Length..]);
        if (tag.Length == 0 || tag.Contains('/'))
            throw new InvalidDataException(Loc.Format("AppUpdate.InvalidRedirect", target));
        return FromTag(tag, current, stableOnly: true);
    }

    public static AppRelease? FromTag(string tag, string current, bool stableOnly = false)
    {
        // Four-part Windows releases predate the SemVer-based desktop app (6.0 onward).
        if (Version.TryParse(tag.TrimStart('v', 'V'), out var legacy) && legacy is { Major: < 6, Revision: >= 0 })
            return null;
        var latest = SemVersion.Parse(tag, SemVersionStyles.AllowV);
        if (stableOnly && latest.IsPrerelease) throw new InvalidDataException(Loc.Format("AppUpdate.InvalidStableRelease", tag));
        var installed = SemVersion.Parse(current, SemVersionStyles.Strict);
        return latest.ComparePrecedenceTo(installed) > 0 ? new(tag) : null;
    }
}

public sealed class AppUpdateViewModel(DistributionClient client) : ObservableObject
{
    private AppRelease? _available;
    public AppRelease? Available { get => _available; private set => Set(ref _available, value); }

    private bool _canCheck = true;
    public bool CanCheck { get => _canCheck; private set => Set(ref _canCheck, value); }
    private string _status = Loc.Format("AppUpdate.Current", AppVersion.Current);
    public string Status { get => _status; private set => Set(ref _status, value); }

    public async Task CheckAsync(CancellationToken token)
    {
        if (!CanCheck) return;
        CanCheck = false;
        Status = Loc.Text("AppUpdate.Checking");
        try
        {
            var target = await client.RedirectAsync(AppRelease.ReleasesUrl + "latest", token);
            Available = AppRelease.FromRedirect(target, AppVersion.Current);
            Status = Available is null ? Loc.Format("AppUpdate.UpToDate", AppVersion.Current) : Available.MenuLabel;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status = Loc.Text("AppUpdate.Cancelled"); }
        catch (Exception ex) { Status = Loc.Format("AppUpdate.CheckFailed", ex.Message); }
        finally { CanCheck = true; }
    }
}
