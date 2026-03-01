# llmstruct

Deterministic C# structural analyzer for LLM context injection.

Analyzes `.sln` / `.csproj` files using the Roslyn compiler APIs and emits a compact architectural summary — types, members, dependencies — with zero AI involvement. Only your own project's source types are included; third-party and NuGet types appear only as dependency references.

---

## Requirements

- .NET 10 SDK (ensure `dotnet` is on your PATH — MSBuild is resolved from the SDK automatically)
- No Visual Studio required

---

## Install as a global tool

```bash
cd llmstruct
dotnet pack -o ./nupkg
dotnet tool install --global --add-source ./nupkg llmstruct
```

After installation, `llmstruct` is available from any directory.

To update after pulling changes:

```bash
dotnet pack -o ./nupkg
dotnet tool update --global --add-source ./nupkg llmstruct
```

To uninstall:

```bash
dotnet tool uninstall --global llmstruct
```

---

## Run without installing

```bash
dotnet run --project llmstruct -- [options] <path>
```

---

## Usage

```
llmstruct [options] <path>

  <path>   .sln file, .csproj file, or directory
           (directory: prefers one .sln, falls back to one .csproj)

Output:
  --output <file>          Write to file instead of stdout
  --format text|json       Output format (default: text)

Structural control:
  --include-private        Include private members
  --include-internal       Include internal members
  --include-method-bodies  Append raw method bodies (max 200 lines each)

Focus mode:
  --focus <TypeName>       Limit to a type + its dependency neighbourhood
  --depth <int>            BFS depth for --focus (default: 1)

Graph export:
  --export-graph <file>    Write dependency graph JSON to a file
```

---

## Examples

```bash
# Full solution summary (text)
llmstruct ./MyApp.sln

# JSON output to file
llmstruct --format json --output summary.json ./MyApp.sln

# Focus on one type with 2 levels of context
llmstruct --focus UserService --depth 2 ./MyApp.sln

# Export dependency graph for visualization
llmstruct --export-graph graph.json ./MyApp.sln

# Include everything
llmstruct --include-private --include-internal --include-method-bodies ./MyApp.csproj
```

---

## Text output format

```
# Project Summary

Projects: 3
Types:    142
Edges:    608

## MyApp.Services.UserService

Kind:          class
Accessibility: public
Base:          MyApp.Services.ServiceBase
Implements:    MyApp.Contracts.IUserService

Dependencies:
  - MyApp.Data.IUserRepository (constructor)
  - Microsoft.Extensions.Logging.ILogger (constructor)
  - MyApp.Models.CreateUserDto (method parameter)
  - MyApp.Models.User (return type)

Constructors:
  public UserService(IUserRepository repo, ILogger<UserService> logger)

Public Methods:
  public async Task<User> GetUserAsync(Guid id)
  public async Task CreateUserAsync(CreateUserDto dto)

Properties:
  public string ServiceName { get; init; }

Fields:
  private readonly IUserRepository _repo;
```

Third-party types (BCL, NuGet packages) are referenced by name in `Dependencies` but do not get their own sections.

---

## Graph JSON format

```json
{
  "nodes": [
    { "id": "MyApp.Services.UserService", "kind": "class" }
  ],
  "edges": [
    { "from": "MyApp.Services.UserService", "to": "MyApp.Data.IUserRepository", "type": "uses" },
    { "from": "MyApp.Services.UserService", "to": "MyApp.Contracts.IUserService", "type": "implements" }
  ]
}
```

Edge types: `inherits` | `implements` | `uses` | `calls`

---

## Design notes

- **No AI** — purely deterministic Roslyn analysis
- **Source types only** — types without a declaring syntax reference (i.e., from referenced assemblies) are skipped entirely
- **SemanticModel throughout** — no string-based heuristics for symbol resolution
- **Deterministic output** — all collections sorted, no timestamps or environment state
- **Partial classes** — handled correctly; the compiler merges partials before analysis
- **Method invocation edges** — resolved via `SemanticModel`, recorded at the type level only
- **Focus + depth** — BFS over the edge graph in both directions (deps and dependents)

---

## Dependencies

| Package                                   | Version |
|-------------------------------------------|---------|
| Microsoft.Build.Locator                   | 1.7.8   |
| Microsoft.CodeAnalysis.CSharp             | 4.11.0  |
| Microsoft.CodeAnalysis.CSharp.Workspaces  | 4.11.0  |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 4.11.0  |
| Microsoft.Build                           | 18.x.x  |
| Microsoft.Build.Framework                 | 18.x.x  |
| Microsoft.Build.Tasks.Core                | 18.x.x  |