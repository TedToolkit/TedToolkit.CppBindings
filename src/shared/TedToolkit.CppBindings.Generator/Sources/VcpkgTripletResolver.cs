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
    /// <summary>
    /// Resolves the best installed triplet containing the specified package include subdirectory.
    /// </summary>
    /// <param name="packageIncludeDirectory">The package directory name under <c>include/</c>.</param>
    /// <param name="vcpkgRoot">Optional vcpkg root; defaults to <c>VCPKG_ROOT</c>.</param>
    /// <returns>The selected vcpkg triplet.</returns>
    /// <exception cref="InvalidOperationException">The operating system is unsupported or no compatible triplet is installed.</exception>
    public static string GetTriplet(string packageIncludeDirectory, string? vcpkgRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageIncludeDirectory);
        var root = string.IsNullOrWhiteSpace(vcpkgRoot) ? VcpkgHeaderInventory.ResolveRoot().FullName : vcpkgRoot;
        OSPlatform platform;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            platform = OSPlatform.Windows;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            platform = OSPlatform.Linux;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            platform = OSPlatform.OSX;
        }
        else
        {
            throw new InvalidOperationException("Can't identify which system it is.");
        }

        return SelectBestTriplet(
            GetInstalledTriplets(root, packageIncludeDirectory),
            platform,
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
    /// <exception cref="ArgumentOutOfRangeException">The architecture is unsupported.</exception>
    public static string SelectBestTriplet(
        IEnumerable<string> installedTriplets,
        in OSPlatform osPlatform,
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

        var archPrefix = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => throw new ArgumentOutOfRangeException(nameof(architecture), architecture, "Unsupported architecture."),
        };
        var (platformToken, suffixes) = GetPlatformTriplets(osPlatform);
        foreach (var suffix in suffixes)
        {
            var preferred = archPrefix + suffix;
            var exact = candidates.FirstOrDefault(
                item => string.Equals(item, preferred, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        return candidates
            .Where(triplet => triplet.Contains(platformToken, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(triplet => triplet.StartsWith(archPrefix + "-", StringComparison.OrdinalIgnoreCase))
            .ThenBy(static triplet => !triplet.Contains("-static", StringComparison.OrdinalIgnoreCase))
            .ThenBy(static triplet => triplet, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? candidates[0];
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
        var installedFolder = Path.Combine(vcpkgRoot, "installed");
        if (!Directory.Exists(installedFolder))
        {
            return [];
        }

        return Directory.EnumerateDirectories(installedFolder)
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name)
                && Directory.Exists(Path.Combine(installedFolder, name, "include", packageIncludeDirectory)))
            .Select(static name => name!);
    }

    private static (string Token, string[] Suffixes) GetPlatformTriplets(in OSPlatform osPlatform)
    {
        if (osPlatform == OSPlatform.Windows)
        {
            return ("-windows", ["-windows", "-windows-static", "-windows-static-md",]);
        }

        if (osPlatform == OSPlatform.Linux)
        {
            return ("-linux", ["-linux", "-linux-release",]);
        }

        if (osPlatform == OSPlatform.OSX)
        {
            return ("-osx", ["-osx", "-osx-static",]);
        }

        throw new InvalidOperationException("Can't identify which system it is.");
    }
}