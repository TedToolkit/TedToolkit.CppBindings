// -----------------------------------------------------------------------
// <copyright file="FclGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.ObjectModel;

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Generator.Semantics;

using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Fcl.Generator;

/// <summary>Supplies the finite FCL profile to the provider-neutral Shared semantic engine.</summary>
public sealed class FclGenerationProvider : SemanticGenerationProvider
{
    private const string FclHeader = "fcl/fcl.h";

    private static readonly string[] Admitted =
    [
        "FclVector3", "FclBvhReturnCode", "FclBvhModel.Create", "FclModelBuildResult",
        "FclContinuousCollision.Query", "FclContinuousCollisionResult",
    ];

    private readonly DirectoryPath _vcpkgRoot;

    /// <summary>Initializes a provider using the process <c>VCPKG_ROOT</c>.</summary>
    public FclGenerationProvider()
        : this(VcpkgHeaderInventory.ResolveRoot())
    {
    }

    /// <summary>Initializes a provider from the selected vcpkg installation.</summary>
    /// <param name="vcpkgRoot">The vcpkg root that supplies the locked FCL package.</param>
    public FclGenerationProvider(in DirectoryPath vcpkgRoot)
        : this(vcpkgRoot, "x64-windows")
    {
    }

    /// <summary>Initializes a provider for a supported target vcpkg triplet.</summary>
    /// <param name="vcpkgRoot">The vcpkg root that supplies the locked FCL package.</param>
    /// <param name="triplet">The installed target triplet.</param>
    public FclGenerationProvider(in DirectoryPath vcpkgRoot, string triplet)
        : base(BindingSemanticProfiles.CreateFinite(
            closedTemplateRejectionReason: "The FCL profile admits only closed templates."))
    {
        ArgumentNullException.ThrowIfNull(vcpkgRoot.FullName, nameof(vcpkgRoot));
        _vcpkgRoot = vcpkgRoot.GetFullPath();
        if (triplet == "x64-windows")
        {
            return;
        }

        if (triplet is not ("x64-linux" or "arm64-osx"))
        {
            throw new ArgumentException($"Unsupported FCL triplet '{triplet}'.", nameof(triplet));
        }

        var versions = new Dictionary<string, string>(Profile.Versions, StringComparer.Ordinal)
        {
            ["Triplet"] = triplet,
        };
        versions.Remove("Msvc");
        Profile = Profile with
        {
            ProfileId = $"fcl-0.7.0-obbrss-double-{triplet}-v2",
            Versions = new ReadOnlyDictionary<string, string>(versions),
        };
    }

    /// <summary>Gets the finite profile.</summary>
    public FclProfile Profile { get; } = new();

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
        ValidateLockedVersion(nativeLibraryVersion, Profile.Versions["Fcl"], "FCL", Profile.ProfileId);
        var sourceInventory = VcpkgHeaderInventory.ResolveLocked(
            _vcpkgRoot / "installed", Profile.Versions["Triplet"], "FCL", Profile.Versions["Fcl"], [FclHeader,]);
        BindingSourceDefinition[] managedSources =
        [
            BindingSourceDefinition.FromJson("admitted-inventory.json", Admitted),
            BindingSourceDefinition.FromJson("candidate-inventory.json", Admitted.Select(static id => new
            {
                id,
                disposition = "finite-profile-candidate",
            })),
            BindingSourceDefinition.FromJson("layout-inventory.json", new[]
            {
                new { id = "FclVector3", size = 24, alignment = 8, proof = "compiler-static-assert" },
                new { id = "FclBvhModelAdapter", size = 8, alignment = 8, proof = "compiler-static-assert" },
            }),
            BindingSourceDefinition.FromJson("managed-inventory.json", Admitted),
            BindingSourceDefinition.FromJson("ownership-inventory.json", new[]
            {
                new { id = "FclBvhModel", ownership = "Owned", nativeStorage = "FclBvhModelAdapter" },
                new { id = "FclVector3", ownership = "value", nativeStorage = "FclVector3Transport" },
            }),
            BindingSourceDefinition.FromJson("profile-manifest.json", Profile),
            BindingSourceDefinition.FromJson("source-declaration-inventory.json", Admitted.Select(static id => new
            {
                id,
                header = FclHeader,
                disposition = "finite-profile-candidate",
            })),
            BindingSourceDefinition.FromJson("source-inventory.json", sourceInventory.Select(static item => new
            {
                header = item.Header,
                disposition = item.Disposition,
            })),
            BindingSourceDefinition.FromJson("toolchain-inventory.json", Profile.Versions),
            BindingSourceDefinition.FromJson("unsupported-inventory.json", new[]
            {
                new { id = "callbacks", reason = "callbacks-outside-finite-profile" },
                new { id = "contact-transforms", reason = "contact-transforms-outside-finite-profile" },
                new { id = "request-controls", reason = "ignored-by-selected-obbrss-dispatch" },
                new { id = "reverse-mesh-conversion", reason = "outside-finite-profile" },
            }),
        ];
        var finiteApi = FclFiniteProfile.Create(Profile);
        return Task.FromResult(new BindingProviderModel(
            [],
            [],
            new()
            {
                CSharpNamespace = "TedToolkit.CppBindings.Fcl",
                ManagedNativeErrorProjection = "global::TedToolkit.CppBindings.Fcl.NativeErrorProjection",
                NativeErrorClearExport = "Fcl_NativeError_Clear",
                NativePreamble = "// <auto-generated />\n",
                NativeErrorPreamble = "",
                NativeErrorSetter = "SetError",
            },
            managedSources,
            [BindingSourceDefinition.FromJson("native-inventory.json", finiteApi.NativeExportOrder),],
            [],
            BindingSemanticProfiles.ManagedSourceStem,
            BindingSemanticProfiles.NativeSourceStem,
            FclFiniteProfile.CreateNativeProject(Profile, nativeLibraryVersion),
            [finiteApi,]));
    }
}