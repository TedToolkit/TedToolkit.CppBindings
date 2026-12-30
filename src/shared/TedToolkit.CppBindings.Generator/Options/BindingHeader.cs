// -----------------------------------------------------------------------
// <copyright file="BindingHeader.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Generator;

/// <summary>
/// Identifies a public input header for shared discovery.
/// </summary>
/// <param name="Path">The source header path.</param>
/// <param name="WrapperClassName">The managed class name, or null to use the header stem followed by Wrapper.</param>
public sealed record BindingHeader(FilePath Path, string? WrapperClassName = null);