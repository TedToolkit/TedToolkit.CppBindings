// -----------------------------------------------------------------------
// <copyright file="ClangHeaderCollector.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Resolves native declaring headers, transitive include requirements, and Unix SDK header ownership.
/// </summary>
/// <param name="policy">The library record policy.</param>
internal sealed class ClangHeaderCollector(ClangRecordPolicy policy)
{
    private Dictionary<string, string>? _unixHeaderOwners;

    /// <summary>
    /// Resolves the includable native header name for a Clang declaration path.
    /// </summary>
    /// <param name="declaration">The declaration whose translation unit supplies include stacks.</param>
    /// <param name="path">The physical file path of the declaration.</param>
    /// <returns>The normalized header filename.</returns>
    internal string GetNativeHeader(Decl declaration, string path)
    {
        if (policy.RuntimeIdentifier is "linux-x64" or "osx-arm64")
        {
            _unixHeaderOwners ??= FindUnixHeaderOwners(declaration.TranslationUnit.Handle);
            if (_unixHeaderOwners.TryGetValue(path, out var owner))
            {
                return owner;
            }
        }

        return Path.GetFileName(path);
    }

    /// <summary>
    /// Collects all native headers required by a single Clang type.
    /// </summary>
    /// <param name="type">The Clang type.</param>
    /// <returns>The required header filenames.</returns>
    internal IReadOnlyList<string> GetRequiredHeaders(ClangSharp.Type type)
    {
        var headers = new HashSet<string>(StringComparer.Ordinal);
        CollectRequiredHeaders(type, headers, [], []);
        return [.. headers,];
    }

    /// <summary>
    /// Collects all native headers required to compile wrappers for a record declaration.
    /// </summary>
    /// <param name="record">The record declaration.</param>
    /// <returns>The sorted required header filenames.</returns>
    internal string[] GetNativeRequiredHeaders(CXXRecordDecl record)
    {
        var headers = new HashSet<string>(StringComparer.Ordinal);
        policy.CollectExtraRequiredHeaders?.Invoke(record, headers);
        if (record is ClassTemplateSpecializationDecl specialization)
        {
            foreach (var argument in specialization.TemplateArgs)
            {
                CollectRequiredHeaders(argument, headers, [], []);
            }
        }

        foreach (var field in record.Fields)
        {
            headers.UnionWith(GetRequiredHeaders(field.Type));
        }

        foreach (var method in record.Methods)
        {
            headers.UnionWith(GetRequiredHeaders(method.ReturnType));
            foreach (var parameter in method.Parameters)
            {
                headers.UnionWith(GetRequiredHeaders(parameter.Type));
            }
        }

        return headers.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Shares the union of required headers across all records declared in the same source header.
    /// </summary>
    /// <param name="records">The registered record models.</param>
    internal static void ShareHeaderRequirements(IEnumerable<RecordModel> records)
    {
        foreach (var models in records.GroupBy(static model => model.SourceHeader, StringComparer.Ordinal))
        {
            var requiredHeaders = models
                .SelectMany(static model => model.NativeRequiredHeaders)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            foreach (var model in models)
            {
                model.NativeRequiredHeaders = requiredHeaders;
            }
        }
    }

    private void CollectRequiredHeaders(
        ClangSharp.Type? type,
        HashSet<string> headers,
        HashSet<CXType> visitedTypes,
        HashSet<CXCursor> visitedDecls)
    {
        if (type is null)
        {
            return;
        }

        type = type.CanonicalType;
        if (!visitedTypes.Add(type.Handle))
        {
            return;
        }

        switch (type)
        {
            case PointerType or LValueReferenceType or RValueReferenceType:
                CollectRequiredHeaders(type.PointeeType, headers, visitedTypes, visitedDecls);
                return;

            case TemplateSpecializationType templateSpecializationType:
                foreach (var templateArgument in templateSpecializationType.Args)
                {
                    CollectRequiredHeaders(templateArgument, headers, visitedTypes, visitedDecls);
                }

                break;
        }

        if (type.TryGetEnumDecl(out var enumDecl))
        {
            AddHeader(enumDecl, headers, visitedDecls);
            return;
        }

        if (type.AsCXXRecordDecl is { } declaration)
        {
            var recordDecl = declaration.Definition ?? declaration;
            AddHeader(recordDecl, headers, visitedDecls);
            if (recordDecl is ClassTemplateSpecializationDecl specialization)
            {
                foreach (var templateArgument in specialization.TemplateArgs)
                {
                    CollectRequiredHeaders(templateArgument, headers, visitedTypes, visitedDecls);
                }
            }
        }
    }

    private void CollectRequiredHeaders(
        TemplateArgument templateArgument,
        HashSet<string> headers,
        HashSet<CXType> visitedTypes,
        HashSet<CXCursor> visitedDecls)
    {
        switch (templateArgument.Kind)
        {
            case CXTemplateArgumentKind.CXTemplateArgumentKind_Type:
                CollectRequiredHeaders(templateArgument.AsType, headers, visitedTypes, visitedDecls);
                break;

            case CXTemplateArgumentKind.CXTemplateArgumentKind_Declaration:
                AddHeader(templateArgument.AsDecl, headers, visitedDecls);
                break;

            case CXTemplateArgumentKind.CXTemplateArgumentKind_NullPtr:
                CollectRequiredHeaders(templateArgument.NullPtrType, headers, visitedTypes, visitedDecls);
                break;
        }
    }

    private void AddHeader(Decl decl, HashSet<string> headers, HashSet<CXCursor> visitedDecls)
    {
        if (!visitedDecls.Add(decl.Handle))
        {
            return;
        }

        var path = decl.Handle.GetLocationPath();
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var header = GetNativeHeader(decl, path);
        _ = headers.Add(string.Equals(header, "winnt.h", StringComparison.OrdinalIgnoreCase)
            ? "Windows.h"
            : header);
    }

    private unsafe Dictionary<string, string> FindUnixHeaderOwners(CXTranslationUnit unit)
    {
        var includeRootRaw = policy.GetLibraryIncludeRoot?.Invoke();
        if (string.IsNullOrEmpty(includeRootRaw))
        {
            return [];
        }

        var includeRoot = Path.TrimEndingDirectorySeparator(includeRootRaw);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        unit.GetInclusions((file, stack, depth, _) =>
        {
            using var includedFile = ((CXFile)file).Name;
            var path = includedFile.CString;
            if (IsLibraryHeader(path))
            {
                return;
            }

            // SDK internals are reached through the public library header that brought them into the translation unit.
            for (var index = 0u; index < depth; index++)
            {
                stack[index].GetFileLocation(out var includingFile, out uint _, out uint _, out uint _);
                using var includingName = includingFile.Name;
                var includingPath = includingName.CString;
                if (IsLibraryHeader(includingPath))
                {
                    owners.TryAdd(path, Path.GetFileName(includingPath));
                    break;
                }
            }
        }, default);
        return owners;

        bool IsLibraryHeader(string path)
        {
            return string.Equals(Path.GetDirectoryName(path), includeRoot, StringComparison.Ordinal);
        }
    }
}