// -----------------------------------------------------------------------
// <copyright file="NativeCompilerProbe.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics;
using System.Globalization;
using System.Text;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Compiles and executes a native C++ traits probe to verify record layouts and classify ownership semantics.
/// </summary>
public static class NativeCompilerProbe
{
    /// <summary>
    /// Executes the native traits probe for the supplied records and completes their layout and ownership facts.
    /// </summary>
    /// <param name="records">The records to probe.</param>
    /// <param name="options">The probe compiler and policy options.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the probe operation.</returns>
    public static async Task ExecuteAsync(
        IEnumerable<RecordModel> records,
        NativeCompilerProbeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(options);
        var ordered = records
            .OrderBy(static record => record.Type.CppTypeName, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length is 0)
        {
            return;
        }

        var temporaryDirectory = Directory.CreateTempSubdirectory(options.TempDirectoryPrefix);
        try
        {
            var sourcePath = Path.Combine(temporaryDirectory.FullName, "probe.cpp");
            var executablePath = Path.Combine(
                temporaryDirectory.FullName,
                OperatingSystem.IsWindows() ? "probe.exe" : "probe");
            await File.WriteAllTextAsync(sourcePath, CreateSource(ordered, options.Preamble), cancellationToken)
                .ConfigureAwait(false);
            await CompileAsync(sourcePath, executablePath, options, cancellationToken).ConfigureAwait(false);
            var output = await RunAsync(executablePath, options, cancellationToken).ConfigureAwait(false);
            CompleteRecords(
                ordered,
                output,
                verifyParsedAlignment: !OperatingSystem.IsWindows(),
                runtimeIdentifier: options.RuntimeIdentifier,
                unsupportedNativeExports: options.UnsupportedNativeExports,
                canGenerateImplicitDestructor: options.CanGenerateImplicitDestructor,
                canGenerateImplicitValueDestructor: options.CanGenerateImplicitValueDestructor);
        }
        finally
        {
            temporaryDirectory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Validates probe output rows and completes record alignment, ownership kind, and implicit lifecycle exports.
    /// </summary>
    /// <param name="records">The records in probe order.</param>
    /// <param name="output">The tab-delimited probe process output.</param>
    /// <param name="verifyParsedAlignment">Whether parsed alignment must match the native compiler.</param>
    /// <param name="runtimeIdentifier">The target runtime identifier.</param>
    /// <param name="unsupportedNativeExports">Optional export names to drop from completed records.</param>
    /// <param name="canGenerateImplicitDestructor">Optional predicate allowing implicit owned destructors.</param>
    /// <param name="canGenerateImplicitValueDestructor">Optional predicate allowing implicit value destructors on intrusive records.</param>
    /// <exception cref="InvalidOperationException">
    /// The output is incomplete, malformed, duplicated, or disagrees with parsed layout evidence.
    /// </exception>
    public static void CompleteRecords(
        RecordModel[] records,
        string output,
        bool verifyParsedAlignment = false,
        string runtimeIdentifier = "win-x64",
        IReadOnlySet<string>? unsupportedNativeExports = null,
        Func<RecordModel, bool>? canGenerateImplicitDestructor = null,
        Func<RecordModel, string, bool>? canGenerateImplicitValueDestructor = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(output);
        var lines = output.Split(['\r', '\n',], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != records.Length)
        {
            throw new InvalidOperationException(
                $"Native compiler probe returned {lines.Length} records; expected {records.Length}.");
        }

        var observed = new bool[records.Length];
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length is not 6
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || index < 0
                || index >= records.Length
                || observed[index]
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size)
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var alignment)
                || !TryParseBoolean(parts[3], out var triviallyCopyable)
                || !TryParseBoolean(parts[4], out var triviallyDestructible)
                || !TryParseBoolean(parts[5], out var isDestructible))
            {
                throw new InvalidOperationException($"Invalid native compiler probe row: '{line}'.");
            }

            var record = records[index];
            if (size != record.Size || alignment < 1 || (verifyParsedAlignment && alignment != record.Alignment))
            {
                throw new InvalidOperationException(
                    $"Native compiler probe disagrees with parsed layout for '{record.Type.CppTypeName}': "
                    + $"size {size}/{record.Size}, alignment {alignment}/{record.Alignment}.");
            }

            record.Alignment = alignment;
            record.ObjectKind = GetObjectKind(record, triviallyCopyable, triviallyDestructible);
            if (record.ObjectKind is NativeObjectKind.Value)
            {
                record.MethodModels = record.MethodModels
                    .Where(static method => method.Type is not MethodModelType.DELETE)
                    .ToArray();
                NativeExportNameBuilder.Assign(record);
            }
            else if (record.ObjectKind is NativeObjectKind.Owned
                     && isDestructible
                     && (canGenerateImplicitDestructor?.Invoke(record) ?? true)
                     && !record.MethodModels.Any(static method => method.Type is MethodModelType.DELETE))
            {
                record.MethodModels =
                [
                    .. record.MethodModels,
                    CreateImplicitDestructor(),
                ];
                NativeExportNameBuilder.Assign(record);
            }
            else if (record.ObjectKind is NativeObjectKind.IntrusiveHandle
                     && isDestructible
                     && (canGenerateImplicitValueDestructor?.Invoke(record, runtimeIdentifier) ?? true)
                     && !record.MethodModels.Any(static method =>
                         method.Type is MethodModelType.VALUE_DELETE))
            {
                record.MethodModels =
                [
                    .. record.MethodModels,
                    CreateImplicitDestructor(MethodModelType.VALUE_DELETE),
                ];
                NativeExportNameBuilder.Assign(record);
            }

            observed[index] = true;
        }

        AddHandleReleaseOperations(records);
        if (unsupportedNativeExports is { Count: > 0, })
        {
            foreach (var record in records)
            {
                record.MethodModels = record.MethodModels
                    .Where(method => !unsupportedNativeExports.Contains(method.NativeExportName))
                    .ToArray();
            }
        }
    }

    private static string CreateSource(RecordModel[] records, string preamble)
    {
        var builder = new StringBuilder("#include <cstddef>\n#include <iostream>\n#include <type_traits>\n");
        if (!string.IsNullOrEmpty(preamble))
        {
            _ = builder.Append(preamble);
            if (preamble[^1] is not '\n')
            {
                _ = builder.Append('\n');
            }
        }

        foreach (var header in records.Select(static record => record.SourceHeader).Distinct(StringComparer.Ordinal))
        {
            _ = builder.Append("#include <").Append(header).Append(">\n");
        }

        _ = builder.Append("\nint main()\n{\n");
        for (var index = 0; index < records.Length; index++)
        {
            var type = records[index].Type.CppTypeName;
            _ = builder.Append("    std::cout << ").Append(index).Append(" << '\\t' << sizeof(")
                .Append(type).Append(") << '\\t' << alignof(").Append(type)
                .Append(") << '\\t' << std::is_trivially_copyable_v<").Append(type)
                .Append("> << '\\t' << std::is_trivially_destructible_v<").Append(type)
                .Append("> << '\\t' << std::is_destructible_v<").Append(type)
                .Append("> << '\\n';\n");
        }

        return builder.Append("    return 0;\n}\n").ToString();
    }

    private static async Task CompileAsync(
        string sourcePath,
        string executablePath,
        NativeCompilerProbeOptions options,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            await CompileUnixAsync(sourcePath, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        var startInfo = CreateStartInfo("clang++");
        startInfo.ArgumentList.Add($"-std=c++{options.CppVersion}");
        foreach (var includeDirectory in options.IncludeDirectories)
        {
            startInfo.ArgumentList.Add("-I" + includeDirectory);
        }

        foreach (var argument in options.CommandLineArgs)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add(sourcePath);
        foreach (var library in options.WindowsLinkLibraries)
        {
            startInfo.ArgumentList.Add(library);
        }

        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(executablePath);
        _ = await RunProcessAsync(startInfo, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CompileUnixAsync(
        string sourcePath,
        NativeCompilerProbeOptions options,
        CancellationToken cancellationToken)
    {
        var definition = options.UnixCMakeDefinition
            ?? throw new InvalidOperationException("A Unix CMake project definition is required for non-Windows compiler probes.");
        var sourceDirectory = Path.GetDirectoryName(sourcePath)!;
        var buildDirectory = Path.Combine(sourceDirectory, "build");
        var source = BindingCMakeProjectEmitter.RenderExecutable(definition, ["probe.cpp",]);
        await File.WriteAllTextAsync(Path.Combine(sourceDirectory, "CMakeLists.txt"), source, cancellationToken)
            .ConfigureAwait(false);

        var configure = CreateStartInfo("cmake");
        string[] arguments =
        [
            "-S", sourceDirectory, "-B", buildDirectory, "-G", "Ninja",
            "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_CXX_COMPILER=clang++", "-DVCPKG_MANIFEST_MODE=OFF",
        ];
        foreach (var argument in arguments)
        {
            configure.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(options.VcpkgRoot))
        {
            configure.ArgumentList.Add(
                "-DCMAKE_TOOLCHAIN_FILE=" + Path.Combine(options.VcpkgRoot, "scripts", "buildsystems", "vcpkg.cmake"));
        }

        if (!string.IsNullOrWhiteSpace(options.Triplet))
        {
            configure.ArgumentList.Add("-DVCPKG_TARGET_TRIPLET=" + options.Triplet);
            if (options.Triplet == "arm64-osx")
            {
                configure.ArgumentList.Add("-DCMAKE_OSX_DEPLOYMENT_TARGET=15.0");
            }
        }

        _ = await RunProcessAsync(configure, cancellationToken).ConfigureAwait(false);
        var build = CreateStartInfo("cmake");
        build.ArgumentList.Add("--build");
        build.ArgumentList.Add(buildDirectory);
        _ = await RunProcessAsync(build, cancellationToken).ConfigureAwait(false);
    }

    private static Task<string> RunAsync(
        string executablePath,
        NativeCompilerProbeOptions options,
        in CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(executablePath);
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(options.WindowsRuntimeBinDirectory))
        {
            startInfo.Environment["PATH"] = options.WindowsRuntimeBinDirectory
                + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        return RunProcessAsync(startInfo, cancellationToken);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName)
    {
        return new(fileName)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
    }

    private static async Task<string> RunProcessAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException($"Could not start '{startInfo.FileName}'.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode is not 0)
        {
            throw new InvalidOperationException(
                $"Native compiler probe '{startInfo.FileName}' failed with exit code {process.ExitCode}:"
                + Environment.NewLine + output + Environment.NewLine + error);
        }

        return output;
    }

    private static void AddHandleReleaseOperations(RecordModel[] records)
    {
        var handleTargets = records
            .SelectMany(static record => record.MethodModels)
            .SelectMany(static method => method.Parameters.Select(static parameter => parameter.Type)
                .Prepend(method.ReturnType))
            .Where(static type => type.IsIntrusiveHandle)
            .Select(static type => type.IntrusiveHandleElementCppType)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var record in records.Where(record =>
                     record.ObjectKind is NativeObjectKind.IntrusiveHandle
                     && handleTargets.Contains(record.Type.CppTypeName)
                     && !record.MethodModels.Any(static method =>
                         method.Type is MethodModelType.INTRUSIVE_RELEASE
                             or MethodModelType.DELETE
                             && method.NativeExportName.EndsWith("_Release", StringComparison.Ordinal))))
        {
            record.MethodModels =
            [
                .. record.MethodModels,
                CreateImplicitDestructor(MethodModelType.INTRUSIVE_RELEASE),
            ];
            NativeExportNameBuilder.Assign(record);
        }
    }

    private static MethodModel CreateImplicitDestructor(
        MethodModelType methodType = MethodModelType.DELETE)
    {
        return new()
        {
            DescriptionItems = [],
            ReturnTypeDescriptionItems = [],
            NoExceptions = true,
            IsConst = false,
            IsVolatile = false,
            RefQualifier = "",
            IsStatic = false,
            ReturnType = new()
            {
                CppTypeName = "void",
                CppValueTypeName = "void",
                CSharpPInvokeType = DataType.Void,
                CSharpPublicType = DataType.Void,
            },
            MethodName = "Delete",
            Type = methodType,
            Parameters = [],
        };
    }

    private static NativeObjectKind GetObjectKind(
        RecordModel record,
        bool triviallyCopyable,
        bool triviallyDestructible)
    {
        if (record.UsesIntrusiveReferenceCounting)
        {
            return NativeObjectKind.IntrusiveHandle;
        }

        return triviallyCopyable && triviallyDestructible
            ? NativeObjectKind.Value
            : NativeObjectKind.Owned;
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (value is "0")
        {
            result = false;
            return true;
        }

        if (value is "1")
        {
            result = true;
            return true;
        }

        result = false;
        return false;
    }
}