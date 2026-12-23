// SPDX-License-Identifier: GPL-2.0-only
using System.Collections.Concurrent;
using System.Diagnostics;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

static void Check(bool condition, string reason)
{
    if (!condition) throw new Exception(reason);
}

static void Git(string dir, params string[] args)
{
    var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in args) psi.ArgumentList.Add(arg);
    using var git = Process.Start(psi)!;
    git.WaitForExit();
    Check(git.ExitCode == 0, "Could not prepare a local Git fixture");
}

var root = Directory.CreateTempSubdirectory("Launcher custom origin ");
try
{
    Environment.SetEnvironmentVariable("GIT_ALLOW_PROTOCOL", "file");
    Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", "NUL");
    Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
    Environment.SetEnvironmentVariable("HOME", root.FullName);
    string Repo(string name)
    {
        var dir = root.CreateSubdirectory(name).FullName;
        Git(dir, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(dir, "runner.txt"), name);
        Git(dir, "add", "runner.txt");
        Git(dir, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", name);
        return new Uri(dir).AbsoluteUri;
    }
    var old = Repo("old runner");
    var next = Repo("new runner");
    RunnerService.CustomRunnersRoot = root.CreateSubdirectory("launcher").FullName;
    var runners = new RunnerService();
    var log = new ConcurrentQueue<string>();
    foreach (var id in new[] { "custom", "custom2", "custom3" })
    {
        var p = new RunnerProfile { Id = id, GitUrl = old, Name = "Fixture", Exe = "runner.exe", Branch = "main" };
        var dir = RunnerService.SourceDir(p);
        Check(await runners.UpdateSourceAsync(p, log.Enqueue), "New slot did not clone");
        Check(log.Any(line => line == "=== Checking Git ===") && !log.Any(line => line.Contains($"{p.Name}:")),
            "Update headings should not repeat the runner name");
        Check(await runners.UpdateSourceAsync(p, log.Enqueue), "Matching origin was rejected");
        var source = Path.Combine(dir, "runner.txt");
        var marker = Path.Combine(dir, ".al-exe.txt");
        File.WriteAllText(source, "local edits");
        File.WriteAllText(marker, "previous.exe");
        File.WriteAllText(Path.Combine(dir, "previous.exe"), "inert text");
        p.GitUrl = next;
        log.Clear();
        Check(!await runners.UpdateSourceAsync(p, log.Enqueue) && File.ReadAllText(source) == "local edits",
            "Updating the reused slot fetched the old origin or lost changes");
        Check(log.Any(line => line.Contains("origin") && line.Contains(dir)), "No recovery instructions for this slot");
        Check(!await runners.BuildAsync(p, new AppConfig(), log.Enqueue) &&
            !log.Any(line => line.Contains("checking requirements", StringComparison.OrdinalIgnoreCase)),
            "Build did not stop before the prerequisites");
        Check(!await runners.InstallOrUpdateAsync(p, new AppConfig(), log.Enqueue), "Install reused the old origin");
        Check(await runners.GetSourceVersionAsync(p) == "" && await runners.GetInstalledVersionAsync(p) == "",
            "The previous checkout is still displayed as the new runner");
        Check(await runners.CheckHealthAsync(p) == RunnerHealthState.NotInstalled, "The old build was marked current");
        Check(await runners.CheckForUpdateAsync(p) == UpdateStatus.NotInstalled, "Checked the wrong repository for updates");
        try
        {
            // Both game paths are absent. Even if the guard regresses, a process cannot start.
            await new LaunchService().Launch(p, "", "", log.Enqueue);
            throw new Exception("Launch was not blocked");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("origin")) { }
        Check(File.ReadAllText(marker) == "previous.exe" && File.ReadAllText(source) == "local edits",
            "Changed the previous checkout");

        p.GitUrl = old;
        Check(await runners.GetInstalledVersionAsync(p) != "", "Restoring the original URL did not work");
        Git(dir, "remote", "set-url", "origin", "https://github.com/Example/Repo.git");
        p.GitUrl = "https://github.com/example/repo/";
        Check(await runners.GetInstalledVersionAsync(p) != "", "Equivalent GitHub URL rejected");
        p.GitUrl = "https://github.com/different/repo";
        Check(await runners.GetInstalledVersionAsync(p) == "", "Same repository name under a different account");
        Git(dir, "remote", "remove", "origin");
        Check(!await runners.UpdateSourceAsync(p, log.Enqueue), "Accepted a missing origin");
        Directory.Move(dir, dir + ".kept");
        p.GitUrl = next;
        Check(await runners.UpdateSourceAsync(p, log.Enqueue) && File.ReadAllText(source) == "new runner"
            && !File.Exists(marker) && File.ReadAllText(Path.Combine(dir + ".kept", "runner.txt")) == "local edits",
            "A clean retry did not keep both repositories separate");
    }
    Console.WriteLine("All three custom slots passed origin, build, install, launch, version, health and recovery checks.");
}
finally { RunnerService.DeleteDirectorySafe(root.FullName); }
