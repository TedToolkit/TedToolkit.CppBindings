// -----------------------------------------------------------------------
// <copyright file="IClangTypeRule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Attempts to resolve a Clang type into a binding <see cref="ClangTypeResolveResult"/>.
/// </summary>
public interface IClangTypeRule
{
    /// <summary>
    /// Attempts to resolve the supplied Clang type.
    /// </summary>
    /// <param name="type">The canonical Clang type to inspect.</param>
    /// <param name="result">When successful, receives the resolved type model and declaration.</param>
    /// <returns><see langword="true"/> when this rule handled <paramref name="type"/>; otherwise <see langword="false"/>.</returns>
    bool TryResolve(ClangSharp.Type type, out ClangTypeResolveResult result);
}