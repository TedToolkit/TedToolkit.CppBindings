// -----------------------------------------------------------------------
// <copyright file="OcctClangPolicy.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text.RegularExpressions;

using ClangSharp;

using TedToolkit.CppBindings.Generator.Clang;
using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Occt.Generator.Services;

/// <summary>
/// Supplies OCCT-specific Clang parsing, header, and template-instantiation rules on top of Shared.
/// </summary>
internal static class OcctClangPolicy
{
    private static readonly Regex NativeIdentifierRegex = new("[A-Za-z_][A-Za-z0-9_]*");

    /// <summary>
    /// Gets the OCCT intrusive smart-pointer template prefixes.
    /// </summary>
    internal static IReadOnlyList<string> HandlePrefixes { get; } = ["opencascade::handle<", "occ::handle<",];

    /// <summary>
    /// Creates the ordered Clang type rules for OCCT headers.
    /// </summary>
    /// <returns>The ordered type rules.</returns>
    internal static IClangTypeRule[] CreateTypeRules()
    {
        return
        [
            new IntrusiveHandleTypeRule(HandlePrefixes, "global::TedToolkit.CppBindings.Occt.handle"),
            new Utf8StringTypeRule(),
        ];
    }

    /// <summary>
    /// Creates the OCCT <see cref="ClangRecordPolicy"/> for a generation run.
    /// </summary>
    /// <param name="options">The OCCT generation options.</param>
    /// <param name="getOcctIncludeFolder">Resolves the installed OCCT include directory.</param>
    /// <returns>The OCCT record policy.</returns>
    internal static ClangRecordPolicy CreateRecordPolicy(
        OcctGenerationOptions options,
        Func<string?> getOcctIncludeFolder)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(getOcctIncludeFolder);
        return new()
        {
            RuntimeIdentifier = options.RuntimeIdentifier,
            GetLibraryIncludeRoot = getOcctIncludeFolder,
            FieldFilter = options.FieldTypeToGenerate,
            IntrusiveHandlePrefixes = HandlePrefixes,
            IntrusiveRootCppTypeName = "Standard_Transient",
            PlacementAllocatorTypeHint = "Allocator",
            CollectExtraRequiredHeaders = (record, headers) =>
                CollectOcctExtraHeaders(record, headers, getOcctIncludeFolder),
            IsInstantiableTemplateMember = IsInstantiableOcctTemplateMember,
        };
    }

    /// <summary>
    /// Determines whether an implicit <c>DELETE</c> wrapper may be synthesized for an owned OCCT record.
    /// </summary>
    /// <param name="record">The candidate record.</param>
    /// <returns><see langword="true"/> when synthesis is safe.</returns>
    internal static bool CanGenerateImplicitDestructor(RecordModel record)
    {
        return !record.Type.CppTypeName.StartsWith(
            "std::unique_ptr<Geom_OsculatingSurface",
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Determines whether an implicit <c>VALUE_DELETE</c> wrapper may be synthesized for an intrusive OCCT record.
    /// </summary>
    /// <param name="record">The candidate record.</param>
    /// <param name="runtimeIdentifier">The target runtime identifier.</param>
    /// <returns><see langword="true"/> when synthesis is safe.</returns>
    internal static bool CanGenerateImplicitValueDestructor(RecordModel record, string runtimeIdentifier)
    {
        // OCCT 8.0.1 defines BRepGraph_CacheMesh::Slot only inside the implementation.
        // Unix Clang needs that definition to instantiate the explicit destructor call.
        return runtimeIdentifier is not ("linux-x64" or "osx-arm64")
               || record.Type.CppTypeName != "BRepGraph_CacheMesh";
    }

    private static readonly (string Marker, string Header)[] PrerequisiteHeaders =
    [
        ("OCCT_DUMP_", "Standard_Dump.hxx"),
        ("NCollection_List<TopoDS_Shape>", "TopoDS_Shape.hxx"),
        ("TopoDS_TShape.hxx", "TopoDS_Shape.hxx"),
        ("XCAFDoc_AssemblyIterator.hxx", "TDF_Label.hxx"),
    ];

    private static void CollectOcctExtraHeaders(
        CXXRecordDecl record,
        HashSet<string> headers,
        Func<string?> getOcctIncludeFolder)
    {
        record.Location.GetFileLocation(out var file, out _, out _, out _);
        var sourceHeader = file.Name.CString;
        if (File.Exists(sourceHeader))
        {
            var source = File.ReadAllText(sourceHeader);
            foreach (var (marker, header) in PrerequisiteHeaders)
            {
                if (source.Contains(marker, StringComparison.Ordinal))
                {
                    _ = headers.Add(header);
                }
            }
        }

        var includeFolder = getOcctIncludeFolder();
        if (string.IsNullOrEmpty(includeFolder))
        {
            return;
        }

        foreach (Match match in NativeIdentifierRegex.Matches(record.TypeForDecl.AsString))
        {
            var header = match.Value + ".hxx";
            if (File.Exists(Path.Combine(includeFolder, header)))
            {
                _ = headers.Add(header);
            }
        }
    }

    private static bool IsInstantiableOcctTemplateMember(
        CXXRecordDecl record,
        string cppTypeName,
        MethodModel method)
    {
        if (cppTypeName is "IntPolyh_Array<IntPolyh_Edge>" or "IntPolyh_Array<IntPolyh_Triangle>")
        {
            return method.MethodName is not "Dump" || method.Parameters.Count is not 0;
        }

        if ((cppTypeName is "NCollection_CellFilter<BRepExtrema_VertexInspector>" && method.MethodName is "Remove")
            || (cppTypeName is "NCollection_Vec3<unsigned long>" or "NCollection_Vec3<unsigned long long>"
                && method.MethodName is "cwiseAbs")
            || (cppTypeName is "BVH_PairTraverse<double, 3>" && method.MethodName is "Select"
                && method.Parameters.Count is 0)
            || (cppTypeName.StartsWith("std::unique_ptr<Geom_OsculatingSurface", StringComparison.Ordinal)
                && method.Type is MethodModelType.DELETE))
        {
            return false;
        }

        var variantPrefix = method.NativeMethodName switch
        {
            "swap" => "std::variant<",
            "__swap" => "std::__variant_detail::__impl<",
            _ => null,
        };
        if (variantPrefix is not null && cppTypeName.StartsWith(variantPrefix, StringComparison.Ordinal))
        {
            var arguments = cppTypeName.AsSpan(variantPrefix.Length);
            if (arguments.StartsWith("std::monostate, Geom2dGridEval_", StringComparison.Ordinal)
                || arguments.StartsWith("std::monostate, GeomBndLib_", StringComparison.Ordinal)
                || arguments.StartsWith("std::monostate, GeomGridEval_", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return cppTypeName is not "NCollection_Sequence<CSLib_Class2d>"
            || (method.MethodName is not ("Assign" or "SetValue")
                && (method.MethodName is not ("Append" or "Prepend" or "InsertBefore" or "InsertAfter")
                    || !method.Parameters.Any(parameter => parameter.Type.CppValueTypeName == cppTypeName)));
    }
}