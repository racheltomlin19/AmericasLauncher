// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using AmericasLauncher;
using AmericasLauncher.Services;

var root = Directory.CreateTempSubdirectory("AmericasLauncher-runner-list-");
try
{
    var path = Path.Combine(root.FullName, "runners.json");
    var darner = ConfigService.ParseRunners("""[{"id":"nvidia","name":"My Darner"}]""")?.Single();
    if (darner is not { Id: "darner", Name: "My Darner", IsPageRunner: true })
        throw new Exception("The old Darner profile lost its identity or edits.");
    var optionsPath = Path.Combine(root.FullName, "launch-options.json");
    File.WriteAllText(optionsPath, """{"runners":{"nvidia":{"extraArgs":"--test"}}}""");
    if (LaunchOptionsStore.Load(optionsPath).Get("darner")?.ExtraArgs != "--test")
        throw new Exception("Legacy Darner launch options were lost.");

    const string bundled = """[{"id":"custom2","exe":"victory.exe"}]""";
    const string edited = """[{"id":"custom2","exe":"larp.exe","launchArgs":"--personal"},{"id":"extra"}]""";
    const string next = """[{"id":"custom2","exe":"next.exe"}]""";
    File.WriteAllText(path + ".bak", "older backup");
    File.WriteAllText(path, edited);
    foreach (var marker in new[] { null, bundled, "broken" })
    {
        if (marker != null) File.WriteAllText(path + ".shipped", marker);
        var list = ConfigService.LoadRunnerList(path, bundled);
        if (list.Count != 2 || list[0].Exe != "larp.exe" || list[0].LaunchArgs != "--personal"
            || list[1].Id != "extra" || File.ReadAllText(path) != edited || File.ReadAllText(path + ".shipped") != bundled)
            throw new Exception("First startup or a damaged marker lost custom runner settings.");
    }

    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        if (ConfigService.LoadRunnerList(path, bundled).Single().Exe != "victory.exe")
            throw new Exception("Cannot start while the list is locked.");
    if (File.ReadAllText(path) != edited || ConfigService.LoadRunnerList(path, "[]").Count != 2)
        throw new Exception("An unreadable list or bad resource lost custom runner settings.");

    if (ConfigService.LoadRunnerList(path, next).Single().Exe != "next.exe"
        || !Directory.GetFiles(root.FullName, "*.bak").Any(file => File.ReadAllText(file) == edited))
        throw new Exception("An actual list update must keep a copy of the edited list.");
    foreach (var invalid in new[] { "{}", "[]", "[null]", """[{"id":"x"},{"id":"X"}]""" })
    {
        File.WriteAllText(path, invalid);
        if (ConfigService.LoadRunnerList(path, next).Single().Exe != "next.exe"
            || File.ReadAllText(path) != next || File.ReadAllText(path + ".bak") != "older backup")
            throw new Exception("Repair failed or replaced a previous backup.");
    }
    Console.WriteLine("Runner list startup, marker, backup and repair checks passed.");
}
finally { root.Delete(recursive: true); }

// Keep one source pending while another fails. The other results must still appear immediately.
var pending = new TaskCompletionSource<UpdateStatus>();
var progress = new List<int>();
var batch = RunnerUpdateCheck.RunAsync([
    new("Slow", () => pending.Task),
    new("Offline", () => throw new HttpRequestException()),
    new("Current", () => Task.FromResult(RunnerUpdateCheck.CompareTags("v2", "V2"))),
    new("Manual", () => Task.FromResult(RunnerUpdateCheck.CompareTags("unknown", "v2")))
], progress.Add);
if (batch.IsCompleted || !progress.SequenceEqual([1, 2, 3]))
    throw new Exception("A slow runner blocked the other checks.");
pending.SetResult(RunnerUpdateCheck.CompareTags("v1", "v2"));
var results = await batch;
if (!results.SequenceEqual(new[]
    {
        ("Slow", UpdateStatus.UpdateAvailable), ("Offline", UpdateStatus.Unknown),
        ("Current", UpdateStatus.UpToDate), ("Manual", UpdateStatus.NotChecked)
    }) || !progress.SequenceEqual([1, 2, 3, 4]))
    throw new Exception("Incorrect per-runner results or progress after a failed check.");
Console.WriteLine("Parallel runner update and partial failure checks passed.");

// The newest matching prerelease is only a fallback. A stable release for another GPU cannot replace it.
using var releases = JsonDocument.Parse("""
    [
      {"prerelease":true, "assets":[{"name":"new-windows-amd-FULL.zip","browser_download_url":"amd-preview"}]},
      {"prerelease":true, "assets":[{"name":"old-windows-amd-FULL.zip","browser_download_url":"amd-old"}]},
      {"prerelease":true, "assets":[{"name":"new-windows-FULL.zip","browser_download_url":"preview"}]},
      {"prerelease":false,"assets":[{"name":"old-windows-FULL.zip","browser_download_url":"stable"}]}
    ]
    """);
var runner = MainWindow.CnfRunner.Community;
if (MainWindow.SelectCommunityRelease(releases.RootElement, runner, "Windows-Nvidia").Url != "stable")
    throw new Exception("A prerelease was chosen instead of an available stable build.");
if (MainWindow.SelectCommunityRelease(releases.RootElement, runner, "Windows-AMD").Url != "amd-preview")
    throw new Exception("The latest prerelease for the selected GPU should be used as a fallback.");
Console.WriteLine("Community release channel and platform checks passed.");
