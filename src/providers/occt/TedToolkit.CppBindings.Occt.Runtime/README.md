# TedToolkit.CppBindings.Occt.Runtime

OCCT-specific .NET 8 ownership and exception interpretation, built on the provider-neutral
[Runtime](../../../shared/TedToolkit.CppBindings.Runtime/README.md). This package has no generated declarations
or native imports. All its public types use `TedToolkit.CppBindings.Occt`.

## Consume

This identity is unreleased; generated OCCT wrappers reference the locally built project/package.
Applications acquire owners through generated factories. Opt into
[TedToolkit.CppBindings.Analyzers](../../../tools/TedToolkit.CppBindings.Analyzers/README.md) directly;
this Runtime does not embed or transitively deliver analyzer assets.

## Native ownership and borrowing

- `IStandard_Transient` marks an exact-layout unmanaged transient projection.
- `Handle<T>` requires `T : unmanaged, IStandard_Transient` and owns one already-acquired
  intrusive reference. Its generated-only constructor adopts a non-null native address and matching
  non-throwing release callback. Assignment aliases the same owner. Disposal or finalization calls
  the callback at most once.
- Lowercase `handle<T>` is pointer-sized non-owning storage matching native
  `opencascade::handle<T>`. It requires `T : unmanaged` and exposes a non-owning `ref T Value`.

`Handle<T>.Value` checks disposal; lowercase storage does not supply owner liveness checks.
Both references remain subject to the original C++ owner's lifetime and invalidation rules.
Neither access extends native lifetime, and neither permits use after or concurrently with disposal.
Keep the producing native module loaded until all owned callbacks have completed.

`Handle<T>` implements generic `ICppOwner<T>` for access metadata, but generated OCCT operations
use separate direct `Handle<T>` and `in handle<T>` receiver overloads, not a common interface
receiver. The lowercase layout does not implement `ICppOwner<T>`.

### Passing a borrowed handle

A live `Handle<T>` can convert implicitly to `handle<T>`. The lowercase layout also converts
implicitly from an `in T` reference or a `T*` pointer. These conversions store the target address
without adjusting it or acquiring an intrusive reference. For use as an OCCT intrusive handle, the
target must have a native `Standard_Transient` base at offset zero. Keep the target alive at a
stable address through the last use of the handle.

Pass the owner directly to a generated factory's `in handle<T>` parameter. Omit the call-site
`in` so C# applies the conversion. The resulting argument carries only the native address, so
keep the owner alive and undisposed through the call.

```csharp
using TedToolkit.CppBindings.Occt;

using var display = Aspect_DisplayConnection.Create();
using var driver = OpenGl_GraphicDriver.Create(display, false);
```

To borrow through `in T`, bind a `ref` or `ref readonly` local to the original native object.
`var connection = display.Value` copies the struct, and C# can also materialize a temporary for a
value expression passed to `in T`. The resulting handle stores the address of the supplied storage,
which must stay valid and address-stable through use. With `display` still in scope, pass the
converted handle to the same factory.

```csharp
ref readonly var connection = ref display.Value;
handle<Aspect_DisplayConnection> borrowed = connection;
using var driverFromReference = OpenGl_GraphicDriver.Create(in borrowed, false);
```

## Native errors

`NativeErrorProjection.ThrowIfFailed` is a thin generated-code facade over Shared projection. Shared
copies UTF-8 diagnostics, consumes the carrier exactly once, and owns common kinds 1 through 8 and
255. OCCT extends that contract only for local kind 9, which maps `Standard_Failure` to
`OcctFailureException`; ordinary `std::exception` remains Shared kind 8 and becomes
`NativeStandardException`.

`IOcctException` extends the common `INativeException` diagnostic contract for OCCT-local failures.
Native stack text is distinct from managed `Exception.StackTrace`. Generated-only
projection/constructors are diagnostic hooks, not a security boundary or an alternative handwritten
calling convention.

## Verify locally

From the repository root:

```powershell
dotnet run --project tests/TedToolkit.CppBindings.Runtime.Tests/TedToolkit.CppBindings.Runtime.Tests.csproj -c Release -- --report-trx
dotnet build tests/TedToolkit.CppBindings.Runtime.NativeIntegration/TedToolkit.CppBindings.Runtime.NativeIntegration.csproj -c Release
```

The managed suite checks Runtime contracts; the native integration runner consumes the two libraries
from `tests/native/handle-fixtures` through that fixture's CMake/CTest gate. Native OCCT generated
binding proof remains a separate generator/Windows integration gate.

[Repository overview](../../../../README.md) · [Platform architecture](../../../../docs/architecture/cpp-bindings-platform.md)

## Agent skill

The `preserve-cpp-binding-lifetimes` skill ships in `TedToolkit.CppBindings.Runtime`, which this package restores as a dependency. If your project references only this package, get the resolved `TedToolkit.CppBindings.Runtime` version from `dotnet package list --include-transitive` and import the skill with `dotnet-package-skills install --package TedToolkit.CppBindings.Runtime@<resolved-version>`.
