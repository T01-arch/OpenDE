namespace GoSupport;

// go plugin
public sealed class GoPlugin : IOpenBenchPlugin
{
    private const string FolderKey = "ExtraFolder", VersionKey = "Version", AutoToolchainKey = "AutoToolchain";
    private IOpenBenchHost _host = null!;
    private IPluginSettings _settings = null!;

    public string Name => "Go Support";
    public string Version => "1.0.0";
    public string Author => "OpenBench";
    public string Description => "Go projects: SDK picker (Preferences > Go), build / run / test, go.mod template, colouring, outline, gofmt.";

    public void Initialize(IOpenBenchHost host)
    {
        _host = host;
        _settings = host.OpenSettings("GoSupport");
        host.RegisterLanguage(GoSyntax.Language);

        // preferences > go
        IEnumerable<string> Installs(Func<string, string> value) => GoSdk.Find(value(FolderKey)).Select(i => i.Display);
        host.RegisterPreferencePage(new PreferencePage("Go", _settings,
            new PreferenceField(FolderKey, "Extra Go folder:", PreferenceKind.Folder),
            new PreferenceField("Found", "Go SDKs found:", PreferenceKind.List) { Options = v => Installs(v).DefaultIfEmpty("None. Install Go or set a folder above.") },
            new PreferenceField(VersionKey, "Go version:", PreferenceKind.Choice) { Options = v => Installs(v).Prepend(GoSdk.Newest) },
            new PreferenceField(AutoToolchainKey, "Let go.mod switch toolchains (GOTOOLCHAIN=auto)", PreferenceKind.Check) { Default = "false" }));

        // project type
        host.RegisterProjectType(new ProjectType("go", "Go")
        {
            FileExtension = ".go",
            Templates = new[] { new ProjectTemplate("Console application (go.mod + main.go)", CreateConsole) },
            NewFileText = path => Path.GetFileName(path).EndsWith("_test.go", StringComparison.OrdinalIgnoreCase)
                ? $"package {GoSyntax.PackageFor(path)}\n\nimport \"testing\"\n\nfunc TestSomething(t *testing.T) {{\n}}\n"
                : $"package {GoSyntax.PackageFor(path)}\n",
            Build = BuildAsync,
            Run = Run,
            Test = ctx => GoAsync(ctx, "test ./..."),
            Clean = CleanAsync,
        });
    }

    public IEnumerable<PluginCommand> GetCommands() => new[]
    {
        new PluginCommand("Format file (gofmt)", () => _ = FormatAsync(), "Ctrl+Shift+F"),
        new PluginCommand("go mod tidy", () => _ = TidyAsync()),
        PluginCommand.Separator,
        new PluginCommand("Show Go SDK in use", () => _host.ShowMessage(Sdk()?.Display ?? "No Go SDK found.", Name)),
    };

    public void Shutdown() { }

    // sdk from preferences
    private GoInstall? Sdk()
    {
        var all = GoSdk.Find(_settings.Get(FolderKey));
        var pick = _settings.Get(VersionKey);
        var go = all.FirstOrDefault(i => i.Display == pick) ?? all.FirstOrDefault();
        if (go is null) _host.Log("No Go SDK found. Install Go or set a folder under Window > Preferences > Go.");
        else if (pick.Length > 0 && pick != GoSdk.Newest && go.Display != pick) _host.Log($"Go '{pick}' not found, using {go.Display}.");
        return go;
    }

    private Dictionary<string, string> Env(GoInstall go) => new()
    {
        ["GOROOT"] = go.Root,
        ["PATH"] = Path.Combine(go.Root, "bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
        ["GOTOOLCHAIN"] = _settings.Get(AutoToolchainKey) == "true" ? "auto" : "local",
    };

    // runs go, problems -> Problems view
    private async Task<bool> GoAsync(ProjectContext ctx, string args)
    {
        if (Sdk() is not { } go) return false;
        _host.Log($"> go {args}   ({go.Display})");
        return await _host.RunProcessAsync(go.GoExe, args, ctx.ProjectDirectory, Env(go), line =>
        {
            if (GoSyntax.ParseProblem(line, ctx) is { } p) ctx.ReportProblem(p);
        }) == 0;
    }

    // bin\ gets one exe per main package
    private Task<bool> BuildAsync(ProjectContext ctx) => GoAsync(ctx, $"build {(ctx.Rebuild ? "-a " : "")}-o bin/ ./...");

    private async Task<bool> CleanAsync(ProjectContext ctx)
    {
        var ok = await GoAsync(ctx, "clean");
        var bin = Path.Combine(ctx.ProjectDirectory, "bin");
        if (Directory.Exists(bin)) { Directory.Delete(bin, true); _host.Log("Deleted " + bin); }
        return ok;
    }

    private void Run(ProjectContext ctx)
    {
        if (FindExe(ctx) is not { } exe) { _host.ShowMessage("Nothing to run: no main package was built into bin\\.", Name); return; }
        Process.Start(new ProcessStartInfo("cmd.exe", $"/k \"\"{exe}\"\"") { UseShellExecute = false, WorkingDirectory = ctx.ProjectDirectory });
    }

    // bin\<last part of module path>.exe, else newest exe in bin
    private static string? FindExe(ProjectContext ctx)
    {
        var bin = Path.Combine(ctx.ProjectDirectory, "bin");
        if (!Directory.Exists(bin)) return null;
        var mod = Path.Combine(ctx.ProjectDirectory, "go.mod");
        if (File.Exists(mod) && Regex.Match(File.ReadAllText(mod), @"^module\s+(\S+)", RegexOptions.Multiline) is { Success: true } m
            && Path.Combine(bin, m.Groups[1].Value.Split('/')[^1] + ".exe") is var exe && File.Exists(exe)) return exe;
        return new DirectoryInfo(bin).GetFiles("*.exe").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    // new project template
    private IReadOnlyList<string> CreateConsole(string dir, string name)
    {
        var module = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9._\-]", "-");
        var version = Sdk()?.LanguageVersion ?? "1.22";
        File.WriteAllText(Path.Combine(dir, "go.mod"), $"module {module}\n\ngo {version}\n");
        File.WriteAllText(Path.Combine(dir, "main.go"), "package main\n\nimport \"fmt\"\n\nfunc main() {\n\tfmt.Println(\"Hello from OpenBench!\")\n}\n");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "bin/\n");
        return new[] { "main.go", "go.mod" };
    }

    // commands
    private async Task FormatAsync()
    {
        try
        {
            if (_host.GetActiveDocumentText() is not { } text || !(_host.ActiveDocumentPath ?? "").EndsWith(".go", StringComparison.OrdinalIgnoreCase)) { _host.ShowMessage("Open a .go file first.", Name); return; }
            if (Sdk() is not { } go) return;
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(Path.Combine(go.Root, "bin", "gofmt.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var errors = p.StandardError.ReadToEndAsync();
            await p.StandardInput.WriteAsync(text);
            p.StandardInput.Close();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) { _host.Log("gofmt: " + (await errors).Trim()); _host.ShowMessage("gofmt found syntax errors, see the Console.", Name); return; }
            if (await output is var formatted && formatted != text) _host.SetActiveDocumentText(formatted);
        }
        catch (Exception ex) { _host.ShowMessage("gofmt failed: " + ex.Message, Name); }
    }

    private async Task TidyAsync()
    {
        if (_host.ProjectFilePath is not { } project) { _host.ShowMessage("Open a Go project first.", Name); return; }
        try
        {
            await GoAsync(new ProjectContext(project, "", _host.ProjectFiles, false, _ => { }), "mod tidy");
        }
        catch (Exception ex) { _host.Log("go mod tidy failed: " + ex.Message); }
    }
}
