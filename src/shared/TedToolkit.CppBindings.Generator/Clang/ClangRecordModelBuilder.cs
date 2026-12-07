// -----------------------------------------------------------------------
// <copyright file="ClangRecordModelBuilder.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Builds and caches normalized <see cref="RecordModel"/> and <see cref="EnumModel"/> graphs from parsed Clang AST declarations.
/// </summary>
/// <param name="resolver">The Clang type resolver.</param>
/// <param name="policy">Optional library-specific projection policy.</param>
public sealed class ClangRecordModelBuilder(
    ClangTypeResolver resolver,
    ClangRecordPolicy? policy = null)
{
    private static readonly Regex RefQualifierRegex = new(
        @"\)\s*(?:const\s*)?(?:volatile\s*)?(&&|&)(?:\s*noexcept)?$");

    private readonly ClangTypeResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    private readonly ClangRecordPolicy _policy = policy ?? new();

    private readonly List<EnumModel> _enumModels = [];

    private readonly HashSet<CXCursor> _enumNames = [];

    private readonly Dictionary<CXCursor, RecordModel> _recordNames = [];

    private readonly Dictionary<string, byte[]> _sourceFiles = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> _unsupportedDeclarations = [];

    private Dictionary<string, string>? _unixHeaderOwners;

    private bool _managedTemplateReferencesFinalized;

    private RecordModel[] _managedRecords = [];

    /// <summary>
    /// Gets deterministic admission diagnostics for the completed managed declaration graph.
    /// </summary>
    public IReadOnlyList<string> UnsupportedDeclarations
    {
        get
        {
            return _unsupportedDeclarations;
        }
    }

    /// <summary>
    /// Gets records eligible for native traits probing and layout preparation.
    /// </summary>
    public IEnumerable<RecordModel> NativePreparationRecords
    {
        get
        {
            ShareHeaderRequirements();
            return _recordNames.Values.Where(static record =>
                (record.IsPubliclyAccessible || record.IsRequiredDependency)
                && record.IsClosedTemplateSpecialization
                && !IsAnonymousTypeName(record.Type.CppTypeName));
        }
    }

    /// <summary>
    /// Gets all projected enum models.
    /// </summary>
    public IReadOnlyList<EnumModel> EnumModels
    {
        get
        {
            return _enumModels;
        }
    }

    /// <summary>
    /// Gets the admitted and template-finalized record models ready for managed and native emission.
    /// </summary>
    public IEnumerable<RecordModel> RecordModels
    {
        get
        {
            FinalizeManagedTemplateReferences();
            return _managedRecords;
        }
    }

    /// <summary>
    /// Classifies whether a direct base conversion is address preserving.
    /// </summary>
    /// <param name="directBaseCount">The number of direct bases.</param>
    /// <param name="isVirtual">Whether this direct base is virtual.</param>
    /// <param name="virtualBaseCount">The number of virtual bases in the record.</param>
    /// <returns>The required pointer adjustment strategy.</returns>
    public static PointerAdjustmentKind GetPointerAdjustmentKind(
        int directBaseCount,
        bool isVirtual,
        uint virtualBaseCount)
    {
        return directBaseCount is 1 && !isVirtual && virtualBaseCount is 0
            ? PointerAdjustmentKind.Identity
            : PointerAdjustmentKind.NativeAdjust;
    }

    /// <summary>
    /// Projects and registers a C++ record declaration and its reachable dependencies.
    /// </summary>
    /// <param name="record">The Clang record declaration.</param>
    /// <returns>The cached or newly created record model.</returns>
    /// <exception cref="NotSupportedException">The record's native size cannot be determined.</exception>
    public RecordModel Add(CXXRecordDecl record)
    {
        ArgumentNullException.ThrowIfNull(record);
        record = UnwrapRecord(record.Definition!);

        var key = record.CanonicalDecl.Handle;
        if (_recordNames.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var commentProjection = record.ToCommentProjection();
        var type = clang.getCanonicalType(record.TypeForDecl.Handle);
        var size = clang.Type_getSizeOf(type);
        if (size < 0)
        {
            throw new NotSupportedException($"Can't get size of type ({record.TypeForDecl.AsString})");
        }

        record.Location.GetFileLocation(out var file, out _, out _, out _);
        var projectedType = ApplyRequiredHeaders(
            _resolver.Resolve(record.TypeForDecl).Type,
            record.TypeForDecl);
        var templateProjection = ClangTemplateProjectionHelper.CreateProjection(
            record,
            _resolver,
            IsHandleSpecialization);
        if (templateProjection is not null)
        {
            projectedType.CSharpPInvokeType = new(templateProjection.ClosedTypeName);
            projectedType.CSharpPublicType = new(templateProjection.ClosedTypeName);
        }

        var result = new RecordModel()
        {
            TemplateProjection = templateProjection,
            IsPubliclyAccessible = IsPubliclyAccessible(record),
            IsClosedTemplateSpecialization = IsClosedTemplateSpecialization(record),
            DescriptionItems = commentProjection.DescriptionItems,
            SourceHeader = GetNativeHeader(record, file.Name.CString),
            Type = projectedType,
            Size = size,
            Alignment = clang.Type_getAlignOf(type),
            IsAbstract = record.IsAbstract,
            UsesIntrusiveReferenceCounting = false,
            RequiresStableAddress = projectedType.CppTypeName is "std::ios_base"
                || projectedType.CppTypeName.StartsWith("std::basic_streambuf<", StringComparison.Ordinal),
        };
        _recordNames.Add(key, result);
        projectedType.ReferencedRecord = result;

        var libraryIncludeRoot = _policy.GetLibraryIncludeRoot?.Invoke();
        var isLibraryType = !string.IsNullOrEmpty(libraryIncludeRoot)
            && file.Name.CString.Contains(libraryIncludeRoot, StringComparison.InvariantCulture);
        var fieldFilter = _policy.FieldFilter;

        result.FieldModels = record.Fields
            .Where(field => (isLibraryType || field.Access is CX_CXXAccessSpecifier.CX_CXXPublic)
                && (fieldFilter is null || fieldFilter(field))
                && IsDefined(field.Type)
                && HasProvedFieldStorage(result, field))
            .Select(field => ToModel(field, record, templateProjection))
            .ToArray();
        if (result.TemplateProjection is not null && !ClangTemplateProjectionHelper.HasGenericPhysicalLayout(result))
        {
            ClangTemplateProjectionHelper.KeepClosed(result);
        }

        result.MethodModels = record.Methods
            .Where(method => ShouldIncludeMethod(method, record.IsAbstract))
            .GroupBy(GetMethodSignatureKey)
            .Select(static methods => methods
                .OrderBy(GetConstQualificationWeight)
                .First())
            .Select(ToModel)
            .SelectMany(ExpandDefaultArgumentOverloads)
            .GroupBy(GetProjectedMethodSignatureKey)
            .Select(SelectProjectedOverload)
            .Where(method => IsInstantiableTemplateMember(record, result.Type.CppTypeName, method))
            .ToArray();

        result.NativeRequiredHeaders = GetNativeRequiredHeaders(record);
        result.NativeDependencyRecords = GetNativeDependencyRecords(record);
        if (result.TemplateProjection is { } projection && record is ClassTemplateSpecializationDecl specialization)
        {
            for (var index = 0; index < projection.Arguments.Count; index++)
            {
                if (projection.Arguments[index].Kind is TemplateArgumentProjectionKind.Generic
                    && _resolver.Resolve(specialization.TemplateArgs[index].AsType).Decl is { } argumentRecord)
                {
                    projection.Arguments[index].ReferencedRecord = Add(argumentRecord);
                }
            }
        }

        result.UsesAllocatorPlacementNew = record.Methods.Any(static method =>
            method.Name is "operator new" && method.Parameters.Count is 2);

        result.Bases = record.Bases
            .Where(baseSpecifier => isLibraryType
                || clang.getCXXAccessSpecifier(baseSpecifier.Handle) is CX_CXXAccessSpecifier.CX_CXXPublic)
            .Select(baseSpecifier => CreateBaseRelation(record, baseSpecifier))
            .ToArray();
        result.UsesIntrusiveReferenceCounting = !string.IsNullOrEmpty(_policy.IntrusiveRootCppTypeName)
            && DerivesFromType(record, _policy.IntrusiveRootCppTypeName, []);
        NativeExportNameBuilder.Assign(result);

        return result;
    }

    /// <summary>
    /// Projects and registers a C++ enum declaration.
    /// </summary>
    /// <param name="declaration">The Clang enum declaration.</param>
    public void Add(EnumDecl declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (!_enumNames.Add(declaration.CanonicalDecl.Handle))
        {
            return;
        }

        _enumModels.Add(CreateEnumModel(declaration));
    }

    private void ShareHeaderRequirements()
    {
        foreach (var models in _recordNames.Values.GroupBy(static model => model.SourceHeader, StringComparer.Ordinal))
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

    private void FinalizeManagedTemplateReferences()
    {
        if (_managedTemplateReferencesFinalized)
        {
            return;
        }

        _managedTemplateReferencesFinalized = true;
        var records = ManagedLayoutAdmission.Apply(NativePreparationRecords.ToArray(), _unsupportedDeclarations);
        ManagedHandleCycles.Mark(records);
        _managedRecords = records;
        ClangTemplateProjectionHelper.FinalizeReferences(records);
    }

    private bool HasProvedFieldStorage(RecordModel record, FieldDecl field)
    {
        if (!field.IsBitField && field.Type.CanonicalType is not ReferenceType)
        {
            return true;
        }

        using var target = field.TranslationUnit.Handle.TargetInfo;
        var triple = target.Triple.CString;
        if (target.PointerWidth == 64 && triple.Contains("windows-msvc", StringComparison.Ordinal))
        {
            return true;
        }

        _unsupportedDeclarations.Add($"field {field.Name} in {record.Type.CppTypeName}: storage is not proved for "
            + $"{triple}; field omitted from the managed projection.");
        return false;
    }

    private RecordModel[] GetNativeDependencyRecords(CXXRecordDecl record)
    {
        var dependencies = new HashSet<RecordModel>();
        var visitedTypes = new HashSet<CXType>();
        if (record is ClassTemplateSpecializationDecl specialization)
        {
            foreach (var argument in specialization.TemplateArgs)
            {
                if (argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
                {
                    AddNativeDependency(argument.AsType, dependencies, visitedTypes);
                }
            }
        }

        foreach (var field in record.Fields)
        {
            AddNativeDependency(field.Type, dependencies, visitedTypes);
        }

        foreach (var method in record.Methods)
        {
            AddNativeDependency(method.ReturnType, dependencies, visitedTypes);
            foreach (var parameter in method.Parameters)
            {
                AddNativeDependency(parameter.Type, dependencies, visitedTypes);
            }
        }

        return dependencies
            .Where(dependency => !ReferenceEquals(dependency, _recordNames[record.CanonicalDecl.Handle]))
            .OrderBy(static dependency => dependency.SourceHeader, StringComparer.Ordinal)
            .ToArray();
    }

    private void AddNativeDependency(
        ClangSharp.Type type,
        HashSet<RecordModel> dependencies,
        HashSet<CXType> visitedTypes)
    {
        var terminalType = type.CanonicalType;
        if (!visitedTypes.Add(terminalType.Handle))
        {
            return;
        }

        while (terminalType is PointerType or LValueReferenceType or RValueReferenceType)
        {
            terminalType = terminalType.PointeeType.CanonicalType;
            if (!visitedTypes.Add(terminalType.Handle))
            {
                return;
            }
        }

        if (terminalType.AsCXXRecordDecl?.Definition is not { } dependency)
        {
            return;
        }

        if (dependency is ClassTemplateSpecializationDecl specialization)
        {
            foreach (var argument in specialization.TemplateArgs)
            {
                if (argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
                {
                    AddNativeDependency(argument.AsType, dependencies, visitedTypes);
                }
            }
        }

        if (TryUnwrapRecord(dependency) is not { } unwrappedDependency
            || !HasDefinedTemplateArguments(unwrappedDependency)
            || (!IsPubliclyAccessible(unwrappedDependency)
                && !HasPublicTemplateArguments(unwrappedDependency)))
        {
            return;
        }

        var dependencyModel = Add(unwrappedDependency);
        dependencyModel.IsRequiredDependency = true;
        _ = dependencies.Add(dependencyModel);
    }

    private static bool HasDefinedTemplateArguments(CXXRecordDecl record)
    {
        if (record is not ClassTemplateSpecializationDecl specialization)
        {
            return true;
        }

        foreach (var argument in specialization.TemplateArgs.Where(static argument =>
                     argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type))
        {
            var argumentRecord = argument.AsType.GetAddingType()?.AsCXXRecordDecl;
            if (argumentRecord is not null && argumentRecord.Definition is null)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasPublicTemplateArguments(CXXRecordDecl record)
    {
        if (record is not ClassTemplateSpecializationDecl specialization)
        {
            return false;
        }

        var templateCursor = clang.getSpecializedCursorTemplate(specialization.Handle);
        if (!IsPubliclyAccessibleTemplate(templateCursor))
        {
            return false;
        }

        foreach (var argument in specialization.TemplateArgs.Where(static argument =>
                     argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type))
        {
            var argumentType = argument.AsType.GetAddingType();
            if (argumentType?.AsCXXRecordDecl is { } argumentRecord
                && !IsPubliclyAccessible(argumentRecord.Definition ?? argumentRecord))
            {
                return false;
            }

            if (argumentType is not null
                && TryGetEnumDecl(argumentType, out var argumentEnum)
                && !IsPubliclyAccessible(argumentEnum))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPubliclyAccessibleTemplate(CXCursor cursor)
    {
        if (cursor.kind is CXCursorKind.CXCursor_NoDeclFound
            or CXCursorKind.CXCursor_InvalidFile
            or CXCursorKind.CXCursor_NotImplemented
            or CXCursorKind.CXCursor_InvalidCode)
        {
            return false;
        }

        while (true)
        {
            var parent = GetAccessScopeParent(cursor);
            if (parent.kind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace)
            {
                return true;
            }

            if (parent.kind is not (CXCursorKind.CXCursor_StructDecl
                or CXCursorKind.CXCursor_ClassDecl
                or CXCursorKind.CXCursor_ClassTemplate
                or CXCursorKind.CXCursor_ClassTemplatePartialSpecialization)
                || !HasPublicAccess(cursor))
            {
                return false;
            }

            cursor = parent;
        }
    }

    private static bool IsClosedTemplateSpecialization(CXXRecordDecl record)
    {
        if (record is not ClassTemplateSpecializationDecl specialization)
        {
            return true;
        }

        return specialization.TemplateArgs.Any(static argument =>
            argument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type
            || argument.AsType.CanonicalType.Kind is not CXTypeKind.CXType_Void);
    }

    private string[] GetNativeRequiredHeaders(CXXRecordDecl record)
    {
        var headers = new HashSet<string>(StringComparer.Ordinal);
        _policy.CollectExtraRequiredHeaders?.Invoke(record, headers);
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

    private static bool IsPubliclyAccessible(CXXRecordDecl record)
    {
        return IsPubliclyAccessible(record, []);
    }

    private static bool IsPubliclyAccessible(CXXRecordDecl record, HashSet<CXCursor> visited)
    {
        if (!visited.Add(record.CanonicalDecl.Handle))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(record.Name)
            || record.TypeForDecl.AsString.Contains("(unnamed", StringComparison.Ordinal))
        {
            return false;
        }

        var cursor = record.Handle;
        while (true)
        {
            var parent = GetAccessScopeParent(cursor);
            if (parent.kind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace)
            {
                break;
            }

            if (parent.kind is not (CXCursorKind.CXCursor_StructDecl
                or CXCursorKind.CXCursor_ClassDecl
                or CXCursorKind.CXCursor_ClassTemplate
                or CXCursorKind.CXCursor_ClassTemplatePartialSpecialization)
                || !HasPublicAccess(cursor))
            {
                return false;
            }

            cursor = parent;
        }

        if (record is not ClassTemplateSpecializationDecl specialization)
        {
            return true;
        }

        foreach (var argument in specialization.TemplateArgs)
        {
            if (argument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
            {
                continue;
            }

            var argumentType = argument.AsType.GetAddingType();
            if (argumentType?.AsCXXRecordDecl is { } argumentRecord
                && !IsPubliclyAccessible(argumentRecord.Definition ?? argumentRecord, visited))
            {
                return false;
            }

            if (argumentType is not null
                && TryGetEnumDecl(argumentType, out var argumentEnum)
                && !IsPubliclyAccessible(argumentEnum))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPubliclyAccessible(EnumDecl declaration)
    {
        if (string.IsNullOrWhiteSpace(declaration.Name)
            || IsAnonymousTypeName(declaration.TypeForDecl.AsString))
        {
            return false;
        }

        var cursor = declaration.Handle;
        while (true)
        {
            var parent = GetAccessScopeParent(cursor);
            if (parent.kind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace)
            {
                return true;
            }

            if (parent.kind is not (CXCursorKind.CXCursor_StructDecl
                or CXCursorKind.CXCursor_ClassDecl
                or CXCursorKind.CXCursor_ClassTemplate
                or CXCursorKind.CXCursor_ClassTemplatePartialSpecialization)
                || !HasPublicAccess(cursor))
            {
                return false;
            }

            cursor = parent;
        }
    }

    private static CXCursor GetAccessScopeParent(CXCursor cursor)
    {
        var parent = clang.getCursorSemanticParent(cursor);
        while (parent.kind is CXCursorKind.CXCursor_LinkageSpec)
        {
            parent = clang.getCursorSemanticParent(parent);
        }

        return parent;
    }

    private static bool HasPublicAccess(CXCursor cursor)
    {
        if (clang.getCXXAccessSpecifier(cursor) is CX_CXXAccessSpecifier.CX_CXXPublic)
        {
            return true;
        }

        var template = clang.getSpecializedCursorTemplate(cursor);
        return clang.getCXXAccessSpecifier(template) is CX_CXXAccessSpecifier.CX_CXXPublic;
    }

    private static bool DerivesFromType(
        CXXRecordDecl record,
        string rootCppTypeName,
        HashSet<CXCursor> visited)
    {
        record = record.Definition ?? record;
        if (!visited.Add(record.CanonicalDecl.Handle))
        {
            return false;
        }

        if (string.Equals(record.TypeForDecl.CanonicalType.AsString, rootCppTypeName, StringComparison.Ordinal))
        {
            return true;
        }

        return record.Bases.Any(baseSpecifier =>
            baseSpecifier.Type.AsCXXRecordDecl is { } baseRecord
            && DerivesFromType(baseRecord, rootCppTypeName, visited));
    }

    private BaseRelationModel CreateBaseRelation(CXXRecordDecl record, CXXBaseSpecifier baseSpecifier)
    {
        var baseRecord = baseSpecifier.Type.AsCXXRecordDecl?.Definition
                         ?? throw new NotSupportedException(
                             $"Can't resolve base of '{record.TypeForDecl.AsString}'.");
        return new()
        {
            Base = Add(baseRecord),
            IsVirtual = baseSpecifier.IsVirtual,
            IsPublic = clang.getCXXAccessSpecifier(baseSpecifier.Handle)
                is CX_CXXAccessSpecifier.CX_CXXPublic,
            PointerAdjustment = GetPointerAdjustmentKind(
                record.Bases.Count,
                baseSpecifier.IsVirtual,
                record.NumVBases),
        };
    }

    private TypeModel ToModel(ClangSharp.Type type)
    {
        var result = _resolver.Resolve(type);

        if (result.Decl is { } recordDecl)
        {
            result.Type.ReferencedRecord = Add(recordDecl);
        }

        if (result.Enum is { } enumDecl)
        {
            Add(enumDecl);
        }

        return ApplyRequiredHeaders(result.Type, type);
    }

    private TypeModel ApplyRequiredHeaders(TypeModel typeModel, ClangSharp.Type type)
    {
        typeModel.RequiredHeaders = GetRequiredHeaders(type);
        return typeModel;
    }

    private IReadOnlyList<string> GetRequiredHeaders(ClangSharp.Type type)
    {
        var headers = new HashSet<string>(StringComparer.Ordinal);
        var visitedTypes = new HashSet<CXType>();
        var visitedDecls = new HashSet<CXCursor>();
        CollectRequiredHeaders(type, headers, visitedTypes, visitedDecls);
        return [.. headers,];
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
            case PointerType pointerType:
                CollectRequiredHeaders(pointerType.PointeeType, headers, visitedTypes, visitedDecls);
                return;

            case LValueReferenceType lValueReferenceType:
                CollectRequiredHeaders(lValueReferenceType.PointeeType, headers, visitedTypes, visitedDecls);
                return;

            case RValueReferenceType rValueReferenceType:
                CollectRequiredHeaders(rValueReferenceType.PointeeType, headers, visitedTypes, visitedDecls);
                return;

            case TemplateSpecializationType templateSpecializationType:
                foreach (var templateArgument in templateSpecializationType.Args)
                {
                    CollectRequiredHeaders(templateArgument, headers, visitedTypes, visitedDecls);
                }

                break;
        }

        if (TryGetEnumDecl(type, out var enumDecl))
        {
            AddHeader(enumDecl, headers, visitedDecls);
            return;
        }

        if (type.AsCXXRecordDecl is { } declaration)
        {
            var recordDecl = declaration.Definition ?? declaration;
            AddHeader(recordDecl, headers, visitedDecls);

            if (recordDecl is ClassTemplateSpecializationDecl classTemplateSpecializationDecl)
            {
                foreach (var templateArgument in classTemplateSpecializationDecl.TemplateArgs)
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

        decl.Location.GetFileLocation(out var file, out _, out _, out _);
        if (string.IsNullOrEmpty(file.Name.CString))
        {
            return;
        }

        var header = GetNativeHeader(decl, file.Name.CString);
        _ = headers.Add(string.Equals(header, "winnt.h", StringComparison.OrdinalIgnoreCase)
            ? "Windows.h"
            : header);
    }

    private string GetNativeHeader(Decl declaration, string path)
    {
        if (_policy.RuntimeIdentifier is "linux-x64" or "osx-arm64")
        {
            _unixHeaderOwners ??= FindUnixHeaderOwners(declaration.TranslationUnit.Handle);
            if (_unixHeaderOwners.TryGetValue(path, out var owner))
            {
                return owner;
            }
        }

        return Path.GetFileName(path);
    }

    private unsafe Dictionary<string, string> FindUnixHeaderOwners(CXTranslationUnit unit)
    {
        var includeRootRaw = _policy.GetLibraryIncludeRoot?.Invoke();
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

    private static bool TryGetEnumDecl(ClangSharp.Type type, [NotNullWhen(true)] out EnumDecl? enumDecl)
    {
        enumDecl = type switch
        {
            EnumType enumType => enumType.Decl,
            _ => type.AsTagDecl as EnumDecl,
        };

        return enumDecl is not null;
    }

    private MethodModel ToModel(CXXMethodDecl method)
    {
        var commentProjection = method.ToCommentProjection();

        return new()
        {
            DescriptionItems = commentProjection.DescriptionItems,
            ReturnTypeDescriptionItems = commentProjection.ReturnTypeDescriptionItems,
            ReturnType = ToModel(method.ReturnType),
            ReturnSelf = IsCompoundAssignmentOperator(method),
            MethodName = GetMethodName(method),
            NativeMethodName = method.Name,
            Type = GetMethodType(method),
            Parameters = method.Parameters.Select((parameter, index) => ToModel(
                    parameter,
                    index,
                    commentProjection))
                .ToArray(),
            OverloadPriority = method.Parameters.Count,
            NoExceptions = IsNoExcept(method),
            IsConst = method.IsConst,
            IsVolatile = method.Type.AsString.Contains(" volatile", StringComparison.Ordinal),
            RefQualifier = GetRefQualifier(method.Type.AsString),
            IsStatic = method.IsStatic,
        };
    }

    private static MethodModelType GetMethodType(CXXMethodDecl method)
    {
        return method switch
        {
            CXXConstructorDecl => MethodModelType.NEW,
            CXXDestructorDecl => MethodModelType.DELETE,
            CXXConversionDecl conversionDecl => conversionDecl.IsExplicit
                ? MethodModelType.EXPLICIT
                : MethodModelType.IMPLICIT,
            _ when method.IsOverloadedOperator => MethodModelType.OPERATOR,
            _ => MethodModelType.NORMAL,
        };
    }

    private static string GetMethodName(CXXMethodDecl method)
    {
        return GetMethodType(method) switch
        {
            MethodModelType.NEW => "New",
            MethodModelType.DELETE => "Delete",
            MethodModelType.IMPLICIT => "Implicit",
            MethodModelType.EXPLICIT => "Explicit",
            MethodModelType.OPERATOR => method.OverloadedOperator switch
            {
                CX_OverloadedOperatorKind.CX_OO_Invalid => "unknown",
                CX_OverloadedOperatorKind.CX_OO_Plus => "+",
                CX_OverloadedOperatorKind.CX_OO_Minus => "-",
                CX_OverloadedOperatorKind.CX_OO_Star => "*",
                CX_OverloadedOperatorKind.CX_OO_Slash => "/",
                CX_OverloadedOperatorKind.CX_OO_Percent => "%",
                CX_OverloadedOperatorKind.CX_OO_Caret => "^",
                CX_OverloadedOperatorKind.CX_OO_Amp => "&",
                CX_OverloadedOperatorKind.CX_OO_Pipe => "|",
                CX_OverloadedOperatorKind.CX_OO_Tilde => "~",
                CX_OverloadedOperatorKind.CX_OO_Exclaim => "!",
                CX_OverloadedOperatorKind.CX_OO_Less => "<",
                CX_OverloadedOperatorKind.CX_OO_Greater => ">",
                CX_OverloadedOperatorKind.CX_OO_PlusEqual => "+=",
                CX_OverloadedOperatorKind.CX_OO_MinusEqual => "-=",
                CX_OverloadedOperatorKind.CX_OO_StarEqual => "*=",
                CX_OverloadedOperatorKind.CX_OO_SlashEqual => "/=",
                CX_OverloadedOperatorKind.CX_OO_PercentEqual => "%=",
                CX_OverloadedOperatorKind.CX_OO_CaretEqual => "^=",
                CX_OverloadedOperatorKind.CX_OO_AmpEqual => "&=",
                CX_OverloadedOperatorKind.CX_OO_PipeEqual => "|=",
                CX_OverloadedOperatorKind.CX_OO_LessLess => "<<",
                CX_OverloadedOperatorKind.CX_OO_GreaterGreater => ">>",
                CX_OverloadedOperatorKind.CX_OO_LessLessEqual => "<<=",
                CX_OverloadedOperatorKind.CX_OO_GreaterGreaterEqual => ">>=",
                CX_OverloadedOperatorKind.CX_OO_EqualEqual => "==",
                CX_OverloadedOperatorKind.CX_OO_ExclaimEqual => "!=",
                CX_OverloadedOperatorKind.CX_OO_LessEqual => "<=",
                CX_OverloadedOperatorKind.CX_OO_GreaterEqual => ">=",
                CX_OverloadedOperatorKind.CX_OO_Spaceship => "<=>",
                CX_OverloadedOperatorKind.CX_OO_AmpAmp => "&&",
                CX_OverloadedOperatorKind.CX_OO_PipePipe => "||",
                CX_OverloadedOperatorKind.CX_OO_PlusPlus => "++",
                CX_OverloadedOperatorKind.CX_OO_MinusMinus => "--",
                CX_OverloadedOperatorKind.CX_OO_Comma => ",",
                CX_OverloadedOperatorKind.CX_OO_Arrow => "->",
                CX_OverloadedOperatorKind.CX_OO_Subscript => "[]",
                _ => throw new ArgumentOutOfRangeException(
                    nameof(method),
                    method.OverloadedOperator,
                    "Unsupported overloaded operator kind."),
            },
            _ => method.Name.ToValidCSharpName(),
        };
    }

    private static string GetMethodSignatureKey(CXXMethodDecl method)
    {
        var methodType = GetMethodType(method);
        return string.Join("|",
        [
            methodType.ToString(),
            GetMethodName(method),
            .. GetConversionReturnTypeSignatureParts(method, methodType),
            .. method.Parameters.Select(static p => p.Type.ToPInvokeDataType().ToCode()),
        ]);
    }

    private static IEnumerable<string> GetConversionReturnTypeSignatureParts(
        CXXMethodDecl method,
        MethodModelType methodType)
    {
        if (methodType is not (MethodModelType.IMPLICIT or MethodModelType.EXPLICIT))
        {
            yield break;
        }

        yield return method.ReturnType.ToPInvokeDataType().ToCode();
    }

    private static int GetConstQualificationWeight(CXXMethodDecl method)
    {
        var weight = method.IsConst ? 1 : 0;
        weight += CountConstQualifier(method.ReturnType);
        weight += method.Parameters.Sum(static p => CountConstQualifier(p.Type));
        return weight;
    }

    private static int CountConstQualifier(ClangSharp.Type type)
    {
        var count = 0;
        for (var current = type; ;)
        {
            if (current.IsLocalConstQualified)
            {
                count++;
                current = current.Desugar;
                continue;
            }

            if (current is PointerType or LValueReferenceType or RValueReferenceType)
            {
                current = current.PointeeType;
                continue;
            }

            break;
        }

        return count;
    }

    private static bool IsNoExcept(CXXMethodDecl method)
    {
        if (method.Type is not FunctionProtoType fpt)
        {
            return false;
        }

        return fpt.ExceptionSpecType switch
        {
            CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_BasicNoexcept => true,
            CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_ComputedNoexcept => true,
            CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_NoThrow => true,
            CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_DynamicNone => true,
            _ => false,
        };
    }

    private ParameterModel ToModel(
        ParmVarDecl parameterDecl,
        int parameterIndex,
        CommentProjection methodCommentProjection)
    {
        methodCommentProjection.ParameterDescriptionItems.TryGetValue(parameterDecl.Name, out var descriptionItems);
        var type = ToModel(parameterDecl.Type);

        return new()
        {
            CppDefaultValue = GetCppDefaultValue(parameterDecl),
            DescriptionItems = descriptionItems ?? [],
            Type = type,
            IsPlacementAllocator = type.IsIntrusiveHandle
                && !string.IsNullOrEmpty(_policy.PlacementAllocatorTypeHint)
                && type.IntrusiveHandleElementCppType.Contains(
                    _policy.PlacementAllocatorTypeHint,
                    StringComparison.Ordinal),
            Name = string.IsNullOrEmpty(parameterDecl.Name) ? $"value{parameterIndex}" : parameterDecl.Name,
        };
    }

    private static IEnumerable<MethodModel> ExpandDefaultArgumentOverloads(MethodModel method)
    {
        yield return method;

        if (method.Type is not MethodModelType.NEW)
        {
            yield break;
        }

        var requiredCount = method.Parameters.Count;
        while (requiredCount > 0
               && method.Parameters[requiredCount - 1].CppDefaultValue is not null)
        {
            requiredCount--;
        }

        for (var parameterCount = requiredCount; parameterCount < method.Parameters.Count; parameterCount++)
        {
            yield return new()
            {
                DescriptionItems = method.DescriptionItems,
                ReturnTypeDescriptionItems = method.ReturnTypeDescriptionItems,
                NativeDefaultArguments = method.Parameters
                    .Skip(parameterCount)
                    .Select(static parameter => parameter.CppDefaultValue!)
                    .ToArray(),
                OverloadPriority = method.Parameters.Count,
                NativeExportName = method.NativeExportName,
                NativeMethodName = method.NativeMethodName,
                NoExceptions = method.NoExceptions,
                IsConst = method.IsConst,
                IsVolatile = method.IsVolatile,
                RefQualifier = method.RefQualifier,
                IsStatic = method.IsStatic,
                ReturnType = method.ReturnType,
                ReturnSelf = method.ReturnSelf,
                MethodName = method.MethodName,
                Type = method.Type,
                Parameters = method.Parameters.Take(parameterCount).ToArray(),
            };
        }
    }

    private static MethodModel SelectProjectedOverload(IEnumerable<MethodModel> methods)
    {
        var candidates = methods.ToArray();
        var selected = candidates
            .OrderByDescending(static method => method.OverloadPriority)
            .First();
        if (candidates.Length > 1 || selected.NativeDefaultArguments.Count is 0)
        {
            return selected;
        }

        return new()
        {
            DescriptionItems = selected.DescriptionItems,
            ReturnTypeDescriptionItems = selected.ReturnTypeDescriptionItems,
            NativeDefaultArguments = [],
            OverloadPriority = selected.OverloadPriority,
            NativeExportName = selected.NativeExportName,
            NativeMethodName = selected.NativeMethodName,
            NoExceptions = selected.NoExceptions,
            IsConst = selected.IsConst,
            IsVolatile = selected.IsVolatile,
            RefQualifier = selected.RefQualifier,
            IsStatic = selected.IsStatic,
            ReturnType = selected.ReturnType,
            ReturnSelf = selected.ReturnSelf,
            MethodName = selected.MethodName,
            Type = selected.Type,
            Parameters = selected.Parameters,
        };
    }

    private static string GetRefQualifier(string functionType)
    {
        var match = RefQualifierRegex.Match(functionType);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string GetProjectedMethodSignatureKey(MethodModel method)
    {
        return string.Join("|",
        [
            method.Type.ToString(),
            method.MethodName,
            method.ReturnType.CSharpPublicType.ToCode(),
            .. method.Parameters.Select(static parameter => parameter.Type.CSharpPublicType.ToCode()),
        ]);
    }

    private bool IsInstantiableTemplateMember(CXXRecordDecl record, string cppTypeName, MethodModel method)
    {
        if (method.NativeMethodName is "operator[]"
            && cppTypeName.StartsWith("std::shared_ptr<", StringComparison.Ordinal)
            && record is ClassTemplateSpecializationDecl { TemplateArgs: [var element,], }
            && element.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type
            && element.AsType.CanonicalType is not ArrayType)
        {
            return false;
        }

        return _policy.IsInstantiableTemplateMember?.Invoke(record, cppTypeName, method) ?? true;
    }

    private string? GetCppDefaultValue(ParmVarDecl parameter)
    {
        if (parameter.DefaultArg is { } defaultArgument)
        {
            return ReadSourceRange(defaultArgument.Extent)?.Trim();
        }

        var parameterSource = ReadSourceRange(parameter.SourceRange);
        if (parameterSource is null)
        {
            return null;
        }

        var assignmentIndex = FindDefaultAssignment(parameterSource);
        return assignmentIndex < 0 ? null : parameterSource[(assignmentIndex + 1)..].Trim();
    }

    private string? ReadSourceRange(CXSourceRange range)
    {
        range.Start.GetFileLocation(out var startFile, out _, out _, out var startOffset);
        range.End.GetFileLocation(out var endFile, out _, out _, out var endOffset);
        var fileName = startFile.Name.CString;
        if (string.IsNullOrEmpty(fileName)
            || !string.Equals(fileName, endFile.Name.CString, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(fileName)
            || endOffset <= startOffset)
        {
            return null;
        }

        if (!_sourceFiles.TryGetValue(fileName, out var source))
        {
            source = File.ReadAllBytes(fileName);
            _sourceFiles.Add(fileName, source);
        }

        return Encoding.UTF8.GetString(source, checked((int)startOffset), checked((int)(endOffset - startOffset)))
            .Trim();
    }

    private static int FindDefaultAssignment(string parameterSource)
    {
        var depth = 0;
        for (var index = 0; index < parameterSource.Length; index++)
        {
            switch (parameterSource[index])
            {
                case '(':
                case '[':
                case '{':
                case '<':
                    depth++;
                    break;

                case ')':
                case ']':
                case '}':
                case '>':
                    depth--;
                    break;

                case '=' when depth is 0
                                   && (index is 0 || parameterSource[index - 1] is not '!' and not '<' and not '>' and not '=')
                                   && (index + 1 >= parameterSource.Length || parameterSource[index + 1] is not '='):
                    return index;
            }
        }

        return -1;
    }

    private FieldModel ToModel(
        FieldDecl fieldDecl,
        CXXRecordDecl declaringRecord,
        TemplateProjectionModel? templateProjection)
    {
        var commentProjection = fieldDecl.ToCommentProjection();

        var offset = fieldDecl.Handle.OffsetOfField / 8;
        var size = clang.Type_getSizeOf(fieldDecl.Type.Handle);
        var alignment = clang.Type_getAlignOf(fieldDecl.Type.Handle);
        if (fieldDecl.Type.CanonicalType is ReferenceType)
        {
            using var target = fieldDecl.TranslationUnit.Handle.TargetInfo;
            var triple = target.Triple.CString;
            if (target.PointerWidth != 64 || !triple.Contains("windows-msvc", StringComparison.Ordinal))
            {
                throw new NotSupportedException($"Reference member storage is not proved for target {triple}.");
            }

            // The supported MSVC x64 ABI stores references as naturally aligned addresses.
            size = target.PointerWidth / 8;
            alignment = size;
        }

        if (offset < 0 || size <= 0 || alignment <= 0)
        {
            throw new NotSupportedException(
                $"Can't get physical layout of field ({fieldDecl.Name} in {fieldDecl.Parent?.Name})");
        }

        var templateField = ClangTemplateProjectionHelper.GetTemplateField(fieldDecl, declaringRecord, templateProjection);
        var storageOffset = fieldDecl.IsBitField ? GetBitFieldStorageOffset(fieldDecl, declaringRecord) : offset;
        return new()
        {
            BitWidth = fieldDecl.IsBitField ? fieldDecl.BitWidthValue : null,
            BitOffset = fieldDecl.IsBitField ? checked((int)(fieldDecl.Handle.OffsetOfField - (storageOffset * 8))) : 0,
            IsSignedBitField = fieldDecl.IsBitField && IsSignedBitField(fieldDecl),
            IsReadOnlyBitField = fieldDecl.IsBitField && fieldDecl.Type.CanonicalType.IsLocalConstQualified,
            CSharpTemplateType = ClangTemplateProjectionHelper.GetDirectTemplateFieldType(templateField, templateProjection),
            CppTemplateType = templateField?.Type.AsString ?? "",
            DescriptionItems = commentProjection.DescriptionItems,
            Name = fieldDecl.Name,
            Type = ToModel(fieldDecl.Type),
            Offset = storageOffset,
            Size = size,
            Alignment = alignment,
        };
    }

    private static bool IsSignedBitField(FieldDecl field)
    {
        var type = field.Type.CanonicalType;
        if (type is EnumType enumeration)
        {
            type = enumeration.Decl.IntegerType.CanonicalType;
        }

        return type.Kind is CXTypeKind.CXType_Char_S or CXTypeKind.CXType_SChar or CXTypeKind.CXType_Short
            or CXTypeKind.CXType_Int or CXTypeKind.CXType_Long or CXTypeKind.CXType_LongLong;
    }

    private static long GetBitFieldStorageOffset(FieldDecl field, CXXRecordDecl record)
    {
        using var target = field.TranslationUnit.Handle.TargetInfo;
        if (target.PointerWidth != 64 || !target.Triple.CString.Contains("windows-msvc", StringComparison.Ordinal))
        {
            throw new NotSupportedException("Bitfield allocation units are only proved for MSVC x64.");
        }

        var storageOffset = -1L;
        var storageSize = 0L;
        foreach (var candidate in record.Fields)
        {
            if (!candidate.IsBitField || candidate.BitWidthValue is 0)
            {
                storageOffset = -1;
            }
            else
            {
                var size = clang.Type_getSizeOf(candidate.Type.Handle);
                var bitOffset = candidate.Handle.OffsetOfField;
                if (storageOffset < 0 || size != storageSize
                    || bitOffset + candidate.BitWidthValue > (storageOffset + storageSize) * 8)
                {
                    storageOffset = bitOffset / 8;
                    storageSize = size;
                }
            }

            if (candidate == field)
            {
                return storageOffset < 0 ? candidate.Handle.OffsetOfField / 8 : storageOffset;
            }
        }

        throw new InvalidOperationException("Bitfield declaration is missing from its record.");
    }

    private bool IsDefined(ClangSharp.Type type)
    {
        if (IsAnonymousTypeName(type.CanonicalType.AsString))
        {
            return false;
        }

        var addingType = type.CanonicalType.GetAddingType()?.CanonicalType;
        if (addingType is null || IsAnonymousTypeName(addingType.AsString))
        {
            return false;
        }

        if (addingType.Kind is CXTypeKind.CXType_LongDouble
            or CXTypeKind.CXType_Overload
            or CXTypeKind.CXType_Dependent
            or CXTypeKind.CXType_ObjCId
            or CXTypeKind.CXType_ObjCClass
            or CXTypeKind.CXType_ObjCSel
            or CXTypeKind.CXType_Float128
            or CXTypeKind.CXType_ShortAccum
            or CXTypeKind.CXType_Accum
            or CXTypeKind.CXType_LongAccum
            or CXTypeKind.CXType_UShortAccum
            or CXTypeKind.CXType_UAccum
            or CXTypeKind.CXType_ULongAccum
            or CXTypeKind.CXType_BFloat16
            or CXTypeKind.CXType_Ibm128)
        {
            return false;
        }

        if (addingType is BuiltinType)
        {
            return true;
        }

        if (TryGetEnumDecl(addingType, out var enumDeclaration))
        {
            return IsPubliclyAccessible(enumDeclaration);
        }

        return TryUnwrapRecord(addingType.AsCXXRecordDecl?.Definition) is { } record
               && IsPubliclyAccessible(record);
    }

    private static bool IsAnonymousTypeName(string cppTypeName)
    {
        return cppTypeName.Contains("(unnamed", StringComparison.Ordinal)
               || cppTypeName.Contains("(anonymous", StringComparison.Ordinal);
    }

    private bool ShouldIncludeMethod(CXXMethodDecl method, bool isAbstract)
    {
        if (method is not (CXXConstructorDecl or CXXDestructorDecl) && !IsDefined(method.ReturnType))
        {
            return false;
        }

        if (method.Parameters.Any(p => !ShouldIncludeParameter(p, method.IsOverloadedOperator)))
        {
            return false;
        }

        if (method.Access is not CX_CXXAccessSpecifier.CX_CXXPublic)
        {
            return false;
        }

        if (method.IsDeleted || method.IsUnavailable || method.IsInvalidDecl)
        {
            return false;
        }

        if (method.OverloadedOperator
            is CX_OverloadedOperatorKind.CX_OO_Call
            or CX_OverloadedOperatorKind.CX_OO_Equal)
        {
            return false;
        }

        if (IsOperatorNewOrDelete(method))
        {
            return false;
        }

        if (isAbstract && method is CXXConstructorDecl or CXXDestructorDecl)
        {
            return false;
        }

        return true;
    }

    private bool ShouldIncludeParameter(ParmVarDecl parameter, bool allowUnnamed)
    {
        if (!IsDefined(parameter.Type) || (!allowUnnamed && string.IsNullOrEmpty(parameter.Name)))
        {
            return false;
        }

        return !RequiresDeletedCopyForByValuePassing(parameter.Type);
    }

    private static bool RequiresDeletedCopyForByValuePassing(ClangSharp.Type type)
    {
        type = type.CanonicalType;
        while (type.IsLocalConstQualified)
        {
            type = type.Desugar.CanonicalType;
        }

        if (type is PointerType or LValueReferenceType or RValueReferenceType)
        {
            return false;
        }

        if (type.AsCXXRecordDecl?.Definition is not { } record)
        {
            return false;
        }

        var copyConstructors = record.Methods
            .OfType<CXXConstructorDecl>()
            .Where(static ctor => ctor.IsCopyConstructor)
            .ToArray();
        if (copyConstructors.Length is 0)
        {
            return record.HasUserDeclaredMoveOperation;
        }

        return !copyConstructors.Any(static ctor =>
            ctor.Access is CX_CXXAccessSpecifier.CX_CXXPublic
            && !ctor.IsDeleted
            && !ctor.IsUnavailable
            && !ctor.IsInvalidDecl);
    }

    private static bool IsOperatorNewOrDelete(CXXMethodDecl method)
    {
        if (!method.IsOverloadedOperator)
        {
            return false;
        }

        return method.OverloadedOperator switch
        {
            CX_OverloadedOperatorKind.CX_OO_New => true,
            CX_OverloadedOperatorKind.CX_OO_Delete => true,
            CX_OverloadedOperatorKind.CX_OO_Array_New => true,
            CX_OverloadedOperatorKind.CX_OO_Array_Delete => true,
            _ => false,
        };
    }

    private static bool IsCompoundAssignmentOperator(CXXMethodDecl method)
    {
        if (!method.IsOverloadedOperator)
        {
            return false;
        }

        return method.OverloadedOperator switch
        {
            CX_OverloadedOperatorKind.CX_OO_PlusEqual => true,
            CX_OverloadedOperatorKind.CX_OO_MinusEqual => true,
            CX_OverloadedOperatorKind.CX_OO_StarEqual => true,
            CX_OverloadedOperatorKind.CX_OO_SlashEqual => true,
            CX_OverloadedOperatorKind.CX_OO_PercentEqual => true,
            CX_OverloadedOperatorKind.CX_OO_CaretEqual => true,
            CX_OverloadedOperatorKind.CX_OO_AmpEqual => true,
            CX_OverloadedOperatorKind.CX_OO_PipeEqual => true,
            CX_OverloadedOperatorKind.CX_OO_LessLessEqual => true,
            CX_OverloadedOperatorKind.CX_OO_GreaterGreaterEqual => true,
            _ => false,
        };
    }

    private CXXRecordDecl UnwrapRecord(CXXRecordDecl record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return TryUnwrapRecord(record)
               ?? throw new NotSupportedException(
                   $"Can't unwrap handle specialization ({record.TypeForDecl.AsString})");
    }

    private CXXRecordDecl? TryUnwrapRecord(CXXRecordDecl? record)
    {
        if (record is null)
        {
            return null;
        }

        if ((record.Definition ?? record) is not ClassTemplateSpecializationDecl classTemplateSpecializationDecl)
        {
            return record;
        }

        if (!IsHandleSpecialization(classTemplateSpecializationDecl))
        {
            return record;
        }

        foreach (var templateArgument in classTemplateSpecializationDecl.TemplateArgs)
        {
            if (templateArgument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
            {
                continue;
            }

            if (templateArgument.AsType.AsCXXRecordDecl?.Definition is { } innerRecord)
            {
                return innerRecord;
            }
        }

        return null;
    }

    private bool IsHandleSpecialization(ClassTemplateSpecializationDecl record)
    {
        var spelling = record.TypeForDecl.AsString;
        foreach (var prefix in _policy.IntrusiveHandlePrefixes)
        {
            if (spelling.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static EnumModel CreateEnumModel(EnumDecl enumDecl)
    {
        if (enumDecl.IntegerType.CanonicalType is not BuiltinType builtinType)
        {
            throw new NotSupportedException($"Unsupported enum underlying type ({enumDecl.IntegerType.AsString})");
        }

        return new()
        {
            DescriptionItems = enumDecl.ToCommentProjection().DescriptionItems,
            Name = enumDecl.QualifiedName.ToValidCSharpName(),
            SourceType = enumDecl.QualifiedName,
            UnderlyingType = builtinType.ToDataType(),
            Members = enumDecl.Enumerators.Select(ToEnumMember).ToArray(),
        };
    }

    private static EnumMemberModel ToEnumMember(EnumConstantDecl enumConstant)
    {
        return new()
        {
            DescriptionItems = enumConstant.ToCommentProjection().DescriptionItems,
            Name = enumConstant.Name,
            Value = enumConstant.IsUnsigned
                ? enumConstant.UnsignedInitVal.ToLiteral()
                : enumConstant.InitVal.ToLiteral(),
        };
    }
}