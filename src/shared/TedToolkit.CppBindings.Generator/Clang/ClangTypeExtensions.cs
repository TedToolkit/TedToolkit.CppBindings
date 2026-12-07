// -----------------------------------------------------------------------
// <copyright file="ClangTypeExtensions.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Provides shared Clang type, identifier, file-stem, and documentation-comment projection helpers.
/// </summary>
public static class ClangTypeExtensions
{
    private const int MaximumGeneratedFileStemLength = 120;

    /// <summary>
    /// Converts a Clang type into its projected public C# data type.
    /// </summary>
    /// <param name="type">The Clang type to convert.</param>
    /// <returns>The projected public data type.</returns>
    public static DataType ToPublicDataType(this ClangSharp.Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (type.DePointer() is
            {
                CanonicalType: BuiltinType
                {
                    Kind: CXTypeKind.CXType_Void,
                },
            })
        {
            return type.ToPInvokeDataType();
        }

        if (type.DePointer() is { } pointer)
        {
            return pointer.IsLocalConstQualified
                ? pointer.ToPInvokeDataType().RefReadonly
                : pointer.ToPInvokeDataType().Ref;
        }

        return type.ToPInvokeDataType();
    }

    /// <summary>
    /// Walks through pointers and const wrappers until the underlying type is reached.
    /// </summary>
    /// <param name="type">The type to unwrap.</param>
    /// <returns>The innermost type, or <see langword="null"/>.</returns>
    public static ClangSharp.Type? GetAddingType(this ClangSharp.Type? type)
    {
        if (type is null)
        {
            return null;
        }

        if (DePointer(type) is { } pointer)
        {
            return GetAddingType(pointer);
        }

        if (DeConst(type) is { } constPointer)
        {
            return GetAddingType(constPointer);
        }

        return type;
    }

    /// <summary>
    /// Converts a Clang type into its projected P/Invoke C# data type.
    /// </summary>
    /// <param name="type">The Clang type to convert.</param>
    /// <returns>The projected P/Invoke data type.</returns>
    public static DataType ToPInvokeDataType(this ClangSharp.Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        type = type.CanonicalType;

        if (type.DeConst() is { } constType)
        {
            return constType.ToPInvokeDataType();
        }

        if (type.DePointer() is { } pointer)
        {
            return pointer.ToPInvokeDataType().Pointer;
        }

        if (type is BuiltinType builtinType)
        {
            return builtinType.ToDataType();
        }

        return new(type.AsString.ToGeneratedTypeName());
    }

    /// <summary>
    /// Returns whether a Clang type kind is supported by managed builtin projection.
    /// </summary>
    /// <param name="kind">The Clang type kind.</param>
    /// <returns><see langword="false"/> for unsupported exotic or dependent type kinds; otherwise <see langword="true"/>.</returns>
    public static bool IsSupportedBuiltinKind(CXTypeKind kind)
    {
        return kind is not (CXTypeKind.CXType_LongDouble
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
            or CXTypeKind.CXType_Ibm128);
    }

    /// <summary>
    /// Converts a Clang builtin type into its projected C# data type.
    /// </summary>
    /// <param name="builtinType">The builtin type to convert.</param>
    /// <returns>The projected data type.</returns>
    /// <exception cref="NotSupportedException">Thrown when the builtin type cannot be projected.</exception>
    public static DataType ToDataType(this BuiltinType builtinType)
    {
        ArgumentNullException.ThrowIfNull(builtinType);

        return builtinType.Kind switch
        {
            CXTypeKind.CXType_Void => DataType.Void,
            CXTypeKind.CXType_Bool => DataType.Bool,
            CXTypeKind.CXType_Char_U or CXTypeKind.CXType_UChar => DataType.Byte,
            CXTypeKind.CXType_Char16 => DataType.Char,
            CXTypeKind.CXType_WChar when builtinType.Handle.SizeOf == 2 => DataType.Char,
            CXTypeKind.CXType_WChar when builtinType.Handle.SizeOf == 4 => DataType.Int,
            CXTypeKind.CXType_Char32 => DataType.Uint,
            CXTypeKind.CXType_UShort => DataType.Ushort,
            CXTypeKind.CXType_UInt => DataType.Uint,
            CXTypeKind.CXType_ULong => DataType.FromType<CULong>(),
            CXTypeKind.CXType_ULongLong => DataType.Ulong,
            CXTypeKind.CXType_UInt128 => DataType.FromType<UInt128>(),
            CXTypeKind.CXType_Char_S or CXTypeKind.CXType_SChar => DataType.Sbyte,
            CXTypeKind.CXType_Short => DataType.Short,
            CXTypeKind.CXType_Int => DataType.Int,
            CXTypeKind.CXType_Long => DataType.FromType<CLong>(),
            CXTypeKind.CXType_LongLong => DataType.Long,
            CXTypeKind.CXType_Int128 => DataType.FromType<Int128>(),
            CXTypeKind.CXType_Float => DataType.Float,
            CXTypeKind.CXType_Double => DataType.Double,
            CXTypeKind.CXType_Float16 or CXTypeKind.CXType_Half => DataType.FromType<Half>(),
            CXTypeKind.CXType_NullPtr => DataType.FromType<nint>(),
            var kind when !IsSupportedBuiltinKind(kind)
                => throw new NotSupportedException(
                    $"Unsupported builtin type ({builtinType.AsString}, {builtinType.Kind})"),
            _ => throw new NotSupportedException($"Unknown builtin type ({builtinType.AsString}, {builtinType.Kind})"),
        };
    }

    /// <summary>
    /// Converts an arbitrary native identifier into a valid C# identifier.
    /// </summary>
    /// <param name="name">The identifier to normalize.</param>
    /// <returns>The normalized C# identifier.</returns>
    public static string ToValidCSharpName(this string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var builder = new StringBuilder(name.Length);
        var last = false;
        foreach (var c in name)
        {
            if (builder.Length is 0 && char.IsNumber(c))
            {
                AppendUnderscore();
            }
            else if (char.IsLetterOrDigit(c))
            {
                Append(c);
            }
            else
            {
                AppendUnderscore();
            }
        }

        if (last)
        {
            _ = builder.Remove(builder.Length - 1, 1);
        }

        return builder.ToString();

        void Append(char c)
        {
            _ = builder.Append(c);
            last = false;
        }

        void AppendUnderscore()
        {
            if (last)
            {
                return;
            }

            _ = builder.Append('_');
            last = true;
        }
    }

    /// <summary>
    /// Converts a native type spelling into a stable generated type name without losing pointer and reference identity.
    /// </summary>
    /// <param name="name">The native type spelling to normalize.</param>
    /// <returns>The normalized generated type name.</returns>
    public static string ToGeneratedTypeName(this string name)
    {
        return NativeExportNameBuilder.GetTypeIdentifier(name);
    }

    /// <summary>
    /// Shortens a generated type name only when required for a portable physical file name.
    /// </summary>
    /// <param name="name">The generated type name.</param>
    /// <param name="maximumLength">The physical filename budget, including the stable hash suffix.</param>
    /// <returns>The original name, or a readable prefix followed by a stable content hash.</returns>
    public static string ToGeneratedFileStem(this string name, int maximumLength = MaximumGeneratedFileStemLength)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumLength, 18);
        if (name.Length <= maximumLength)
        {
            return name;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
        return string.Concat(
            name.AsSpan(0, maximumLength - hash.Length - 1),
            "_",
            hash);
    }

    /// <summary>
    /// Projects the parsed comment information for a Clang cursor.
    /// </summary>
    /// <param name="cursor">The cursor to inspect.</param>
    /// <returns>The extracted comment projection.</returns>
    public static CommentProjection ToCommentProjection(this Cursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);

        return cursor.Handle.ToCommentProjection();
    }

    /// <summary>
    /// Projects the parsed comment information for a native Clang cursor handle.
    /// </summary>
    /// <param name="cursor">The cursor handle to inspect.</param>
    /// <returns>The extracted comment projection.</returns>
    public static CommentProjection ToCommentProjection(this CXCursor cursor)
    {
        return ClangCommentProjector.Project(cursor);
    }

    private static ClangSharp.Type? DePointer(this ClangSharp.Type? type)
    {
        return type is PointerType or LValueReferenceType or RValueReferenceType ? type.PointeeType : null;
    }

    private static ClangSharp.Type? DeConst(this ClangSharp.Type? type)
    {
        return type?.IsLocalConstQualified is true ? type.Desugar : null;
    }
}