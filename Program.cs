// IMPORTANT: MSBuildLocator.RegisterDefaults() MUST be called before any
// Microsoft.CodeAnalysis.MSBuild types are loaded by the JIT.
// Keep this file free of Roslyn workspace type references so the runtime
// call at the top happens before any workspace assembly is loaded.

using Microsoft.Build.Locator;
using LlmStruct;

// Register MSBuild FIRST — before any method referencing workspace types is called.
try
{
    MSBuildLocator.RegisterDefaults();
}
catch (InvalidOperationException)
{
    // Already registered (e.g. in tests). Ignore.
}

await RunAsync(args);
return;

// ── Deferred entry-point (Roslyn types only referenced inside this method) ───

static async Task RunAsync(string[] args)
{
    CliOptions opts;
    try
    {
        opts = CliOptions.Parse(args);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine($"[ERROR] {ex.Message}");
        Console.Error.WriteLine("Run with --help for usage.");
        Environment.Exit(1);
        return;
    }

    string resolvedPath;
    try
    {
        resolvedPath = Analyzer.ResolvePath(opts.Path);
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"[ERROR] {ex.Message}");
        Environment.Exit(1);
        return;
    }

    Console.Error.WriteLine($"[INFO] Analyzing: {resolvedPath}");

    AnalysisResult result;
    try
    {
        var analyzer = new Analyzer(opts);
        result = await analyzer.AnalyzeAsync(resolvedPath);
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"[ERROR] {ex.Message}");
        Environment.Exit(2);
        return;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[FATAL] {ex}");
        Environment.Exit(3);
        return;
    }

    // ── Produce main output ───────────────────────────────────────────────────
    string output = opts.Format switch
    {
        "json" => Formatter.FormatJson(result),
        _      => Formatter.FormatText(result)
    };

    if (opts.Output is not null)
    {
        var dir = Path.GetDirectoryName(opts.Output);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(opts.Output, output);
        Console.Error.WriteLine($"[INFO] Output written to: {opts.Output}");
    }
    else
    {
        Console.Write(output);
    }

    // ── Export graph ──────────────────────────────────────────────────────────
    if (opts.ExportGraph is not null)
    {
        var graphJson = Formatter.FormatGraph(result.Types, result.Edges);
        var dir = Path.GetDirectoryName(opts.ExportGraph);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(opts.ExportGraph, graphJson);
        Console.Error.WriteLine($"[INFO] Graph written to: {opts.ExportGraph}");
    }

    Console.Error.WriteLine($"[INFO] Done. {result.Types.Count} types, {result.Edges.Count} edges.");
}
