// -----------------------------------------------------------------------
// <copyright file="ClangTypeResolver.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

using ClangSharp;

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Resolves Clang types into projection models by applying ordered <see cref="IClangTypeRule"/> rules.
/// </summary>
/// <param name="typeRules">The ordered projection rules.</param>
public sealed class ClangTypeResolver(IEnumerable<IClangTypeRule> typeRules)
{
    private readonly IClangTypeRule[] _typeRules = typeRules?.ToArray()
        ?? throw new ArgumentNullException(nameof(typeRules));

    /// <summary>
    /// Resolves a Clang type into its native and managed type model.
    /// </summary>
    /// <param name="type">The Clang type to resolve.</param>
    /// <returns>The resolved type model and any associated record or enum declaration.</returns>
    public ClangTypeResolveResult Resolve(ClangSharp.Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var originalType = type;
        var transport = TypeTransportModel.FromClang(type, out var terminalType);
        type = type.CanonicalType;

        if (TryGetEnumDecl(terminalType, out var enumDecl)
            && transport.Indirections.Count is 0)
        {
            return Complete(new()
            {
                Decl = type.AsCXXRecordDecl,
                Type = new()
                {
                    CppTypeName = enumDecl.QualifiedName,
                    CSharpPInvokeType = enumDecl.IntegerType.ToPInvokeDataType(),
                    CSharpPublicType = new(enumDecl.QualifiedName.ToValidCSharpName()),
                },
                Enum = enumDecl,
            }, terminalType, transport);
        }

        foreach (var typeRule in _typeRules)
        {
            if (typeRule.TryResolve(type, out var result))
            {
                return Complete(result, terminalType, transport);
            }
        }

        return Complete(new()
        {
            Decl = terminalType.AsCXXRecordDecl,
            Type = new()
            {
                CppTypeName = FormatCppTypeName(originalType, type, terminalType),
                CSharpPInvokeType = type.ToPInvokeDataType(),
                CSharpPublicType = type.ToPublicDataType(),
            },
        }, terminalType, transport);
    }

    private static string FormatCppTypeName(
        ClangSharp.Type originalType,
        ClangSharp.Type canonicalType,
        ClangSharp.Type canonicalTerminalType)
    {
        var cppTypeName = canonicalType.AsString;
        if (!TryGetPreservedStlTypedefName(originalType, out var preservedTypedefName))
        {
            return cppTypeName;
        }

        var canonicalTerminalName = GetUnqualifiedValueTypeName(canonicalTerminalType.AsString);
        if (string.IsNullOrEmpty(canonicalTerminalName))
        {
            return cppTypeName;
        }

        return cppTypeName.Replace(canonicalTerminalName, preservedTypedefName, StringComparison.Ordinal);
    }

    private static bool TryGetPreservedStlTypedefName(
        ClangSharp.Type type,
        [NotNullWhen(true)] out string? typedefName)
    {
        var current = type;
        while (true)
        {
            switch (current)
            {
                case PointerType pointerType:
                    current = pointerType.PointeeType;
                    continue;

                case LValueReferenceType lValueReferenceType:
                    current = lValueReferenceType.PointeeType;
                    continue;

                case RValueReferenceType rValueReferenceType:
                    current = rValueReferenceType.PointeeType;
                    continue;

                case ParenType parenType:
                    current = parenType.InnerType;
                    continue;

                case AttributedType attributedType:
                    current = attributedType.ModifiedType;
                    continue;

                case TypedefType typedefType:
                    var qualifiedName = typedefType.Decl.QualifiedName;
                    if (qualifiedName is "std::_Container_base" or "std::_Iterator_base")
                    {
                        typedefName = qualifiedName;
                        return true;
                    }

                    var desugared = typedefType.Desugar;
                    if (ReferenceEquals(desugared, current) || desugared.Handle == current.Handle)
                    {
                        typedefName = null;
                        return false;
                    }

                    current = desugared;
                    continue;

                default:
                    typedefName = null;
                    return false;
            }
        }
    }

    private static ClangTypeResolveResult Complete(
        ClangTypeResolveResult result,
        ClangSharp.Type terminalType,
        TypeTransportModel transport)
    {
        result.Type.CppValueTypeName = GetUnqualifiedValueTypeName(terminalType.AsString);
        result.Type.IsRecord = terminalType.AsCXXRecordDecl is not null;
        result.Type.Transport = transport;
        return result;
    }

    private static string GetUnqualifiedValueTypeName(string typeName)
    {
        const string Prefix = "const ";
        const string Suffix = " const";
        var result = typeName.Trim();
        if (result.StartsWith(Prefix, StringComparison.Ordinal))
        {
            result = result[Prefix.Length..];
        }

        if (result.EndsWith(Suffix, StringComparison.Ordinal))
        {
            result = result[..^Suffix.Length];
        }

        return result;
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
}