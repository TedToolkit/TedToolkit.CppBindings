// -----------------------------------------------------------------------
// <copyright file="NativeHandleLayoutAttribute.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Occt;

/// <summary>
/// Represents the native OCCT handle layout of a generated object projection.
/// </summary>
/// <param name="baseOffset">The byte offset to the intrusive base, or -1 when it has no fixed offset.</param>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class NativeHandleLayoutAttribute(long baseOffset) : Attribute
{
    /// <summary>
    /// Gets the offset of the native <c>Standard_Transient</c> subobject in bytes.
    /// </summary>
    /// <value>The byte offset, or -1 when the subobject has no fixed offset.</value>
    public long BaseOffset { get; } = baseOffset;
}