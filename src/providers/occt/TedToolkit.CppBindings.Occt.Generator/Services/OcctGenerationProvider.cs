// -----------------------------------------------------------------------
// <copyright file="OcctGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text.Json;

using Microsoft.Extensions.Options;

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.CppBindings.Occt.Generator.Services.Rules;

namespace TedToolkit.CppBindings.Occt.Generator.Services;

/// <summary>
/// Supplies OCCT roots, policies, metadata, and renderers to Shared plan construction.
/// </summary>
internal sealed class OcctGenerationProvider : SemanticGenerationProvider
{
    private readonly IOptions<OcctGenerationOptions> _options;

    private readonly VcpkgDefaultTripletResolver _tripletResolver = new();

    private readonly VcpkgEnvironment _environment = new();

    private readonly RecordModelManager _records;

    /// <summary>
    /// Initializes a new instance of the <see cref="OcctGenerationProvider"/> class.
    /// </summary>
    /// <param name="options">The OCCT configuration for this run.</param>
    internal OcctGenerationProvider(OcctGenerationOptions options)
        : base(OcctSemanticProfile.Create())
    {
        _options = Microsoft.Extensions.Options.Options.Create(options);
        _records = new(
            _options,
            new Resolver([new HandleTypeRule(), new Utf8StringTypeRule(),]),
            _tripletResolver,
            _environment);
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
            return new(_records, _options, _tripletResolver, _environment);
        }
    }

    /// <summary>
    /// Gets a native fact preparation stage over the same private model.
    /// </summary>
    internal OcctCompilerProbeModule ProbeModule
    {
        get
        {
            return new(_records, _options, _tripletResolver, _environment);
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
        ValidateSharedHandleLayouts(records);
        var catalog = records.ToDictionary(static record => record.Type.CppTypeName, StringComparer.Ordinal);
        var declarations = records.Select(record => new BindingDeclaration(
            record,
            record.TemplateProjection?.FamilyName ?? record.Type.CSharpTypeName,
            record.IsPubliclyAccessible,
            record.NativeDependencyRecords
                .Where(dependency => catalog.ContainsKey(dependency.Type.CppTypeName))
                .Select(static dependency => dependency.Type.CppTypeName))).ToArray();
        var managed = new List<BindingSourceDefinition>();
        var admissionReport = $"Target: {_options.Value.RuntimeIdentifier}; supported native alignments: 1, 2, 4, 8.\n"
            + string.Join("\n", _records.UnsupportedDeclarations) + "\n";
        managed.Add(new BindingSourceDefinition("unsupported-declarations.txt",
            (writer, token) => writer.WriteAsync(admissionReport.AsMemory(), token)));
        var layouts = JsonSerializer.Serialize(new
        {
            Namespace = _options.Value.CSharpNamespace,
            Records = records.OrderBy(static record => record.Type.CppTypeName, StringComparer.Ordinal).Select(static record => new
            {
                NativeType = record.Type.CppTypeName,
                ManagedType = record.Type.CSharpTypeName,
                record.Size,
                record.Alignment,
                record.IntrusiveHandleBaseOffset,
                IsGeneric = record.TemplateProjection is not null,
            }),
        });
        managed.Add(new BindingSourceDefinition("native-layouts.json",
            (writer, token) => writer.WriteAsync(layouts.AsMemory(), token)));
        BindingSourceDefinition[] native =
        [
            new(
            "NativeError.h",
            static (writer, token) => writer.WriteAsync(
                BindingNativeErrorTransportEmitter.RenderHeader(
                    "NativeError_Clear",
                    "NativeError_Set").AsMemory(),
                token)),
            new(
            "NativeError.cpp",
            static (writer, token) => writer.WriteAsync(
                BindingNativeErrorTransportEmitter.RenderSource(
                    "NativeError.h",
                    "NativeError_Clear",
                    "NativeError_Set",
                    "NativeError_Copy").AsMemory(),
                token)),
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

    private static void ValidateSharedHandleLayouts(IEnumerable<RecordModel> records)
    {
        var incompatible = records.Where(static record => record.TemplateProjection is not null)
            .GroupBy(static record => record.TemplateProjection!.FamilyName, StringComparer.Ordinal)
            .FirstOrDefault(static family => family.Select(static record => record.IntrusiveHandleBaseOffset)
                .Distinct().Skip(1).Any());
        if (incompatible is null)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Native handle base offsets differ within managed template family '{incompatible.Key}'.");
    }

    private void ValidateNativeLibraryVersion(Version? requestedVersion)
    {
        if (requestedVersion is null)
        {
            return;
        }

        ValidateInstalledVersion(requestedVersion);
    }

    private void ValidateInstalledVersion(Version requestedVersion)
    {
        var triplet = _options.Value.GetTriplet(_tripletResolver);
        var installedVersion = _environment.GetInstalledPackageVersion(triplet, "opencascade");
        if (requestedVersion == installedVersion)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Requested Open CASCADE {requestedVersion} does not match installed opencascade {installedVersion}.");
    }
}