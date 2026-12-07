// -----------------------------------------------------------------------
// <copyright file="OcctGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text.Json;

using Microsoft.Extensions.Options;

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Generator.Clang;
using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Occt.Generator.Services;

/// <summary>
/// Supplies OCCT roots, policies, metadata, and renderers to Shared plan construction.
/// </summary>
internal sealed class OcctGenerationProvider : SemanticGenerationProvider
{
    private readonly IOptions<OcctGenerationOptions> _options;

    private readonly VcpkgEnvironment _environment = new();

    private readonly ClangRecordModelBuilder _records;

    /// <summary>
    /// Initializes a new instance of the <see cref="OcctGenerationProvider"/> class.
    /// </summary>
    /// <param name="options">The OCCT configuration for this run.</param>
    internal OcctGenerationProvider(OcctGenerationOptions options)
        : base(OcctSemanticProfile.Create())
    {
        _options = Microsoft.Extensions.Options.Options.Create(options);
        _records = new(
            new ClangTypeResolver(OcctClangPolicy.CreateTypeRules()),
            OcctClangPolicy.CreateRecordPolicy(
                options,
                () => _environment.GetOcctIncludeFolder(_options.Value.GetTriplet())));
    }

    /// <inheritdoc />
    public override IReadOnlyList<Type> PreparationModules { get; } = Array.AsReadOnly(new[] { typeof(OcctCompilerProbeModule), });

    /// <summary>
    /// Gets a parsing stage over the same private model used to prepare the plan.
    /// </summary>
    internal OcctParseModule ParseModule
    {
        get
        {
            return new(_records, _options, _environment);
        }
    }

    /// <summary>
    /// Gets a native fact preparation stage over the same private model.
    /// </summary>
    internal OcctCompilerProbeModule ProbeModule
    {
        get
        {
            return new(_records, _options, _environment);
        }
    }

    /// <inheritdoc />
    protected override Task<BindingProviderModel> CreateProviderModelAsync(CancellationToken cancellationToken)
    {
        return CreateProviderModelAsync(_options.Value.NativeLibraryVersion, cancellationToken);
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
        var records = _records.RecordModels.ToArray();
        var catalog = records.ToDictionary(static record => record.Type.CppTypeName, StringComparer.Ordinal);
        var declarations = records.Select(record => new BindingDeclaration(
            record,
            record.TemplateProjection?.FamilyName ?? record.Type.CSharpTypeName,
            record.IsPubliclyAccessible,
            record.NativeDependencyRecords
                .Where(dependency => catalog.ContainsKey(dependency.Type.CppTypeName))
                .Select(static dependency => dependency.Type.CppTypeName))).ToArray();
        var admissionReport = $"Target: {_options.Value.RuntimeIdentifier}; supported native alignments: 1, 2, 4, 8.\n"
            + string.Join("\n", _records.UnsupportedDeclarations) + "\n";
        var layouts = JsonSerializer.Serialize(new
        {
            Namespace = _options.Value.CSharpNamespace,
            Records = records.OrderBy(static record => record.Type.CppTypeName, StringComparer.Ordinal).Select(static record => new
            {
                NativeType = record.Type.CppTypeName,
                ManagedType = record.Type.CSharpTypeName,
                record.Size,
                record.Alignment,
                IsGeneric = record.TemplateProjection is not null,
            }),
        });
        BindingSourceDefinition[] managed =
        [
            BindingSourceDefinition.FromText("unsupported-declarations.txt", admissionReport),
            BindingSourceDefinition.FromText("native-layouts.json", layouts),
        ];
        BindingSourceDefinition[] native =
        [
            BindingSourceDefinition.FromText(
                "NativeError.h",
                BindingNativeErrorTransportEmitter.RenderHeader("NativeError_Clear", "NativeError_Set")),
            BindingSourceDefinition.FromText(
                "NativeError.cpp",
                BindingNativeErrorTransportEmitter.RenderSource(
                    "NativeError.h", "NativeError_Clear", "NativeError_Set", "NativeError_Copy")),
        ];
        var nativeProject = BindingCMakeProjectEmitter.CreateNativeProject(
            CreateNativeProjectDefinition(_options.Value, nativeLibraryVersion));
        return Task.FromResult(new BindingProviderModel(
            declarations,
            _records.EnumModels,
            OcctSemanticProfile.CreateEmissionProfile(
                _options.Value.CSharpNamespace, _options.Value.IsInternal, _options.Value.RuntimeIdentifier),
            managed,
            native,
            ["NativeError_Clear",],
            OcctSemanticProfile.ManagedSourceStem,
            OcctSemanticProfile.NativeSourceStem,
            nativeProject));
    }

    /// <summary>
    /// Creates the OCCT-specific native dependency and compilation facts consumed by Shared.
    /// </summary>
    /// <param name="options">The current provider options.</param>
    /// <param name="nativeLibraryVersion">The optional exact Open CASCADE version.</param>
    /// <returns>The provider-neutral CMake project definition.</returns>
    internal static BindingCMakeProjectDefinition CreateNativeProjectDefinition(
        OcctGenerationOptions options,
        Version? nativeLibraryVersion = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new(
            "TedToolkitOcctGenerated",
            options.NativeLibraryBaseName,
            options.CppVersion,
            [new("OpenCASCADE", "CONFIG REQUIRED", nativeLibraryVersion),],
            compileOptions: ["$<$<CXX_COMPILER_ID:MSVC>:/MP1>",],
            includeDirectories: ["${OpenCASCADE_INCLUDE_DIR}",],
            linkLibraries: ["${OpenCASCADE_LIBRARIES}", "$<$<PLATFORM_ID:Linux>:atomic>",],
            targetProperties:
            [
                new("UNITY_BUILD", "ON"),
                new("UNITY_BUILD_MODE", "GROUP"),
                new("RUNTIME_OUTPUT_DIRECTORY", "\"${CMAKE_BINARY_DIR}/$<CONFIG>\""),
            ],
            unityBuild: new(32));
    }

    private void ValidateNativeLibraryVersion(Version? requestedVersion)
    {
        if (requestedVersion is null)
        {
            return;
        }

        var triplet = _options.Value.GetTriplet();
        var installedVersion = _environment.GetInstalledPackageVersion(triplet, "opencascade");
        if (requestedVersion == installedVersion)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Requested Open CASCADE {requestedVersion} does not match installed opencascade {installedVersion}.");
    }
}