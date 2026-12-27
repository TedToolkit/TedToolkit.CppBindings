// -----------------------------------------------------------------------
// <copyright file="ControlledRaii.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;

using TedToolkit.CppBindings;

namespace TedToolkit.CppBindings.Runtime.Tests.OwnedTests;

/// <summary>
/// Represents exact-layout fixture storage with a controlled destruction counter.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ControlledRaii : ICppRaii
{
    /// <summary>
    /// Gets or sets the fixture value.
    /// </summary>
    internal int Value;

    /// <summary>
    /// Gets or sets the unmanaged destruction counter used by this fixture.
    /// </summary>
    internal int* DestroyCount;
}