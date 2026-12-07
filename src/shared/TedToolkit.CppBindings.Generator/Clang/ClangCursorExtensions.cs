// -----------------------------------------------------------------------
// <copyright file="ClangCursorExtensions.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;

using ClangSharp;
using ClangSharp.Interop;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Provides shared Clang cursor, access-specifier, header-location, and handle-template inspection helpers.
/// </summary>
public static class ClangCursorExtensions
{
    /// <summary>
    /// Extracts the underlying <see cref="EnumDecl"/> from a Clang enum type, when present.
    /// </summary>
    /// <param name="type">The Clang type to inspect.</param>
    /// <param name="enumDecl">When successful, receives the enum declaration.</param>
    /// <returns><see langword="true"/> when <paramref name="type"/> refers to an enum.</returns>
    public static bool TryGetEnumDecl(this ClangSharp.Type type, [NotNullWhen(true)] out EnumDecl? enumDecl)
    {
        ArgumentNullException.ThrowIfNull(type);
        enumDecl = type switch
        {
            EnumType enumType => enumType.Decl,
            _ => type.AsTagDecl as EnumDecl,
        };
        return enumDecl is not null;
    }

    /// <summary>
    /// Returns whether <paramref name="cursor"/> and all of its enclosing record/template scopes have public C++ access.
    /// </summary>
    /// <param name="cursor">The Clang cursor to inspect.</param>
    /// <returns><see langword="true"/> when the declaration is publicly accessible up to namespace/translation-unit scope.</returns>
    public static bool HasPublicAccessChain(this CXCursor cursor)
    {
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

    /// <summary>
    /// Returns whether no cursor along <paramref name="cursor"/>'s semantic parent chain is private or protected.
    /// </summary>
    /// <param name="cursor">The Clang cursor to inspect.</param>
    /// <returns><see langword="true"/> when no enclosing declaration is private or protected.</returns>
    public static bool IsPublicDeclaration(this CXCursor cursor)
    {
        var current = cursor;
        while (current.kind is not (CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_NoDeclFound))
        {
            if (clang.getCXXAccessSpecifier(current) is
                CX_CXXAccessSpecifier.CX_CXXPrivate or CX_CXXAccessSpecifier.CX_CXXProtected)
            {
                return false;
            }

            var parent = clang.getCursorSemanticParent(current);
            if (parent == current)
            {
                break;
            }

            current = parent;
        }

        return true;
    }

    /// <summary>
    /// Computes the <c>::</c>-qualified C++ name of a Clang cursor from its semantic parent chain.
    /// </summary>
    /// <param name="cursor">The Clang cursor.</param>
    /// <returns>The qualified C++ name.</returns>
    public static string GetQualifiedName(this CXCursor cursor)
    {
        var names = new Stack<string>();
        var current = cursor;
        while (!current.IsNull && current.kind != CXCursorKind.CXCursor_TranslationUnit)
        {
            using var name = current.Spelling;
            var spelling = name.CString;
            if (!string.IsNullOrWhiteSpace(spelling))
            {
                names.Push(spelling);
            }

            current = current.SemanticParent;
        }

        return string.Join("::", names);
    }

    /// <summary>
    /// Returns whether a cursor kind represents an open C++ template or template parameter declaration.
    /// </summary>
    /// <param name="kind">The cursor kind.</param>
    /// <returns><see langword="true"/> for open template or template-parameter cursors.</returns>
    public static bool IsOpenTemplateKind(this CXCursorKind kind)
    {
        return kind is CXCursorKind.CXCursor_TemplateTypeParameter
            or CXCursorKind.CXCursor_NonTypeTemplateParameter
            or CXCursorKind.CXCursor_TemplateTemplateParameter
            or CXCursorKind.CXCursor_FunctionTemplate
            or CXCursorKind.CXCursor_ClassTemplate
            or CXCursorKind.CXCursor_ClassTemplatePartialSpecialization
            or CXCursorKind.CXCursor_TypeAliasTemplateDecl;
    }

    /// <summary>
    /// Resolves a cursor's declaring header path relative to <paramref name="includeRoot"/>, using forward slashes.
    /// </summary>
    /// <param name="cursor">The Clang cursor.</param>
    /// <param name="includeRoot">The include root directory.</param>
    /// <param name="header">When successful, receives the normalized relative header path.</param>
    /// <returns><see langword="true"/> when the cursor is declared beneath <paramref name="includeRoot"/>.</returns>
    public static bool TryGetRelativeHeader(this CXCursor cursor, string includeRoot, out string header)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(includeRoot);
        var path = GetLocationPath(cursor);
        if (string.IsNullOrWhiteSpace(path))
        {
            header = "";
            return false;
        }

        var relative = Path.GetRelativePath(includeRoot, path).Replace('\\', '/');
        if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            header = "";
            return false;
        }

        header = relative;
        return true;
    }

    /// <summary>
    /// Returns whether a cursor is declared inside a header directly beneath <paramref name="root"/> matching <paramref name="extension"/>.
    /// </summary>
    /// <param name="declaration">The Clang cursor.</param>
    /// <param name="root">The include root directory.</param>
    /// <param name="extension">The required file extension (for example <c>.hxx</c>).</param>
    /// <returns><see langword="true"/> when the cursor location is beneath <paramref name="root"/> with the given extension.</returns>
    public static bool IsDeclaredBelow(this CXCursor declaration, string root, string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        var path = GetLocationPath(declaration);
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
               && path.Length > root.Length
               && (path[root.Length] is '\\' or '/')
               && path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns whether a record declaration has a known non-negative native size.
    /// </summary>
    /// <param name="declaration">The record declaration.</param>
    /// <returns><see langword="true"/> when the record has a concrete layout.</returns>
    public static bool HasConcreteLayout(this CXXRecordDecl declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        return clang.Type_getSizeOf(clang.getCanonicalType(declaration.TypeForDecl.Handle)) >= 0;
    }

    /// <summary>
    /// Returns whether a top-level or namespace-scoped declaration has a non-anonymous public name.
    /// </summary>
    /// <param name="cursor">The declaration cursor.</param>
    /// <param name="name">The unqualified declaration name.</param>
    /// <param name="typeSpelling">The declaration's type spelling.</param>
    /// <returns><see langword="true"/> when the declaration is publicly nameable.</returns>
    public static bool IsPubliclyNameable(this CXCursor cursor, string name, string typeSpelling)
    {
        ArgumentNullException.ThrowIfNull(typeSpelling);
        var parentKind = clang.getCursorSemanticParent(cursor).kind;
        return parentKind is CXCursorKind.CXCursor_TranslationUnit or CXCursorKind.CXCursor_Namespace
               && !string.IsNullOrWhiteSpace(name)
               && !IsAnonymousTypeName(typeSpelling);
    }

    /// <summary>
    /// Returns whether a Clang type spelling describes an unnamed or anonymous declaration.
    /// </summary>
    /// <param name="cppTypeName">The C++ type spelling.</param>
    /// <returns><see langword="true"/> when the spelling contains an unnamed or anonymous marker.</returns>
    public static bool IsAnonymousTypeName(string cppTypeName)
    {
        ArgumentNullException.ThrowIfNull(cppTypeName);
        return cppTypeName.Contains("(unnamed", StringComparison.Ordinal)
               || cppTypeName.Contains("(anonymous", StringComparison.Ordinal);
    }

    /// <summary>
    /// Matches a class template specialization against intrusive smart-pointer prefixes and extracts its first type argument.
    /// </summary>
    /// <param name="specialization">The template specialization declaration.</param>
    /// <param name="handlePrefixes">The configured intrusive handle spelling prefixes.</param>
    /// <param name="elementType">When successful, receives the handle's element type.</param>
    /// <returns><see langword="true"/> when <paramref name="specialization"/> matches one of <paramref name="handlePrefixes"/>.</returns>
    public static bool TryGetHandleElementType(
        this ClassTemplateSpecializationDecl specialization,
        IReadOnlyList<string> handlePrefixes,
        [NotNullWhen(true)] out ClangSharp.Type? elementType)
    {
        ArgumentNullException.ThrowIfNull(specialization);
        ArgumentNullException.ThrowIfNull(handlePrefixes);
        elementType = MatchesPrefix(specialization.TypeForDecl.AsString, handlePrefixes)
            ? specialization.TemplateArgs
                .FirstOrDefault(static argument => argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
                ?.AsType
            : null;
        return elementType is not null;
    }

    /// <summary>
    /// Returns whether <paramref name="value"/> starts with any of the supplied ordinal prefixes.
    /// </summary>
    /// <param name="value">The string to test.</param>
    /// <param name="prefixes">The candidate prefixes.</param>
    /// <returns><see langword="true"/> when any prefix matches.</returns>
    public static bool MatchesPrefix(string value, IReadOnlyList<string> prefixes)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(prefixes);
        return prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns whether a libclang exception specification guarantees non-throwing behavior.
    /// </summary>
    /// <param name="specification">The exception specification kind.</param>
    /// <returns><see langword="true"/> for non-throwing specifications.</returns>
    public static bool IsNoExcept(this CXCursor_ExceptionSpecificationKind specification)
    {
        return specification is CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_BasicNoexcept
            or CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_ComputedNoexcept
            or CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_NoThrow
            or CXCursor_ExceptionSpecificationKind.CXCursor_ExceptionSpecificationKind_DynamicNone;
    }

    /// <summary>
    /// Resolves the physical source file path where <paramref name="cursor"/> is located.
    /// </summary>
    /// <param name="cursor">The Clang cursor.</param>
    /// <returns>The source file path, or an empty string when unavailable.</returns>
    public static string GetLocationPath(this CXCursor cursor)
    {
        clang.getCursorLocation(cursor).GetFileLocation(out var file, out _, out _, out _);
        using var name = file.Name;
        return name.CString;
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
}