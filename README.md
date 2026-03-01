# llmstruct

Deterministic C# structural analyzer for LLM context injection.

Analyzes `.sln` / `.csproj` files using the Roslyn compiler APIs and emits a compact architectural summary — types, members, dependencies — with zero AI involvement.

---

## Requirements

- .NET 10 SDK
- MSBuild 17.x (ships with Visual Studio or the .NET SDK)

---

## Build & Run

```bash
# Run directly
dotnet run --project llmstruct -- [options] <path>

# Install as global tool
dotnet pack
dotnet tool install --global --add-source ./nupkg llmstruct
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
- **SemanticModel** used throughout — no string-based heuristics
- **Deterministic output** — all collections sorted, no timestamps
- **Partial classes** — handled correctly (symbols aggregate all partials)
- **Method invocation edges** — resolved via SemanticModel, type-level only
- **Focus + depth** — BFS over the edge graph in both directions (deps + dependents)
- **Performance** — loads via MSBuildWorkspace; handles 2000+ file solutions
