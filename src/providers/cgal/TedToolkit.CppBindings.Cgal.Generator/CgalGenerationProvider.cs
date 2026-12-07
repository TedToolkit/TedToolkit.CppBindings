// -----------------------------------------------------------------------
// <copyright file="CgalGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Cgal.Generator;

/// <summary>
/// Supplies the finite CGAL profile to the provider-neutral Shared semantic engine.
/// </summary>
public sealed class CgalGenerationProvider : SemanticGenerationProvider
{
    private readonly CgalGenerationOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="CgalGenerationProvider"/> class.
    /// </summary>
    /// <param name="options">The finite profile and vcpkg location.</param>
    public CgalGenerationProvider(CgalGenerationOptions options)
        : base(BindingSemanticProfiles.Create(
            layoutAdmission: static layout => layout.Alignment is 1 or 2 or 4 or 8
                ? BindingAdmission.Admitted
                : BindingAdmission.Reject($"Unsupported managed storage alignment {layout.Alignment}."),
            templateAdmission: static template => template.IsClosed
                ? BindingAdmission.Admitted
                : BindingAdmission.Reject("The CGAL profile admits only explicit closed template instances.")))
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        var manifest = options.ProfileManifestFile is null
            ? CgalProfileManifest.LoadDefault()
            : CgalProfileManifest.Load(options.ProfileManifestFile.Value);
        ValidateOptions(manifest);
        Profile = options.ProfileManifestFile is null
            ? SelectPlatformProfile(manifest, options.RuntimeIdentifier)
            : manifest;
        Inventory = CgalProfileDiscovery.Resolve(options, Profile);
    }

    /// <summary>
    /// Gets the resolved default profile.
    /// </summary>
    public CgalProfileManifest Profile { get; }

    /// <summary>
    /// Gets the deterministic resolved inventory.
    /// </summary>
    public CgalGenerationInventory Inventory { get; }

    /// <inheritdoc />
    public override IReadOnlyList<Type> PreparationModules { get; } = Array.Empty<Type>();

    /// <inheritdoc />
    protected override Task<BindingProviderModel> CreateProviderModelAsync(CancellationToken cancellationToken)
    {
        return CreateProviderModelAsync(_options.NativeLibraryVersion, cancellationToken);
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
        ValidateNativeLibraryVersion(nativeLibraryVersion);
        var managedSources = new List<BindingSourceDefinition>()
        {
            JsonSource(
                "profile-manifest.json",
                new
                {
                    Profile,
                    InstalledPublicHeaders = Inventory.Sources.Select(static item => item.Header),
                }),
            JsonSource("source-inventory.json", Inventory.Sources),
            JsonSource("source-declaration-inventory.json", Inventory.SourceDeclarations),
            JsonSource("candidate-inventory.json", Inventory.Candidates),
            JsonSource("admitted-inventory.json", Inventory.Admitted),
            JsonSource("unsupported-inventory.json", Inventory.Unsupported),
            JsonSource("managed-inventory.json", Inventory.ManagedArtifacts),
            JsonSource("toolchain-inventory.json", Inventory.Toolchain),
        };
        if (Inventory.Admitted.Any(static item => item.Id == "intersection-segment-2"))
        {
            managedSources.Add(BindingSourceDefinition.FromText(
                "Cgal.ResultProjection.g.cs",
                CgalSourceRenderer.RenderManagedResultProjection(_options.CSharpNamespace)));
        }

        BindingSourceDefinition[] nativeSources =
        [
            BindingSourceDefinition.FromText("CgalProfileAdapter.hpp", CgalSourceRenderer.RenderAdapter(Profile)),
            BindingSourceDefinition.FromText(
                "CgalNativeError.hpp",
                BindingNativeErrorTransportEmitter.RenderHeader(
                    "Cgal_NativeError_Clear",
                    "Cgal_NativeError_Set",
                    includeStackTrace: true,
                    providerPreamble: CgalSourceRenderer.RenderNativeErrorPreamble())),
            BindingSourceDefinition.FromText(
                "CgalNativeError.cpp",
                BindingNativeErrorTransportEmitter.RenderSource(
                    "CgalNativeError.hpp",
                    "Cgal_NativeError_Clear",
                    "Cgal_NativeError_Set",
                    "CgalCopyText",
                    includeStackTrace: true)),
            JsonSource("native-inventory.json", Inventory.NativeArtifacts),
        ];
        var nativeProject = BindingCMakeProjectEmitter.CreateNativeProject(new(
            "TedToolkitCppBindingsCgal",
            _options.NativeLibraryBaseName,
            20,
            [new("CGAL", "CONFIG REQUIRED", nativeLibraryVersion),],
            compileDefinitions: ["CGAL_DEBUG",],
            includeDirectories: ["\"${CMAKE_CURRENT_SOURCE_DIR}\"",],
            linkLibraries: ["CGAL::CGAL",]));
        return Task.FromResult(new BindingProviderModel(
            CgalSemanticCatalog.CreateDeclarations(Inventory.Admitted),
            [],
            CreateEmissionProfile(_options.CSharpNamespace, _options.IsInternal),
            managedSources,
            nativeSources,
            ["Cgal_NativeError_Clear",],
            BindingSemanticProfiles.ManagedSourceStem,
            BindingSemanticProfiles.NativeSourceStem,
            nativeProject));
    }

    private static BindingEmissionProfile CreateEmissionProfile(string cSharpNamespace, bool isInternal)
    {
        return new()
        {
            CSharpNamespace = cSharpNamespace,
            IsInternal = isInternal,
            ManagedNativeErrorProjection = "global::TedToolkit.CppBindings.Cgal.NativeErrorProjection",
            NativeErrorClearExport = "Cgal_NativeError_Clear",
            NativePreamble = "// <auto-generated />\n",
            NativeErrorPreamble = "#include \"CgalNativeError.hpp\"\n",
            NativeErrorType = "NativeError",
            NativeErrorSetter = "Cgal_NativeError_Set",
            NativeExceptionProjections =
            [
                Failure("CGAL::Error_exception", 10),
                Failure("CGAL::Precondition_exception", 11),
                Failure("CGAL::Postcondition_exception", 12),
                Failure("CGAL::Assertion_exception", 13),
                Failure("CGAL::Test_exception", 14),
                Failure("CGAL::Warning_exception", 15),
                Failure("CGAL::Failure_exception", 16),
            ],
            UnknownNativeStackExpression = "nullptr",
        };
    }

    private static BindingNativeExceptionProjection Failure(string type, int code)
    {
        return new(type, code, $"\"{type}\"", "exception.what()", "CgalFailureStack(exception).c_str()");
    }

    private static BindingSourceDefinition JsonSource(string path, object value)
    {
        return BindingSourceDefinition.FromJson(path, value, CgalProfileResources.JsonOptions);
    }

    private static CgalProfileManifest SelectPlatformProfile(CgalProfileManifest profile, string runtimeIdentifier)
    {
        if (runtimeIdentifier == "win-x64")
        {
            return profile;
        }

        var triplet = runtimeIdentifier switch
        {
            "linux-x64" => "x64-linux",
            "osx-arm64" => "arm64-osx",
            _ => throw new NotSupportedException($"Unsupported CGAL target '{runtimeIdentifier}'."),
        };
        return profile with
        {
            ProfileId = $"epick-{triplet}-v2",
            Triplet = triplet,
            Toolchain = profile.Toolchain with { Msvc = "", },
        };
    }

    private void ValidateOptions(CgalProfileManifest manifest)
    {
        if (!string.Equals(_options.ProfileId, manifest.ProfileId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Requested profile '{_options.ProfileId}' does not match manifest '{manifest.ProfileId}'.");
        }

        if (_options.ProfileManifestFile is not null
            || (string.Equals(manifest.CgalVersion, "6.2.1", StringComparison.Ordinal)
                && string.Equals(manifest.Triplet, "x64-windows", StringComparison.Ordinal)
                && string.Equals(
                    manifest.VcpkgBuiltinBaseline,
                    "0611577cb91e188502a6757f402d7ff5a7ff3af8",
                    StringComparison.Ordinal)))
        {
            return;
        }

        throw new InvalidOperationException("The embedded CGAL profile identity is inconsistent.");
    }

    private void ValidateNativeLibraryVersion(Version? requestedVersion)
    {
        if (requestedVersion is null)
        {
            return;
        }

        RequireVersionMatch(requestedVersion, Profile.CgalVersion, $"finite profile '{Profile.ProfileId}'");
        RequireVersionMatch(requestedVersion, Inventory.Toolchain.Cgal, "installed CGAL");
    }

    private static void RequireVersionMatch(Version requestedVersion, string actualVersionText, string source)
    {
        if (Version.TryParse(actualVersionText, out var actualVersion)
            && requestedVersion == actualVersion)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Requested CGAL {requestedVersion} does not match {source} version {actualVersionText}.");
    }
}