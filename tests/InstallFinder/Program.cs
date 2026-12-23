// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;

var repositories = new Dictionary<string, string>
{
    ["vodka"] = "https://github.com/skuza-oss/vodka",
    ["vodka-rdna"] = "https://github.com/VGLALALA/vodka-rdna",
    ["sandbar"] = "https://github.com/SandBar-developer/VIctory-SandBar.git",
    ["victory-bogdy"] = "https://github.com/ByBogdy/victory-bogdy.git",
};

var root = Directory.CreateTempSubdirectory("launcher-installs-");
try
{
    string Put(params string[] parts)
    {
        var file = Path.Combine(parts.Prepend(root.FullName).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "inert");
        return file;
    }

    void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("Failed: " + what);
    }

    string Dir(params string[] parts) => Path.Combine(parts.Prepend(root.FullName).ToArray());

    // A plain Vodka release folder, and one built from source.
    Put("games", "Vodka release", "vodka.exe");
    Put("games", "vodka-src", "target", "release", "vodka.exe");
    var release = InstallFinder.Find("vodka", Dir("games", "Vodka release"), repositories);
    Check(release?.Folder == Dir("games", "Vodka release"), "a release folder");
    var source = InstallFinder.Find("vodka", Dir("games", "vodka-src"), repositories);
    Check(source?.Folder == Dir("games", "vodka-src") && source.Exe.EndsWith("vodka.exe"), "a built checkout");
    Check(InstallFinder.Find("vodka", Dir("games", "vodka-src", "target", "release"), repositories)?.Folder
          == Dir("games", "vodka-src"), "picking target\\release means the checkout");
    Check(InstallFinder.Find("vodka", Dir("games"), repositories) != null, "picking the parent folder");
    Check(InstallFinder.Find("darner", Dir("games", "vodka-src"), repositories) == null, "another runner's folder");
    // Vodka-RDNA: a checkout is identified as vodka-rdna (not vodka), and picking a prebuilt release binds to vodka-rdna.
    Put("rdna-src", "target", "release", "vodka.exe");
    File.WriteAllText(Put("rdna-src", ".git", "config"), "url = https://github.com/VGLALALA/vodka-rdna.git");
    var rdnaId = InstallFinder.Identify(Dir("rdna-src"), repositories);
    Check(rdnaId is [{ RunnerId: "vodka-rdna" }], "a Vodka-RDNA checkout is identified as vodka-rdna");
    var rdnaPick = InstallFinder.Find("vodka-rdna", Dir("games", "Vodka release"), repositories);
    Check(rdnaPick?.RunnerId == "vodka-rdna" && rdnaPick.Folder == Dir("games", "Vodka release"),
        "picking a prebuilt vodka.exe folder for vodka-rdna binds to vodka-rdna");

    // victory.exe: the checkout's origin tells which runner; without one the player chooses.
    Put("sb", "target", "release", "victory.exe");
    File.WriteAllText(Put("sb", ".git", "config"), "url = https://github.com/SandBar-developer/VIctory-SandBar.git");
    var sandbar = InstallFinder.Identify(Dir("sb"), repositories);
    Check(sandbar is [{ RunnerId: "sandbar" }], "a SandBar checkout");
    Put("loose", "victory.exe");
    var loose = InstallFinder.Identify(Dir("loose"), repositories);
    Check(loose is [{ RunnerId: InstallFinder.VictoryOwn }], "a lone victory.exe is listed once, not as three runners");
    Check(InstallFinder.VictorySlots(loose[0]).SequenceEqual(new[] { "revictory", "sandbar" }), "it can be revictory or sandbar, never Bogdy");
    Check(InstallFinder.Find("sandbar", Dir("loose"), repositories)?.RunnerId == "sandbar", "picking it for one runner works");
    Put("built", "target", "release", "victory.exe");
    Check(InstallFinder.Find("revictory", Dir("built"), repositories) == null, "ReVIctory cannot use a source build");
    Check(InstallFinder.Find("victory-bogdy", Dir("built"), repositories) != null, "a source runner can");
    Check(InstallFinder.Find("custom", Dir("loose"), repositories) != null, "a custom slot takes what was picked");

    // A custom runner whose program is named like its repository (#1033), as its release and as a checkout.
    var tequila = new Dictionary<string, string>(repositories) { ["custom2"] = "https://github.com/recompdev/tequila.git/" };
    foreach (var name in new[] { "tequila.exe", "tequila-launcher.exe", "SDL3.dll" }) Put("own", "Tequila", name);
    var own = InstallFinder.Find("custom2", Dir("own", "Tequila"), tequila);
    Check(own?.Folder == Dir("own", "Tequila") && own.Exe == Dir("own", "Tequila", "tequila.exe"), "tequila.exe, not its launcher");
    Check(InstallFinder.Find("custom2", Dir("own"), tequila)?.Exe == own!.Exe, "the parent of a custom runner's folder");
    Check(InstallFinder.Find("custom", Dir("own", "Tequila"), tequila) == null, "another custom slot does not take it by itself");
    Check(InstallFinder.Identify(Dir("own", "Tequila"), tequila) is [{ RunnerId: "custom2" }], "dropping the folder finds it");
    Put("own-src", "target", "release", "tequila.exe");
    Check(InstallFinder.Find("custom2", Dir("own-src"), tequila) is { } checkout && checkout.Folder == Dir("own-src")
          && checkout.Exe == Dir("own-src", "target", "release", "tequila.exe"), "a custom runner built from source");
    foreach (var url in new[] { "", "https://github.com/someone/vodka", "https://example.com/a/b?c", "/" })
        Check(InstallFinder.Identify(Dir("games", "Vodka release"), new Dictionary<string, string> { ["custom"] = url })
            is [{ RunnerId: "vodka" }], "a custom address does not take another runner's name: " + url);

    // Any other name is the player's choice.
    string[] Programs(params string[] parts) => InstallFinder.Programs(Dir(parts)).Select(f => Path.GetFileName(f)!).Order().ToArray();
    Check(Programs("own", "Tequila") is ["tequila.exe"], "the only program, without the launcher");
    foreach (var name in new[] { "mine.exe", "setup.exe", "unins000.exe", "game_scarlett_master.exe", "readme.txt" }) Put("other", name);
    Check(InstallFinder.Find("custom", Dir("other"), tequila) == null && Programs("other") is ["mine.exe"], "an unexpected name is offered, not taken");
    Put("other", "second.exe");
    Check(Programs("other") is ["mine.exe", "second.exe"], "several programs");
    Check(Programs("missing").Length == 0 && Programs("cnf-empty").Length == 0, "nothing to offer");

    // CNF variants come from what the build says, never from a folder that merely mentions amd.
    foreach (var (folder, build) in new[]
             {
                 ("CNF-Larp", ""),
                 ("city", "LarpCity v1.2.4 - Windows NVIDIA"),
                 ("amd", "larp.exe built from github.com/iceboerg00/larp-amd, tag amd-4.6.1"),
                 ("my-amd-build", "my own branch - bin\\larp.exe SHA-256 abc"),
             })
    {
        Put("cnf", folder, "bin", "larp.exe");
        Put("cnf", folder, "series-x.cmd");
        if (build != "") File.WriteAllText(Dir("cnf", folder, "BUILD.txt"), build);
    }
    foreach (var (folder, id) in new[]
             {
                 ("CNF-Larp", InstallFinder.CnfOriginal), ("city", InstallFinder.CnfCommunity),
                 ("amd", InstallFinder.CnfAmd), ("my-amd-build", InstallFinder.CnfOwn),
             })
        Check(InstallFinder.Identify(Dir("cnf", folder), repositories) is [var one] && one.RunnerId == id, folder);
    Check(InstallFinder.Describe(Dir("cnf", "my-amd-build")) == "my own branch", "the build names itself");

    // The search finds them all, skips what it should and stops at the depth limit.
    Put("Windows", "vodka.exe");
    Put("a", "b", "c", "d", "e", "f", "darner.exe");
    var found = new List<FoundInstall>();
    InstallFinder.Search(new[] { root.FullName }, repositories, found.Add, null, CancellationToken.None);
    Check(found.Count(f => f.RunnerId == "vodka") == 2, "both Vodka copies, not the one under Windows");
    Check(found.All(f => f.RunnerId != "darner"), "below the depth limit");
    // A folder listed as a root of its own is searched from there, and only once.
    found.Clear();
    InstallFinder.Search(new[] { Dir("a", "b", "c"), root.FullName }, repositories, found.Add, null, CancellationToken.None);
    Check(found.Count(f => f.RunnerId == "darner") == 1 && found.Count(f => f.RunnerId == "vodka") == 2, "a root below a root");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    found.Clear();
    InstallFinder.Search(new[] { root.FullName }, repositories, found.Add, null, cancelled.Token);
    Check(found.Count == 0, "a cancelled search");

    Console.WriteLine("Install finder checks passed.");
}
finally
{
    root.Delete(recursive: true);
}
