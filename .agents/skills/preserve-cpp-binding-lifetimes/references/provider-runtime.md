# Provider runtime semantics

## Cgal

- Keep CGAL-specific diagnostic kinds separate from Shared native errors and keep precondition diagnostics available without changing the carrier cleanup path.
- Use generated entry points for native operations and keep borrowed values tied to the relevant owner.
- Exercise an ordinary call and a provider failure to verify the intended outcome and cleanup behavior.

## Fcl

- Keep FCL native errors on Shared’s error projection and preserve the provider’s explicit model build status.
- Use generated entry points for native operations and keep borrowed values tied to the relevant owner.
- Exercise an ordinary call and a provider failure to verify the intended outcome and cleanup behavior.

## Manifold

- Keep Manifold native errors on Shared’s error projection and preserve the lifetime of returned native owners.
- Use generated entry points for native operations and keep borrowed values tied to the relevant owner.
- Exercise an ordinary call and a provider failure to verify the intended outcome and cleanup behavior.

## Occt

- Preserve the distinction between the owning `Handle<T>` and the non-owning lowercase `handle<T>` storage projection.
- For a generated `in handle<T>` argument, pass a live `Handle<T>` directly without call-site `in`
  to use the implicit conversion. Keep the owner alive and undisposed through the call.
- The implicit conversions from `Handle<T>`, `in T`, and `T*` use the target address as-is. Use
  them for a live, stable native target whose `Standard_Transient` base is at offset zero. For
  `in T`, bind a `ref` or `ref readonly` alias to the original native target. An ordinary
  `var` assignment from `owner.Value` copies the struct, and a value expression can create a
  temporary. The resulting handle stores only the address and relies on the original owner's lifetime.
- Exercise an ordinary call and a provider failure to verify the intended outcome and cleanup behavior.
