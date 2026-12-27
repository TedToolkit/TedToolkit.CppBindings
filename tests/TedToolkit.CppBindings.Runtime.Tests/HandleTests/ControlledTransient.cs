// -----------------------------------------------------------------------
// <copyright file="ControlledTransient.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;

using TedToolkit.CppBindings;
using TedToolkit.CppBindings.Occt;

namespace TedToolkit.CppBindings.Runtime.Tests.HandleTests;

/// <summary>
/// Represents exact-layout fixture storage with a controlled release counter.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ControlledTransient : IStandard_Transient
{
    /// <summary>
    /// Gets or sets the fixture value.
    /// </summary>
    internal int Value;

    /// <summary>
    /// Gets or sets the unmanaged release counter used by this fixture.
    /// </summary>
    internal int* ReleaseCount;
}