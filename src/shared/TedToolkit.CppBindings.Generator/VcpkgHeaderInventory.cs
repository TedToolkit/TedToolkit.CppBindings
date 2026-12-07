// -----------------------------------------------------------------------
// <copyright file="VcpkgHeaderInventory.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text.RegularExpressions;

using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Generator;

/// <summary>
/// Reads installed vcpkg header lists and classifies the headers of locked binding profiles.
/// </summary>
public static partial class VcpkgHeaderInventory
{
    /// <summary>
    /// Resolves the vcpkg root directory from the <c>VCPKG_ROOT</c> environment variable.
    /// </summary>
    /// <returns>The normalized full vcpkg root directory path.</returns>
    /// <exception cref="InvalidOperationException"><c>VCPKG_ROOT</c> is not set or empty.</exception>
    public static DirectoryPath ResolveRoot()
    {
#pragma warning disable RS1035
        var path = Environment.GetEnvironmentVariable("VCPKG_ROOT");
#pragma warning restore RS1035
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException(
                "VCPKG_ROOT is required when a vcpkg root is not supplied explicitly.");
        }

        return new DirectoryPath(path).GetFullPath();
    }

    /// <summary>
    /// Reads the installed version and ABI metadata for a single vcpkg package and triplet.
    /// </summary>
    /// <param name="installationRoot">The vcpkg installation directory containing <c>vcpkg/status</c>.</param>
    /// <param name="triplet">The installed triplet.</param>
    /// <param name="packageName">The vcpkg package name.</param>
    /// <returns>The installed package status.</returns>
    /// <exception cref="InvalidOperationException">The status file is missing or does not contain a unique installed entry.</exception>
    public static VcpkgPackageStatus ReadPackageStatus(
        in DirectoryPath installationRoot,
        string triplet,
        string packageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(triplet);
        var port = GetPortName(packageName);
        var statusPath = installationRoot / "vcpkg" / new FileName("status");
        if (!statusPath.Exists)
        {
            throw new InvalidOperationException($"The vcpkg installed-package status file '{statusPath}' was not found.");
        }

        var matches = Regex.Matches(
                statusPath.ReadAllText(),
                $"(?ms)^Package: {Regex.Escape(port)}\\r?\\n(?<body>.*?)(?=\\r?\\n\\r?\\n|\\z)",
                RegexOptions.CultureInvariant)
            .Select(static match => match.Groups["body"].Value)
            .Where(body => HasStatusValue(body, "Architecture", triplet)
                && HasStatusValue(body, "Status", "install ok installed")
                && TryReadStatusValue(body, "Version") is not null)
            .ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidOperationException(
                $"Expected one installed {packageName} package for triplet '{triplet}', found {matches.Length}.");
        }

        var body = matches[0];
        var version = TryReadStatusValue(body, "Version")!;
        var portVersion = TryReadStatusValue(body, "Port-Version");
        var abi = TryReadStatusValue(body, "Abi") ?? "";
        return new(version, portVersion, abi);
    }

    /// <summary>
    /// Reads and parses the installed semantic <see cref="Version"/> for one vcpkg package and triplet.
    /// </summary>
    /// <param name="installationRoot">The vcpkg installation directory containing <c>vcpkg/status</c>.</param>
    /// <param name="triplet">The installed triplet.</param>
    /// <param name="packageName">The vcpkg package name.</param>
    /// <returns>The parsed package version.</returns>
    /// <exception cref="InvalidOperationException">The installed version cannot be parsed as a <see cref="Version"/>.</exception>
    public static Version ReadInstalledPackageVersion(
        in DirectoryPath installationRoot,
        string triplet,
        string packageName)
    {
        var status = ReadPackageStatus(installationRoot, triplet, packageName);
        if (Version.TryParse(status.Version, out var version))
        {
            return version;
        }

        throw new InvalidOperationException(
            $"Installed {packageName} version '{status.Version}' is not a supported native library version.");
    }

    /// <summary>
    /// Verifies a locked package and classifies its public headers by reachability from the profile roots.
    /// </summary>
    /// <param name="installationRoot">The vcpkg installation directory containing the triplet and package metadata.</param>
    /// <param name="triplet">The installed triplet.</param>
    /// <param name="packageName">The package name used in diagnostics. The port and include directory use its lowercase form.</param>
    /// <param name="lockedVersion">The version, optionally followed by <c>#</c> and the port revision.</param>
    /// <param name="profileHeaders">The entry headers relative to the triplet include directory.</param>
    /// <returns>The installed header paths and their dispositions, ordered by path.</returns>
    /// <exception cref="DirectoryNotFoundException">The package's include directory is absent.</exception>
    /// <exception cref="InvalidOperationException">The installed package or its headers do not match the profile.</exception>
    public static (string Header, string Disposition)[] ResolveLocked(
        in DirectoryPath installationRoot,
        string triplet,
        string packageName,
        string lockedVersion,
        IReadOnlyCollection<string> profileHeaders)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockedVersion);
        ArgumentNullException.ThrowIfNull(profileHeaders);
        var includeRoot = NativeSources.GetVcpkgIncludeRoot(installationRoot, triplet);
        var packageRoot = includeRoot / GetPortName(packageName);
        if (!packageRoot.Exists)
        {
            throw new DirectoryNotFoundException($"{packageName} public headers were not found beneath '{packageRoot}'.");
        }

        var installed = packageRoot.EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(path => Normalize(path.GetRelativePath(includeRoot).FullName))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var versionParts = lockedVersion.Split('#', 2);
        var version = versionParts[0];
        var portVersion = versionParts.Length == 2 ? versionParts[1] : null;
        VerifyPackageStatus(installationRoot, triplet, packageName, version, portVersion, lockedVersion);
        var packaged = ReadPackageHeaders(installationRoot, triplet, packageName, packageRoot.Name, version);
        if (!installed.SequenceEqual(packaged, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"The installed {packageName} public-header inventory does not match the vcpkg package list.");
        }

        var roots = profileHeaders.ToHashSet(StringComparer.Ordinal);
        var reachable = CloseIncludes(includeRoot.FullName, packageRoot.FullName, packageRoot.Name, roots);
        return installed.Select(header => (header, GetDisposition(header, roots, reachable)))
            .ToArray();
    }

    /// <summary>
    /// Reads the public headers listed for a single installed package.
    /// </summary>
    /// <param name="installationRoot">The vcpkg installation directory containing package metadata.</param>
    /// <param name="triplet">The installed triplet.</param>
    /// <param name="packageName">The package name used in diagnostics. The port uses its lowercase form.</param>
    /// <param name="includeDirectoryName">The case-sensitive package directory under the triplet include root.</param>
    /// <param name="version">The required version in the list filename, when the profile locks it.</param>
    /// <returns>The package's include-relative header paths, ordered by path.</returns>
    /// <exception cref="InvalidOperationException">A single matching package list with headers could not be found.</exception>
    public static string[] ReadPackageHeaders(
        in DirectoryPath installationRoot,
        string triplet,
        string packageName,
        string includeDirectoryName,
        string? version = null)
    {
        var port = GetPortName(packageName);
        var infoRoot = installationRoot / "vcpkg" / "info";
        if (!infoRoot.Exists)
        {
            throw new InvalidOperationException(
                $"The vcpkg installed-package list directory '{infoRoot}' was not found.");
        }

        var suffix = $"_{triplet}.list";
        var lists = infoRoot.EnumerateFiles($"{port}_*.list", SearchOption.TopDirectoryOnly)
            .Where(path => path.Name.EndsWith(suffix, StringComparison.Ordinal))
            .ToArray();
        var expectedName = version is null ? null : $"{port}_{version}_{triplet}.list";
        if (lists.Length != 1
            || (expectedName is not null && !string.Equals(lists[0].Name, expectedName, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(expectedName is null
                ? $"Expected one installed {packageName} package list for triplet '{triplet}', found {lists.Length}."
                : $"Expected the installed {packageName} package list '{expectedName}', found {lists.Length} candidate(s).");
        }

        var includePrefix = $"{triplet}/include/";
        var packagePrefix = $"{includePrefix}{includeDirectoryName}/";
        var headers = lists[0].ReadLines()
            .Select(Normalize)
            .Where(line => line.StartsWith(packagePrefix, StringComparison.Ordinal) && line is not [.., '/'])
            .Select(line => line[includePrefix.Length..])
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (headers.Length == 0)
        {
            throw new InvalidOperationException(
                $"The installed {packageName} package list for triplet '{triplet}' contains no public headers.");
        }

        return headers;
    }

    private static void VerifyPackageStatus(
        in DirectoryPath installationRoot,
        string triplet,
        string packageName,
        string version,
        string? portVersion,
        string lockedVersion)
    {
        var statusPath = installationRoot / "vcpkg" / new FileName("status");
        if (!statusPath.Exists)
        {
            throw new InvalidOperationException($"The vcpkg installed-package status file '{statusPath}' was not found.");
        }

        var port = Regex.Escape(GetPortName(packageName));
        var blocks = Regex.Matches(statusPath.ReadAllText(),
                $"(?ms)^Package: {port}\\r?\\n(?<body>.*?)(?=\\r?\\n\\r?\\n|\\z)",
                RegexOptions.CultureInvariant)
            .Select(static match => match.Groups["body"].Value)
            .Count(body => HasStatusValue(body, "Architecture", triplet)
                && HasStatusValue(body, "Version", version)
                && (portVersion is null
                    ? !PortVersionStatusLine().IsMatch(body)
                    : HasStatusValue(body, "Port-Version", portVersion))
                && HasStatusValue(body, "Status", "install ok installed"));
        if (blocks == 1)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected installed {packageName} {lockedVersion} for triplet '{triplet}'.");
    }

    private static string GetPortName(string packageName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        if (!packageName.All(static value => char.IsAsciiLetterOrDigit(value) || value == '-'))
        {
            throw new ArgumentException("Expected a vcpkg package name.", nameof(packageName));
        }

        // vcpkg stores port identifiers in lowercase in its status file and package list names.
#pragma warning disable CA1308
        return packageName.ToLowerInvariant();
#pragma warning restore CA1308
    }

    private static bool HasStatusValue(string block, string name, string value)
    {
        return Regex.IsMatch(
            block,
            $"(?m)^{Regex.Escape(name)}: {Regex.Escape(value)}\\r?$",
            RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Computes the transitive include closure within one package directory starting from the supplied root headers.
    /// </summary>
    /// <param name="includeRoot">The triplet include root directory.</param>
    /// <param name="packageRoot">The package's include subdirectory beneath <paramref name="includeRoot"/>.</param>
    /// <param name="includeDirectoryName">The package directory name under <paramref name="includeRoot"/>.</param>
    /// <param name="roots">The include-relative root headers.</param>
    /// <returns>The normalized include-relative paths reachable from <paramref name="roots"/>.</returns>
    /// <exception cref="InvalidOperationException">A root header is absent from the installed package.</exception>
    public static HashSet<string> CloseIncludes(
        string includeRoot,
        string packageRoot,
        string includeDirectoryName,
        IReadOnlySet<string> roots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(includeRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(includeDirectoryName);
        ArgumentNullException.ThrowIfNull(roots);
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(roots.Order(StringComparer.Ordinal));
        var allowedPrefix = Path.GetFullPath(packageRoot) + Path.DirectorySeparatorChar;
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var includePrefix = includeDirectoryName + "/";
        while (pending.TryDequeue(out var header))
        {
            var normalized = Normalize(header);
            if (!closure.Add(normalized))
            {
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(includeRoot, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(allowedPrefix, pathComparison) || !File.Exists(path))
            {
                throw new InvalidOperationException($"Profile header '{normalized}' is absent from the installed package.");
            }

            foreach (Match match in HeaderInclude().Matches(File.ReadAllText(path)))
            {
                var dependency = match.Groups["path"].Value;
                var relativeTo = dependency.StartsWith(includePrefix, StringComparison.Ordinal)
                    ? includeRoot
                    : Path.GetDirectoryName(path)!;
                var normalizedPath = Path.GetFullPath(
                    dependency.Replace('/', Path.DirectorySeparatorChar),
                    relativeTo);
                if (normalizedPath.StartsWith(allowedPrefix, pathComparison)
                    && File.Exists(normalizedPath))
                {
                    pending.Enqueue(Normalize(Path.GetRelativePath(includeRoot, normalizedPath)));
                }
            }
        }

        return closure;
    }

    private static string? TryReadStatusValue(string block, string name)
    {
        var match = Regex.Match(
            block,
            $"(?m)^{Regex.Escape(name)}: (?<value>[^\\r\\n]+)$",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups["value"].Value.Trim() : null;
    }

    private static string GetDisposition(string header, HashSet<string> roots, HashSet<string> reachable)
    {
        if (roots.Contains(header))
        {
            return "profile-root";
        }

        return reachable.Contains(header) ? "reachable-dependency" : "not-reachable-from-finite-profile";
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/');
    }

    [GeneratedRegex("""(?m)^\s*#\s*include\s*[<"](?<path>[^>"]+)[>"]""", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderInclude();

    [GeneratedRegex("(?m)^Port-Version:", RegexOptions.CultureInvariant)]
    private static partial Regex PortVersionStatusLine();
}