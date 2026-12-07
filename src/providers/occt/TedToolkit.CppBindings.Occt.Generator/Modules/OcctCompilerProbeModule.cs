// -----------------------------------------------------------------------
// <copyright file="OcctCompilerProbeModule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.Extensions.Options;

using ModularPipelines.Attributes;
using ModularPipelines.Context;
using ModularPipelines.Modules;

using TedToolkit.CppBindings.Generator.Clang;
using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.CppBindings.Occt.Generator.Services;
using TedToolkit.CppBindings.Occt.Generator.Services.Interfaces;

namespace TedToolkit.CppBindings.Occt.Generator;

/// <summary>
/// Compiles and runs native OCCT type traits via Shared's <see cref="NativeCompilerProbe"/>,
/// then completes record ownership facts.
/// </summary>
[DependsOn<OcctParseModule>]
public sealed class OcctCompilerProbeModule : Module<bool>
{
    private const string ProbePreamble =
        "#include <Standard_Handle.hxx>\n#include <Standard_Transient.hxx>\n"
        + "static_assert(sizeof(opencascade::handle<Standard_Transient>) == sizeof(Standard_Transient*));\n"
        + "static_assert(alignof(opencascade::handle<Standard_Transient>) == alignof(Standard_Transient*));\n";

    private static readonly HashSet<string> UnsupportedNativeExports = LoadUnsupportedNativeExports();

    private readonly ClangRecordModelBuilder _recordBuilder;

    private readonly IOptions<OcctGenerationOptions> _options;

    private readonly IVcpkgEnvironment _vcpkgEnvironment;

    /// <summary>
    /// Initializes a new instance of the <see cref="OcctCompilerProbeModule"/> class.
    /// </summary>
    /// <param name="recordBuilder">The parsed record builder.</param>
    /// <param name="options">The generation options.</param>
    /// <param name="vcpkgEnvironment">The vcpkg environment.</param>
    internal OcctCompilerProbeModule(
        ClangRecordModelBuilder recordBuilder,
        IOptions<OcctGenerationOptions> options,
        IVcpkgEnvironment vcpkgEnvironment)
    {
        _recordBuilder = recordBuilder;
        _options = options;
        _vcpkgEnvironment = vcpkgEnvironment;
    }

    /// <inheritdoc />
    protected override async Task<bool> ExecuteAsync(
        IModuleContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var triplet = _options.Value.GetTriplet();
        var vcpkgRoot = _vcpkgEnvironment.GetRoot();
        var libraryFolder = Path.Combine(vcpkgRoot, "installed", triplet, "lib");
        var windowsLibraries = OperatingSystem.IsWindows()
            ? Directory.EnumerateFiles(libraryFolder, "TK*.lib").Order(StringComparer.Ordinal).ToArray()
            : [];
        var dependencyIncludes = BindingCMakeProjectEmitter.QuoteArgument(_vcpkgEnvironment.GetIncludeFolder(triplet));
        var probeOptions = new NativeCompilerProbeOptions()
        {
            TempDirectoryPrefix = "TedToolkit.CppBindings.Occt.Probe.",
            Preamble = ProbePreamble,
            CppVersion = _options.Value.CppVersion,
            RuntimeIdentifier = _options.Value.RuntimeIdentifier,
            IncludeDirectories =
            [
                _vcpkgEnvironment.GetOcctIncludeFolder(triplet),
                _vcpkgEnvironment.GetIncludeFolder(triplet),
            ],
            CommandLineArgs = _options.Value.CommandLineArgs,
            WindowsLinkLibraries = windowsLibraries,
            WindowsRuntimeBinDirectory = Path.Combine(vcpkgRoot, "installed", triplet, "bin"),
            UnixCMakeDefinition = new(
                "OcctCompilerProbe",
                "probe",
                _options.Value.CppVersion,
                [new("OpenCASCADE", "CONFIG REQUIRED", _options.Value.NativeLibraryVersion),],
                includeDirectories: ["\"${OpenCASCADE_INCLUDE_DIR}\"", dependencyIncludes,],
                linkLibraries: ["${OpenCASCADE_LIBRARIES}",],
                targetProperties: [new("RUNTIME_OUTPUT_DIRECTORY", "\"${CMAKE_CURRENT_SOURCE_DIR}\""),]),
            VcpkgRoot = vcpkgRoot,
            Triplet = triplet,
            UnsupportedNativeExports = UnsupportedNativeExports,
            CanGenerateImplicitDestructor = OcctClangPolicy.CanGenerateImplicitDestructor,
            CanGenerateImplicitValueDestructor = OcctClangPolicy.CanGenerateImplicitValueDestructor,
        };
        await NativeCompilerProbe.ExecuteAsync(
                _recordBuilder.NativePreparationRecords,
                probeOptions,
                cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Validates probe rows and completes the corresponding records using OCCT rules.
    /// </summary>
    /// <param name="records">The records in probe order.</param>
    /// <param name="output">The probe process output.</param>
    /// <param name="verifyParsedAlignment">Whether parsed alignment must match the native compiler.</param>
    /// <param name="runtimeIdentifier">The native target runtime.</param>
    internal static void CompleteRecords(
        RecordModel[] records,
        string output,
        bool verifyParsedAlignment = false,
        string runtimeIdentifier = "win-x64")
    {
        NativeCompilerProbe.CompleteRecords(
            records,
            output,
            verifyParsedAlignment,
            runtimeIdentifier,
            UnsupportedNativeExports,
            OcctClangPolicy.CanGenerateImplicitDestructor,
            OcctClangPolicy.CanGenerateImplicitValueDestructor);
    }

    private static HashSet<string> LoadUnsupportedNativeExports()
    {
        const string resourceName =
            "TedToolkit.CppBindings.Occt.Generator.Resources.UnsupportedNativeExports.txt";
        using var stream = typeof(OcctCompilerProbeModule).Assembly.GetManifestResourceStream(resourceName)
                           ?? throw new InvalidOperationException(
                               $"Embedded resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split(['\r', '\n',], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
    }
}