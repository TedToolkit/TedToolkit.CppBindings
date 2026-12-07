// -----------------------------------------------------------------------
// <copyright file="ClangTypeResolveResult.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Represents the resolved type model and any associated Clang declaration.
/// </summary>
public sealed class ClangTypeResolveResult
{
    /// <summary>
    /// Gets or sets the resolved type model.
    /// </summary>
    public required TypeModel Type { get; set; }

    /// <summary>
    /// Gets or sets the referenced record declaration, if any.
    /// </summary>
    public CXXRecordDecl? Decl { get; set; }

    /// <summary>
    /// Gets or sets the referenced enum declaration, if any.
    /// </summary>
    public EnumDecl? Enum { get; set; }
}