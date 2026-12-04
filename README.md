# TedToolkit.CppBindings

TedToolkit.CppBindings is a .NET platform for generating C++ bindings. This repository provides
Open CASCADE Technology (OCCT), Computational Geometry Algorithms Library (CGAL), Manifold,
Flexible Collision Library (FCL), and SMLib providers.
Each builds one normalized semantic model and emits a matched C++ ABI boundary and C# API through
the shared generation platform.

> [!WARNING]
> The project is under active development. The release workflow builds and verifies the platform
> packages before publication. See [platform NuGet packages](#platform-nuget-packages) for the
> target matrix and [GitHub releases](https://github.com/TedToolkit/TedToolkit.CppBindings/releases)
> for published versions.

## What this repository provides

- A provider-neutral generation pipeline, runtime contracts, and consumer analyzers.
- An OCCT generator that discovers transitive declaration dependencies from selected public headers.
- Exact-layout managed representations paired with compiler-matched native storage and invocation.
- Explicit projections for OCCT value types, inheritance, intrusive handles, RAII ownership,
  reference returns, and native exceptions.
- A ready-to-use Windows package that generates every representable declaration supported by the
  delivered OCCT DLLs.
- A deterministic CGAL Generator, provider-specific Runtime, and self-contained Windows package
  for the finite versioned `epick-windows-v2` profile.
- A deterministic Manifold Generator, provider-specific Runtime, and self-contained Windows package
  for the finite versioned `manifold-3.5.5-windows-v2` profile.
- A deterministic FCL Generator, provider-specific Runtime, and self-contained Windows package for
  the finite versioned `fcl-0.7.0-obbrss-double-windows-v2` profile.

## Start here

| Goal | Documentation |
| --- | --- |
| Understand the generated OCCT API and supported package | [OCCT Windows bindings](src/providers/occt/TedToolkit.CppBindings.Occt.Windows/README.md) |
| Use the finite CGAL EPICK package | [CGAL Windows bindings](src/providers/cgal/TedToolkit.CppBindings.Cgal.Windows/README.md) |
| Generate a finite CGAL profile | [CGAL Generator](src/providers/cgal/TedToolkit.CppBindings.Cgal.Generator/README.md) |
| Use the finite Manifold package | [Manifold Windows bindings](src/providers/manifold/TedToolkit.CppBindings.Manifold.Windows/README.md) |
| Generate the finite Manifold profile | [Manifold Generator](src/providers/manifold/TedToolkit.CppBindings.Manifold.Generator/README.md) |
| Use the finite FCL package | [FCL Windows bindings](src/providers/fcl/TedToolkit.CppBindings.Fcl.Windows/README.md) |
| Generate the finite FCL profile | [FCL Generator](src/providers/fcl/TedToolkit.CppBindings.Fcl.Generator/README.md) |
| Build SMLib directly from source | [SMLib provider](src/providers/smlib/README.md) |
| Bind external C linkage functions from C++ headers | [Shared header generation](src/shared/TedToolkit.CppBindings.Generator/README.md#generate-from-headers) |
| Generate OCCT bindings | [OCCT Generator](src/providers/occt/TedToolkit.CppBindings.Occt.Generator/README.md) |
| Use provider-neutral generation stages | [Generator](src/shared/TedToolkit.CppBindings.Generator/README.md) |
| Understand ownership and generated-code contracts | [Runtime](src/shared/TedToolkit.CppBindings.Runtime/README.md) |
| Understand OCCT intrusive ownership and error projection | [OCCT Runtime](src/providers/occt/TedToolkit.CppBindings.Occt.Runtime/README.md) |
| Configure consumer diagnostics | [Analyzers](src/tools/TedToolkit.CppBindings.Analyzers/README.md) |
| Review the system design | [Generated binding architecture](docs/architecture/generated-binding-system.md) |
| Run the generation benchmark workflow | [Benchmarks](benchmarks/README.md) |

## Architecture at a glance

The generation path is model-first. Parsing and normalization finish before either emitter runs;
the C# and C++ outputs therefore describe one semantic model and one exact-match artifact set.

```text
native headers + provider profile/options
                 |
                 v
       ClangSharp / libclang
                 |
                 v
      normalized semantic model
          /               \
         v                 v
generated C++ boundary   generated C# bindings
          \               /
           v             v
       matched artifact set
                 |
                 v
    optional native build and package
```

The native boundary exposes a deterministic function table generated from the same completed model.
Managed bindings load the package-owned module, resolve the table bootstrap, and call exact typed
slots. See the [architecture record](docs/architecture/generated-binding-system.md) for the full
layout, dispatch, lifetime, and packaging contracts.

## Semantic guarantees

- Generated bindings preserve C++ reference returns: `const T&` becomes `ref readonly T`, and
  `T&` becomes `ref T`. The original owner's lifetime and invalidation rules still apply.
- `Owned<T>` stores a non-transient RAII object in address-stable managed storage. Disposal invokes
  its C++ destructor; the garbage collector reclaims the backing memory.
- `Handle<T>` owns and releases one OCCT intrusive reference. Lowercase `handle<T>` is a
  pointer-sized, non-owning view used for fields, parameters, and borrowed references.
- C++ inheritance is projected through C# interfaces, while instance behavior and native lifetime
  remain in extension methods and separate owner types.
- Supported C++ exceptions are captured at the native boundary and projected through the matching
  provider Runtime as .NET exceptions.

These guarantees are governed by the [repository principles](docs/principles/README.md), not by
convenience policy in generated bindings.

## Platform NuGet packages

For each provider, choose the package suffix for the machine where the consumer will run.
For example, restore `TedToolkit.CppBindings.Occt.Linux` for Linux x64. The supported
provider IDs are `Occt`, `Cgal`, `Manifold`, `Fcl`, and `Smlib`.

| Package suffix | RID | Verification environment |
| --- | --- | --- |
| `.Windows` | `win-x64` | Windows x64 with MSVC |
| `.Linux` | `linux-x64` | Ubuntu 24.04 x64 with glibc |
| `.MacOS` | `osx-arm64` | macOS 15 on Apple Silicon |

The packages target .NET 8. Linux consumers use Ubuntu's `libatomic1`, OpenGL, and X11
system libraries for OCCT. Each platform package supplies its app-local native dependencies.
Use the verified OS versions when validating deployments.

On Linux and macOS, the OCCT 8.0.1 bindings omit the by-value destruction entry point for
`BRepGraph_CacheMesh` because Clang requires a private type defined in the OCCT implementation.

The [Build workflow](.github/workflows/build.yml) packs and verifies the three platform sets
and checks their combined release inventory. It pushes those same archives on `main` after
verification. If a feed push stops partway through, rerun the failed publish job while the
original workflow artifacts are retained. The retry uses the same version and archives.

## Supported Windows profile

| Concern | Current support |
| --- | --- |
| Ready-to-use packages | `TedToolkit.CppBindings.Occt.Windows`, `TedToolkit.CppBindings.Cgal.Windows`, `TedToolkit.CppBindings.Manifold.Windows`, `TedToolkit.CppBindings.Fcl.Windows`, `TedToolkit.CppBindings.Smlib.Windows` |
| Managed API namespaces | `TedToolkit.CppBindings.Occt`, `TedToolkit.CppBindings.Cgal`, `TedToolkit.CppBindings.Manifold`, `TedToolkit.CppBindings.Fcl`, `TedToolkit.CppBindings.Smlib` |
| Runtime identifier | `win-x64` |
| Native profiles | OCCT 8.0.1, CGAL 6.2.1 `epick-windows-v2`, Manifold 3.5.5 `manifold-3.5.5-windows-v2`, FCL 0.7.0 `fcl-0.7.0-obbrss-double-windows-v2`, and SMLib 1.0.1 box solids |
| Binding target framework | `net8.0` |
| Generator and development host | .NET 11 |
| Native toolchain | Visual C++ with C++17 for OCCT, CGAL and SMLib, C++20 for Manifold and FCL, and CMake 3.28 or later |

The repository root does not contain a `vcpkg.json` manifest. OCCT generation uses the installation
under `VCPKG_ROOT`; the CGAL and Manifold Generator packages embed their locked profile manifests
and registry configurations. FCL does the same for FCL, libccd, Eigen, and Octomap. SMLib builds
from the pinned `externals/SMLib` source checkout. A new platform, architecture, compiler ABI, or
header scope requires fresh compiler and native-behavior proof.

## Build and generate locally

### Prerequisites

- .NET 11 SDK
- PowerShell 7
- CMake 3.28 or later
- Visual Studio with MSVC, CMake tools, and LLVM (`clang-cl`) components
- vcpkg with OCCT 8.0.1 installed for `x64-windows`
- vcpkg with CGAL 6.2.1, GMP 6.3.0#6, and MPFR 4.2.2#2 installed for `x64-windows`
- vcpkg with Manifold 3.5.5 installed for `x64-windows`
- vcpkg with FCL 0.7.0, libccd 2.1, Eigen 5.0.1, and Octomap 2.0.1 installed for `x64-windows`
- `VCPKG_ROOT` set to the vcpkg installation directory

Windows CI selects the MSVC toolset and CMake version declared by the CGAL profile before installing
vcpkg packages, then parses a standard library header with the bundled Clang. Update the locked
Windows provider profiles together when moving to a new toolset.

Confirm the OCCT installation:

```powershell
& "$env:VCPKG_ROOT\vcpkg.exe" list opencascade
```

Restore and build the solution:

```powershell
dotnet restore TedToolkit.CppBindings.slnx
dotnet build TedToolkit.CppBindings.slnx -c Release --no-restore
```

Run the shared Windows generation host to generate the public OCCT surface under `output/generated`:

```powershell
dotnet run --project src/tools/TedToolkit.CppBindings.Windows.Generation.Tool/TedToolkit.CppBindings.Windows.Generation.Tool.csproj -c Release -- --provider occt --repository-root . --output-root output/generated --vcpkg-root $env:VCPKG_ROOT --configuration Release
```

The generated tree contains managed sources under `output/generated/csharp` and native sources,
build files, and build outputs under `output/generated/cpp` and related generated directories.
Declarations that cannot be instantiated or are absent from the delivered OCCT DLLs are excluded
only after compiler or linker proof.

Generate, compile, pack, and consume the locked CGAL profile with:

```powershell
pwsh -NoProfile -File Build/VerifyCgalWindowsPackage.ps1
```

CGAL outputs remain isolated under `output/providers/cgal`; its native build is serial to keep disk
and compiler pressure bounded.

Generate, compile, pack, and consume the locked Manifold profile with:

```powershell
pwsh -NoProfile -File Build/VerifyManifoldWindowsPackage.ps1
```

Manifold outputs remain isolated under `output/providers/manifold`. The package contains only its
unique binding DLL and exact recursive non-system import closure; it has no cross-provider package
dependency or conversion API.

Generate, compile, pack, and consume the locked FCL profile with:

```powershell
pwsh -NoProfile -File Build/VerifyFclWindowsPackage.ps1
```

FCL outputs remain isolated under `output/providers/fcl`; its package has a unique binding DLL,
exact recursive dependency closure, and no cross-provider conversion API.

Use a short Windows checkout path. Deep worktrees combined with generated template names can exceed
MSVC object-path limits.

## Projects

| Project | Responsibility |
| --- | --- |
| `TedToolkit.CppBindings.Runtime` | Provider-neutral ownership and generated-code contracts |
| `TedToolkit.CppBindings.Generator` | Provider-neutral generation orchestration and source publication |
| `TedToolkit.CppBindings.Analyzers` | Consumer diagnostics for generated-only and borrowed-reference contracts |
| `TedToolkit.CppBindings.Occt.Runtime` | OCCT intrusive ownership and native error projection |
| `TedToolkit.CppBindings.Occt.Generator` | OCCT discovery, classification, finite provider policy, build metadata, and pipeline integration |
| `TedToolkit.CppBindings.Occt.SourceGenerators` | Build-time generation of the selectable OCCT header inventory |
| `TedToolkit.CppBindings.Occt.Windows` | Ready-to-use Windows binding artifact for the proved profile |
| `TedToolkit.CppBindings.Cgal.Generator` | Locked finite-profile CGAL discovery, admission, and paired generation |
| `TedToolkit.CppBindings.Cgal.Runtime` | CGAL exception, diagnostic, and finite polymorphic-result contracts |
| `TedToolkit.CppBindings.Cgal.Windows` | Self-contained `win-x64` artifact for the admitted EPICK profile |
| `TedToolkit.CppBindings.Manifold.Generator` | Locked Manifold profile and deterministic paired-source generation |
| `TedToolkit.CppBindings.Manifold.Runtime` | Manifold diagnostic ownership and exception taxonomy |
| `TedToolkit.CppBindings.Manifold.Windows` | Self-contained `win-x64` Manifold binding and exact native closure |
| `TedToolkit.CppBindings.Fcl.Generator` | Locked FCL OBBRSS profile and deterministic paired-source generation |
| `TedToolkit.CppBindings.Fcl.Runtime` | FCL diagnostic ownership and exception taxonomy |
| `TedToolkit.CppBindings.Fcl.Windows` | Self-contained `win-x64` FCL binding and exact native closure |
| `TedToolkit.CppBindings.Smlib.Generator` | Paired-source generation from an official USD BRep checkout |
| `TedToolkit.CppBindings.Smlib.Windows` | Source-built `win-x64` SMLib binding and exact native closure |
| `TedToolkit.CppBindings.Windows.Generation.Tool` | The only non-packable repository tool that runs each provider Generator and owns Windows generation, native build, caching, staging, and notices |
| `Build` | Repository build, test, native fixture, and integration gates |

## Test and verification

Tests use TUnit with Microsoft Testing Platform. After building, run the managed suites through
their executable entry points:

```powershell
dotnet run --project tests/TedToolkit.CppBindings.Runtime.Tests/TedToolkit.CppBindings.Runtime.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Occt.Generator.Tests/TedToolkit.CppBindings.Occt.Generator.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Cgal.Generator.Tests/TedToolkit.CppBindings.Cgal.Generator.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Cgal.Runtime.Tests/TedToolkit.CppBindings.Cgal.Runtime.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Manifold.Generator.Tests/TedToolkit.CppBindings.Manifold.Generator.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Fcl.Generator.Tests/TedToolkit.CppBindings.Fcl.Generator.Tests.csproj -c Release --no-build -- --report-trx
dotnet run --project tests/TedToolkit.CppBindings.Fcl.Runtime.Tests/TedToolkit.CppBindings.Fcl.Runtime.Tests.csproj -c Release --no-build -- --report-trx
```

Run the complete repository pipeline, including native handle fixtures and managed integration:

```powershell
dotnet run --project Build/Build.csproj
```

The reflection-based managed test gate requires PowerShell 7.7 or later. Run it with the following commands:

```powershell
pwsh -NoProfile -File Build/VerifyGenerationCache.ps1
dotnet build Build/Build.csproj -c Release
pwsh -NoProfile -File Build/VerifyManagedTestGate.ps1
```

The real OCCT boundary test requires a usable `VCPKG_ROOT`; only that environment-dependent test is
reported as skipped when the required installation is unavailable.

## Further documentation

- [C++ bindings platform architecture](docs/architecture/cpp-bindings-platform.md)
- [Runtime and analyzer boundary](docs/architecture/runtime-analyzer-boundary.md)
- [Architecture decisions](docs/adr)
- [Repository design principles](docs/principles/README.md)
- [Binding-generation performance evidence](docs/performance/binding-generation.md)

## License

This project is licensed under LGPL-3.0. See [COPYING](COPYING) and
[COPYING.LESSER](COPYING.LESSER). OCCT, CGAL, GMP, MPFR, and other dependencies retain their
respective licenses. FCL, libccd, Eigen, and Octomap retain their respective licenses.
