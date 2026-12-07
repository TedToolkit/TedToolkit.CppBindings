// -----------------------------------------------------------------------
// <copyright file="ManifoldGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Generator.Semantics;

using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Manifold.Generator;

/// <summary>Supplies the finite Manifold profile to the provider-neutral Shared semantic engine.</summary>
public sealed class ManifoldGenerationProvider : SemanticGenerationProvider
{
    private const string ManifoldHeader = "manifold/manifold.h";

    private const string MeshHeader = "manifold/mesh.h";

    private static readonly string[] Admitted =
    [
        "Manifold", "Manifold.Create", "Manifold.Status", "Manifold.Boolean",
        "Manifold.Translate", "Manifold.NumTri", "Manifold.GetMesh", "ManifoldMeshData",
        "ManifoldOp", "ManifoldError",
    ];

    private readonly DirectoryPath _vcpkgRoot;

    /// <summary>Initializes a provider using the process <c>VCPKG_ROOT</c>.</summary>
    public ManifoldGenerationProvider()
        : this(VcpkgHeaderInventory.ResolveRoot())
    {
    }

    /// <summary>Initializes a provider from the selected vcpkg installation.</summary>
    /// <param name="vcpkgRoot">The vcpkg root that supplies the locked Manifold package.</param>
    public ManifoldGenerationProvider(in DirectoryPath vcpkgRoot)
        : this(vcpkgRoot, "x64-windows")
    {
    }

    /// <summary>Initializes a provider for a supported target vcpkg triplet.</summary>
    /// <param name="vcpkgRoot">The vcpkg root that supplies the locked Manifold package.</param>
    /// <param name="triplet">The installed target triplet.</param>
    public ManifoldGenerationProvider(in DirectoryPath vcpkgRoot, string triplet)
        : base(BindingSemanticProfiles.CreateFinite(
            closedTemplateRejectionReason: "The Manifold profile admits only closed templates."))
    {
        ArgumentNullException.ThrowIfNull(vcpkgRoot.FullName, nameof(vcpkgRoot));
        _vcpkgRoot = vcpkgRoot.GetFullPath();
        Profile = triplet switch
        {
            "x64-windows" => new(),
            "x64-linux" or "arm64-osx" => new()
            {
                ProfileId = $"manifold-3.5.5-{triplet}-v2",
                Triplet = triplet,
                Msvc = "",
            },
            _ => throw new ArgumentException($"Unsupported Manifold triplet '{triplet}'.", nameof(triplet)),
        };
    }

    /// <summary>Gets the finite profile.</summary>
    public ManifoldProfile Profile { get; }

    /// <inheritdoc />
    public override IReadOnlyList<Type> PreparationModules { get; } = Array.Empty<Type>();

    /// <inheritdoc />
    protected override Task<BindingProviderModel> CreateProviderModelAsync(CancellationToken cancellationToken)
    {
        return CreateProviderModelAsync(null, cancellationToken);
    }

    /// <inheritdoc />
    protected override Task<BindingProviderModel> CreateProviderModelAsync(
        in GenerationOptions options,
        in CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CreateProviderModelAsync(options.NativeLibraryVersion, cancellationToken);
    }

    private Task<BindingProviderModel> CreateProviderModelAsync(
        Version? nativeLibraryVersion,
        in CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateLockedVersion(nativeLibraryVersion, Profile.ManifoldVersion, "Manifold", Profile.ProfileId);
        var sourceInventory = VcpkgHeaderInventory.ResolveLocked(
            _vcpkgRoot / "installed", Profile.Triplet, "Manifold", Profile.ManifoldVersion,
            [ManifoldHeader, MeshHeader,]);
        var sourceDeclarations = Admitted.Select(static value => new
        {
            id = value,
            header = value.StartsWith("Manifold", StringComparison.Ordinal)
                ? ManifoldHeader
                : MeshHeader,
            disposition = "finite-profile-candidate",
        }).ToArray();
        BindingSourceDefinition[] managedSources =
        [
            BindingSourceDefinition.FromJson("admitted-inventory.json", Admitted.Select(static value => new
            {
                id = value,
                disposition = "admitted",
            })),
            BindingSourceDefinition.FromJson("candidate-inventory.json", sourceDeclarations),
            BindingSourceDefinition.FromJson("layout-inventory.json", new[]
            {
                new { id = "ManifoldAdapter", size = 8, alignment = 8, proof = "compiler-static-assert" },
            }),
            BindingSourceDefinition.FromJson("managed-inventory.json", Admitted),
            BindingSourceDefinition.FromJson("ownership-inventory.json", new[]
            {
                new { id = "Manifold", ownership = "Owned", nativeStorage = "ManifoldAdapter" },
                new { id = "ManifoldMeshData", ownership = "managed-arrays", nativeStorage = "none" },
            }),
            BindingSourceDefinition.FromJson("profile-manifest.json", Profile),
            BindingSourceDefinition.FromJson("source-declaration-inventory.json", sourceDeclarations),
            BindingSourceDefinition.FromJson("source-inventory.json", sourceInventory.Select(static item => new
            {
                header = item.Header,
                disposition = item.Disposition,
            })),
            BindingSourceDefinition.FromJson("toolchain-inventory.json", new
            {
                Profile.ManifoldVersion,
                Profile.Triplet,
                Profile.VcpkgBuiltinBaseline,
                Profile.CMake,
                Profile.Msvc,
            }),
            BindingSourceDefinition.FromJson("unsupported-inventory.json", new[]
            {
                new { id = "callbacks", reason = "callbacks-outside-finite-profile" },
                new { id = "optional-mesh-properties", reason = "optional-properties-outside-finite-profile" },
                new { id = "manifoldc", reason = "alternate-c-api-outside-finite-profile" },
            }),
        ];
        var finiteApi = ManifoldFiniteProfile.Create(Profile);
        return Task.FromResult(new BindingProviderModel(
            [],
            [ManifoldFiniteProfile.CreateOperationEnum(Profile),],
            new()
            {
                CSharpNamespace = "TedToolkit.CppBindings.Manifold",
                ManagedNativeErrorProjection = "global::TedToolkit.CppBindings.Manifold.NativeErrorProjection",
                NativeErrorClearExport = "Manifold_NativeError_Clear",
                NativePreamble = "// <auto-generated />\n",
                NativeErrorPreamble = "",
                NativeErrorSetter = "SetError",
            },
            managedSources,
            [BindingSourceDefinition.FromJson("native-inventory.json", finiteApi.NativeExportOrder),],
            [],
            BindingSemanticProfiles.ManagedSourceStem,
            BindingSemanticProfiles.NativeSourceStem,
            ManifoldFiniteProfile.CreateNativeProject(Profile, nativeLibraryVersion),
            [finiteApi,]));
    }
}