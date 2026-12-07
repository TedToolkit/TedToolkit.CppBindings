// -----------------------------------------------------------------------
// <copyright file="CommentProjection.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.ObjectModel;

using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Represents the documentation comment items extracted from a Clang declaration.
/// </summary>
public sealed class CommentProjection
{
    /// <summary>
    /// Gets an empty comment projection with no documentation items.
    /// </summary>
    public static CommentProjection Empty { get; } = new()
    {
        DescriptionItems = [],
        ParameterDescriptionItems = new ReadOnlyDictionary<string, IReadOnlyList<IDescriptionItem>>(
            new Dictionary<string, IReadOnlyList<IDescriptionItem>>(StringComparer.Ordinal)),
        ReturnTypeDescriptionItems = [],
    };

    /// <summary>
    /// Gets the root XML documentation items for the declaration.
    /// </summary>
    public required IReadOnlyList<IRootDescriptionItem> DescriptionItems { get; init; }

    /// <summary>
    /// Gets the parameter XML documentation items keyed by parameter name.
    /// </summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<IDescriptionItem>> ParameterDescriptionItems { get; init; }

    /// <summary>
    /// Gets the return value XML documentation items.
    /// </summary>
    public required IReadOnlyList<IDescriptionItem> ReturnTypeDescriptionItems { get; init; }
}