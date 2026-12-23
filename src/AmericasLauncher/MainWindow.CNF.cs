// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// CNF (git.gtahub.st/recklessfish/CNF-Larp), a sub-page of Launch after ReVIctory. Install downloads larp.zip from a
/// release, extracts it into %LOCALAPPDATA%\CNF-Larp and then runs configure.cmd in the log.
/// Play Series S / Play Series X run series-s.cmd / series-x.cmd in that folder, and their output shows in the log.
/// </summary>
public partial class MainWindow
{
    private const string CnfUnreachableText = "Could not connect to git.gtahub.st. The site may be blocked on your network or temporarily unavailable. Check your internet connection (or try a different network), then try again.";

    /// <summary>The text for a failed CNF page request. A network failure (site blocked or down) gets a plain explanation; other errors keep their message.</summary>
    private static string CnfReadError(string what, Exception ex, string? site = null)
    {
        if (ex is GitHubRateLimitException) return ex.Message;   // not a network fault: the message says what it is
        if (!IsNetworkError(ex)) return what + ": " + ex.Message;
        if (string.IsNullOrEmpty(site) || string.Equals(site, CnfSite, StringComparison.OrdinalIgnoreCase))
            return CnfUnreachableText;
        var host = Uri.TryCreate(site, UriKind.Absolute, out var uri) ? uri.Host : site;
        return $"Could not connect to {host}. The site may be blocked on your network or temporarily unavailable. Check your internet connection (or try a different network), then try again.";
    }

    /// <summary>True for a connection-level failure (the site is blocked or down). An HTTP error answer
    /// (a 403 rate limit, a 404, ...) is not one: it keeps its message, so the real cause is shown.</summary>
    private static bool IsNetworkError(Exception ex)
    {
        if (ex is System.Net.Http.HttpRequestException http && http.StatusCode.HasValue) return false;
        return ex is System.Net.Http.HttpRequestException or System.Threading.Tasks.TaskCanceledException or System.Net.Sockets.SocketException
            || ex.InnerException is System.Net.Sockets.SocketException;
    }

    private const string CnfSite = "https://git.gtahub.st";
    private const string CnfRepo = "recklessfish/CNF-Larp";
    private const string CnfPage = CnfSite + "/" + CnfRepo + "/";
    private const string CnfZipName = "larp.zip";

    private bool _cnfBusy;
    private bool _cnfKeptFiles;   // the player declined to have their own folder overwritten
    private bool _cnfRunning;
    /// <summary>The version whose game is running; null while no game runs (also while configure runs).</summary>
    private CnfRunner? _cnfPlaying;

    /// <summary>Installing and configuring read the shown version, so it must stay shown. A running game does not: the
    /// other versions can be looked at, only Play is locked.</summary>
    private bool CnfHoldsPage => _cnfBusy || (_cnfRunning && _cnfPlaying == null);
    private bool _cnfConfiguring;
    private bool _cnfRecoveryRequired;
    private string? _cnfNote;
    /// <summary>True when the last CNF request failed at the connection level (its site is unreachable).</summary>
    private bool _cnfUnreachable;
    private string? _cnfLatestTag;
    private string? _cnfLatestUrl;
    /// <summary>The UPDATE zip of the newest Community CNF-Larp release, null when it has none.</summary>
    private string? _cnfLatestUpdateUrl;
    private Action<string>? _cnfSend;
    private CancellationTokenSource? _cnfCts;

    /// <summary>The folder the user chose or moved CNF to. Empty means the default folder.</summary>
    internal static string CnfFolderOverride = "";

    private static string CnfDefaultFolder =>
        Path.Combine(Paths.DataHome, "CNF-Larp");

    private static string CnfFolderPath => CnfFolderFor(CnfActive);

    /// <summary>The folder of the given CNF version (its override, else its default folder).</summary>
    private static string CnfFolderFor(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => CnfCommunityFolder,
        CnfRunner.Amd => CnfAmdFolder,
        CnfRunner.Gimzzy => CnfGimzzyFolder,
        _ => string.IsNullOrWhiteSpace(CnfFolderOverride) ? CnfDefaultFolder : CnfFolderOverride,
    };

    /// <summary>Which runner the CNF page shows: the original CNF, the Community CNF-Larp or the Larp-AMD.</summary>
    internal enum CnfRunner { Original, Community, Amd, Gimzzy }

    /// <summary>Canonical display name for a CNF runner (used by Discord RPC, Quick Play and storage views).</summary>
    internal static string CnfDisplayName(CnfRunner runner) => runner switch
    {
        CnfRunner.Original => "Original CNF",
        CnfRunner.Community => "Larpcity (Community)",
        CnfRunner.Amd => "Larp-AMD",
        CnfRunner.Gimzzy => "Gimzzy",
        _ => runner.ToString()
    };

    /// <summary>True for the community runners (their own folder, releases and settings path).</summary>
    private static bool CnfIsCommunity => CnfActive != CnfRunner.Original;

    private static CnfRunner CnfActive = CnfRunner.Original;

    /// <summary>The Larpcity / Larp-AMD folder the user chose or moved it to. Empty means its default folder.</summary>
    internal static string CnfCommunityFolderOverride = "";
    internal static string CnfAmdFolderOverride = "";

    private static string CnfCommunityDefaultFolder =>
        Path.Combine(Paths.DataHome, "CNF-Larp-Community");

    private static string CnfAmdDefaultFolder =>
        Path.Combine(Paths.DataHome, "CNF-Larp-AMD");

    private static string CnfCommunityFolder =>
        string.IsNullOrWhiteSpace(CnfCommunityFolderOverride) ? CnfCommunityDefaultFolder : CnfCommunityFolderOverride;

    private static string CnfAmdFolder =>
        string.IsNullOrWhiteSpace(CnfAmdFolderOverride) ? CnfAmdDefaultFolder : CnfAmdFolderOverride;

    /// <summary>Gimzzy has one fixed folder, %LOCALAPPDATA%\gimzzylarp (no folder choice).</summary>
    internal static string CnfGimzzyFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "gimzzylarp");

    private static string CnfDefaultFolderOf(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => CnfCommunityDefaultFolder,
        CnfRunner.Amd => CnfAmdDefaultFolder,
        CnfRunner.Gimzzy => CnfGimzzyFolder,
        _ => CnfDefaultFolder,
    };

    private static string CnfActiveDefaultFolder => CnfDefaultFolderOf(CnfActive);

    /// <summary>The folder name of the runner that is shown: CNF-Larp, CNF-Larp-Community or CNF-Larp-AMD.</summary>
    private static string CnfActiveFolderName => Path.GetFileName(CnfActiveDefaultFolder);

    /// <summary>
    /// Reads the installed tag for any CNF variant without changing the selected card: the saved one, and for Larp-AMD the
    /// one in its BUILD.txt when the files were updated by hand.
    /// </summary>
    private string CnfInstalledTag(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => _config.CnfCommunityTag,
        CnfRunner.Amd => LarpAmdBuild.InstalledTag(CnfAmdFolder, _config.CnfAmdTag),
        CnfRunner.Gimzzy => _config.CnfGimzzyTag,
        _ => _config.CnfTag,
    };

    private string CnfActiveTag
    {
        get => CnfInstalledTag(CnfActive);
        set
        {
            if (CnfActive == CnfRunner.Community) _config.CnfCommunityTag = value;
            else if (CnfActive == CnfRunner.Amd) _config.CnfAmdTag = value;
            else if (CnfActive == CnfRunner.Gimzzy) _config.CnfGimzzyTag = value;
            else _config.CnfTag = value;
        }
    }

    private bool _cnfExpanded;

    /// <summary>CNF files are present. The launcher's own Install also records a tag in the
    /// config, but a manual zip extract (see the manual-install hint) may not have one.</summary>
    private bool CnfFilesPresent => CnfFilesPresentIn(CnfFolderPath);

    private static bool CnfFilesPresentIn(string folder) => Directory.Exists(folder)
        && ((File.Exists(Path.Combine(folder, "bin", "larp.exe"))
            && (File.Exists(Path.Combine(folder, "series-s.cmd")) || File.Exists(Path.Combine(folder, "series-x.cmd"))))
            // Gimzzy starts with play.cmd and has no series-*.cmd
            || (File.Exists(Path.Combine(folder, "bin", "launch.ps1")) && File.Exists(Path.Combine(folder, "play.cmd"))));

    // Installed means the game files are there. A saved tag or an existing (mods) folder alone does not count: both stay
    // behind after the files are deleted.
    private bool CnfInstalled => CnfFilesPresent;

    /// <summary>
    /// True when the release tag <paramref name="candidate"/> is newer than <paramref name="current"/>.
    /// A stable tag beats a prerelease with the same numbers (v1.2.4 is newer than v1.2.4-rc.1).
    /// </summary>
    private static bool CnfIsNewerTag(string candidate, string current)
    {
        if (LarpAmdBuild.IsNewer(candidate, current) is { } newer) return newer;
        static (int[] Parts, bool Pre)? Parse(string tag)
        {
            var m = System.Text.RegularExpressions.Regex.Match(tag, @"^[vV]?(\d+(?:\.\d+)*)(.*)$");
            if (!m.Success) return null;
            var parts = m.Groups[1].Value.Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            return (parts, m.Groups[2].Value.Length > 0);
        }
        var a = Parse(candidate);
        var b = Parse(current);
        if (a is null || b is null) return !string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase);
        var len = Math.Max(a.Value.Parts.Length, b.Value.Parts.Length);
        for (var i = 0; i < len; i++)
        {
            var x = i < a.Value.Parts.Length ? a.Value.Parts[i] : 0;
            var y = i < b.Value.Parts.Length ? b.Value.Parts[i] : 0;
            if (x != y) return x > y;
        }
        return !a.Value.Pre && b.Value.Pre;
    }

    private void UpdateCnfState()
    {
        if (CnfStatusText == null) return;
        UpdateCnfDetails();
        UpdateCnfCards();
    }

    /// <summary>Refreshes the selected runner's panel independently of the cards in the list.</summary>
    private void UpdateCnfDetails()
    {
        SyncCnfPlatformBox();   // the platform choice is only for Larpcity
        if (CnfConfigureHintText != null)
        {
            CnfConfigureHintText.Visibility = _cnfConfiguring ? Visibility.Visible : Visibility.Collapsed;
            if (_cnfConfiguring && CnfConfigureHintText.Text.Length == 0)
                CnfConfigureHintText.Text = Localizer.T("Please continue from the log below.");
        }
        if (CnfManualHintText != null)
        {
            var unreachable = _cnfUnreachable;
            CnfManualHintText.Visibility = unreachable ? Visibility.Visible : Visibility.Collapsed;
            if (unreachable && CnfManualHintText.Inlines.Count == 0)
            {
                CnfManualHintText.Inlines.Add(new System.Windows.Documents.Run(Localizer.T("To add a CNF folder you downloaded yourself, click Choose folder under the Play button, or drop the folder onto the launcher."))
                    { Foreground = Themed("Status.Attention") });
                CnfManualHintText.Inlines.Add(new System.Windows.Documents.Run(" " + Localizer.T("(please extract the file from the zip)"))
                    { Foreground = Themed("Text.Muted") });
            }
        }
        var installed = CnfInstalled;
        var hasUpdate = _cnfLatestTag != null && installed && !string.IsNullOrEmpty(CnfActiveTag) && CnfIsNewerTag(_cnfLatestTag, CnfActiveTag);

        var mismatch = !_cnfBusy && !_cnfRunning ? CommunityPlatformWarning() : null;
        var runsHere = _cnfRunning && (_cnfPlaying == null || _cnfPlaying == CnfActive);
        CnfPlatformBox.ToolTip = mismatch;
        if (_cnfNote != null) CnfStatusText.Text = _cnfNote;
        else if (mismatch != null) CnfStatusText.Text = mismatch;
        else if (_cnfBusy) CnfStatusText.Text = "Working...";
        else if (runsHere) CnfStatusText.Text = "Running...";
        else if (!installed) CnfStatusText.Text = "Not installed yet. Click Install.";
        else if (hasUpdate) CnfStatusText.Text = $"Installed: {CnfActiveTag}. Update available: {_cnfLatestTag}.";
        else if (string.IsNullOrEmpty(CnfActiveTag)) CnfStatusText.Text = "Installed (manual install).";
        else CnfStatusText.Text = $"Installed: {CnfActiveTag}" + (_cnfLatestTag == null ? "" : " (up to date).");

        // The pill above the name: a short state, its colour in the dot (as on Launch); the line above keeps the detail.
        var (pill, dot) = runsHere ? ("Running...", "Accent.Light")
            : _cnfBusy ? ("Working...", "Accent.Light")
            : !installed ? ("Not installed", "Text.StatusIdle")
            : mismatch != null ? ("Different build", "Status.Attention")
            : hasUpdate ? ("New Update Available", "Status.Attention")
            : ("Installed", "Status.SuccessVivid");
        CnfStatePill.Text = pill;
        CnfStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dot);
        CnfStatusLineDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dot);

        CnfInstallButton.IsEnabled = !_cnfBusy && !_cnfRunning;
        if (CnfGitHubButton != null) CnfGitHubButton.ToolTip = CnfIsCommunity ? CommunityPageFor(CnfActive) : CnfPage;
        // Larpcity keeps the same two actions under the names Select Version (+ Pre-Release) and Stable Last.
        CnfInstallOldButton.Content = Localizer.T("Select Version (+ Pre-Release)");
        CnfInstallLastButton.Content = Localizer.T("Stable Last");
        CnfCheckButton.IsEnabled = !_cnfBusy && !_cnfRunning;
        CnfUninstallButton.Visibility = installed && !IsPlayerRunnerPath(CnfFolderPath)
            ? Visibility.Visible : Visibility.Collapsed;
        CnfUninstallButton.IsEnabled = !_cnfBusy && !_cnfRunning && !_cnfConfiguring;
        if (CnfOriginalWarningText != null) CnfOriginalWarningText.Visibility = CnfActive == CnfRunner.Original ? Visibility.Visible : Visibility.Collapsed;
        CnfPlayButton.IsEnabled = installed && !_cnfBusy && !_cnfRunning;
        ApplyCnfFirstLaunchName();
        CnfFirstLaunchCard.Visibility = FirstLaunchNoticeShown(PlayKey(CnfActive)) ? Visibility.Visible : Visibility.Collapsed;
        ApplyCnfConsoleThumb(animate: false);
        CnfStopButton.IsEnabled = runsHere;
        RefreshCnfLocationBar();
        // The error guide is for LarpCity only (the Community runner).
        CnfPhotosButton.Visibility = CnfActive == CnfRunner.Community ? Visibility.Visible : Visibility.Collapsed;
        CnfErrorFixButton.Visibility = CnfActive == CnfRunner.Community ? Visibility.Visible : Visibility.Collapsed;
        CnfAchievementsButton.Visibility = CnfErrorFixButton.Visibility;
    }

    private async void CnfUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_cnfConfiguring) return;
        var runner = CnfActive;
        await DeleteCnfFolderAsync(CnfStorageItem(CnfDisplayName(runner), CnfFolderFor(runner)));
    }

    private static async Task<System.Text.Json.JsonElement> GetCnfApiAsync(string path)
    {
        using var resp = await ApiHttp.GetAsync($"{CnfSite}/api/v1/repos/{CnfRepo}/{path}");
        resp.EnsureSuccessStatusCode();
        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>The larp.zip of a release (else the first zip); "" when there is none.</summary>
    private static string CnfAssetUrl(System.Text.Json.JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != System.Text.Json.JsonValueKind.Array) return "";
        var fallback = "";
        foreach (var asset in assets.EnumerateArray())
        {
            var name = JsonText(asset, "name");
            var url = JsonText(asset, "browser_download_url");
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, CnfZipName, StringComparison.OrdinalIgnoreCase)) return url;
            if (fallback.Length == 0) fallback = url;
        }
        return fallback;
    }

    /// <summary>Reads the release tag and download links without changing the active CNF panel.</summary>
    private static async Task<(string Tag, string Url, string? UpdateUrl)> ReadCnfReleaseAsync(CnfRunner runner, string platform)
    {
        if (runner != CnfRunner.Original) return await ReadCommunityReleaseAsync(runner, platform);
        var release = await GetCnfApiAsync("releases/latest");
        var tag = JsonText(release, "tag_name");
        var url = CnfAssetUrl(release);
        if (tag.Length == 0 || url.Length == 0) throw new InvalidOperationException($"the newest release has no {CnfZipName}.");
        return (tag, url, null);
    }

    private readonly Dictionary<CnfRunner, (string Platform, string Tag)> _cnfReleases = new();
    /// <summary>Identifies the platform used for release selection. Only Larpcity has a selectable platform.</summary>
    private string CnfPlatformFor(CnfRunner runner) => runner == CnfRunner.Community ? SelectedCommunityPlatform : "";

    /// <summary>Loads the active runner's release for installation and records its tag for later card refreshes.</summary>
    private async Task<bool> CnfFetchLatestAsync()
    {
        try
        {
            var platform = CnfPlatformFor(CnfActive);
            (_cnfLatestTag, _cnfLatestUrl, _cnfLatestUpdateUrl) = await ReadCnfReleaseAsync(CnfActive, platform);
            _cnfReleases[CnfActive] = (platform, _cnfLatestTag);
            _cnfUnreachable = false;
            return true;
        }
        catch (Exception ex)
        {
            _cnfLatestTag = _cnfLatestUrl = _cnfLatestUpdateUrl = null;
            _cnfUnreachable = IsNetworkError(ex);
            _cnfNote = CnfIsCommunity
                ? CnfReadError("Could not read the community releases", ex, CommunityApiFor(CnfActive))
                : CnfReadError("Could not read the CNF release page", ex);
            return false;
        }
    }

    private async void CnfCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_cnfBusy || _cnfRunning) return;
        _cnfBusy = _cnfChecking = true;
        _cnfNote = "Checking for updates...";
        UpdateCnfState();
        try
        {
            if (await CnfFetchLatestAsync())
                _cnfNote = CommunityPlatformWarning() != null ? null
                    : string.IsNullOrEmpty(CnfActiveTag) ? $"Latest release: {_cnfLatestTag}. Click Install to download it."
                    : string.Equals(_cnfLatestTag, CnfActiveTag, StringComparison.OrdinalIgnoreCase) ? $"Up to date ({_cnfLatestTag})."
                    : !CnfIsNewerTag(_cnfLatestTag!, CnfActiveTag) ? $"Up to date. Installed {CnfActiveTag} is newer than the stable release {_cnfLatestTag}."
                    : $"A new release is available ({CnfActiveTag} -> {_cnfLatestTag}). Click Install to update.";
        }
        finally
        {
            _cnfBusy = _cnfChecking = false;
            UpdateCnfState();
            var next = _cnfAfterCheck;
            _cnfAfterCheck = null;
            next?.Invoke();
        }
    }

    private const int DoubleClickMs = 500;
    private (CnfRunner Runner, long At) _cnfLastClick;
    private bool _cnfChecking;
    private Action? _cnfAfterCheck;


    /// <summary>True when a Vodka family card on Larp Based uses the shared profile actions and log.</summary>
    private bool _vodkaOnCnf;

    private void CnfCardVodka_Click(object sender, RoutedEventArgs e) => OpenVodkaFamily("vodka", sender, e);

    private void CnfCardVodkaRdna_Click(object sender, RoutedEventArgs e) => OpenVodkaFamily("vodka-rdna", sender, e);

    private void CnfCardBogdy_Click(object sender, RoutedEventArgs e) => OpenVodkaFamily("victory-bogdy", sender, e);

    /// <summary>Shows one Vodka family card (Vodka or Vodka-RDNA). Clicking the card that is already shown looks for updates.</summary>
    private void OpenVodkaFamily(string id, object sender, RoutedEventArgs e)
    {
        if (!HideLmbPanel()) return;
        _cnfAfterCheck = null;
        if (_cnfChecking) { _cnfAfterCheck = () => OpenVodkaFamily(id, sender, e); return; }
        if (_vodkaOnCnf && _vodkaFamilyId == id) { ClickCheckForUpdates(); return; }
        if (CnfHoldsPage)
        {
            LocBox.Show("Wait until CNF has finished.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _vodkaFamilyId = id;
        if (_vodkaOnCnf)
        {
            // Already on the page: the other Vodka card takes over the panel.
            RebuildLaunchList(id);
            ApplyVodkaFamilyTexts();
            UpdateRunnerLegendAndButtons(Selected);
            UpdateCnfCards();
            _ = RefreshVersionAsync();
        }
        else SetVodkaOnCnf(true);
        VersionOpened();
    }

    /// <summary>Include the selected Vodka family profile in the shared list while its Larp Based card is open.</summary>
    private void SetVodkaOnCnf(bool on)
    {
        if (RunnerView == null || LaunchSummary == null) return;
        if (on == _vodkaOnCnf)
        {
            if (on) _ = RefreshVersionAsync();
            return;
        }
        _vodkaOnCnf = on;
        if (on)
        {
            UpdateVodkaNoticeVisibility();
            VodkaNoteBorder.Visibility = Visibility.Collapsed;
            ApplyVodkaFamilyTexts();
        }
        LaunchSummary.ScrollToTop();
        // Vodka replaces the shown CNF version: none is selected then, so clicking one of them selects it again.
        if (on) _cnfExpanded = false;
        RebuildLaunchList(on ? _vodkaFamilyId : _config.SelectedRunnerId);   // back on Launch: the card that was selected there
        // Rebuilding the list skips SelectionChanged, so refresh the card actions here.
        // While a game runs the primary button stays Stop Game (UpdatePageRunnerUi sees to that).
        UpdateRunnerLegendAndButtons(Selected);
        UpdateCnfCards();
        if (on || (_launchCts == null && !Progress.IsIndeterminate)) _ = RefreshVersionAsync();   // version line and pill of the card that is shown now
    }

    private void CnfCardCommunity_Click(object sender, RoutedEventArgs e)
    {
        CnfSelectRunner(CnfRunner.Community);
        SyncCnfPlatformBox();
    }

    private void SyncCnfPlatformBox()
    {
        if (CnfPlatformBox == null) return;
        CnfPlatformBox.Visibility = CnfActive == CnfRunner.Community ? Visibility.Visible : Visibility.Collapsed;
        CnfPlatformBox.IsEnabled = !_cnfBusy && !_cnfRunning;
        ApplyCnfConsoleThumb(animate: false);
        var target = SelectedCommunityPlatform;
        foreach (System.Windows.Controls.ComboBoxItem item in CnfPlatformBox.Items)
        {
            if (string.Equals(item.Content?.ToString(), target, StringComparison.OrdinalIgnoreCase))
            {
                CnfPlatformBox.SelectedItem = item;
                break;
            }
        }
    }

    private void CnfPlatform_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CnfPlatformBox?.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
        var val = item.Content?.ToString() ?? "Windows-Nvidia";
        if (string.Equals(SelectedCommunityPlatform, val, StringComparison.OrdinalIgnoreCase)) return;
        if (_cnfBusy || _cnfRunning) { SyncCnfPlatformBox(); return; }
        _config.CnfCommunityPlatform = val;
        _configService.Save(_config);
        // One release tag can have several incompatible FULL and UPDATE packages.
        // Neither the earlier check result nor its URLs apply to the new choice.
        _cnfLatestTag = _cnfLatestUrl = _cnfLatestUpdateUrl = _cnfNote = null;
        _cnfUnreachable = false;
        UpdateCnfState();
    }

    private void CnfCardAmd_Click(object sender, RoutedEventArgs e) => CnfSelectRunner(CnfRunner.Amd);


    /// <summary>A runner chip on the Home page: opens the Larp Based page with that runner's card open.</summary>
    private void HomeRunnerChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string runner }) return;
        if (runner == "minixs")
        {
            // MiniXS lives on the Launch page, so open that and select its card
            LaunchNavButton.IsChecked = true;
            if (RunnerBox.Items.OfType<RunnerProfile>().FirstOrDefault(IsMiniXs) is { } mini)
                RunnerBox.SelectedItem = mini;
            return;
        }
        CnfNavButton.IsChecked = true;
        switch (runner)
        {
            case "vodka": CnfCardVodka_Click(sender, e); break;
            case "vodka-rdna": CnfCardVodkaRdna_Click(sender, e); break;
            case "community": CnfCardCommunity_Click(sender, e); break;
            case "original": CnfSelectRunner(CnfRunner.Original); break;
            case "amd": CnfSelectRunner(CnfRunner.Amd); break;
            case "gimzzy": CnfSelectRunner(CnfRunner.Gimzzy); break;
            case "victory-bogdy": CnfCardBogdy_Click(sender, e); break;
            case "lmb": CnfCardLmb_Click(sender, e); break;
        }
    }

    /// <summary>Refreshes selection and installation badges across Launch Game, including runners outside the active panel.</summary>
    private void UpdateCnfCards()
    {
        ApplyCnfFavorites();
        RefreshLmbCard();

        UpdateProfileCard("vodka");
        UpdateProfileCard("vodka-rdna");
        UpdateProfileCard("victory-bogdy");

        foreach (var runner in Enum.GetValues<CnfRunner>())
            UpdateCnfCard(runner);
    }

    /// <summary>Uses the profile's latest health state for the Vodka, Vodka-RDNA and Bogdy badges.</summary>
    private void UpdateProfileCard(string id)
    {
        var (profile, card, tint, icon) = id switch
        {
            "vodka" => (RuntimeVodkaProfile(), CnfCardVodka, CnfCardVodkaTint, CnfCardVodkaIcon),
            "vodka-rdna" => (RuntimeRdnaProfile(), CnfCardVodkaRdna, CnfCardVodkaRdnaTint, CnfCardVodkaRdnaIcon),
            "victory-bogdy" => (RuntimeBogdyProfile(), CnfCardBogdy, CnfCardBogdyTint, CnfCardBogdyIcon),
            _ => (null, null, null, null)
        };
        if (card == null) return;
        card.Tag = _vodkaOnCnf && _vodkaFamilyId == profile?.Id ? "Selected" : null;
        var installed = profile != null && _runners.IsInstalled(profile);
        SetCnfBadge(tint, icon, installed, profile?.HealthState == RunnerHealthState.UpdateAvailable);
    }

    /// <summary>Refreshes a CNF card from its local files and the last release check for that variant.</summary>
    private void UpdateCnfCard(CnfRunner runner)
    {
        if (runner is CnfRunner.Gimzzy or CnfRunner.Original) return;   // their cards are on Other Runners
        var (card, tint, icon) = runner switch
        {
            CnfRunner.Community => (CnfCardCommunity, CnfCardCommunityTint, CnfCardCommunityIcon),
            CnfRunner.Amd => (CnfCardAmd, CnfCardAmdTint, CnfCardAmdIcon),
            _ => throw new ArgumentOutOfRangeException(nameof(runner))
        };
        card.Tag = _cnfExpanded && CnfActive == runner ? "Selected" : null;
        var installed = CnfFilesPresentIn(CnfFolderFor(runner));
        SetCnfBadge(tint, icon, installed, installed && HasCnfUpdate(runner));
    }

    /// <summary>Compares the installed tag with a cached release only when the selected platform still matches.</summary>
    private bool HasCnfUpdate(CnfRunner runner)
    {
        if (!_cnfReleases.TryGetValue(runner, out var release)) return false;
        if (release.Platform != CnfPlatformFor(runner)) return false;

        var installedTag = CnfInstalledTag(runner);
        return !string.IsNullOrEmpty(installedTag) && CnfIsNewerTag(release.Tag, installedTag);
    }

    /// <summary>
    /// Shows a download arrow for a missing installation, a check mark for an installed runner
    /// or refresh arrows for a pending update.
    /// </summary>
    private static void SetCnfBadge(Border? tint, TextBlock? icon, bool installed, bool hasUpdate)
    {
        if (tint == null || icon == null) return;
        DimPortrait(tint, installed);
        if (!installed)
        {
            tint.Background = System.Windows.Media.Brushes.Transparent;
            icon.Text = "\uE896";
            icon.SetResourceReference(TextBlock.ForegroundProperty, "Text.Muted");
            return;
        }

        tint.SetResourceReference(Border.BackgroundProperty, hasUpdate ? "Status.Warning" : "Status.Success");
        icon.Text = hasUpdate ? "\uE895" : "\uE73E";
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Text.Heading");
    }

    private void CnfGear_Click(object sender, RoutedEventArgs e) => CnfGearMenu.IsOpen = true;

    /// <summary>
    /// Shows the given version on the right: its state, actions, notices, settings and log all work on its folder from now on.
    /// Save the selected CNF version independently of the default card on Larp Based.
    /// </summary>
    private void ShowCnfRunner(CnfRunner runner, bool clearUpdateUrl = true)
    {
        if (!_cnfExpanded || CnfActive != runner) RevealBannerText(CnfBannerText);
        SetVodkaOnCnf(false);   // a CNF version replaces Vodka's panel
        CnfActive = runner;
        UpdateRunnerView();
        _cnfExpanded = true;
        _cnfNote = null;
        VersionOpened();
        _cnfUnreachable = false;
        _cnfLatestTag = null;
        _cnfLatestUrl = null;
        if (clearUpdateUrl) _cnfLatestUpdateUrl = null;
        CnfBannerName.Text = Localizer.T(CnfDisplayName(runner));
        CnfHeaderDescription.Text = Localizer.T(runner switch
        {
            CnfRunner.Community => "Install downloads the nvidia-FULL or amd-FULL release from git.larpcity.xyz/larpcity/larp/releases, then runs configure.cmd in the log below. Play runs series-s.cmd or series-x.cmd.",
            CnfRunner.Amd => "Install downloads the zip release from git.gtahub.st/github/iceboerg00--larp-amd, then runs configure.cmd in the log below. Play runs series-s.cmd or series-x.cmd.",
            CnfRunner.Gimzzy => "Gimzzy - Based from Larp",
            _ => "Install downloads larp.zip, extracts it and then runs configure.cmd in the log below. Play runs series-s.cmd or series-x.cmd.",
        });
        if (_config.CnfSelected != runner.ToString())
        {
            _config.CnfSelected = runner.ToString();
            _configService.Save(_config);
        }
        RefreshCnfPaths();
        LoadCnfSettings();
        UpdateCnfState();
    }

    /// <summary>Keep LMB or an active CNF operation visible. Otherwise open Larp Based on Vodka.</summary>
    private void OpenLarpPage()
    {
        if (_lmbPanel != null) return;

        if (CnfHoldsPage && !_cnfExpanded)
        {
            ShowCnfRunner(CnfActive);
            return;
        }
        if (!CnfHoldsPage && !_vodkaOnCnf)
        {
            _vodkaFamilyId = "vodka";
            SetVodkaOnCnf(true);
            return;
        }

        UpdateCnfState();
        LoadCnfSettings();
    }

    /// <summary>
    /// True when the CNF page may work on the given version now. While CNF is installing, configuring or running, the
    /// work in progress reads the shown version for its folder and its tag, so another version must not be shown
    /// under it: that is refused with a message.
    /// </summary>
    private bool CnfCanWorkOn(CnfRunner runner)
    {
        if (!CnfHoldsPage) return true;
        if (_cnfExpanded && CnfActive == runner) return true;
        LocBox.Show("Wait until CNF has finished.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    /// <summary>Opens the given CNF section on the CNF page (as clicking its card does), so Quick Play works in that section.</summary>
    /// <remarks>False, with the CNF page shown, when CNF is busy with another version. The version CNF is busy with is
    /// shown as it is: its note and its release are not reset under the work in progress.</remarks>
    private bool OpenCnfSection(CnfRunner runner)
    {
        if (!HideLmbPanel()) return false;
        var working = CnfHoldsPage;
        // Navigation can select the default card. Apply the requested runner afterwards.
        CnfNavButton.IsChecked = true;
        if (!CnfCanWorkOn(runner)) return false;
        if (!working) ShowCnfRunner(runner, clearUpdateUrl: false);
        return true;
    }

    /// <summary>A click on a version selects it. Clicking the shown one again keeps it: one version is always selected.</summary>
    private void CnfSelectRunner(CnfRunner runner)
    {
        if (!HideLmbPanel()) return;
        // Every click on a card checks that runner for updates, also when it is the one already shown.
        // The second click of a double-click is not another request.
        var now = Environment.TickCount64;
        var repeated = _cnfLastClick.Runner == runner && now - _cnfLastClick.At < DoubleClickMs;
        _cnfLastClick = (runner, now);
        _cnfAfterCheck = null;
        if (_cnfExpanded && CnfActive == runner)
        {
            if (!repeated) CnfCheck_Click(this, new RoutedEventArgs());
            return;
        }
        // A check takes a moment: the click is carried out when it ends.
        if (_cnfChecking) { _cnfAfterCheck = () => CnfSelectRunner(runner); return; }
        if (CnfHoldsPage)
        {
            LocBox.Show("Wait until CNF has finished.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ShowCnfRunner(runner);
        CnfCheck_Click(this, new RoutedEventArgs());
    }

    /// <summary>
    /// Game Settings: the shown version's settings in a pop-up. As in ShowRunnerSettingsPopup, the controls are moved into
    /// the pop-up and put back when it closes; each one still saves as it changes.
    /// </summary>
    private void CnfGameSettings_Click(object sender, RoutedEventArgs e)
    {
        CnfGearMenu.IsOpen = false;
        LoadCnfSettings();
        if (CnfSettingsExpander.Content is not UIElement content) return;
        CnfSettingsExpander.Content = null;

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0), Content = CnfActive == CnfRunner.Gimzzy ? WithGimzzyResolution(content) : content
        };
        var heading = new TextBlock
        {
            Text = "Game Settings", FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Display"),
            FontSize = (double)FindResource("Type.Subtitle"), FontWeight = FontWeights.SemiBold, Foreground = Themed("Text.Heading")
        };
        var subtitle = new TextBlock
        {
            Text = CnfDisplayName(CnfActive), FontSize = (double)FindResource("Type.Small"), Foreground = Themed("Text.Muted"),
            Margin = new Thickness(0, 2, 0, 16)
        };
        var close = new Button { Content = "Close", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(22, 8, 22, 8), IsCancel = true };

        var win = NewDialog($"{Localizer.T(CnfDisplayName(CnfActive))}: {Localizer.T("Game Settings")}", 980, 800);
        win.MinWidth = 700;
        win.MinHeight = 460;
        var grid = new Grid { Margin = new Thickness(24, 20, 20, 20) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(heading);
        Grid.SetRow(subtitle, 1);
        grid.Children.Add(subtitle);
        Grid.SetRow(scroller, 2);
        grid.Children.Add(scroller);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        bar.Children.Add(close);
        Grid.SetRow(bar, 3);
        grid.Children.Add(bar);
        win.Content = grid;

        close.Click += (_, _) => win.Close();
        win.Closed += (_, _) =>
        {
            scroller.Content = null;   // the controls go back where they were
            // Gimzzy's pop-up puts them in a panel of its own (under its resolution box). They have to leave it,
            // or they cannot go back and Game Settings never opens again, for any version.
            if (content is FrameworkElement { Parent: Panel wrap }) wrap.Children.Remove(content);
            CnfSettingsExpander.Content = content;
        };
        win.ShowDialog();
    }

    /// <summary>Remembers the folder of the runner that is shown (its default folder is stored as empty) and refreshes everything that uses it.</summary>
    private void CnfSetFolder(string folder)
    {
        var value = string.Equals(folder.TrimEnd('\\'), CnfActiveDefaultFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "" : folder;
        switch (CnfActive)
        {
            case CnfRunner.Community:
                CnfCommunityFolderOverride = value;
                _config.CnfCommunityFolder = value;
                break;
            case CnfRunner.Amd:
                CnfAmdFolderOverride = value;
                _config.CnfAmdFolder = value;
                break;
            case CnfRunner.Gimzzy:
                break;   // Gimzzy has one fixed folder
            default:
                CnfFolderOverride = value;
                _config.CnfFolder = value;
                break;
        }
        _configService.Save(_config);
        RefreshCnfPaths();
        UpdateCnfState();
        LoadCnfSettings();
        _ = RefreshStorageAsync();
        RefreshLocationBars();
    }

    private async void CnfCheckFolder_Click(object sender, RoutedEventArgs e)
    {
        if (CnfActive == CnfRunner.Gimzzy || !CanChangeCnfFolder()) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the CNF-Larp folder",
            InitialDirectory = Directory.Exists(CnfFolderPath) ? CnfFolderPath : ""
        };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName)) return;

        await AdoptCnfFolder(dlg.FolderName);
    }

    /// <summary>Uses a CNF-Larp folder for the version that is shown. False when it is not one, or the player declines.</summary>
    private async Task<bool> AdoptCnfFolder(string folder)
    {
        if (!CanChangeCnfFolder()) return false;
        var looksLikeCnf = File.Exists(Path.Combine(folder, "bin", "larp.exe"))
            || File.Exists(Path.Combine(folder, "series-s.cmd"))
            || File.Exists(Path.Combine(folder, "series-x.cmd"));
        // Picking bin itself (where larp.exe is) means its parent folder.
        if (!looksLikeCnf && string.Equals(Path.GetFileName(folder.TrimEnd('\\')), "bin", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(folder, "larp.exe")))
        {
            folder = Path.GetDirectoryName(folder.TrimEnd('\\'))!;
            looksLikeCnf = true;
        }
        if (!looksLikeCnf)
        {
            LocBox.Show("This folder does not look like CNF-Larp. Pick the folder that contains bin\\larp.exe, series-s.cmd or series-x.cmd.",
                "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        // The original CNF folder is always used as CNF-Larp: rename it when it has another name.
        // Larpcity and Larp-AMD keep the chosen folder as it is.
        if (CnfActive == CnfRunner.Original && !string.Equals(Path.GetFileName(folder.TrimEnd('\\')), "CNF-Larp", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(folder.TrimEnd('\\'))!;
            var renamed = Path.Combine(parent, "CNF-Larp");
            if (Directory.Exists(renamed) || File.Exists(renamed))
            {
                LocBox.Show($"A folder named CNF-Larp already exists in {parent}. Rename or move it first.", "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (LocBox.Show($"Rename this folder and everything in it?\n\n{folder}\n\nNew name:\n{renamed}",
                    "CNF", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes || !CanChangeCnfFolder()) return false;
            try
            {
                if (_sharedSaves.Protects(folder, SaveRunners)) throw new IOException("Cannot rename a folder that contains shared saves.");
                Directory.Move(folder, renamed);
            }
            catch (Exception ex)
            {
                LocBox.Show("Could not rename the folder to CNF-Larp: " + ex.Message, "CNF", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            folder = renamed;
        }
        if (!folder.Equals(CnfFolderPath, StringComparison.OrdinalIgnoreCase)) CnfActiveTag = "";
        RememberPlayerRunnerFolder(folder);
        CnfSetFolder(folder);
        // A folder added by hand counts as a first install: Play needs a tag, and configure.cmd runs in the log.
        if (string.IsNullOrEmpty(CnfActiveTag))
        {
            // Larpcity folders have a BUILD.txt whose first line names the version, e.g. "LarpCity v1.2.4 - Windows NVIDIA (UPDATE)".
            // That release counts as the installed build, so it shows as installed in Select Build(All).
            // The tag lookup can wait for GitHub. Pin the selected runner until it completes.
            string buildTag;
            _cnfBusy = true;
            UpdateCnfState();
            try { buildTag = CnfActive == CnfRunner.Community ? await CnfCommunityTagFromBuildFileAsync(folder) : ""; }
            finally { _cnfBusy = false; }
            CnfActiveTag = buildTag.Length > 0 ? buildTag : "manual";
            _configService.Save(_config);
            UpdateCnfState();
        }
        await CnfConfigureAsync();
        return true;
    }

    /// <summary>Release tag matching the version on the first line of a folder's BUILD.txt, or "" when there is none.</summary>
    private static async Task<string> CnfCommunityTagFromBuildFileAsync(string folder)
    {
        string first;
        try { first = File.ReadLines(Path.Combine(folder, "BUILD.txt")).FirstOrDefault() ?? ""; }
        catch { return ""; }
        var m = System.Text.RegularExpressions.Regex.Match(first, @"v?\d+(?:\.\d+)+");
        if (!m.Success) return "";
        var version = m.Value.TrimStart('v', 'V');
        try
        {
            var releases = await GetCommunityApiAsync(CnfRunner.Community, "releases?per_page=30");
            if (releases.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var release in releases.EnumerateArray())
                {
                    var tag = JsonText(release, "tag_name");
                    if (string.Equals(tag.TrimStart('v', 'V'), version, StringComparison.OrdinalIgnoreCase)) return tag;
                }
        }
        catch { }
        return m.Value;
    }

    private async void CnfMoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (CnfActive == CnfRunner.Gimzzy || !CanChangeCnfFolder()) return;
        var source = Path.TrimEndingDirectorySeparator(CnfFolderPath);
        if (!Directory.Exists(source))
        {
            LocBox.Show("CNF is not installed here, so there is nothing to move.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (LocBox.Show("The CNF-Larp folder will be moved to a new place. Moving it can break system settings that point to the old folder, for example shortcuts or links. Continue carefully?",
                "CNF", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to move CNF-Larp" };
        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName) || !CanChangeCnfFolder()) return;

        var parent = Path.TrimEndingDirectorySeparator(dlg.FolderName);
        if (string.Equals(parent, source, StringComparison.OrdinalIgnoreCase)
            || parent.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase))
        {
            LocBox.Show("Pick a place outside the CNF-Larp folder.", "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var target = Path.Combine(parent, CnfActiveFolderName);
        if (Directory.Exists(target) || File.Exists(target))
        {
            LocBox.Show($"A folder named {CnfActiveFolderName} already exists in {parent}. Pick another place.", "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Progress window: a percentage line and a bar that fills while the folder moves.
        var label = Txt(Localizer.T("Preparing the move..."), 13, "Text.Heading");
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18, Margin = new Thickness(0, 4, 0, 0) };
        var win = NewDialog(Localizer.T("Move CNF folder"), 460, 150);
        win.ResizeMode = ResizeMode.NoResize;
        win.Content = DialogLayout(new UIElement[] { label, bar });
        var template = Localizer.T("Moving CNF-Larp: {0}% ({1} of {2})");
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            var pct = p.Total <= 0 ? 100 : (int)Math.Min(100, p.Done * 100 / p.Total);
            bar.Value = pct;
            label.Text = string.Format(template, pct, RunnerService.FormatBytes(p.Done), RunnerService.FormatBytes(p.Total));
        });

        _cnfBusy = true;
        string? error = null;
        string? leftover = null;
        try
        {
            win.Show();
            var total = await System.Threading.Tasks.Task.Run(() => FolderTransfer.Measure(source));
            await System.Threading.Tasks.Task.Run(() => FolderTransfer.Move(source, target, progress, total));
        }
        catch (FolderTransfer.LeftoverException ex)
        {
            leftover = ex.Message;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            _cnfBusy = false;
            win.Close();
        }

        if (error != null)
        {
            LocBox.Show("Could not move CNF-Larp: " + error, "CNF", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        // The copy in the new place is complete, so the new place is the active CNF folder either way.
        CnfSetFolder(target);
        if (leftover != null)
        {
            LocBox.Show("CNF-Larp was copied to " + target + ", and CNF now uses that folder. " + leftover, "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        LocBox.Show($"CNF-Larp was moved to: {target}", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private bool CanChangeCnfFolder()
    {
        if (!_cnfBusy && !_cnfRunning && !_autoSaveBusy && !_saveBackupBusy && !_wsBusy) return true;
        LocBox.Show("Wait until CNF has finished.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void ResetCnfFolder(CnfRunner runner)
    {
        if (runner == CnfRunner.Gimzzy || !CanChangeCnfFolder()) return;
        var target = CnfDefaultFolderOf(runner);
        if (LocBox.Show($"Use the default folder for {CnfDisplayName(runner)}?\n\n{target}\n\n" +
                $"All files, including saves and mods, will stay in the old folder.\n\n{CnfFolderFor(runner)}",
                "Folders", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes || !CanChangeCnfFolder()) return;
        ShowCnfRunner(runner);
        CnfActiveTag = "";
        CnfSetFolder(target);
    }

    private void CnfGitHub_Click(object sender, RoutedEventArgs e) =>
        AmericasLauncher.Services.ExternalLink.Open(CnfIsCommunity ? CommunityPageFor(CnfActive) : CnfPage);

    private void CnfInstall_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireGamePaths()) return;
        CnfInstallMenu.IsOpen = true;
    }

    private async void CnfInstallLast_Click(object sender, RoutedEventArgs e)
    {
        CnfInstallMenu.IsOpen = false;
        if (_cnfBusy || _cnfRunning) return;
        var log = _runnerLogs.WriterFor(PlayKey(CnfActive));
        if (_cnfLatestTag == null || _cnfLatestUrl == null)
        {
            // Busy while the release is looked up: no other version can be shown until the answer is back, so the
            // release that is found is installed into the version it was asked for.
            _cnfBusy = true;
            _cnfNote = "Checking for updates...";
            UpdateCnfState();
            bool found;
            try { found = await CnfFetchLatestAsync(); }
            finally { _cnfBusy = false; }
            if (!found)
            {
                _quickSetupCnf = null;   // nothing was installed, so no setup waits on a later install
                UpdateCnfState();
                return;
            }
            _cnfNote = null;
        }
        // Only an existing installation for this platform can take its smaller UPDATE package.
        var tag = _cnfLatestTag!;
        var fullUrl = _cnfLatestUrl!;
        if (CnfActive == CnfRunner.Community && _cnfLatestUpdateUrl != null && CommunityCanUpdate(CnfFolderPath, SelectedCommunityPlatform))
        {
            log($"Updating to {tag} with the UPDATE zip. The files it does not carry are kept.");
            var setup = _quickSetupCnf;
            if (await CnfInstallAsync(tag, _cnfLatestUpdateUrl)) return;
            if (_cnfBusy || _cnfRunning || _cnfRecoveryRequired || _cnfKeptFiles) return;
            _quickSetupCnf = setup;
            log($"The UPDATE zip could not be installed ({_cnfNote}). Installing the FULL zip instead.");
        }
        await CnfInstallAsync(tag, fullUrl);
    }

    /// <summary>Install old: lists the releases with a larp.zip and installs the one picked.</summary>
    private async void CnfInstallOld_Click(object sender, RoutedEventArgs e)
    {
        CnfInstallMenu.IsOpen = false;
        if (_cnfBusy || _cnfRunning) return;
        _cnfBusy = true;
        _cnfNote = "Loading releases...";
        UpdateCnfState();
        var list = new List<(string Tag, string Url, bool Pre, string Label)>();
        try
        {
            var releases = CnfIsCommunity
                ? await GetCommunityApiAsync(CnfActive, "releases?per_page=30")
                : await GetCnfApiAsync("releases?limit=30");
            if (releases.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var release in releases.EnumerateArray())
                {
                    var tag = JsonText(release, "tag_name");
                    if (tag.Length == 0) continue;
                    var pre = release.TryGetProperty("prerelease", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.True;
                    if (CnfActive == CnfRunner.Community)
                    {
                        foreach (var (build, buildUrl) in CommunityBuilds(release, SelectedCommunityPlatform))
                            list.Add((tag, buildUrl, pre, tag + " " + build));
                        continue;
                    }
                    var url = CnfIsCommunity ? CommunityDownloadUrl(CnfActive, release, SelectedCommunityPlatform) : CnfAssetUrl(release);
                    if (url.Length == 0) continue;
                    list.Add((tag, url, pre, tag));
                }
        }
        catch (Exception ex)
        {
            _cnfNote = CnfReadError("Could not load the CNF releases", ex,
                CnfActive == CnfRunner.Amd ? AmdApi : CnfActive == CnfRunner.Gimzzy ? GimzzyApi : CnfActive == CnfRunner.Community ? CommunityApi : CnfSite);
            _cnfUnreachable = IsNetworkError(ex);
        }
        finally
        {
            _cnfBusy = false;
            if (list.Count > 0) { _cnfNote = null; _cnfUnreachable = false; }
            UpdateCnfState();
        }
        if (list.Count == 0)
        {
            if (_cnfNote == null) LocBox.Show("No releases with a larp.zip were found.", "CNF", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var win = NewDialog("Install an older version", 520, 560);
        var matchingBuild = CnfActive != CnfRunner.Community || CommunityCanUpdate(CnfFolderPath, SelectedCommunityPlatform);
        var stack = new StackPanel();
        stack.Children.Add(Txt("Only Install \"Update\" if you have a full build!", 13, "Status.Attention"));
        foreach (var (tag, url, pre, baseLabel) in list)
        {
            var updateOnly = CnfActive == CnfRunner.Community && baseLabel.EndsWith(" UPDATE", StringComparison.OrdinalIgnoreCase);
            var isInstalled = matchingBuild && !updateOnly && string.Equals(tag, CnfActiveTag, StringComparison.OrdinalIgnoreCase);
            var label = baseLabel + (pre ? "  (experimental)" : "") + (isInstalled ? "  (installed)" : "");
            var button = new Button
            {
                Content = label,
                IsEnabled = !updateOnly || matchingBuild,
                Style = (Style)FindResource("SecondaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };
            button.Click += async (_, _) =>
            {
                win.Close();
                // Choosing an older build must never pair its tag with a previously checked stable URL.
                _cnfLatestTag = _cnfLatestUrl = _cnfLatestUpdateUrl = null;
                await CnfInstallAsync(tag, url);
            };
            stack.Children.Add(button);
        }
        var close = new Button { Content = "Close", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        win.Content = DialogLayout(new UIElement[] { Txt("Choose a CNF release to download:", 14, "Text.Heading"), new ScrollViewer { Content = stack, Height = 410, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }, close);
        win.ShowDialog();
    }

    /// <summary>A large, bold warning window, so the user cannot miss it.</summary>
    private void CnfShowBigWarning(string text)
    {
        var win = NewDialog("CNF", 560, 260);
        var message = new TextBlock
        {
            Text = Localizer.T(text),
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = Themed("Status.DangerText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        var ok = new Button
        {
            Content = Localizer.T("OK"),
            Style = (Style)FindResource("PatriotBlueButton"),
            Padding = new Thickness(22, 8, 22, 8),
            IsDefault = true,
            IsCancel = true
        };
        ok.Click += (_, _) => win.Close();
        win.Content = DialogLayout(new UIElement[] { message }, ok);
        win.ShowDialog();
    }

    /// <summary>
    /// Downloads the zip, extracts it into the CNF folder, then runs configure.cmd.
    /// Returns true once the files and the tag are in place, also when configure.cmd fails after that.
    /// </summary>
    private async Task<bool> CnfInstallAsync(string tag, string url)
    {
        if (_cnfBusy || _cnfRunning || _switchingSaves)
        {
            _cnfNote = $"Install skipped: CNF is busy (busy={_cnfBusy}, running={_cnfRunning}).";
            UpdateCnfState();
            return false;
        }
        var installed = false;
        _cnfKeptFiles = false;
        // A folder the player chose may hold their own build: never replace it without asking.
        if (CnfActive != CnfRunner.Gimzzy && CnfFilesPresent
            && !CnfFolderPath.Equals(CnfDefaultFolderOf(CnfActive), StringComparison.OrdinalIgnoreCase)
            && LocBox.Show(Localizer.T("This replaces the runner files in a folder you chose yourself:") + "\n\n" + CnfFolderPath
                    + "\n" + InstallFinder.Describe(CnfFolderPath) + "\n\n" + Localizer.T("Continue?"),
                "CNF", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _cnfKeptFiles = true;
            _quickSetupCnf = null;
            UpdateCnfState();
            return false;
        }
        _cnfRecoveryRequired = false;
        var zipPath = Path.Combine(Path.GetTempPath(), "cnf-" + Guid.NewGuid().ToString("N") + ".zip");
        var gimzzy = CnfActive == CnfRunner.Gimzzy;
        var dir = CnfFolderPath;
        var log = _runnerLogs.WriterFor(PlayKey(CnfActive));
        _cnfBusy = true;
        _cnfNote = "Downloading larp.zip...";
        UpdateCnfState();
        try
        {
            // Progress<T> brings the text back to the window's thread; the download itself runs outside it.
            IProgress<string> shown = new Progress<string>(ShowCnfDownload);
            var progress = new DownloadProgress(shown.Report);
            await Task.Run(() => ReleaseDownload.DownloadAsync(DownloadHttp, url, zipPath, progress.Report));
            ShowCnfNote(Localizer.T("Checking the download..."));
            await DownloadCheck.EnsureFileAsync(DownloadHttp, url, zipPath);
            // A linked runner folder is updated where it leads.
            var realDir = RunnerPackage.ResolveLinks(dir);
            ShowCnfNote(Localizer.T("Unpacking..."));
            await Task.Run(() => RunnerPackage.Install(zipPath, realDir, "bin/larp.exe", CnfIsKeptFile,
                gimzzy ? GimzzyRedirectDataFolder : null));
            CnfActiveTag = tag;
            _configService.Save(_config);
            _cnfNote = null;
            installed = true;
            log($"Installed release {tag} into {dir}.");
            QuickSetupCnfConfiguring();
            EndQuickSetupCnf(await CnfConfigureAsync());
        }
        catch (Exception ex)
        {
            _cnfRecoveryRequired = ex is RunnerPackage.RecoveryException;
            _quickSetupCnf = null;
            _cnfNote = "Install failed: " + ex.Message;
        }
        finally
        {
            _cnfBusy = false;
            try { File.Delete(zipPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            UpdateCnfState();
        }
        return installed;
    }

    /// <summary>The status line during an install. Only the text changes, so the rest of the page is not worked out again.</summary>
    private void ShowCnfNote(string note)
    {
        _cnfNote = note;
        CnfStatusText.Text = note;
    }

    /// <summary>The download's percentage, size and speed, after the (already translated) line that names the file.</summary>
    private void ShowCnfDownload(string progress)
    {
        if (Localizer.RightToLeft) progress = DownloadProgress.KeepLeftToRight(progress);
        ShowCnfNote(Localizer.T("Downloading larp.zip...") + " " + progress);
    }

    /// <summary>
    /// Saves and settings (data) and the user's mods are kept: an install or update never overwrites a file
    /// that already exists there, and never deletes anything. Only new files from the zip are added.
    /// </summary>
    private static bool CnfIsKeptFile(string relative)
    {
        var r = relative.Replace('\\', '/').TrimStart('/');
        // options.ini holds the frame rate and stream budget the user set: an update zip does not carry it either.
        return r.StartsWith("data/", StringComparison.OrdinalIgnoreCase)
            || r.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)
            || r.StartsWith("saves/", StringComparison.OrdinalIgnoreCase)
            || r.StartsWith("saves.", StringComparison.OrdinalIgnoreCase)
            || r.Equals("last-choice.txt", StringComparison.OrdinalIgnoreCase)
            || r.Equals("game-dir.txt", StringComparison.OrdinalIgnoreCase)
            || r.Equals("options.ini", StringComparison.OrdinalIgnoreCase);
    }

    private void CnfErrorFix_Click(object sender, RoutedEventArgs e)
    {
        CnfGearMenu.IsOpen = false;
        AmericasLauncher.Services.ExternalLink.Open("https://larpcity.xyz/wiki/errors.html");
    }

    private void CnfPlayS_Click(object sender, RoutedEventArgs e) => _ = CnfRunAsync("series-s.cmd");

    /// <summary>Play starts the console the switch shows: Series X when the switch is on X, otherwise Series S.</summary>
    private void CnfPlay_Click(object sender, RoutedEventArgs e) =>
        _ = CnfRunAsync(CnfActive == CnfRunner.Gimzzy ? "play.cmd" : CnfSelectedIsX() ? "series-x.cmd" : "series-s.cmd");

    private bool CnfSelectedIsX() => CnfActive == CnfRunner.Gimzzy ? ReadGimzzyChoice().Console == 0 : _config.OneClickCnfConsole == "x";

    private void CnfConsoleS_Click(object sender, RoutedEventArgs e) => SetCnfConsole(isX: false);

    private void CnfConsoleX_Click(object sender, RoutedEventArgs e) => SetCnfConsole(isX: true);

    /// <summary>Saves the chosen console (shared with Quick Play) and slides the thumb to it.</summary>
    private void SetCnfConsole(bool isX)
    {
        if (CnfActive == CnfRunner.Gimzzy)
        {
            WriteGimzzyChoice(console: isX ? 0 : 1, size: null);   // Gimzzy reads its start settings from last-choice.txt
        }
        else
        {
            _config.OneClickCnfConsole = isX ? "x" : "s";
            try { _configService.Save(_config); } catch { }
            // Game Settings shows menu_style.ini's console: keep it in step with the switch now, not only at the next Play.
            if (CnfActive == CnfRunner.Community && CnfTitleFolder() is { } title)
                try { LarpCitySettings.SelectLaunchConsole(Path.Combine(title, "menu_style.ini"), seriesS: !isX); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        ApplyCnfConsoleThumb(animate: true);
    }

    /// <summary>Moves the thumb under the selected label. The track is 200 px; the thumb is 96 px with 3 px margin on the left.</summary>
    private void ApplyCnfConsoleThumb(bool animate)
    {
        if (CnfConsoleThumbOffset is null) return;
        var isX = CnfSelectedIsX();
        CnfConsoleSButton.SetResourceReference(Control.ForegroundProperty, isX ? "Text.Secondary" : "Text.OnAccent");
        CnfConsoleXButton.SetResourceReference(Control.ForegroundProperty, isX ? "Text.OnAccent" : "Text.Secondary");
        double target = isX ? 101 : 0;
        if (!animate)
        {
            // A held animation would override a direct value, so clear it first.
            CnfConsoleThumbOffset.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            CnfConsoleThumbOffset.X = target;
            return;
        }
        var anim = new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };
        CnfConsoleThumbOffset.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
    }

    private void CnfPlayX_Click(object sender, RoutedEventArgs e) => _ = CnfRunAsync("series-x.cmd");

    /// <summary>
    /// Runs the CNF setup (bin\configure.ps1, the script configure.cmd starts) in the log below, with the Game Folder
    /// passed as -GameDir, so its first question is never asked. Its other questions are answered in the box under the log.
    /// configure.cmd itself is not used: its final pause waits for a key that nobody can press here.
    /// </summary>
    /// <returns>
    /// True when configure ran to its end without an error, and when the release has no configure script to run.
    /// False when it was stopped, failed or could not start.
    /// </returns>
    private async Task<bool> CnfConfigureAsync()
    {
        // Remembered across restarts: files in the folder do not tell whether configure ever finished.
        var runner = CnfActive;
        SetCnfConfigurePending(runner, true);
        var configured = await CnfRunConfigureAsync();
        SetCnfConfigurePending(runner, !configured);
        return configured;
    }

    private bool CnfConfigureIsPending(CnfRunner runner) =>
        _config.CnfConfigurePending.Contains(runner.ToString(), StringComparer.OrdinalIgnoreCase);

    private void SetCnfConfigurePending(CnfRunner runner, bool pending)
    {
        if (CnfConfigureIsPending(runner) == pending) return;
        _config.CnfConfigurePending.RemoveAll(name => string.Equals(name, runner.ToString(), StringComparison.OrdinalIgnoreCase));
        if (pending) _config.CnfConfigurePending.Add(runner.ToString());
        _configService.Save(_config);
    }

    private async Task<bool> CnfRunConfigureAsync()
    {
        var source = _runnerLogs.Get(PlayKey(CnfActive));
        Action<string> log = source.Write;
        void SetCnfPrompt(string text) => Dispatcher.BeginInvoke(() => RunnerConsole.SetPromptFor(source, text));

        var ps1 = Path.Combine(CnfFolderPath, "bin", "configure.ps1");
        if (!File.Exists(ps1))
        {
            log("bin\\configure.ps1 is not in the install folder, so nothing was configured.");
            return true;
        }
        if (string.IsNullOrWhiteSpace(_config.GameFolder) || !Directory.Exists(_config.GameFolder))
        {
            CnfShowBigWarning("Set the Game Folder in Settings first. configure.cmd asks for it as its first question.");
            return false;
        }

        var gameDir = _config.GameFolder.TrimEnd('\\');
        // Read-Host writes its question straight to the console, not to the redirected output, so the question would
        // never reach the log. This wrapper replaces Read-Host with one that writes the question to the output and reads
        // the answer from the input the log box sends to. The CNF scripts themselves are not changed.
        var wrapper = Path.Combine(Path.GetTempPath(), "AmericasLauncher-configure.ps1");
        // Keep the script ASCII for Windows PowerShell 5.1. Pass the Unicode path as a command-line argument.
        File.WriteAllText(wrapper,
            "param([string]$ConfigurePath, [string]$GameDir)\r\n" +
            "$ErrorActionPreference = 'Stop'\r\n" +
            "function Read-Host {\r\n" +
            "    param([Parameter(Position = 0)][string]$Prompt, [switch]$AsSecureString)\r\n" +
            "    Write-Host -NoNewline \"$Prompt \"\r\n" +
            "    return [Console]::In.ReadLine()\r\n" +
            "}\r\n" +
            "& $ConfigurePath -GameDir $GameDir\r\n" +
            "if (-not $?) { exit 1 }\r\n");
        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{wrapper}\" -ConfigurePath \"{ps1}\" -GameDir \"{gameDir}\"";
        var cts = new CancellationTokenSource();
        _cnfCts = cts;
        _cnfRunning = true;
        _cnfConfiguring = true;
        _cnfNote = null;
        UpdateCnfState();
        log("> configure.cmd");
        string? lastShown = null;
        var configured = false;
        try
        {
            // A finished line goes to the log once. The unfinished line (a question waiting for an answer) is shown in
            // the yellow line above the input box, so it is never logged twice.
            void Line(string line)
            {
                log(line);
                SetCnfPrompt("");
            }
            void Partial(string text)
            {
                var plain = TerminalText.StripControlSequences(text).Trim();
                if (plain == lastShown) return;
                lastShown = plain;
                SetCnfPrompt(plain);
            }
            var code = await ProcessRunner.RunInteractiveAsync("powershell.exe", args, CnfFolderPath, Line,
                send => { _cnfSend = send; }, cts.Token, partial: Partial);
            log($"configure finished with code {code}.");
            if (code == 0 && CnfActive == CnfRunner.Gimzzy) await GimzzyChooseCacheAsync();
            configured = code == 0;
        }
        catch (OperationCanceledException)
        {
            log("configure stopped.");
        }
        catch (Exception ex)
        {
            log("ERROR: " + ex.Message);
        }
        finally
        {
            _cnfSend = null;
            _cnfCts = null;
            cts.Dispose();
            _cnfRunning = false;
            _cnfConfiguring = false;
            SetCnfPrompt("");
            UpdateCnfState();
            LoadCnfSettings();
        }
        return configured;
    }

    /// <summary>Runs one of the .cmd files in the CNF folder; its output goes to the log below.</summary>
    private async Task CnfRunAsync(string script)
    {
        if (!CnfInstalled || _cnfRunning || _cnfBusy || BlockedByRunningGame()) return;
        var path = Path.Combine(CnfFolderPath, script);
        if (!File.Exists(path))
        {
            LocBox.Show($"{script} is not in the CNF folder. Install CNF again.", "CNF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!BeginSharedPlay(PlayKey(CnfActive), CnfDisplayName(CnfActive))) return;
        var cts = new CancellationTokenSource();
        var watch = new CancellationTokenSource();
        _cnfCts = cts;
        _cnfRunning = true;
        _cnfPlaying = CnfActive;
        var autoStopped = false;
        _cnfNote = null;
        UpdateCnfState();
        DiscordRpcService.SetBuild(DiscordBuildName(CnfActive));
        var playKey = PlayKey(CnfActive);
        var log = _runnerLogs.WriterFor(playKey);
        PlayTimeStart(playKey, CnfDisplayName(CnfActive));
        log($"> {script}");
        HideRunProblem();
        // The launcher does not know which exe configure.cmd was given; the Game Exe of Settings is the same dump.
        var diagnosis = new RunDiagnosis(_config.GameExe);
        int? gameCode = null;
        try
        {
            if (CnfActive == CnfRunner.Community && CnfTitleFolder() is { } title)
                LarpCitySettings.SelectLaunchConsole(Path.Combine(title, "menu_style.ini"), script == "series-s.cmd");
            // The script prints "exit N" when the game has closed and then waits at a pause. The pause prompt has no line
            // break, so ProcessRunner does not emit it as a line: the "exit N" line is what stops the cmd window.
            void Line(string line)
            {
                log(line);
                var plain = TerminalText.StripControlSequences(line).Trim();
                diagnosis.Watch(plain);
                var exit = System.Text.RegularExpressions.Regex.Match(plain, @"^exit\s+(-?\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (exit.Success && int.TryParse(exit.Groups[1].Value, out var reported)) gameCode = reported;
                var exited = exit.Success || plain.Contains("Press any key", StringComparison.OrdinalIgnoreCase);
                if (!autoStopped && exited)
                {
                    autoStopped = true;
                    cts.Cancel();
                }
            }
            var hdr = CnfActive == CnfRunner.Community ? _config.CommunityHdr : null;
            var displays = hdr == null ? [] : LarpCityDisplay.Connected();
            var selection = LarpCityDisplay.Select(displays, hdr);
            var display = selection.Effective;
            if (selection.FallbackNotice is { } fallback) log(fallback);
            if (hdr?.Enable == true && selection.HdrNotice is { } notice) log(notice);
            if (CnfIsCommunity)
                WatchCnfGameExit(CnfFolderPath, watch.Token, selection.Target);
            var code = await ProcessRunner.RunInteractiveAsync("cmd.exe", $@"/d /c .\{script}", CnfFolderPath, Line,
                send => { _cnfSend = send; }, cts.Token,
                environment: hdr?.Environment(display?.Active, display?.WhiteNits, display?.PeakNits));
            log(autoStopped ? $"{script} closed: the game has exited, so the window was stopped." : $"{script} finished with code {code}.");
            gameCode ??= code;
        }
        catch (OperationCanceledException)
        {
            log(autoStopped ? $"{script} closed: the game has exited, so the window was stopped." : $"{script} stopped.");
        }
        catch (Exception ex)
        {
            log("ERROR: " + ex.Message);
        }
        finally
        {
            _cnfSend = null;
            _cnfCts = null;
            watch.Cancel();
            cts.Dispose();
            _cnfRunning = false;
            _cnfPlaying = null;
            UpdateCnfState();
            DiscordRpcService.ClearBuild();
            if (PlayTimeStop(playKey) is { } played) log(played);
            // No exit code: the player pressed Stop.
            if (gameCode is { } ended) ShowRunProblem(diagnosis.Finish(ended), log);
            LoadCnfSettings();   // the game may have changed settings.ini: show what it holds now
            CommandLineGameEnded();
        }
    }

    private void CnfStop_Click(object sender, RoutedEventArgs e) => _cnfCts?.Cancel();

    private static string CnfModsPath => Path.Combine(CnfOriginalFolder, "mods");

    /// <summary>Shows the CNF saves and mods folders on the Save and Mods pages. The mods folder is created when missing.</summary>
    private void RefreshCnfPaths()
    {
        if (CnfSavePathBox == null) return;
        RefreshCnfSavePaths();
        RefreshCnfModsBoxes();
    }

    /// <summary>The Original CNF folder: the custom folder when one is set, else the default CNF-Larp folder.</summary>
    private static string CnfOriginalFolder =>
        string.IsNullOrWhiteSpace(CnfFolderOverride) ? CnfDefaultFolder : CnfFolderOverride;

    /// <summary>Shows the saves folder of each CNF runner on the Save page. Each box shows its own runner's folder.</summary>
    private void RefreshCnfSavePaths()
    {
        SetCnfSaveBox(CnfSavePathBox, CnfSaveOpenButton, CnfSaveNesting, CnfOriginalFolder);
        SetCnfSaveBox(CnfCommunitySavePathBox, CnfCommunitySaveOpenButton, CnfCommunitySaveNesting, CnfCommunityFolder);
        SetCnfSaveBox(CnfAmdSavePathBox, CnfAmdSaveOpenButton, CnfAmdSaveNesting, CnfAmdFolder);
        SetCnfSaveBox(CnfGimzzySavePathBox, CnfGimzzySaveOpenButton, CnfGimzzySaveNesting, GimzzyDataRoot,
            "Not found yet. Start Gimzzy once so its data\\TITLE_ID\\saves folder is created, then press Refresh.");
    }

    private static void SetCnfSaveBox(Controls.PathChip? box, Button? open, TextBlock? warning, string folder, string? missing = null)
    {
        if (box == null || open == null) return;
        var saves = FindSavesFolderIn(Path.Combine(folder, "data"));
        box.Text = saves ?? Localizer.T(missing ?? "Not found yet. Start CNF once so its data\\TITLE_ID\\saves folder is created, then press Refresh.");
        box.FlowDirection = saves == null && Localizer.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        open.IsEnabled = saves != null;
        // A ZIP extracted into the existing saves folder can leave files one level too deep.
        // Keep Open pointed at the original directory so both copies can be inspected.
        if (warning != null)
            warning.Visibility = saves != null && Directory.Exists(Path.Combine(saves, "saves"))
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OpenCnfSaves(string folder)
    {
        if (FindSavesFolderIn(Path.Combine(folder, "data")) is string saves) OpenFolder(saves);
    }

    private void CnfSaveOpen_Click(object sender, RoutedEventArgs e) => OpenCnfSaves(CnfOriginalFolder);

    private void CnfCommunitySaveOpen_Click(object sender, RoutedEventArgs e) => OpenCnfSaves(CnfCommunityFolder);

    private void CnfAmdSaveOpen_Click(object sender, RoutedEventArgs e) => OpenCnfSaves(CnfAmdFolder);

    private void CnfGimzzySaveOpen_Click(object sender, RoutedEventArgs e) => OpenCnfSaves(GimzzyDataRoot);

    private void CnfSaveRefresh_Click(object sender, RoutedEventArgs e) => RefreshCnfSavePaths();

    private void CnfModsOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(CnfModsPath)) OpenFolder(CnfModsPath);
    }
}
