// -----------------------------------------------------------------------
// <copyright file="ClangFieldProjector.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Projects Clang record fields into physical layout models, including MSVC x64 reference and bitfield storage proofs.
/// </summary>
internal static class ClangFieldProjector
{
    /// <summary>
    /// Verifies whether a field's physical storage layout is proved for the translation unit's target ABI.
    /// </summary>
    /// <param name="record">The declaring record model.</param>
    /// <param name="field">The field declaration.</param>
    /// <param name="unsupportedDeclarations">Diagnostic sink for omitted unproved fields.</param>
    /// <returns><see langword="true"/> when field storage is proved.</returns>
    internal static bool HasProvedStorage(
        RecordModel record,
        FieldDecl field,
        List<string> unsupportedDeclarations)
    {
        if ((!field.IsBitField && field.Type.CanonicalType is not ReferenceType) || IsMsvcX64(field, out var triple))
        {
            return true;
        }

        unsupportedDeclarations.Add($"field {field.Name} in {record.Type.CppTypeName}: storage is not proved for "
            + $"{triple}; field omitted from the managed projection.");
        return false;
    }

    /// <summary>
    /// Projects a Clang field declaration into a normalized <see cref="FieldModel"/>.
    /// </summary>
    /// <param name="fieldDecl">The Clang field declaration.</param>
    /// <param name="declaringRecord">The declaring record declaration.</param>
    /// <param name="templateProjection">Optional template projection for the declaring record.</param>
    /// <param name="projectType">Callback that resolves and registers the field's Clang type.</param>
    /// <returns>The projected field model.</returns>
    /// <exception cref="NotSupportedException">The field storage layout cannot be proved.</exception>
    internal static FieldModel Project(
        FieldDecl fieldDecl,
        CXXRecordDecl declaringRecord,
        TemplateProjectionModel? templateProjection,
        Func<ClangSharp.Type, TypeModel> projectType)
    {
        var commentProjection = fieldDecl.ToCommentProjection();
        var offset = fieldDecl.Handle.OffsetOfField / 8;
        var size = clang.Type_getSizeOf(fieldDecl.Type.Handle);
        var alignment = clang.Type_getAlignOf(fieldDecl.Type.Handle);
        if (fieldDecl.Type.CanonicalType is ReferenceType)
        {
            if (!IsMsvcX64(fieldDecl, out var triple))
            {
                throw new NotSupportedException($"Reference member storage is not proved for target {triple}.");
            }

            // The supported MSVC x64 ABI stores references as naturally aligned addresses.
            size = 8;
            alignment = 8;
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
            Type = projectType(fieldDecl.Type),
            Offset = storageOffset,
            Size = size,
            Alignment = alignment,
        };
    }

    private static bool IsMsvcX64(FieldDecl field, out string triple)
    {
        using var target = field.TranslationUnit.Handle.TargetInfo;
        triple = target.Triple.CString;
        return target.PointerWidth == 64 && triple.Contains("windows-msvc", StringComparison.Ordinal);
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
        if (!IsMsvcX64(field, out _))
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
}