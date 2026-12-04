// -----------------------------------------------------------------------
// <copyright file="IStandard_Transient.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Occt;

/// <summary>
/// Represents an exact-layout unmanaged projection of an OCCT type derived from
/// <c>Standard_Transient</c>.
/// </summary>
/// <remarks>
/// This marker classifies native representation only. It does not own the represented object and
/// exposes no retain, release, or disposal behavior.
/// </remarks>
public interface IStandard_Transient
{
    /// <summary>
    /// Gets the byte offset from the native target to the base subobject held by an OCCT handle.
    /// </summary>
    /// <returns>The base offset, or a negative value when a fixed offset is unavailable.</returns>
    static virtual long GetNativeHandleBaseOffset()
    {
        return 0;
    }
}