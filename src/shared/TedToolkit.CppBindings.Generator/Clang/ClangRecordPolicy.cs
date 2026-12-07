// -----------------------------------------------------------------------
// <copyright file="ClangRecordPolicy.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Configures library-specific conventions for <see cref="ClangRecordModelBuilder"/> without
/// hardcoding any provider identity inside Shared.
/// </summary>
public sealed record ClangRecordPolicy
{
    /// <summary>
    /// Gets the target runtime identifier (for example <c>win-x64</c>, <c>linux-x64</c>, or <c>osx-arm64</c>).
    /// </summary>
    public string RuntimeIdentifier { get; init; } = "win-x64";

    /// <summary>
    /// Gets a delegate returning the native library's primary public include directory, when known.
    /// Records declared inside this directory keep private fields and non-public bases for exact layout preservation
    /// and serve as Unix SDK header owners.
    /// </summary>
    public Func<string?>? GetLibraryIncludeRoot { get; init; }

    /// <summary>
    /// Gets an optional predicate filtering which fields are included in projected record models.
    /// </summary>
    public Func<FieldDecl, bool>? FieldFilter { get; init; }

    /// <summary>
    /// Gets template specialization spelling prefixes representing intrusive smart pointers (for example <c>ns::handle&lt;</c>).
    /// </summary>
    public IReadOnlyList<string> IntrusiveHandlePrefixes { get; init; } = [];

    /// <summary>
    /// Gets the canonical C++ base type name indicating intrusive reference counting, if any.
    /// </summary>
    public string? IntrusiveRootCppTypeName { get; init; }

    /// <summary>
    /// Gets an optional substring matched against an intrusive handle's element C++ type name to identify
    /// placement-new allocator parameters.
    /// </summary>
    public string? PlacementAllocatorTypeHint { get; init; }

    /// <summary>
    /// Gets an optional callback that contributes additional required native headers for a parsed record.
    /// </summary>
    public Action<CXXRecordDecl, HashSet<string>>? CollectExtraRequiredHeaders { get; init; }

    /// <summary>
    /// Gets an optional predicate rejecting library-specific uninstantiable template member declarations.
    /// </summary>
    public Func<CXXRecordDecl, string, MethodModel, bool>? IsInstantiableTemplateMember { get; init; }
}