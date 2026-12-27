// -----------------------------------------------------------------------
// <copyright file="IBindingSourceEmitter.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Generates source text for a given record declaration.
/// </summary>
public interface IBindingSourceEmitter
{
    /// <summary>
    /// Generates the source text asynchronously.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The generated source text.</returns>
    Task<string> GenerateAsync(CancellationToken cancellationToken);
}