// -----------------------------------------------------------------------
// <copyright file="Utf8StringTypeRule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Resolves native UTF-8 <c>const char*</c> pointer types into managed <see cref="ReadOnlySpan{T}"/> projections.
/// </summary>
public sealed class Utf8StringTypeRule : IClangTypeRule
{
    private static readonly DataType ReadOnlyUtf8SpanType = DataType.FromType(typeof(ReadOnlySpan<byte>));

    /// <inheritdoc/>
    public bool TryResolve(ClangSharp.Type type, out ClangTypeResolveResult result)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!IsConstCharPointer(type))
        {
            result = null!;
            return false;
        }

        result = new()
        {
            Decl = null,
            Type = new()
            {
                CppTypeName = type.AsString,
                CSharpPInvokeType = DataType.Byte.Pointer,
                CSharpPublicType = ReadOnlyUtf8SpanType,
            },
        };

        return true;
    }

    private static bool IsConstCharPointer(ClangSharp.Type type)
    {
        // Structural check on canonical const-qualified char pointees covers typedef aliases as well.
        return type is PointerType pointerType
               && pointerType.PointeeType.IsLocalConstQualified
               && pointerType.PointeeType.Desugar is BuiltinType builtinType
               && builtinType.Kind is CXTypeKind.CXType_Char_S
                   or CXTypeKind.CXType_SChar
                   or CXTypeKind.CXType_Char_U
                   or CXTypeKind.CXType_UChar;
    }
}