// -----------------------------------------------------------------------
// <copyright file="ParsedTranslationUnit.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Owns a parsed <see cref="ClangSharp.TranslationUnit"/> and its underlying <see cref="CXIndex"/>.
/// </summary>
/// <param name="index">The libclang index handle.</param>
/// <param name="unit">The parsed translation unit.</param>
public sealed class ParsedTranslationUnit(CXIndex index, TranslationUnit unit) : IDisposable
{
    private bool _disposed;

    /// <summary>
    /// Gets the parsed ClangSharp translation unit.
    /// </summary>
    public TranslationUnit Unit
    {
        get
        {
            return unit;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        unit.Dispose();
        index.Dispose();
    }
}