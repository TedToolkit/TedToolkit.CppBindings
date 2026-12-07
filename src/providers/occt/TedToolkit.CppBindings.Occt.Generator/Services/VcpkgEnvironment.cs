// -----------------------------------------------------------------------
// <copyright file="VcpkgEnvironment.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Text;

using TedToolkit.CppBindings.Generator;
using TedToolkit.CppBindings.Occt.Generator.Services.Interfaces;
using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Occt.Generator.Services;

/// <summary>
/// Provides access to the local vcpkg installation and OCCT header metadata.
/// </summary>
internal sealed class VcpkgEnvironment : IVcpkgEnvironment
{
    private const string InstalledFolderName = "installed";

    private const string OcctFolderName = "opencascade";

    /// <inheritdoc/>
    public string GetRoot()
    {
        return VcpkgHeaderInventory.ResolveRoot().FullName;
    }

    /// <inheritdoc/>
    public string GetIncludeFolder(string triplet)
    {
        return NativeSources.GetVcpkgIncludeRoot(new DirectoryPath(GetRoot()) / InstalledFolderName, triplet)
            .FullName;
    }

    /// <inheritdoc/>
    public string GetOcctIncludeFolder(string triplet)
    {
        return (new DirectoryPath(GetIncludeFolder(triplet)) / OcctFolderName).FullName;
    }

    /// <summary>
    /// Gets the installed native package version for one triplet.
    /// </summary>
    /// <param name="triplet">The installed vcpkg triplet.</param>
    /// <param name="packageName">The vcpkg package name.</param>
    /// <returns>The installed native package version.</returns>
    internal Version GetInstalledPackageVersion(string triplet, string packageName)
    {
        return VcpkgHeaderInventory.ReadInstalledPackageVersion(
            new DirectoryPath(GetRoot()) / InstalledFolderName,
            triplet,
            packageName);
    }

    /// <inheritdoc/>
    public Task<string> GetIncludingHeaderContentAsync(
        string triplet,
        IReadOnlyList<OcctDeclarationOptions> declarations,
        CancellationToken cancellationToken)
    {
        if (declarations is null || declarations.Count is 0)
        {
            throw new InvalidOperationException("At least one target declaration is required.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var occtIncludeFolder = GetOcctIncludeFolder(triplet);
        var seenTargetStems = new HashSet<string>(StringComparer.Ordinal);
        var builder = new StringBuilder();

        for (var index = 0; index < declarations.Count; index++)
        {
            var targetStem = declarations[index]?.FileName;
            if (!IsValidHeaderStem(targetStem))
            {
                var displayValue = targetStem is null ? "<null>" : $"\"{targetStem}\"";
                throw new InvalidOperationException(
                    $"Target at index {index} has invalid header stem {displayValue}. "
                    + "Expected [A-Za-z_][A-Za-z0-9_]*.");
            }

            var headerPath = new DirectoryPath(occtIncludeFolder) / new FileName($"{targetStem}.hxx");
            if (!headerPath.Exists)
            {
                throw new InvalidOperationException(
                    $"Target '{targetStem}' does not have a public header below OCCT include root "
                    + $"'{occtIncludeFolder}'. Expected '{headerPath}'.");
            }

            if (seenTargetStems.Add(targetStem))
            {
                _ = builder.Append("#include <").Append(targetStem).AppendLine(".hxx>");
            }
        }

        return Task.FromResult(builder.ToString());
    }

    private static bool IsValidHeaderStem([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value) || !IsAsciiIdentifierStart(value[0]))
        {
            return false;
        }

        for (var index = 1; index < value.Length; index++)
        {
            if (!IsAsciiIdentifierPart(value[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiIdentifierStart(char value)
    {
        return value is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';
    }

    private static bool IsAsciiIdentifierPart(char value)
    {
        return IsAsciiIdentifierStart(value) || value is >= '0' and <= '9';
    }
}