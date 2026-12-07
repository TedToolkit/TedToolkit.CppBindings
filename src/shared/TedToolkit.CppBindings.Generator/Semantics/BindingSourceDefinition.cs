// -----------------------------------------------------------------------
// <copyright file="BindingSourceDefinition.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text.Json;

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Describes one provider-specific supplemental source before Shared constructs the generation plan.
/// </summary>
/// <param name="RelativePath">The output-relative source path.</param>
/// <param name="RenderAsync">The cancellation-aware source renderer.</param>
public sealed record BindingSourceDefinition(
    string RelativePath,
    Func<TextWriter, CancellationToken, Task> RenderAsync)
{
    private static readonly JsonSerializerOptions DefaultJsonOptions = new() { WriteIndented = true, };

    /// <summary>
    /// Creates a supplemental source from pre-rendered text.
    /// </summary>
    /// <param name="relativePath">The output-relative source path.</param>
    /// <param name="content">The text content to write.</param>
    /// <returns>The source definition.</returns>
    public static BindingSourceDefinition FromText(string relativePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(content);
        return new(relativePath, (writer, token) => writer.WriteAsync(content.AsMemory(), token));
    }

    /// <summary>
    /// Creates a supplemental JSON source serialized with trailing newline.
    /// </summary>
    /// <param name="relativePath">The output-relative source path.</param>
    /// <param name="value">The object to serialize.</param>
    /// <param name="options">Optional JSON serializer options; defaults to indented JSON.</param>
    /// <returns>The source definition.</returns>
    public static BindingSourceDefinition FromJson(
        string relativePath,
        object value,
        JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = JsonSerializer.Serialize(value, options ?? DefaultJsonOptions) + "\n";
        return FromText(relativePath, text);
    }
}