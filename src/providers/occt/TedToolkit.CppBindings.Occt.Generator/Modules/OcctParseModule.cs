// -----------------------------------------------------------------------
// <copyright file="OcctParseModule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Text;

using ClangSharp;
using ClangSharp.Interop;

using Microsoft.Extensions.Options;

using ModularPipelines.Context;
using ModularPipelines.Modules;

using TedToolkit.CppBindings.Generator.Clang;
using TedToolkit.CppBindings.Occt.Generator.Services.Interfaces;
using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Occt.Generator;

/// <summary>
/// Parses the OCCT headers into a translation unit and feeds declarations into the shared Clang model builder.
/// </summary>
public sealed class OcctParseModule : Module<bool>
{
    private const string RelayFileName = "main.cpp";

    private readonly Action<CXXRecordDecl> _addRecord;

    private readonly Action<EnumDecl> _addEnum;

    private readonly IOptions<OcctGenerationOptions> _generationOptions;

    private readonly Func<string>? _resolveDefaultTriplet;

    private readonly IVcpkgEnvironment _vcpkgEnvironment;

    /// <summary>
    /// Initializes a new instance of the <see cref="OcctParseModule"/> class.
    /// </summary>
    /// <param name="recordBuilder">The shared Clang record model builder.</param>
    /// <param name="generationOptions">The generation options.</param>
    /// <param name="vcpkgEnvironment">The vcpkg environment service.</param>
    /// <param name="resolveDefaultTriplet">Optional default triplet resolver.</param>
    internal OcctParseModule(
        ClangRecordModelBuilder recordBuilder,
        IOptions<OcctGenerationOptions> generationOptions,
        IVcpkgEnvironment vcpkgEnvironment,
        Func<string>? resolveDefaultTriplet = null)
        : this(
            record => _ = recordBuilder.Add(record),
            recordBuilder.Add,
            generationOptions,
            vcpkgEnvironment,
            resolveDefaultTriplet)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OcctParseModule"/> class with custom declaration sinks.
    /// </summary>
    /// <param name="addRecord">Callback invoked for each selected record declaration.</param>
    /// <param name="addEnum">Callback invoked for each selected enum declaration.</param>
    /// <param name="generationOptions">The generation options.</param>
    /// <param name="vcpkgEnvironment">The vcpkg environment service.</param>
    /// <param name="resolveDefaultTriplet">Optional default triplet resolver.</param>
    internal OcctParseModule(
        Action<CXXRecordDecl> addRecord,
        Action<EnumDecl> addEnum,
        IOptions<OcctGenerationOptions> generationOptions,
        IVcpkgEnvironment vcpkgEnvironment,
        Func<string>? resolveDefaultTriplet = null)
    {
        _addRecord = addRecord;
        _addEnum = addEnum;
        _generationOptions = generationOptions;
        _vcpkgEnvironment = vcpkgEnvironment;
        _resolveDefaultTriplet = resolveDefaultTriplet;
    }

    /// <inheritdoc />
    protected override async Task<bool> ExecuteAsync(
        IModuleContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var triplet = _generationOptions.Value.GetTriplet(_resolveDefaultTriplet);

        var declarationsToInclude = _generationOptions.Value.DeclOptions;
        if (!_generationOptions.Value.GenerateAllPublicHeaders && declarationsToInclude.Count is 0)
        {
            throw new InvalidOperationException("At least one target declaration is required.");
        }

        var content = _generationOptions.Value.GenerateAllPublicHeaders
            ? GetAllPublicHeaderContent(triplet)
            : await _vcpkgEnvironment
                .GetIncludingHeaderContentAsync(triplet, declarationsToInclude, cancellationToken)
                .ConfigureAwait(false);
        var args = CreateCommandLineArgs(triplet);
        using var parsed = ClangTranslationUnitParser.Parse(
            RelayFileName,
            content,
            CollectionsMarshal.AsSpan(args),
            CXTranslationUnit_Flags.CXTranslationUnit_None,
            "Clang parsing failed.",
            context.Logger);

        var declarations = parsed.Unit.TranslationUnitDecl.CursorChildren.OfType<CXXRecordDecl>().ToArray();
        if (_generationOptions.Value.GenerateAllPublicHeaders)
        {
            var occtIncludeRoot = _vcpkgEnvironment.GetOcctIncludeFolder(triplet);
            foreach (var definition in declarations
                         .Select(static declaration => declaration.Definition)
                         .OfType<CXXRecordDecl>()
                         .Where(definition => IsDeclaredBelow(definition.Handle, occtIncludeRoot)
                                              && HasConcreteLayout(definition)
                                              && IsPubliclyNameable(definition))
                         .DistinctBy(static definition => definition.CanonicalDecl.Handle))
            {
                _addRecord(definition);
            }

            foreach (var enumDeclaration in parsed.Unit.TranslationUnitDecl.CursorChildren
                         .OfType<EnumDecl>()
                         .Where(declaration => IsDeclaredBelow(declaration.Handle, occtIncludeRoot)
                                               && IsPubliclyNameable(declaration)))
            {
                _addEnum(enumDeclaration);
            }

            return true;
        }

        var targets = _generationOptions.Value.DeclOptions
            .Select(static declaration => declaration.FileName)
            .Distinct(StringComparer.Ordinal);
        var resolvedDefinitions = new List<CXXRecordDecl>();
        foreach (var target in targets)
        {
            var definition = declarations
                .Where(declaration => string.Equals(declaration.Name, target, StringComparison.Ordinal))
                .Select(static declaration => declaration.Definition)
                .OfType<CXXRecordDecl>()
                .FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"Requested declaration '{target}' was not defined by its selected public header.");
            resolvedDefinitions.Add(definition);
        }

        foreach (var definition in resolvedDefinitions)
        {
            _addRecord(definition);
        }

        return true;
    }

    private List<string> CreateCommandLineArgs(string triplet)
    {
        return new(_generationOptions.Value.CommandLineArgs)
        {
            $"-std=c++{_generationOptions.Value.CppVersion}",
            "-x",
            "c++",
            "-I" + _vcpkgEnvironment.GetOcctIncludeFolder(triplet),
            "-I" + _vcpkgEnvironment.GetIncludeFolder(triplet),
        };
    }

    private static bool IsDeclaredBelow(CXCursor declaration, string root)
    {
        clang.getCursorLocation(declaration).GetFileLocation(out var file, out _, out _, out _);
        var path = file.Name.CString;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
               && path.Length > root.Length
               && (path[root.Length] is '\\' or '/')
               && path.EndsWith(".hxx", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasConcreteLayout(CXXRecordDecl declaration)
    {
        var type = clang.getCanonicalType(declaration.TypeForDecl.Handle);
        return clang.Type_getSizeOf(type) >= 0;
    }

    private static bool IsPubliclyNameable(CXXRecordDecl declaration)
    {
        var parentKind = clang.getCursorSemanticParent(declaration.Handle).kind;
        return parentKind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace
               && !string.IsNullOrWhiteSpace(declaration.Name)
               && !declaration.TypeForDecl.AsString.Contains("(unnamed", StringComparison.Ordinal);
    }

    private static bool IsPubliclyNameable(EnumDecl declaration)
    {
        var parentKind = clang.getCursorSemanticParent(declaration.Handle).kind;
        return parentKind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace
               && !string.IsNullOrWhiteSpace(declaration.Name)
               && !declaration.TypeForDecl.AsString.Contains("(unnamed", StringComparison.Ordinal)
               && !declaration.TypeForDecl.AsString.Contains("(anonymous", StringComparison.Ordinal);
    }

    private string GetAllPublicHeaderContent(string triplet)
    {
        var includeRoot = _vcpkgEnvironment.GetOcctIncludeFolder(triplet);
        var headerPaths = Directory.EnumerateFiles(includeRoot, "*.hxx")
            .Order(StringComparer.Ordinal)
            .ToArray();
        var availableHeaders = Directory.EnumerateFiles(includeRoot)
            .Select(static path => Path.GetFileName(path)!)
            .ToHashSet(StringComparer.Ordinal);
        var dependencies = headerPaths.ToDictionary(
            static path => Path.GetFileName(path)!,
            GetOcctHeaderDependencies,
            StringComparer.Ordinal);
        var excludedHeaders = dependencies
            .Where(pair => pair.Value.Any(dependency => !availableHeaders.Contains(dependency)))
            .Select(static pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
        _ = excludedHeaders.Add("MathLin_Jacobi.hxx");
        _ = excludedHeaders.Add("OpenGl_GLESExtensions.hxx");
        while (dependencies
               .Where(pair => !excludedHeaders.Contains(pair.Key)
                              && pair.Value.Any(excludedHeaders.Contains))
               .Select(static pair => pair.Key)
               .Any(excludedHeaders.Add))
        {
        }

        var runtimeIdentifier = _generationOptions.Value.RuntimeIdentifier;
        if (runtimeIdentifier is "linux-x64" or "osx-arm64")
        {
            // Filter relay roots so Clang still handles conditional includes in portable headers.
            excludedHeaders.UnionWith(dependencies.Keys.Where(header =>
                header == "OSD_WNT.hxx"
                || header.StartsWith("WNT_", StringComparison.Ordinal)
                || (runtimeIdentifier == "linux-x64" && header.StartsWith("Cocoa_", StringComparison.Ordinal))));
        }

        var outputDirectory = _generationOptions.Value.CppFolder.TrimEndingDirectorySeparator();
        var reportDirectory = outputDirectory.Parent ?? outputDirectory;
        var reportPath = reportDirectory / new FileName("unsupported-headers.txt");
        reportPath.WriteAllLines(excludedHeaders.Order(StringComparer.Ordinal));

        var builder = new StringBuilder();
        foreach (var path in headerPaths.Where(path => !excludedHeaders.Contains(Path.GetFileName(path)!)))
        {
            _ = builder.Append("#include <")
                .Append(Path.GetFileName(path))
                .AppendLine(">");
        }

        return builder.ToString();
    }

    private static List<string> GetOcctHeaderDependencies(string path)
    {
        var dependencies = new List<string>();
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.TrimStart();
            if (!trimmed.StartsWith("#include", StringComparison.Ordinal))
            {
                continue;
            }

            var start = trimmed.IndexOfAny(['<', '"',]);
            if (start < 0)
            {
                continue;
            }

            var terminator = trimmed[start] is '<' ? '>' : '"';
            var end = trimmed.IndexOf(terminator, start + 1, StringComparison.Ordinal);
            if (end > start)
            {
                var dependency = trimmed[(start + 1)..end];
                if (IsOcctIncludeFile(dependency))
                {
                    dependencies.Add(dependency);
                }
            }
        }

        return dependencies;
    }

    private static bool IsOcctIncludeFile(string path)
    {
        return path.EndsWith(".hxx", StringComparison.Ordinal)
               || path.EndsWith(".pxx", StringComparison.Ordinal)
               || path.EndsWith(".lxx", StringComparison.Ordinal)
               || path.EndsWith(".gxx", StringComparison.Ordinal);
    }
}