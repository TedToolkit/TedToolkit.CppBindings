// -----------------------------------------------------------------------
// <copyright file="IntrusiveHandleTypeRule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Projects native intrusive smart-pointer specializations matching configured template prefixes
/// to their managed non-owning borrowed-handle layout.
/// </summary>
/// <param name="handleTemplatePrefixes">The C++ template spelling prefixes (e.g. <c>ns::handle&lt;</c>).</param>
/// <param name="managedBorrowedHandleType">The fully qualified generic managed borrowed handle type name.</param>
public sealed class IntrusiveHandleTypeRule(
    IReadOnlyList<string> handleTemplatePrefixes,
    string managedBorrowedHandleType) : IClangTypeRule
{
    private readonly string[] _prefixes = handleTemplatePrefixes?.ToArray()
        ?? throw new ArgumentNullException(nameof(handleTemplatePrefixes));

    private readonly string _managedBorrowedHandleType = string.IsNullOrWhiteSpace(managedBorrowedHandleType)
        ? throw new ArgumentException("Managed borrowed handle type is required.", nameof(managedBorrowedHandleType))
        : managedBorrowedHandleType;

    /// <inheritdoc/>
    public bool TryResolve(ClangSharp.Type type, out ClangTypeResolveResult result)
    {
        ArgumentNullException.ThrowIfNull(type);
        var terminal = GetTerminalType(type);
        var record = terminal.AsCXXRecordDecl;
        if ((record?.Definition ?? record) is not ClassTemplateSpecializationDecl specialization
            || !IsHandleSpecialization(specialization)
            || !TryGetElementType(specialization, out var elementType))
        {
            result = null!;
            return false;
        }

        var elementName = elementType.AsString.ToGeneratedTypeName();
        var managedType = new DataType($"{_managedBorrowedHandleType}<{elementName}>");
        result = new()
        {
            Decl = specialization,
            Type = new()
            {
                CppTypeName = type.AsString,
                CSharpPInvokeType = managedType,
                CSharpPublicType = managedType,
                IsIntrusiveHandle = true,
                IntrusiveHandleElementType = elementName,
                IntrusiveHandleElementCppType = elementType.AsString,
            },
        };
        return true;
    }

    private static ClangSharp.Type GetTerminalType(ClangSharp.Type type)
    {
        var current = type.CanonicalType;
        while (current is PointerType or LValueReferenceType or RValueReferenceType)
        {
            current = current.PointeeType.CanonicalType;
        }

        return current;
    }

    private bool IsHandleSpecialization(ClassTemplateSpecializationDecl record)
    {
        var spelling = record.TypeForDecl.AsString;
        foreach (var prefix in _prefixes)
        {
            if (spelling.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetElementType(
        ClassTemplateSpecializationDecl specialization,
        out ClangSharp.Type elementType)
    {
        foreach (var argument in specialization.TemplateArgs)
        {
            if (argument.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type)
            {
                elementType = argument.AsType;
                return true;
            }
        }

        elementType = null!;
        return false;
    }
}