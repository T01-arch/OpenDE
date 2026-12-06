namespace GoSupport;

// one Go install (a folder with bin\go.exe)
public sealed record GoInstall(string Version, string Root)
{
    public string GoExe => Path.Combine(Root, "bin", "go.exe");
    public string Display => $"{Version} — {Root}";
    public System.Version Parsed => Regex.Match(Version, @"go(\d+)\.(\d+)(?:\.(\d+))?") is { Success: true } m
        ? new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0)
        : new(0, 0);
    public string LanguageVersion => $"{Parsed.Major}.{Parsed.Minor}"; // for go.mod
}

// go sdk discovery
public static class GoSdk
{
    public const string Newest = "(newest found)";

    public static List<GoInstall> Find(string extraFolder)
    {
        var roots = new List<string>();
        void Add(string? dir) { if (!string.IsNullOrWhiteSpace(dir)) roots.Add(dir.Trim().Trim('"')); }
        void AddChildren(string? dir)
        {
            try { if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) roots.AddRange(Directory.GetDirectories(dir)); }
            catch { }
        }

        // GOROOT, PATH, default installs
        Add(Environment.GetEnvironmentVariable("GOROOT"));
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(p.Trim('"'), "go.exe"))) Add(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p.Trim('"'))));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Go"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Go"));
        Add(@"C:\Go");

        // golang.org/dl (%USERPROFILE%\sdk\go1.x) and auto-downloaded toolchains
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddChildren(Path.Combine(home, "sdk"));
        var modCache = Environment.GetEnvironmentVariable("GOMODCACHE");
        if (string.IsNullOrWhiteSpace(modCache))
            modCache = Path.Combine((Environment.GetEnvironmentVariable("GOPATH") ?? Path.Combine(home, "go")).Split(';')[0], "pkg", "mod");
        AddChildren(Path.Combine(modCache, "golang.org"));

        // preferences folder: a Go root or a folder of Go roots
        Add(extraFolder);
        AddChildren(extraFolder);

        return roots.Select(Probe).OfType<GoInstall>()
            .DistinctBy(i => Path.TrimEndingDirectorySeparator(i.Root).ToUpperInvariant())
            .OrderByDescending(i => i.Parsed).ToList();
    }

    private static GoInstall? Probe(string root)
    {
        try
        {
            root = Path.GetFullPath(root);
            if (!File.Exists(Path.Combine(root, "bin", "go.exe"))) return null;
            var file = Path.Combine(root, "VERSION");
            var version = File.Exists(file) ? File.ReadLines(file).FirstOrDefault()?.Trim() : null;
            if (string.IsNullOrEmpty(version) || !version.StartsWith("go")) version = Regex.Match(root, @"go\d+\.\d+(?:\.\d+)?").Value;
            return new GoInstall(version.Length > 0 ? version : "go (unknown version)", root);
        }
        catch { return null; }
    }
}
