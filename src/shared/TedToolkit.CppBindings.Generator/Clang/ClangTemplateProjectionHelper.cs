// -----------------------------------------------------------------------
// <copyright file="ClangTemplateProjectionHelper.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Globalization;
using System.Text.RegularExpressions;

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Projects C++ class template specializations into generic managed layouts when physical layout
/// invariance is proved, and falls back to closed specializations otherwise.
/// </summary>
internal static class ClangTemplateProjectionHelper
{
    private static readonly Regex NativeIdentifierRegex = new("[A-Za-z_][A-Za-z0-9_]*");

    /// <summary>
    /// Creates a generic template projection for a class template specialization when eligible.
    /// </summary>
    /// <param name="record">The record declaration.</param>
    /// <param name="resolver">The Clang type resolver.</param>
    /// <param name="isHandleSpecialization">Identifies intrusive handle specializations.</param>
    /// <returns>The template projection, or <see langword="null"/> when the record must stay closed.</returns>
    internal static TemplateProjectionModel? CreateProjection(
        CXXRecordDecl record,
        ClangTypeResolver resolver,
        Func<ClassTemplateSpecializationDecl, bool> isHandleSpecialization)
    {
        if (record is not ClassTemplateSpecializationDecl specialization
            || specialization.IsExplicitSpecialization
            || isHandleSpecialization(specialization))
        {
            // An explicit specialization owns its declarations, not the primary template's fields.
            return null;
        }

        var specializedCursor = clang.getSpecializedCursorTemplate(specialization.Handle);
        if (specializedCursor.kind is CXCursorKind.CXCursor_ClassTemplatePartialSpecialization)
        {
            // Keep the exact closed projection until the wrapper exposes the partial-specialization parameter list.
            return null;
        }

        var parameters = specialization.SpecializedTemplate.TemplateParameters;
        var arguments = specialization.TemplateArgs;
        if (parameters.Count is 0 || parameters.Count != arguments.Count)
        {
            return null;
        }

        var nativeSpellings = GetTemplateArgumentSpellings(record.TypeForDecl.AsString, arguments);
        var projections = new TemplateArgumentProjection[arguments.Count];
        var genericCount = 0;
        for (var index = 0; index < arguments.Count; index++)
        {
            var parameterName = string.IsNullOrWhiteSpace(parameters[index].Name)
                ? $"T{index + 1}"
                : parameters[index].Name.ToValidCSharpName();
            var argument = arguments[index];
            var nativeArgument = nativeSpellings[index];
            if (parameters[index] is TemplateTypeParmDecl
                && IsManagedGenericArgument(argument, resolver, out var closedCSharpType))
            {
                projections[index] = new()
                {
                    ParameterName = parameterName,
                    NativeArgument = nativeArgument,
                    ClosedCSharpType = closedCSharpType,
                    Kind = TemplateArgumentProjectionKind.Generic,
                };
                genericCount++;
            }
            else
            {
                projections[index] = new()
                {
                    ParameterName = parameterName,
                    NativeArgument = nativeArgument,
                    Kind = TemplateArgumentProjectionKind.Fixed,
                };
            }
        }

        if (genericCount is 0)
        {
            return null;
        }

        var familyName = specialization.SpecializedTemplate.QualifiedName.ToGeneratedTypeName();
        foreach (var fixedArgument in projections.Where(static argument =>
                     argument.Kind is TemplateArgumentProjectionKind.Fixed))
        {
            familyName += "_" + ToFixedTemplateArgumentToken(fixedArgument.NativeArgument);
        }

        var genericArguments = projections.Where(static argument =>
                argument.Kind is TemplateArgumentProjectionKind.Generic)
            .ToArray();
        return new()
        {
            FixedTypeName = record.TypeForDecl.AsString.ToGeneratedTypeName(),
            NativeTemplateName = specialization.SpecializedTemplate.QualifiedName,
            NativeTypePattern = CreateNativeTemplatePattern(specialization.SpecializedTemplate.QualifiedName, projections),
            FamilyName = familyName,
            DeclarationTypeName = familyName + "<"
                + string.Join(", ", genericArguments.Select(static argument => argument.ParameterName)) + ">",
            ClosedTypeName = familyName + "<"
                + string.Join(", ", genericArguments.Select(static argument => argument.ClosedCSharpType)) + ">",
            Arguments = projections,
        };
    }

    /// <summary>
    /// Verifies whether all fields occupy a contiguous sequential layout suitable for generic projection.
    /// </summary>
    /// <param name="record">The candidate record model.</param>
    /// <returns><see langword="true"/> when a generic physical layout is proved.</returns>
    internal static bool HasGenericPhysicalLayout(RecordModel record)
    {
        var currentOffset = 0L;
        foreach (var field in record.FieldModels.OrderBy(static field => field.Offset))
        {
            if (field.BitWidth.HasValue || field.Offset != currentOffset)
            {
                return false;
            }

            if (string.IsNullOrEmpty(field.CSharpTemplateType)
                && !string.IsNullOrEmpty(field.CppTemplateType)
                && !string.Equals(
                    field.CppTemplateType,
                    field.Type.CppTypeName,
                    StringComparison.Ordinal))
            {
                // The field depends on template arguments through a nested native type that has
                // not itself been projected as a managed generic layout.
                return false;
            }

            currentOffset = checked(currentOffset + field.Size);
        }

        return currentOffset == record.Size || (record.FieldModels.Count is 0 && record.Size is 1);
    }

    /// <summary>
    /// Reverts a record's template projection back to its fixed closed type name.
    /// </summary>
    /// <param name="record">The record model to keep closed.</param>
    internal static void KeepClosed(RecordModel record)
    {
        var projection = record.TemplateProjection;
        if (projection is null)
        {
            return;
        }

        record.Type.CSharpPInvokeType = new(projection.FixedTypeName);
        record.Type.CSharpPublicType = new(projection.FixedTypeName);
        record.TemplateProjection = null;
    }

    /// <summary>
    /// Finalizes generic template projections and rewrites managed references across all admitted records.
    /// </summary>
    /// <param name="records">The admitted records.</param>
    internal static void FinalizeReferences(RecordModel[] records)
    {
        var admitted = records.ToHashSet();
        foreach (var record in records.Where(static record => record.TemplateProjection is not null))
        {
            if (record.FieldModels.Any(static field => field.UsesIntrusiveHandleReferenceStorage)
                || !HasGenericPhysicalLayout(record)
                || record.TemplateProjection!.GenericArguments.Any(argument =>
                    argument.ReferencedRecord is { } dependency && !admitted.Contains(dependency)))
            {
                KeepClosed(record);
            }
        }

        KeepAmbiguousSpecializationsClosed(records);
        var replacements = records
            .Where(static record => record.TemplateProjection is not null)
            .Select(static record => record.TemplateProjection!)
            .ToDictionary(static projection => projection.FixedTypeName, StringComparer.Ordinal);
        if (replacements.Count is 0)
        {
            return;
        }

        var resolved = new HashSet<string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projection in replacements.Values)
        {
            ResolveTemplateProjection(projection, replacements, resolved, resolving);
        }

        foreach (var record in records)
        {
            if (record.TemplateProjection is not null)
            {
                record.Type.CSharpPInvokeType = new(record.TemplateProjection.ClosedTypeName);
                record.Type.CSharpPublicType = new(record.TemplateProjection.ClosedTypeName);
            }

            UpdateManagedType(record.Type, replacements, resolved, resolving);
            foreach (var field in record.FieldModels)
            {
                UpdateManagedType(field.Type, replacements, resolved, resolving);
            }

            foreach (var method in record.MethodModels)
            {
                UpdateManagedType(method.ReturnType, replacements, resolved, resolving);
                foreach (var parameter in method.Parameters)
                {
                    UpdateManagedType(parameter.Type, replacements, resolved, resolving);
                }
            }
        }
    }

    /// <summary>
    /// Finds the primary template field matching a specialized field declaration.
    /// </summary>
    /// <param name="fieldDecl">The specialized field declaration.</param>
    /// <param name="declaringRecord">The declaring specialization record.</param>
    /// <param name="templateProjection">The record's template projection.</param>
    /// <returns>The primary template field, or <see langword="null"/>.</returns>
    internal static FieldDecl? GetTemplateField(
        FieldDecl fieldDecl,
        CXXRecordDecl declaringRecord,
        TemplateProjectionModel? templateProjection)
    {
        if (templateProjection is null
            || declaringRecord is not ClassTemplateSpecializationDecl specialization)
        {
            return null;
        }

        return specialization.SpecializedTemplate.TemplatedDecl.Fields
            .FirstOrDefault(candidate => string.Equals(candidate.Name, fieldDecl.Name, StringComparison.Ordinal));
    }

    /// <summary>
    /// Resolves a template field's direct managed generic type parameter spelling, if applicable.
    /// </summary>
    /// <param name="templateField">The primary template field declaration.</param>
    /// <param name="templateProjection">The record's template projection.</param>
    /// <returns>The generic type spelling, or an empty string.</returns>
    internal static string GetDirectTemplateFieldType(
        FieldDecl? templateField,
        TemplateProjectionModel? templateProjection)
    {
        if (templateField is null || templateProjection is null)
        {
            return "";
        }

        var current = templateField.Type;
        var pointerDepth = 0;
        while (current is PointerType)
        {
            pointerDepth++;
            current = current.PointeeType;
        }

        if (current is not TemplateTypeParmType templateParameter
            || templateParameter.Index >= templateProjection.Arguments.Count)
        {
            return "";
        }

        var argument = templateProjection.Arguments[(int)templateParameter.Index];
        if (argument.Kind is not TemplateArgumentProjectionKind.Generic)
        {
            return "";
        }

        return argument.ParameterName + new string('*', pointerDepth);
    }

    private static void KeepAmbiguousSpecializationsClosed(IReadOnlyList<RecordModel> records)
    {
        foreach (var specialization in records
                     .Where(static record => record.TemplateProjection is not null)
                     .GroupBy(static record => (
                         record.TemplateProjection!.FamilyName,
                         record.TemplateProjection.ClosedTypeName))
                     .Where(static group => group
                         .Select(static record => record.Type.CppTypeName)
                         .Distinct(StringComparer.Ordinal)
                         .Skip(1)
                         .Any())
                     .SelectMany(static group => group))
        {
            KeepClosed(specialization);
        }

        foreach (var family in records
                     .Where(static record => record.TemplateProjection is not null)
                     .GroupBy(static record => record.TemplateProjection!.FamilyName, StringComparer.Ordinal))
        {
            var shapes = family.Select(GetTemplatePhysicalShape)
                .Distinct(StringComparer.Ordinal)
                .Take(2)
                .Count();
            var pack = GetCommonTemplatePacking(family.ToArray());
            if (shapes < 2 && pack > 0)
            {
                foreach (var specialization in family)
                {
                    specialization.TemplateProjection!.ManagedPack = pack;
                }

                continue;
            }

            foreach (var specialization in family)
            {
                KeepClosed(specialization);
            }
        }
    }

    private static int GetCommonTemplatePacking(IReadOnlyList<RecordModel> family)
    {
        foreach (var pack in new[] { 8, 4, 2, 1, })
        {
            if (family.All(record => MatchesSequentialPacking(record, pack)))
            {
                return pack;
            }
        }

        return 0;
    }

    private static bool MatchesSequentialPacking(RecordModel record, int pack)
    {
        var offset = 0L;
        var alignment = 1L;
        foreach (var field in record.FieldModels.OrderBy(static field => field.Offset))
        {
            var fieldAlignment = Math.Min(field.Alignment, pack);
            if (fieldAlignment <= 0 || field.BitWidth.HasValue)
            {
                return false;
            }

            offset = checked(((offset + fieldAlignment - 1) / fieldAlignment) * fieldAlignment);
            if (offset != field.Offset)
            {
                return false;
            }

            offset = checked(offset + field.Size);
            alignment = Math.Max(alignment, fieldAlignment);
        }

        var size = Math.Max(1, checked(((offset + alignment - 1) / alignment) * alignment));
        return size == record.Size && alignment == record.Alignment;
    }

    private static string GetTemplatePhysicalShape(RecordModel record)
    {
        return string.Join(
            "\n",
            record.ObjectKind,
            record.UsesIntrusiveReferenceCounting,
            string.Join("|", record.Bases.Where(static relation => relation.IsPublic)
                .Select(static relation => relation.Base.Type.CppTypeName)),
            string.Join("|", record.FieldModels.Select(static field =>
                string.Join(":", field.Name, field.CppTemplateType, field.CSharpTemplateType))));
    }

    private static void ResolveTemplateProjection(
        TemplateProjectionModel projection,
        IReadOnlyDictionary<string, TemplateProjectionModel> replacements,
        HashSet<string> resolved,
        HashSet<string> resolving)
    {
        if (resolved.Contains(projection.FixedTypeName)
            || !resolving.Add(projection.FixedTypeName))
        {
            return;
        }

        foreach (var argument in projection.GenericArguments)
        {
            argument.ClosedCSharpType = ReplaceManagedTemplateReferences(
                argument.ClosedCSharpType,
                replacements,
                resolved,
                resolving);
        }

        projection.ClosedTypeName = projection.FamilyName + "<"
            + string.Join(", ", projection.GenericArguments.Select(static argument => argument.ClosedCSharpType))
            + ">";
        _ = resolving.Remove(projection.FixedTypeName);
        _ = resolved.Add(projection.FixedTypeName);
    }

    private static void UpdateManagedType(
        TypeModel type,
        IReadOnlyDictionary<string, TemplateProjectionModel> replacements,
        HashSet<string> resolved,
        HashSet<string> resolving)
    {
        type.CSharpPInvokeType = ReplaceManagedTemplateReferences(
            type.CSharpPInvokeType, replacements, resolved, resolving);
        type.CSharpPublicType = ReplaceManagedTemplateReferences(
            type.CSharpPublicType, replacements, resolved, resolving);
        type.IntrusiveHandleElementType = ReplaceManagedTemplateReferences(
            type.IntrusiveHandleElementType, replacements, resolved, resolving);
    }

    private static DataType ReplaceManagedTemplateReferences(
        DataType source,
        IReadOnlyDictionary<string, TemplateProjectionModel> replacements,
        HashSet<string> resolved,
        HashSet<string> resolving)
    {
        return new(ReplaceManagedTemplateReferences(source.Type.ToCode(), replacements, resolved, resolving))
        {
            StorageKind = source.StorageKind,
            IsArray = source.IsArray,
            PointCounter = source.PointCounter,
        };
    }

    private static string ReplaceManagedTemplateReferences(
        string value,
        IReadOnlyDictionary<string, TemplateProjectionModel> replacements,
        HashSet<string> resolved,
        HashSet<string> resolving)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        return NativeIdentifierRegex.Replace(value, match =>
        {
            if (!replacements.TryGetValue(match.Value, out var projection))
            {
                return match.Value;
            }

            var next = match.Index + match.Length;
            while (next < value.Length && char.IsWhiteSpace(value[next]))
            {
                next++;
            }

            if (next < value.Length && value[next] is '<')
            {
                return match.Value;
            }

            ResolveTemplateProjection(projection, replacements, resolved, resolving);
            return projection.ClosedTypeName;
        });
    }

    private static string CreateNativeTemplatePattern(
        string nativeTemplateName,
        IReadOnlyList<TemplateArgumentProjection> arguments)
    {
        return nativeTemplateName + "<" + string.Join(", ", arguments.Select(static argument =>
            argument.Kind is TemplateArgumentProjectionKind.Generic
                ? argument.ParameterName
                : argument.NativeArgument)) + ">";
    }

    private static bool IsManagedGenericArgument(
        TemplateArgument argument,
        ClangTypeResolver resolver,
        out string closedCSharpType)
    {
        closedCSharpType = "";
        if (argument.Kind is not CXTemplateArgumentKind.CXTemplateArgumentKind_Type
            || argument.AsType.CanonicalType.Kind is CXTypeKind.CXType_Void)
        {
            return false;
        }

        if (argument.AsType.CanonicalType.AsCXXRecordDecl is { Definition: null, })
        {
            return false;
        }

        var transport = TypeTransportModel.FromClang(argument.AsType, out _);
        if (transport.Indirections.Count is not 0)
        {
            return false;
        }

        closedCSharpType = resolver.Resolve(argument.AsType).Type.CSharpPublicType.ToCode();
        return !string.IsNullOrWhiteSpace(closedCSharpType)
               && closedCSharpType is not "void"
               && !closedCSharpType.Contains('*', StringComparison.Ordinal)
               && !closedCSharpType.Contains('&', StringComparison.Ordinal);
    }

    private static string[] GetTemplateArgumentSpellings(
        string nativeTypeName,
        IReadOnlyList<TemplateArgument> arguments)
    {
        var result = SplitInnermostTemplateArguments(nativeTypeName);
        while (result.Count < arguments.Count)
        {
            result.Add(GetTemplateArgumentFallback(arguments[result.Count]));
        }

        if (result.Count > arguments.Count)
        {
            result.RemoveRange(arguments.Count, result.Count - arguments.Count);
        }

        return result.ToArray();
    }

    private static List<string> SplitInnermostTemplateArguments(string nativeTypeName)
    {
        var close = nativeTypeName.LastIndexOf('>', StringComparison.Ordinal);
        if (close < 0)
        {
            return [];
        }

        var depth = 0;
        var open = -1;
        for (var index = close; index >= 0; index--)
        {
            switch (nativeTypeName[index])
            {
                case '>':
                    depth++;
                    break;

                case '<':
                    depth--;
                    if (depth is 0)
                    {
                        open = index;
                        index = -1;
                    }

                    break;
            }
        }

        if (open < 0)
        {
            return [];
        }

        var contents = nativeTypeName.AsSpan(open + 1, close - open - 1);
        var result = new List<string>();
        var start = 0;
        depth = 0;
        for (var index = 0; index < contents.Length; index++)
        {
            switch (contents[index])
            {
                case '<':
                case '(':
                case '[':
                case '{':
                    depth++;
                    break;

                case '>':
                case ')':
                case ']':
                case '}':
                    depth--;
                    break;

                case ',' when depth is 0:
                    result.Add(contents[start..index].Trim().ToString());
                    start = index + 1;
                    break;
            }
        }

        result.Add(contents[start..].Trim().ToString());
        return result;
    }

    private static string GetTemplateArgumentFallback(TemplateArgument argument)
    {
        return argument.Kind switch
        {
            CXTemplateArgumentKind.CXTemplateArgumentKind_Type => argument.AsType.AsString,
            CXTemplateArgumentKind.CXTemplateArgumentKind_Integral
                when argument.IntegralType.CanonicalType.Kind is CXTypeKind.CXType_Bool =>
                argument.AsIntegral is 0 ? "false" : "true",
            CXTemplateArgumentKind.CXTemplateArgumentKind_Integral =>
                argument.AsIntegral.ToString(CultureInfo.InvariantCulture),
            CXTemplateArgumentKind.CXTemplateArgumentKind_Declaration => argument.AsDecl.QualifiedName,
            CXTemplateArgumentKind.CXTemplateArgumentKind_NullPtr => "nullptr",
            _ => "argument",
        };
    }

    private static string ToFixedTemplateArgumentToken(string nativeArgument)
    {
        var value = nativeArgument.Trim();
        if (value is ['-', ..])
        {
            value = "minus_" + value[1..];
        }
        else if (value is ['+', ..])
        {
            value = "plus_" + value[1..];
        }

        value = value.ToGeneratedTypeName().Trim('_');
        return string.IsNullOrEmpty(value) ? "argument" : value;
    }
}