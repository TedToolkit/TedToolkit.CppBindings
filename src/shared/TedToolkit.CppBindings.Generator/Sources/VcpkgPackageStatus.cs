// -----------------------------------------------------------------------
// <copyright file="VcpkgPackageStatus.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Generator;

/// <summary>
/// Represents the installed version and ABI metadata for one vcpkg package.
/// </summary>
/// <param name="Version">The upstream package version string.</param>
/// <param name="PortVersion">The optional vcpkg port revision.</param>
/// <param name="Abi">The vcpkg ABI hash, when recorded.</param>
public sealed record VcpkgPackageStatus(
    string Version,
    string? PortVersion,
    string Abi)
{
    /// <summary>
    /// Gets the combined version string including <c>#PortVersion</c> when present.
    /// </summary>
    public string FullVersion
    {
        get
        {
            return string.IsNullOrEmpty(PortVersion) ? Version : $"{Version}#{PortVersion}";
        }
    }
}