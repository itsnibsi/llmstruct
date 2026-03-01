namespace LlmStruct;

// ─── CLI Options ──────────────────────────────────────────────────────────────

public sealed record CliOptions
{
    public string Path    { get; init; } = "";
    public string? Output { get; init; }
    public string Format  { get; init; } = "text";

    public bool IncludePrivate      { get; init; }
    public bool IncludeInternal     { get; init; }
    public bool IncludeMethodBodies { get; init; }

    public string? Focus      { get; init; }
    public int     Depth      { get; init; } = 1;
    public string? ExportGraph { get; init; }

    public static CliOptions Parse(string[] args)
    {
        if (args.Length == 0 || args.Any(a => a is "--help" or "-h"))
        {
            PrintHelp();
            Environment.Exit(0);
        }

        var opts = new CliOptions();
        string? path = null;

        for (int i = 0; i < args.Length; i++)
        {
            opts = args[i] switch
            {
                "--output"               => opts with { Output = NextArg(args, ref i) },
                "--format"               => opts with { Format = NextArg(args, ref i) },
                "--include-private"      => opts with { IncludePrivate = true },
                "--include-internal"     => opts with { IncludeInternal = true },
                "--include-method-bodies"=> opts with { IncludeMethodBodies = true },
                "--focus"                => opts with { Focus = NextArg(args, ref i) },
                "--depth"                => opts with { Depth = int.Parse(NextArg(args, ref i)) },
                "--export-graph"         => opts with { ExportGraph = NextArg(args, ref i) },
                var a when a.StartsWith("--") => throw new ArgumentException($"Unknown option: {a}"),
                var a => (path = a, opts).Item2
            };
        }

        if (path is null)
            throw new ArgumentException("Missing required <path> argument.");

        if (opts.Format is not "text" and not "json")
            throw new ArgumentException($"Invalid format '{opts.Format}'. Must be 'text' or 'json'.");

        return opts with { Path = path };
    }

    private static string NextArg(string[] args, ref int i)
    {
        if (++i >= args.Length) throw new ArgumentException($"Option '{args[i - 1]}' requires a value.");
        return args[i];
    }

    public static void PrintHelp() => Console.WriteLine("""
        llmstruct – deterministic C# structural analyzer for LLM context

        Usage: llmstruct [options] <path>

          <path>   Path to a .sln file, .csproj file, or directory.
                   In a directory: one .sln is preferred; falls back to one .csproj.

        Output:
          --output <file>          Write output to file (default: stdout)
          --format text|json       Output format (default: text)

        Structural control:
          --include-private        Include private members
          --include-internal       Include internal members
          --include-method-bodies  Append method bodies (max 200 lines each)

        Focus mode:
          --focus <TypeName>       Limit output to type + its dependency neighbourhood
          --depth <int>            Traversal depth for --focus (default: 1)

        Graph export:
          --export-graph <file>    Write dependency graph JSON to file

        Other:
          --help | -h              Show this message
        """);
}

// ─── Structural models ────────────────────────────────────────────────────────

public sealed record ParameterInfo(string Type, string Name);

public sealed record ConstructorInfo(
    string            Accessibility,
    List<ParameterInfo> Parameters,
    List<string>      Attributes,
    string?           Body);

public sealed record MethodInfo(
    string            Accessibility,
    List<string>      Modifiers,
    string            ReturnType,
    string            Name,
    List<string>      TypeParameters,
    List<ParameterInfo> Parameters,
    List<string>      Attributes,
    string?           Body);

public sealed record PropertyInfo(
    string       Accessibility,
    string       Type,
    string       Name,
    bool         HasGetter,
    bool         HasSetter,
    bool         IsInitOnly,
    List<string> Attributes);

public sealed record FieldInfo(
    string Accessibility,
    string Type,
    string Name,
    bool   IsReadonly,
    bool   IsStatic);

public sealed record EnumMemberInfo(string Name);

/// <summary>A type that this type depends on, plus the reason for the dependency.</summary>
public sealed record DependencyRef(string TypeId, string Reason);

public sealed record TypeInfo(
    string               Id,
    string               Name,
    string               Namespace,
    string               Kind,
    string               Accessibility,
    List<string>         Modifiers,
    string?              BaseType,
    List<string>         Interfaces,
    List<string>         TypeParameters,
    List<string>         Attributes,
    List<ConstructorInfo>  Constructors,
    List<MethodInfo>     Methods,
    List<PropertyInfo>   Properties,
    List<FieldInfo>      Fields,
    List<EnumMemberInfo> EnumMembers,
    string?              EnumUnderlyingType,
    List<DependencyRef>  Dependencies);

// ─── Graph models ─────────────────────────────────────────────────────────────

public sealed record DependencyEdge(string From, string To, string Type)
    : IComparable<DependencyEdge>
{
    public int CompareTo(DependencyEdge? other)
    {
        if (other is null) return 1;
        var c = string.Compare(From, other.From, StringComparison.Ordinal);
        if (c != 0) return c;
        c = string.Compare(To, other.To, StringComparison.Ordinal);
        if (c != 0) return c;
        return string.Compare(Type, other.Type, StringComparison.Ordinal);
    }
}

public sealed record GraphNode(string Id, string Kind);

// ─── Analysis result ─────────────────────────────────────────────────────────

public sealed record AnalysisResult(
    List<string>         Projects,
    List<TypeInfo>       Types,
    List<DependencyEdge> Edges);
