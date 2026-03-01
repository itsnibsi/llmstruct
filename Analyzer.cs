using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;

namespace LlmStruct;

public sealed class Analyzer(CliOptions opts)
{
    // ── Display format: Namespace.Type<T> (no global:: prefix) ───────────────
    private static readonly SymbolDisplayFormat FullNameFmt = new(
        typeQualificationStyle:
            SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions:
            SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat ShortTypeFmt = new(
        typeQualificationStyle:
            SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions:
            SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
            SymbolDisplayMiscellaneousOptions.UseErrorTypeSymbolName);

    // ── Path resolution ───────────────────────────────────────────────────────

    public static string ResolvePath(string input)
    {
        if (File.Exists(input))
        {
            var ext = System.IO.Path.GetExtension(input).ToLowerInvariant();
            return ext is ".sln" or ".csproj"
                ? input
                : throw new InvalidOperationException(
                    $"Unsupported file extension '{ext}'. Provide a .sln or .csproj.");
        }

        if (Directory.Exists(input))
        {
            var slns = Directory.GetFiles(input, "*.sln", SearchOption.TopDirectoryOnly);
            if (slns.Length == 1) return slns[0];
            if (slns.Length > 1)
                throw new InvalidOperationException(
                    "Multiple .sln files found. Specify the path explicitly:\n" +
                    string.Join("\n", slns.Select(s => "  " + s)));

            var projs = Directory.GetFiles(input, "*.csproj", SearchOption.TopDirectoryOnly);
            if (projs.Length == 1) return projs[0];
            if (projs.Length > 1)
                throw new InvalidOperationException(
                    "Multiple .csproj files found. Specify one explicitly:\n" +
                    string.Join("\n", projs.Select(p => "  " + p)));

            throw new InvalidOperationException(
                $"No .sln or .csproj found in directory: {input}");
        }

        throw new InvalidOperationException($"Path not found: {input}");
    }

    // ── Main analysis entry-point ─────────────────────────────────────────────

    public async Task<AnalysisResult> AnalyzeAsync(string resolvedPath)
    {
        using var workspace = MSBuildWorkspace.Create(new Dictionary<string, string>
        {
            // Allows loading projects that target frameworks not installed locally
            ["SkipUnsupportedProjects"] = "true"
        });

        workspace.RegisterWorkspaceFailedHandler(e =>
        {
            var level = e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure ? "ERROR" : "WARN";
            Console.Error.WriteLine($"[{level}] {e.Diagnostic.Message}");
        });

        Solution solution;
        var projectNames = new List<string>();

        if (resolvedPath.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
        {
            solution = await workspace.OpenSolutionAsync(resolvedPath);
            projectNames.AddRange(
                solution.Projects.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        }
        else
        {
            var project = await workspace.OpenProjectAsync(resolvedPath);
            solution   = project.Solution;
            projectNames.Add(project.Name);
        }

        var typeInfoMap = new SortedDictionary<string, TypeInfo>(StringComparer.Ordinal);
        var edgeSet     = new SortedSet<DependencyEdge>();

        foreach (var project in solution.Projects.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var compilation = await project.GetCompilationAsync();
            if (compilation is null) continue;

            // ── Phase 1: collect structural info from symbols ─────────────────
            var typeSymbols = new List<INamedTypeSymbol>();
            CollectTypes(compilation.GlobalNamespace, typeSymbols);

            foreach (var sym in typeSymbols)
            {
                var id = GetFullName(sym);
                if (typeInfoMap.ContainsKey(id)) continue;   // already seen (multi-project refs)

                var info = ExtractTypeInfo(sym, compilation);
                if (info is not null)
                    typeInfoMap[id] = info;
            }

            // ── Phase 2: extract structural edges from symbols ────────────────
            foreach (var sym in typeSymbols)
            {
                foreach (var edge in ExtractStructuralEdges(sym))
                    edgeSet.Add(edge);
            }

            // ── Phase 3: extract invocation edges from syntax ─────────────────
            foreach (var document in project.Documents)
            {
                var model = await document.GetSemanticModelAsync();
                if (model is null) continue;

                var root = await document.GetSyntaxRootAsync();
                if (root is null) continue;

                ExtractInvocationEdges(root, model, edgeSet);
            }
        }

        var types = typeInfoMap.Values.ToList();
        var edges = edgeSet.ToList();

        // ── Focus filter ──────────────────────────────────────────────────────
        if (opts.Focus is not null)
            (types, edges) = ApplyFocus(opts.Focus, types, edges);

        return new AnalysisResult(projectNames, types, edges);
    }

    // ── Type collection via namespace visitor ─────────────────────────────────

    private static void CollectTypes(INamespaceOrTypeSymbol symbol, List<INamedTypeSymbol> result)
    {
        if (symbol is INamedTypeSymbol named
            && named.TypeKind is not TypeKind.Error
            && named.DeclaringSyntaxReferences.Length > 0)   // source-only: skip metadata/NuGet types
        {
            result.Add(named);
        }

        foreach (var member in symbol.GetMembers())
        {
            if (member is INamespaceOrTypeSymbol child)
                CollectTypes(child, result);
        }
    }

    // ── Type extraction ───────────────────────────────────────────────────────

    private TypeInfo? ExtractTypeInfo(INamedTypeSymbol sym, Compilation compilation)
    {
        if (!IsAccessibilityIncluded(sym.DeclaredAccessibility)) return null;
        if (sym.TypeKind is TypeKind.Error or TypeKind.Unknown) return null;

        var kind = sym.TypeKind switch
        {
            TypeKind.Interface => "interface",
            TypeKind.Struct    => sym.IsRecord ? "record struct" : "struct",
            TypeKind.Enum      => "enum",
            TypeKind.Class     => sym.IsRecord ? "record" : "class",
            _                  => "class"
        };

        var modifiers = new List<string>();
        if (sym.IsAbstract && sym.TypeKind is TypeKind.Class) modifiers.Add("abstract");
        if (sym.IsSealed   && sym.TypeKind is TypeKind.Class && !sym.IsRecord) modifiers.Add("sealed");
        if (sym.IsStatic)  modifiers.Add("static");

        var baseType = sym.BaseType is { SpecialType: not SpecialType.System_Object } b
            ? GetFullName(b)
            : null;

        var interfaces = sym.Interfaces
            .Select(i => GetFullName(i))
            .OrderBy(i => i, StringComparer.Ordinal)
            .ToList();

        var typeParams = sym.TypeParameters.Select(tp => tp.Name).ToList();

        var attributes = sym.GetAttributes()
            .Select(a => a.AttributeClass?.Name ?? "")
            .Where(n => n.Length > 0)
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        // ── Enum members ──────────────────────────────────────────────────────
        List<EnumMemberInfo> enumMembers   = [];
        string?              enumUnderType = null;

        if (sym.TypeKind is TypeKind.Enum)
        {
            enumUnderType = sym.EnumUnderlyingType?.ToDisplayString(ShortTypeFmt) ?? "int";
            enumMembers   = [.. sym.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(f => f.IsConst)
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => new EnumMemberInfo(f.Name))];
        }

        // ── Regular members ───────────────────────────────────────────────────
        List<ConstructorInfo>  ctors  = [];
        List<MethodInfo>       methods = [];
        List<PropertyInfo>     props  = [];
        List<FieldInfo>        fields = [];

        if (sym.TypeKind is not TypeKind.Enum)
        {
            ctors = [.. sym.Constructors
                .Where(c => !c.IsImplicitlyDeclared && IsAccessibilityIncluded(c.DeclaredAccessibility))
                .OrderBy(c => c.Parameters.Length)
                .ThenBy(c => string.Join(",", c.Parameters.Select(p => p.Type.ToDisplayString(ShortTypeFmt))))
                .Select(c => ExtractConstructor(c))];

            methods = [.. sym.GetMembers()
                .OfType<IMethodSymbol>()
                .Where(m => m.MethodKind is MethodKind.Ordinary
                         && IsAccessibilityIncluded(m.DeclaredAccessibility))
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .ThenBy(m => m.Parameters.Length)
                .Select(m => ExtractMethod(m))];

            props = [.. sym.GetMembers()
                .OfType<IPropertySymbol>()
                .Where(p => !p.IsImplicitlyDeclared
                         && IsAccessibilityIncluded(p.DeclaredAccessibility))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => ExtractProperty(p))];

            fields = [.. sym.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(f => !f.IsImplicitlyDeclared
                         && !f.IsConst
                         && IsAccessibilityIncluded(f.DeclaredAccessibility))
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => ExtractField(f))];
        }

        var deps = CollectDependencyRefs(sym);

        return new TypeInfo(
            Id:                 GetFullName(sym),
            Name:               sym.Name,
            Namespace:          sym.ContainingNamespace?.ToDisplayString() ?? "",
            Kind:               kind,
            Accessibility:      AccessStr(sym.DeclaredAccessibility),
            Modifiers:          modifiers,
            BaseType:           baseType,
            Interfaces:         interfaces,
            TypeParameters:     typeParams,
            Attributes:         attributes,
            Constructors:       ctors,
            Methods:            methods,
            Properties:         props,
            Fields:             fields,
            EnumMembers:        enumMembers,
            EnumUnderlyingType: enumUnderType,
            Dependencies:       deps);
    }

    // ── Member extraction helpers ─────────────────────────────────────────────

    private ConstructorInfo ExtractConstructor(IMethodSymbol ctor) =>
        new(
            Accessibility: AccessStr(ctor.DeclaredAccessibility),
            Parameters:    [.. ctor.Parameters.Select(ExtractParam)],
            Attributes:    ExtractAttrs(ctor),
            Body:          opts.IncludeMethodBodies ? GetBody(ctor) : null);

    private MethodInfo ExtractMethod(IMethodSymbol m)
    {
        var modifiers = new List<string>();
        if (m.IsStatic)   modifiers.Add("static");
        if (m.IsAsync)    modifiers.Add("async");
        if (m.IsVirtual)  modifiers.Add("virtual");
        if (m.IsOverride) modifiers.Add("override");
        if (m.IsAbstract) modifiers.Add("abstract");
        if (m.IsSealed)   modifiers.Add("sealed");

        return new(
            Accessibility:  AccessStr(m.DeclaredAccessibility),
            Modifiers:      modifiers,
            ReturnType:     m.ReturnType.ToDisplayString(ShortTypeFmt),
            Name:           m.Name,
            TypeParameters: [.. m.TypeParameters.Select(tp => tp.Name)],
            Parameters:     [.. m.Parameters.Select(ExtractParam)],
            Attributes:     ExtractAttrs(m),
            Body:           opts.IncludeMethodBodies ? GetBody(m) : null);
    }

    private static PropertyInfo ExtractProperty(IPropertySymbol p)
    {
        var hasSetter  = p.SetMethod is not null;
        var isInitOnly = p.SetMethod?.IsInitOnly ?? false;

        return new(
            Accessibility: AccessStr(p.DeclaredAccessibility),
            Type:          p.Type.ToDisplayString(ShortTypeFmt),
            Name:          p.Name,
            HasGetter:     p.GetMethod is not null,
            HasSetter:     hasSetter && !isInitOnly,
            IsInitOnly:    isInitOnly,
            Attributes:    ExtractAttrs(p));
    }

    private static FieldInfo ExtractField(IFieldSymbol f) =>
        new(AccessStr(f.DeclaredAccessibility),
            f.Type.ToDisplayString(ShortTypeFmt),
            f.Name,
            f.IsReadOnly,
            f.IsStatic);

    private static ParameterInfo ExtractParam(IParameterSymbol p) =>
        new(p.Type.ToDisplayString(ShortTypeFmt), p.Name);

    private static List<string> ExtractAttrs(ISymbol sym) =>
        [.. sym.GetAttributes()
            .Select(a => a.AttributeClass?.Name ?? "")
            .Where(n => n.Length > 0)
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)];

    // ── Method body extraction ────────────────────────────────────────────────

    private static string? GetBody(IMethodSymbol method)
    {
        var syntaxRef = method.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef is null) return null;

        var syntax = syntaxRef.GetSyntax();

        string? bodyText = syntax switch
        {
            MethodDeclarationSyntax mds when mds.Body is not null =>
                mds.Body.ToFullString(),
            MethodDeclarationSyntax mds when mds.ExpressionBody is not null =>
                "=> " + mds.ExpressionBody.Expression.ToFullString(),
            ConstructorDeclarationSyntax cds when cds.Body is not null =>
                cds.Body.ToFullString(),
            ConstructorDeclarationSyntax cds when cds.ExpressionBody is not null =>
                "=> " + cds.ExpressionBody.Expression.ToFullString(),
            _ => null
        };

        if (bodyText is null) return null;

        var lines = bodyText.Split('\n');
        if (lines.Length <= 200) return bodyText;

        return string.Join('\n', lines.Take(200)) + "\n    // ... truncated";
    }

    // ── Dependency references (for the Dependencies section) ──────────────────

    private List<DependencyRef> CollectDependencyRefs(INamedTypeSymbol sym)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);

        void Add(ITypeSymbol? type, string reason)
        {
            if (type is null) return;
            var id = type.ToDisplayString(ShortTypeFmt);
            if (!seen.ContainsKey(id)) seen[id] = reason;
        }

        // Constructors
        foreach (var ctor in sym.Constructors.Where(c => !c.IsImplicitlyDeclared))
            foreach (var p in ctor.Parameters) Add(p.Type, "constructor");

        // Fields
        foreach (var f in sym.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared))
            Add(f.Type, "field");

        // Properties
        foreach (var p in sym.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsImplicitlyDeclared))
            Add(p.Type, "property");

        // Methods
        foreach (var m in sym.GetMembers().OfType<IMethodSymbol>()
                            .Where(m => m.MethodKind is MethodKind.Ordinary))
        {
            Add(m.ReturnType, "return type");
            foreach (var p in m.Parameters) Add(p.Type, "method parameter");
        }

        return [.. seen
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new DependencyRef(kv.Key, kv.Value))];
    }

    // ── Structural edges from symbols ─────────────────────────────────────────

    private static IEnumerable<DependencyEdge> ExtractStructuralEdges(INamedTypeSymbol sym)
    {
        var from = GetFullName(sym);

        // Inheritance
        if (sym.BaseType is { SpecialType: not SpecialType.System_Object } baseType)
            yield return new(from, GetFullName(baseType), "inherits");

        // Interfaces
        foreach (var iface in sym.Interfaces)
            yield return new(from, GetFullName(iface), "implements");

        // Constructors → uses
        foreach (var ctor in sym.Constructors.Where(c => !c.IsImplicitlyDeclared))
            foreach (var p in ctor.Parameters)
                if (p.Type is INamedTypeSymbol named)
                    yield return new(from, GetFullName(named), "uses");

        // Fields → uses
        foreach (var f in sym.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared))
            if (f.Type is INamedTypeSymbol named)
                yield return new(from, GetFullName(named), "uses");

        // Properties → uses
        foreach (var p in sym.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsImplicitlyDeclared))
            if (p.Type is INamedTypeSymbol named)
                yield return new(from, GetFullName(named), "uses");

        // Method signatures → uses
        foreach (var m in sym.GetMembers().OfType<IMethodSymbol>()
                            .Where(m => m.MethodKind is MethodKind.Ordinary))
        {
            if (m.ReturnType is INamedTypeSymbol ret)
                yield return new(from, GetFullName(ret), "uses");

            foreach (var p in m.Parameters)
                if (p.Type is INamedTypeSymbol pNamed)
                    yield return new(from, GetFullName(pNamed), "uses");
        }
    }

    // ── Invocation edges from syntax ──────────────────────────────────────────

    private static void ExtractInvocationEdges(
        SyntaxNode root, SemanticModel model, SortedSet<DependencyEdge> edges)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var invokedSym = model.GetSymbolInfo(invocation).Symbol;
            if (invokedSym is not IMethodSymbol calledMethod) continue;

            var calledType = calledMethod.ContainingType;
            if (calledType is null) continue;

            // Find enclosing type
            var enclosingDecl = invocation.Ancestors()
                .FirstOrDefault(n => n is TypeDeclarationSyntax or RecordDeclarationSyntax);
            if (enclosingDecl is null) continue;

            var enclosingSym = model.GetDeclaredSymbol(enclosingDecl) as INamedTypeSymbol;
            if (enclosingSym is null) continue;

            var from = GetFullName(enclosingSym);
            var to   = GetFullName(calledType);

            if (!string.Equals(from, to, StringComparison.Ordinal))
                edges.Add(new DependencyEdge(from, to, "calls"));
        }
    }

    // ── Focus filter ──────────────────────────────────────────────────────────

    private (List<TypeInfo>, List<DependencyEdge>) ApplyFocus(
        string focusTarget,
        List<TypeInfo> allTypes,
        List<DependencyEdge> allEdges)
    {
        // Resolve the focus type
        var exact = allTypes.Where(t =>
            string.Equals(t.Id, focusTarget, StringComparison.Ordinal)).ToList();

        if (exact.Count == 0)
        {
            // Try suffix match (short name)
            exact = allTypes.Where(t =>
                t.Name.Equals(focusTarget, StringComparison.OrdinalIgnoreCase) ||
                t.Id.EndsWith("." + focusTarget, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (exact.Count == 0)
            throw new InvalidOperationException(
                $"Focus type '{focusTarget}' not found in the solution.");

        if (exact.Count > 1)
        {
            var suggestions = string.Join("\n", exact.Select(t => "  " + t.Id));
            throw new InvalidOperationException(
                $"Ambiguous focus target '{focusTarget}'. Matches:\n{suggestions}\n" +
                "Use the fully-qualified name.");
        }

        var focusId = exact[0].Id;
        var typeById = allTypes.ToDictionary(t => t.Id, StringComparer.Ordinal);

        // BFS outward (edges where From == current node)
        var included = new HashSet<string>(StringComparer.Ordinal) { focusId };
        var frontier = new HashSet<string>(StringComparer.Ordinal) { focusId };

        for (int d = 0; d < opts.Depth; d++)
        {
            var next = new HashSet<string>(StringComparer.Ordinal);
            foreach (var nodeId in frontier)
            {
                // Dependencies of this node
                foreach (var edge in allEdges.Where(e => e.From == nodeId))
                {
                    if (included.Add(edge.To)) next.Add(edge.To);
                }
                // Dependents of this node
                foreach (var edge in allEdges.Where(e => e.To == nodeId))
                {
                    if (included.Add(edge.From)) next.Add(edge.From);
                }
            }
            frontier = next;
            if (frontier.Count == 0) break;
        }

        var filteredTypes = allTypes
            .Where(t => included.Contains(t.Id))
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .ToList();

        var filteredEdges = allEdges
            .Where(e => included.Contains(e.From) && included.Contains(e.To))
            .ToList();

        return (filteredTypes, filteredEdges);
    }

    // ── Accessors / helpers ───────────────────────────────────────────────────

    private bool IsAccessibilityIncluded(Accessibility acc) => acc switch
    {
        Accessibility.Public    => true,
        Accessibility.Protected => true,
        Accessibility.ProtectedOrInternal => true,
        Accessibility.Internal  => opts.IncludeInternal,
        Accessibility.Private   => opts.IncludePrivate,
        Accessibility.ProtectedAndInternal => opts.IncludeInternal,
        _ => false
    };

    private static string AccessStr(Accessibility acc) => acc switch
    {
        Accessibility.Public             => "public",
        Accessibility.Protected          => "protected",
        Accessibility.Internal           => "internal",
        Accessibility.Private            => "private",
        Accessibility.ProtectedOrInternal  => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        _ => "public"
    };

    private static string GetFullName(ITypeSymbol sym)
    {
        // Strip the generic arity suffix for display (List<T> not List`1)
        try { return sym.ToDisplayString(FullNameFmt); }
        catch { return sym.Name; }
    }
}