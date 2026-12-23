// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using AmericasLauncher.Services;

var root = Path.Combine(Path.GetTempPath(), "AmericasLauncher-ConfigSave-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);

try
{
    var configPath = Path.Combine(root, "config.json");
    var backupPath = configPath + ".bak";

    // 1. Fresh write creates config.json without a backup, and a second write populates config.json.bak.
    ConfigService.WriteAtomically(configPath, backupPath, """{"v":1}""");
    Assert(File.ReadAllText(configPath) == """{"v":1}""", "first write");
    Assert(!File.Exists(backupPath), "no backup on first write");

    ConfigService.WriteAtomically(configPath, backupPath, """{"v":2}""");
    Assert(File.ReadAllText(configPath) == """{"v":2}""", "second write");
    Assert(File.ReadAllText(backupPath) == """{"v":1}""", "backup holds previous version");

    // 2. A brief transient read lock on config.json (blocking ReplaceFileW) recovers within the retry window.
    var release = new ManualResetEventSlim(false);
    var locked = new ManualResetEventSlim(false);
    var holder = Task.Run(() =>
    {
        using var fs = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        locked.Set();
        release.Wait();
    });
    locked.Wait();
    var releaseLater = Task.Run(async () =>
    {
        await Task.Delay(60);
        release.Set();
    });
    ConfigService.WriteAtomically(configPath, backupPath, """{"v":3}""");
    Task.WaitAll(holder, releaseLater);
    Assert(File.ReadAllText(configPath) == """{"v":3}""", "recovered after transient lock");
    Assert(File.ReadAllText(backupPath) == """{"v":2}""", "backup preserved after retry");

    // 3. A persistent lock on config.json.bak forces File.Replace to fail, but the Move fallback still commits config.json.
    using (var bakLock = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ConfigService.WriteAtomically(configPath, backupPath, """{"v":4}""");
    }
    Assert(File.ReadAllText(configPath) == """{"v":4}""", "committed via fallback when backup is locked");

    // 4. Temp files are always cleaned up.
    var temps = Directory.GetFiles(root, "*.tmp");
    Assert(temps.Length == 0, $"leftover temp files: {temps.Length}");

    File.WriteAllText(configPath, """
        {
          "NvidiaFolder": "D:\\Darner", "NvidiaTag": "v1",
          "SelectedRunnerId": "nvidia", "OneClickRunnerId": "nvidia", "SteamRunnerId": "nvidia",
          "FavoriteRunnerIds": ["vodka", "nvidia"], "SeenNewTags": ["runner:nvidia"],
          "PlayTime": {"nvidia": {"Seconds": 123}}, "GameStarts": {"nvidia": 3},
          "RunnerGpu": {"vodka": "nvidia"}, "ConsoleMode": {"nvidia": "s", "darner": "x"}
        }
        """);
    var config = ConfigService.TryRead(configPath) ?? throw new Exception("Could not load legacy config");
    Assert(config.DarnerFolder == @"D:\Darner" && config.DarnerTag == "v1", "Darner install");
    Assert(config.SelectedRunnerId == "darner" && config.OneClickRunnerId == "darner" && config.SteamRunnerId == "darner",
        "Darner selections");
    Assert(config.FavoriteRunnerIds is ["vodka", "darner"] && config.SeenNewTags is ["runner:darner"], "Darner cards");
    Assert(config.PlayTime["darner"].Seconds == 123 && config.GameStarts["darner"] == 3, "Darner history");
    Assert(config.RunnerGpu["vodka"] == "nvidia" && config.ConsoleMode["darner"] == "x", "GPU and existing values preserved");
    var saved = JsonSerializer.Serialize(config);
    Assert(!saved.Contains("NvidiaFolder") && !saved.Contains("NvidiaTag") && saved.Contains("DarnerFolder"),
        "write only the new Darner fields");
    Console.WriteLine("Config save, retry, fallback and Darner migration checks passed.");
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}

static void Assert(bool ok, string message)
{
    if (!ok) throw new Exception("Check failed: " + message);
}
