using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmStruct;

public static class Formatter
{
    // ── Text output ───────────────────────────────────────────────────────────

    public static string FormatText(AnalysisResult result)
    {
        var sb = new StringBuilder();

        sb.AppendLine("# Project Summary");
        sb.AppendLine();
        sb.AppendLine($"Projects: {result.Projects.Count}");
        sb.AppendLine($"Types:    {result.Types.Count}");
        sb.AppendLine($"Edges:    {result.Edges.Count}");
        sb.AppendLine();

        if (result.Projects.Count > 0)
        {
            sb.AppendLine("## Projects");
            foreach (var p in result.Projects)
                sb.AppendLine($"  - {p}");
            sb.AppendLine();
        }

        foreach (var t in result.Types)
            AppendType(sb, t);

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendType(StringBuilder sb, TypeInfo t)
    {
        sb.AppendLine($"## {t.Id}");
        sb.AppendLine();
        sb.AppendLine($"Kind:          {t.Kind}");
        sb.AppendLine($"Accessibility: {t.Accessibility}");

        if (t.Modifiers.Count > 0)
            sb.AppendLine($"Modifiers:     {string.Join(", ", t.Modifiers)}");

        if (t.TypeParameters.Count > 0)
            sb.AppendLine($"Type params:   {string.Join(", ", t.TypeParameters)}");

        if (t.BaseType is not null)
            sb.AppendLine($"Base:          {t.BaseType}");

        if (t.Interfaces.Count > 0)
            sb.AppendLine($"Implements:    {string.Join(", ", t.Interfaces)}");

        if (t.Attributes.Count > 0)
            sb.AppendLine($"Attributes:    [{string.Join(", ", t.Attributes)}]");

        // Enum-specific
        if (t.Kind is "enum")
        {
            sb.AppendLine($"Underlying:    {t.EnumUnderlyingType}");
            sb.AppendLine();
            sb.AppendLine("Members:");
            foreach (var m in t.EnumMembers)
                sb.AppendLine($"  {m.Name}");
            sb.AppendLine();
            return;
        }

        // Dependencies
        if (t.Dependencies.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Dependencies:");
            foreach (var d in t.Dependencies)
                sb.AppendLine($"  - {d.TypeId} ({d.Reason})");
        }

        // Constructors
        if (t.Constructors.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Constructors:");
            foreach (var c in t.Constructors)
            {
                var attrs = c.Attributes.Count > 0 ? $"[{string.Join(", ", c.Attributes)}] " : "";
                sb.AppendLine($"  {attrs}{c.Accessibility} {t.Name}({FormatParams(c.Parameters)})");
                if (c.Body is not null)
                {
                    sb.AppendLine("  {");
                    foreach (var line in c.Body.Split('\n'))
                        sb.AppendLine("  " + line);
                    sb.AppendLine("  }");
                }
            }
        }

        // Methods
        var publicMethods    = t.Methods.Where(m => m.Accessibility is "public").ToList();
        var nonPublicMethods = t.Methods.Where(m => m.Accessibility is not "public").ToList();

        AppendMethods(sb, publicMethods,    "Public Methods");
        AppendMethods(sb, nonPublicMethods, "Other Methods");

        // Properties
        if (t.Properties.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Properties:");
            foreach (var p in t.Properties)
            {
                var accessors = AccessorStr(p);
                var attrs = p.Attributes.Count > 0 ? $"[{string.Join(", ", p.Attributes)}] " : "";
                sb.AppendLine($"  {attrs}{p.Accessibility} {p.Type} {p.Name} {accessors}");
            }
        }

        // Fields
        if (t.Fields.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Fields:");
            foreach (var f in t.Fields)
            {
                var mods = new List<string> { f.Accessibility };
                if (f.IsStatic)   mods.Add("static");
                if (f.IsReadonly) mods.Add("readonly");
                sb.AppendLine($"  {string.Join(" ", mods)} {f.Type} {f.Name};");
            }
        }

        sb.AppendLine();
    }

    private static void AppendMethods(StringBuilder sb, List<MethodInfo> methods, string header)
    {
        if (methods.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine($"{header}:");
        foreach (var m in methods)
        {
            var attrs = m.Attributes.Count > 0 ? $"[{string.Join(", ", m.Attributes)}] " : "";
            var mods  = m.Modifiers.Count > 0  ? string.Join(" ", m.Modifiers) + " " : "";
            var tps   = m.TypeParameters.Count > 0 ? $"<{string.Join(", ", m.TypeParameters)}>" : "";
            sb.AppendLine($"  {attrs}{m.Accessibility} {mods}{m.ReturnType} {m.Name}{tps}({FormatParams(m.Parameters)})");
            if (m.Body is not null)
            {
                sb.AppendLine("  {");
                foreach (var line in m.Body.Split('\n'))
                    sb.AppendLine("  " + line);
                sb.AppendLine("  }");
            }
        }
    }

    private static string FormatParams(List<ParameterInfo> ps) =>
        string.Join(", ", ps.Select(p => $"{p.Type} {p.Name}"));

    private static string AccessorStr(PropertyInfo p)
    {
        var parts = new List<string>();
        if (p.HasGetter) parts.Add("get;");
        if (p.IsInitOnly) parts.Add("init;");
        else if (p.HasSetter) parts.Add("set;");
        return parts.Count > 0 ? "{ " + string.Join(" ", parts) + " }" : "{ }";
    }

    // ── JSON output ───────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented              = true,
        DefaultIgnoreCondition     = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy       = JsonNamingPolicy.CamelCase
    };

    public static string FormatJson(AnalysisResult result)
    {
        var output = new
        {
            projects = result.Projects,
            types    = result.Types.Select(MapType).ToList(),
            edges    = result.Edges.Select(e => new { e.From, e.To, e.Type }).ToList()
        };
        return JsonSerializer.Serialize(output, JsonOpts);
    }

    private static object MapType(TypeInfo t) => new
    {
        id             = t.Id,
        name           = t.Name,
        @namespace     = t.Namespace,
        kind           = t.Kind,
        accessibility  = t.Accessibility,
        modifiers      = t.Modifiers.Count > 0 ? t.Modifiers : null,
        typeParameters = t.TypeParameters.Count > 0 ? t.TypeParameters : null,
        baseType       = t.BaseType,
        interfaces     = t.Interfaces.Count > 0 ? t.Interfaces : null,
        attributes     = t.Attributes.Count > 0 ? t.Attributes : null,
        enumUnderlyingType = t.EnumUnderlyingType,
        enumMembers    = t.EnumMembers.Count > 0 ? t.EnumMembers.Select(m => m.Name).ToList() : null,
        constructors   = t.Constructors.Count > 0 ? t.Constructors.Select(MapCtor).ToList()   : null,
        methods        = t.Methods.Count > 0      ? t.Methods.Select(MapMethod).ToList()       : null,
        properties     = t.Properties.Count > 0   ? t.Properties.Select(MapProp).ToList()      : null,
        fields         = t.Fields.Count > 0        ? t.Fields.Select(MapField).ToList()         : null,
        dependencies   = t.Dependencies.Count > 0  ? t.Dependencies.Select(d => new { d.TypeId, d.Reason }).ToList() : null
    };

    private static object MapCtor(ConstructorInfo c) => new
    {
        accessibility = c.Accessibility,
        parameters    = c.Parameters.Count > 0 ? c.Parameters.Select(p => new { p.Type, p.Name }).ToList() : null,
        attributes    = c.Attributes.Count > 0 ? c.Attributes : null,
        body          = c.Body
    };

    private static object MapMethod(MethodInfo m) => new
    {
        accessibility  = m.Accessibility,
        modifiers      = m.Modifiers.Count > 0 ? m.Modifiers : null,
        returnType     = m.ReturnType,
        name           = m.Name,
        typeParameters = m.TypeParameters.Count > 0 ? m.TypeParameters : null,
        parameters     = m.Parameters.Count > 0 ? m.Parameters.Select(p => new { p.Type, p.Name }).ToList() : null,
        attributes     = m.Attributes.Count > 0 ? m.Attributes : null,
        body           = m.Body
    };

    private static object MapProp(PropertyInfo p) => new
    {
        accessibility = p.Accessibility,
        type          = p.Type,
        name          = p.Name,
        hasGetter     = p.HasGetter,
        hasSetter     = p.HasSetter,
        isInitOnly    = p.IsInitOnly ? (bool?)true : null,
        attributes    = p.Attributes.Count > 0 ? p.Attributes : null
    };

    private static object MapField(FieldInfo f) => new
    {
        accessibility = f.Accessibility,
        type          = f.Type,
        name          = f.Name,
        isReadonly    = f.IsReadonly ? (bool?)true : null,
        isStatic      = f.IsStatic  ? (bool?)true : null
    };

    // ── Graph JSON ────────────────────────────────────────────────────────────

    public static string FormatGraph(List<TypeInfo> types, List<DependencyEdge> edges)
    {
        var nodes = types
            .Select(t => new { id = t.Id, kind = t.Kind })
            .OrderBy(n => n.id, StringComparer.Ordinal)
            .ToList();

        var edgeList = edges
            .Select(e => new { from = e.From, to = e.To, type = e.Type })
            .OrderBy(e => e.from, StringComparer.Ordinal)
            .ThenBy(e => e.to,    StringComparer.Ordinal)
            .ThenBy(e => e.type,  StringComparer.Ordinal)
            .ToList();

        return JsonSerializer.Serialize(new { nodes, edges = edgeList }, JsonOpts);
    }
}
