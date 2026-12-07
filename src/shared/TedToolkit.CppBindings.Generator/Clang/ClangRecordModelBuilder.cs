// -----------------------------------------------------------------------
// <copyright file="ClangRecordModelBuilder.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Builds and caches normalized <see cref="RecordModel"/> and <see cref="EnumModel"/> graphs from parsed Clang AST declarations.
/// </summary>
public sealed class ClangRecordModelBuilder
{
    private readonly ClangTypeResolver _resolver;

    private readonly ClangRecordPolicy _policy;

    private readonly ClangHeaderCollector _headers;

    private readonly ClangMethodProjector _methods;

    private readonly List<EnumModel> _enumModels = [];

    private readonly HashSet<CXCursor> _enumNames = [];

    private readonly Dictionary<CXCursor, RecordModel> _recordNames = [];

    private readonly List<string> _unsupportedDeclarations = [];

    private bool _managedTemplateReferencesFinalized;

    private RecordModel[] _managedRecords = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ClangRecordModelBuilder"/> class.
    /// </summary>
    /// <param name="resolver">The Clang type resolver.</param>
    /// <param name="policy">Optional library-specific projection policy.</param>
    public ClangRecordModelBuilder(ClangTypeResolver resolver, ClangRecordPolicy? policy = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _policy = policy ?? new();
        _headers = new(_policy);
        _methods = new(_policy, IsDefined, ToModel);
    }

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
            ClangHeaderCollector.ShareHeaderRequirements(_recordNames.Values);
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
        record = TryUnwrapRecord(record.Definition)
            ?? throw new NotSupportedException($"Can't unwrap handle specialization ({record.TypeForDecl.AsString})");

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

        var sourcePath = record.Handle.GetLocationPath();
        var projectedType = _resolver.Resolve(record.TypeForDecl).Type;
        projectedType.RequiredHeaders = _headers.GetRequiredHeaders(record.TypeForDecl);
        var templateProjection = ClangTemplateProjectionHelper.CreateProjection(record, _resolver, IsHandleSpecialization);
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
            SourceHeader = _headers.GetNativeHeader(record, sourcePath),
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
            && sourcePath.Contains(libraryIncludeRoot, StringComparison.InvariantCulture);
        var fieldFilter = _policy.FieldFilter;

        result.FieldModels = record.Fields
            .Where(field => (isLibraryType || field.Access is CX_CXXAccessSpecifier.CX_CXXPublic)
                && (fieldFilter is null || fieldFilter(field))
                && IsDefined(field.Type)
                && ClangFieldProjector.HasProvedStorage(result, field, _unsupportedDeclarations))
            .Select(field => ClangFieldProjector.Project(field, record, templateProjection, ToModel))
            .ToArray();
        if (result.TemplateProjection is not null && !ClangTemplateProjectionHelper.HasGenericPhysicalLayout(result))
        {
            ClangTemplateProjectionHelper.KeepClosed(result);
        }

        result.MethodModels = _methods.ProjectMethods(record, result.Type.CppTypeName);
        result.NativeRequiredHeaders = _headers.GetNativeRequiredHeaders(record);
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
    /// <exception cref="NotSupportedException">The enum underlying type is unsupported.</exception>
    public void Add(EnumDecl declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        if (!_enumNames.Add(declaration.CanonicalDecl.Handle))
        {
            return;
        }

        if (declaration.IntegerType.CanonicalType is not BuiltinType builtinType)
        {
            throw new NotSupportedException($"Unsupported enum underlying type ({declaration.IntegerType.AsString})");
        }

        _enumModels.Add(new()
        {
            DescriptionItems = declaration.ToCommentProjection().DescriptionItems,
            Name = declaration.QualifiedName.ToValidCSharpName(),
            SourceType = declaration.QualifiedName,
            UnderlyingType = builtinType.ToDataType(),
            Members = declaration.Enumerators.Select(static enumConstant => new EnumMemberModel()
            {
                DescriptionItems = enumConstant.ToCommentProjection().DescriptionItems,
                Name = enumConstant.Name,
                Value = enumConstant.IsUnsigned
                    ? enumConstant.UnsignedInitVal.ToLiteral()
                    : enumConstant.InitVal.ToLiteral(),
            }).ToArray(),
        });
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

    private RecordModel[] GetNativeDependencyRecords(CXXRecordDecl record)
    {
        var dependencies = new HashSet<RecordModel>();
        var visitedTypes = new HashSet<CXType>();
        AddTemplateTypeDependencies(record, dependencies, visitedTypes);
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

    private void AddTemplateTypeDependencies(
        CXXRecordDecl record,
        HashSet<RecordModel> dependencies,
        HashSet<CXType> visitedTypes)
    {
        if (record is not ClassTemplateSpecializationDecl specialization)
        {
            return;
        }

        foreach (var argument in specialization.TemplateArgs.Where(static a =>
                     a.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type))
        {
            AddNativeDependency(argument.AsType, dependencies, visitedTypes);
        }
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

        AddTemplateTypeDependencies(dependency, dependencies, visitedTypes);
        if (TryUnwrapRecord(dependency) is not { } unwrapped
            || !HasDefinedTemplateArguments(unwrapped)
            || (!IsPubliclyAccessible(unwrapped) && !HasPublicTemplateArguments(unwrapped)))
        {
            return;
        }

        var dependencyModel = Add(unwrapped);
        dependencyModel.IsRequiredDependency = true;
        _ = dependencies.Add(dependencyModel);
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

        result.Type.RequiredHeaders = _headers.GetRequiredHeaders(type);
        return result.Type;
    }

    private BaseRelationModel CreateBaseRelation(CXXRecordDecl record, CXXBaseSpecifier baseSpecifier)
    {
        var baseRecord = baseSpecifier.Type.AsCXXRecordDecl?.Definition
            ?? throw new NotSupportedException($"Can't resolve base of '{record.TypeForDecl.AsString}'.");
        return new()
        {
            Base = Add(baseRecord),
            IsVirtual = baseSpecifier.IsVirtual,
            IsPublic = clang.getCXXAccessSpecifier(baseSpecifier.Handle) is CX_CXXAccessSpecifier.CX_CXXPublic,
            PointerAdjustment = GetPointerAdjustmentKind(record.Bases.Count, baseSpecifier.IsVirtual, record.NumVBases),
        };
    }

    private bool IsDefined(ClangSharp.Type type)
    {
        var addingType = type.CanonicalType.GetAddingType()?.CanonicalType;
        if (addingType is null
            || IsAnonymousTypeName(type.CanonicalType.AsString)
            || IsAnonymousTypeName(addingType.AsString)
            || !ClangTypeExtensions.IsSupportedBuiltinKind(addingType.Kind))
        {
            return false;
        }

        if (addingType is BuiltinType)
        {
            return true;
        }

        return addingType.TryGetEnumDecl(out var enumDeclaration)
            ? IsPubliclyAccessible(enumDeclaration)
            : TryUnwrapRecord(addingType.AsCXXRecordDecl?.Definition) is { } record && IsPubliclyAccessible(record);
    }

    private CXXRecordDecl? TryUnwrapRecord(CXXRecordDecl? record)
    {
        if (record is null
            || (record.Definition ?? record) is not ClassTemplateSpecializationDecl specialization
            || !IsHandleSpecialization(specialization))
        {
            return record;
        }

        return specialization.TryGetHandleElementType(_policy.IntrusiveHandlePrefixes, out var elementType)
            ? elementType.AsCXXRecordDecl?.Definition
            : null;
    }

    private bool IsHandleSpecialization(ClassTemplateSpecializationDecl record)
    {
        return ClangCursorExtensions.MatchesPrefix(record.TypeForDecl.AsString, _policy.IntrusiveHandlePrefixes);
    }

    private static bool HasDefinedTemplateArguments(CXXRecordDecl record)
    {
        return record is not ClassTemplateSpecializationDecl specialization
            || specialization.TemplateArgs
                .Where(static a => a.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
                .All(static a => a.AsType.GetAddingType()?.AsCXXRecordDecl is not { Definition: null, });
    }

    private static bool HasPublicTemplateArguments(CXXRecordDecl record)
    {
        return record is ClassTemplateSpecializationDecl specialization
            && IsPubliclyAccessibleTemplate(clang.getSpecializedCursorTemplate(specialization.Handle))
            && AreTemplateArgumentsPublic(specialization, visited: null);
    }

    private static bool AreTemplateArgumentsPublic(
        ClassTemplateSpecializationDecl specialization,
        HashSet<CXCursor>? visited)
    {
        foreach (var argument in specialization.TemplateArgs)
        {
            if (argument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
            {
                continue;
            }

            var argumentType = argument.AsType.GetAddingType();
            if (argumentType?.AsCXXRecordDecl is { } argumentRecord
                && !IsPubliclyAccessible(argumentRecord.Definition ?? argumentRecord, visited ?? []))
            {
                return false;
            }

            if (argumentType is not null
                && argumentType.TryGetEnumDecl(out var argumentEnum)
                && !IsPubliclyAccessible(argumentEnum))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPubliclyAccessibleTemplate(CXCursor cursor)
    {
        return cursor.kind is not (CXCursorKind.CXCursor_NoDeclFound
            or CXCursorKind.CXCursor_InvalidFile
            or CXCursorKind.CXCursor_NotImplemented
            or CXCursorKind.CXCursor_InvalidCode)
            && cursor.HasPublicAccessChain();
    }

    private static bool IsClosedTemplateSpecialization(CXXRecordDecl record)
    {
        return record is not ClassTemplateSpecializationDecl specialization
            || specialization.TemplateArgs.Any(static argument =>
                argument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type
                || argument.AsType.CanonicalType.Kind is not CXTypeKind.CXType_Void);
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
            || record.TypeForDecl.AsString.Contains("(unnamed", StringComparison.Ordinal)
            || !record.Handle.HasPublicAccessChain())
        {
            return false;
        }

        return record is not ClassTemplateSpecializationDecl specialization
            || AreTemplateArgumentsPublic(specialization, visited);
    }

    private static bool IsPubliclyAccessible(EnumDecl declaration)
    {
        return !string.IsNullOrWhiteSpace(declaration.Name)
            && !IsAnonymousTypeName(declaration.TypeForDecl.AsString)
            && declaration.Handle.HasPublicAccessChain();
    }

    private static bool DerivesFromType(CXXRecordDecl record, string rootCppTypeName, HashSet<CXCursor> visited)
    {
        record = record.Definition ?? record;
        if (!visited.Add(record.CanonicalDecl.Handle))
        {
            return false;
        }

        return string.Equals(record.TypeForDecl.CanonicalType.AsString, rootCppTypeName, StringComparison.Ordinal)
            || record.Bases.Any(baseSpecifier =>
                baseSpecifier.Type.AsCXXRecordDecl is { } baseRecord
                && DerivesFromType(baseRecord, rootCppTypeName, visited));
    }

    private static bool IsAnonymousTypeName(string cppTypeName)
    {
        return cppTypeName.Contains("(unnamed", StringComparison.Ordinal)
               || cppTypeName.Contains("(anonymous", StringComparison.Ordinal);
    }
}