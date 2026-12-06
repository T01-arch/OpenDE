namespace GoSupport;

// colouring, outline, error parsing
public static class GoSyntax
{
    private static readonly string[] Keywords =
    {
        "break", "case", "chan", "const", "continue", "default", "defer", "else", "fallthrough", "for", "func", "go", "goto", "if",
        "import", "interface", "map", "package", "range", "return", "select", "struct", "switch", "type", "var",
        "true", "false", "nil", "iota", "any", "comparable", "bool", "byte", "complex64", "complex128", "error", "float32", "float64",
        "int", "int8", "int16", "int32", "int64", "rune", "string", "uint", "uint8", "uint16", "uint32", "uint64", "uintptr",
        "append", "cap", "clear", "close", "complex", "copy", "delete", "imag", "len", "make", "max", "min", "new", "panic",
        "print", "println", "real", "recover",
    };

    public static readonly LanguageDefinition Language = new("Go", ".go")
    {
        Keywords = Keywords,
        StringPattern = @"`[^`]*`|""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])+'",
        Outline = Outline,
    };

    // outline
    private const string TypeParams = @"(?:\[[^\]]*\])?";
    private static readonly Regex MethodRx = new(@"^func\s*\(\s*(?:\w+\s+)?\*?\s*(?<recv>\w+)" + TypeParams + @"\s*\)\s*(?<name>\w+)\s*" + TypeParams + @"\s*\((?<args>[^)]*)", RegexOptions.Compiled);
    private static readonly Regex FuncRx = new(@"^func\s+(?<name>\w+)\s*" + TypeParams + @"\s*\((?<args>[^)]*)", RegexOptions.Compiled);
    private static readonly Regex TypeRx = new(@"^(?:type\s+|\s+)(?<name>\w+)" + TypeParams + @"\s+=?\s*(?<kind>struct|interface|\S+)", RegexOptions.Compiled);

    private static IEnumerable<OutlineEntry> Outline(string text)
    {
        var lines = text.Split('\n');
        var inTypeGroup = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (inTypeGroup)
            {
                if (line.StartsWith(')')) inTypeGroup = false;
                else if (TypeRx.Match(line) is { Success: true } g && !line.TrimStart().StartsWith("//")) yield return TypeEntry(g, i);
                continue;
            }

            if (Regex.IsMatch(line, @"^type\s*\(")) inTypeGroup = true;
            else if (line.StartsWith("type ") && TypeRx.Match(line) is { Success: true } t) yield return TypeEntry(t, i);
            else if (MethodRx.Match(line) is { Success: true } m) yield return new("method", $"{m.Groups["name"].Value}({Args(m)})", i + 1, false, m.Groups["recv"].Value);
            else if (FuncRx.Match(line) is { Success: true } f) yield return new("func", $"{f.Groups["name"].Value}({Args(f)})", i + 1);
        }
    }

    private static OutlineEntry TypeEntry(Match m, int i) =>
        new(m.Groups["kind"].Value is "struct" or "interface" ? m.Groups["kind"].Value : "type", m.Groups["name"].Value, i + 1, true);

    private static string Args(Match m) => Regex.Replace(m.Groups["args"].Value.Trim(), @"\s+", " ");

    // "./main.go:7:2: undefined: x", "    main_test.go:12: got 1"
    private static readonly Regex ProblemRx = new(@"^(?<indent>\s*)(?<file>(?:[A-Za-z]:)?[^:\s][^:]*?\.go):(?<line>\d+)(?::(?<col>\d+))?:\s*(?<msg>.+)$", RegexOptions.Compiled);

    public static Problem? ParseProblem(string line, ProjectContext ctx)
    {
        var m = ProblemRx.Match(line);
        if (!m.Success) return null;
        var file = m.Groups["file"].Value;
        var full = Path.GetFullPath(Path.Combine(ctx.ProjectDirectory, file));
        if (!File.Exists(full)) full = ctx.Files.FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) ?? full;
        var code = m.Groups["indent"].Length > 0 ? "test" : "go";
        return new Problem(true, code, m.Groups["msg"].Value.Trim(), full, int.Parse(m.Groups["line"].Value), m.Groups["col"].Success ? int.Parse(m.Groups["col"].Value) : 1);
    }

    // package name for a new file
    public static string PackageFor(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        foreach (var f in Directory.EnumerateFiles(dir, "*.go"))
            if (Regex.Match(File.ReadAllText(f), @"^package\s+(\w+)", RegexOptions.Multiline) is { Success: true } m)
                return m.Groups[1].Value.EndsWith("_test") ? m.Groups[1].Value[..^5] : m.Groups[1].Value;
        if (File.Exists(Path.Combine(dir, "go.mod"))) return "main";
        var name = Regex.Replace(Path.GetFileName(dir).ToLowerInvariant(), @"[^a-z0-9_]", "");
        return name.Length == 0 || char.IsDigit(name[0]) ? "pkg" + name : name;
    }
}
