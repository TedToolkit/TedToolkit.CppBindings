// -----------------------------------------------------------------------
// <copyright file="VcpkgTripletResolver.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.InteropServices;

namespace TedToolkit.CppBindings.Generator;

/// <summary>
/// Selects the best installed vcpkg triplet for a native package on the current platform.
/// </summary>
public static class VcpkgTripletResolver
{
    private const string InstalledFolderName = "installed";

    /// <summary>
    /// Resolves the best installed triplet containing the specified package include subdirectory.
    /// </summary>
    /// <param name="packageIncludeDirectory">The package directory name under <c>include/</c>.</param>
    /// <param name="vcpkgRoot">Optional vcpkg root; defaults to <c>VCPKG_ROOT</c>.</param>
    /// <returns>The selected vcpkg triplet.</returns>
    public static string GetTriplet(string packageIncludeDirectory, string? vcpkgRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageIncludeDirectory);
        var root = string.IsNullOrWhiteSpace(vcpkgRoot)
            ? VcpkgHeaderInventory.ResolveRoot().FullName
            : vcpkgRoot;
        var installedTriplets = GetInstalledTriplets(root, packageIncludeDirectory);
        return SelectBestTriplet(
            installedTriplets,
            GetCurrentOsPlatform(),
            RuntimeInformation.ProcessArchitecture,
            packageIncludeDirectory);
    }

    /// <summary>
    /// Selects the best installed triplet for the supplied platform and architecture.
    /// </summary>
    /// <param name="installedTriplets">The candidate installed triplets.</param>
    /// <param name="osPlatform">The target operating system platform.</param>
    /// <param name="architecture">The target process architecture.</param>
    /// <param name="packageLabel">Optional package name included in error messages.</param>
    /// <returns>The selected triplet.</returns>
    /// <exception cref="InvalidOperationException">No compatible triplet is installed.</exception>
    public static string SelectBestTriplet(
        IEnumerable<string> installedTriplets,
        OSPlatform osPlatform,
        Architecture architecture,
        string packageLabel = "package")
    {
        ArgumentNullException.ThrowIfNull(installedTriplets);
        var candidates = installedTriplets
            .Where(static triplet => !string.IsNullOrWhiteSpace(triplet))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new InvalidOperationException($"Could not find an installed {packageLabel} triplet.");
        }

        foreach (var preferredTriplet in GetPreferredTriplets(osPlatform, architecture))
        {
            var exactMatch = candidates.FirstOrDefault(
                installedTriplet => string.Equals(installedTriplet, preferredTriplet, StringComparison.OrdinalIgnoreCase));
            if (exactMatch is not null)
            {
                return exactMatch;
            }
        }

        var compatibleTriplet = candidates
            .Where(triplet => IsCompatibleWithPlatform(triplet, osPlatform))
            .OrderByDescending(triplet => HasArchitecturePrefix(triplet, architecture))
            .ThenBy(IsNotStaticTriplet)
            .ThenBy(static triplet => triplet, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        return compatibleTriplet ?? candidates[0];
    }

    /// <summary>
    /// Enumerates installed triplets beneath <paramref name="vcpkgRoot"/> that contain <c>include/&lt;packageIncludeDirectory&gt;</c>.
    /// </summary>
    /// <param name="vcpkgRoot">The vcpkg root directory.</param>
    /// <param name="packageIncludeDirectory">The package include directory name.</param>
    /// <returns>The matching installed triplet names.</returns>
    public static IEnumerable<string> GetInstalledTriplets(string vcpkgRoot, string packageIncludeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vcpkgRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageIncludeDirectory);
        var installedFolder = Path.Combine(vcpkgRoot, InstalledFolderName);
        if (!Directory.Exists(installedFolder))
        {
            return [];
        }

        return Directory.EnumerateDirectories(installedFolder)
            .Select(Path.GetFileName)
            .Where(folderName => !string.IsNullOrWhiteSpace(folderName)
                && Directory.Exists(Path.Combine(installedFolder, folderName, "include", packageIncludeDirectory)))
            .Select(static folderName => folderName!);
    }

    private static IEnumerable<string> GetPreferredTriplets(in OSPlatform osPlatform, Architecture architecture)
    {
        var architecturePrefix = GetArchitecturePrefix(architecture);
        if (osPlatform == OSPlatform.Windows)
        {
            return
            [
                $"{architecturePrefix}-windows",
                $"{architecturePrefix}-windows-static",
                $"{architecturePrefix}-windows-static-md",
            ];
        }

        if (osPlatform == OSPlatform.Linux)
        {
            return
            [
                $"{architecturePrefix}-linux",
                $"{architecturePrefix}-linux-release",
            ];
        }

        if (osPlatform == OSPlatform.OSX)
        {
            return
            [
                $"{architecturePrefix}-osx",
                $"{architecturePrefix}-osx-static",
            ];
        }

        throw new InvalidOperationException("Can't identify which system it is.");
    }

    private static OSPlatform GetCurrentOsPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return OSPlatform.Windows;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return OSPlatform.Linux;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return OSPlatform.OSX;
        }

        throw new InvalidOperationException("Can't identify which system it is.");
    }

    private static string GetArchitecturePrefix(Architecture architecture)
    {
        return architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => throw new ArgumentOutOfRangeException(
                nameof(architecture),
                architecture,
                "Unsupported architecture."),
        };
    }

    private static bool HasArchitecturePrefix(string triplet, Architecture architecture)
    {
        return triplet.StartsWith(GetArchitecturePrefix(architecture) + "-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCompatibleWithPlatform(string triplet, in OSPlatform osPlatform)
    {
        string platformToken;
        if (osPlatform == OSPlatform.Windows)
        {
            platformToken = "-windows";
        }
        else if (osPlatform == OSPlatform.Linux)
        {
            platformToken = "-linux";
        }
        else if (osPlatform == OSPlatform.OSX)
        {
            platformToken = "-osx";
        }
        else
        {
            throw new InvalidOperationException("Can't identify which system it is.");
        }

        return triplet.Contains(platformToken, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNotStaticTriplet(string triplet)
    {
        return !triplet.Contains("-static", StringComparison.OrdinalIgnoreCase);
    }
}