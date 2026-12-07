// -----------------------------------------------------------------------
// <copyright file="CgalProfileDiscovery.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics;
using System.Text.RegularExpressions;

using TedToolkit.CppBindings.Generator;
using TedToolkit.FileSystem;

namespace TedToolkit.CppBindings.Cgal.Generator;

/// <summary>
/// Resolves real header reachability, declaration evidence, and installed toolchain identity.
/// </summary>
internal static partial class CgalProfileDiscovery
{
    /// <summary>
    /// Discovers the finite profile against installed headers and toolchain state.
    /// </summary>
    /// <param name="options">The generation options.</param>
    /// <param name="profile">The selected immutable profile.</param>
    /// <returns>The deterministic discovered inventory.</returns>
    /// <exception cref="DirectoryNotFoundException">The installed CGAL include tree is absent.</exception>
    /// <exception cref="InvalidOperationException">The profile, installed headers, or toolchain is inconsistent.</exception>
    internal static CgalGenerationInventory Resolve(CgalGenerationOptions options, CgalProfileManifest profile)
    {
        ValidateProfile(profile);
        var installationRoot = options.VcpkgRoot / "installed";
        var includeRoot = NativeSources.GetVcpkgIncludeRoot(installationRoot, profile.Triplet);
        var cgalRoot = includeRoot / "CGAL";
        if (!cgalRoot.Exists)
        {
            throw new DirectoryNotFoundException($"CGAL public headers were not found beneath '{cgalRoot}'.");
        }

        var installed = cgalRoot.EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(path => path.GetRelativePath(includeRoot).FullName.Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (options.RequireLockedHeaderInventory
            && !installed.SequenceEqual(
                VcpkgHeaderInventory.ReadPackageHeaders(installationRoot, profile.Triplet, "CGAL", "CGAL"),
                StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The installed CGAL public-header inventory does not match the vcpkg package list.");
        }

        var reachable = VcpkgHeaderInventory.CloseIncludes(
            includeRoot.FullName,
            cgalRoot.FullName,
            cgalRoot.Name,
            profile.SelectedHeaders.ToHashSet(StringComparer.Ordinal));
        var declarationCatalog = profile.Declarations.ToDictionary(static item => item.Id, StringComparer.Ordinal);
        foreach (var declaration in profile.Declarations)
        {
            foreach (var dependency in declaration.Dependencies)
            {
                if (!declarationCatalog.ContainsKey(dependency))
                {
                    throw new InvalidOperationException(
                        $"Profile declaration '{declaration.Id}' requires missing declaration '{dependency}'.");
                }
            }
        }

        var selectedCandidates = profile.Declarations.OrderBy(static item => item.Id, StringComparer.Ordinal)
            .Select(item => Classify(item, includeRoot.FullName, reachable))
            .ToArray();
        var compilerDeclarations = CgalCompilerDiscovery.Discover(
                includeRoot.FullName,
                profile.SelectedHeaders,
                reachable,
                profile,
                options.CommandLineArgs);
        var sourceDeclarations = compilerDeclarations.Select(static item => new CgalDeclarationDisposition(
                item.Identity,
                item.Signature,
                item.Header,
                item.Kind,
                item.IsFiniteCandidate ? "finite-candidate" : "source-only",
                item.IsFiniteCandidate
                    ? "compiler-discovered-direct-non-template-declaration"
                    : "compiler-source-declaration-has-open-template-or-namespace-kind"))
            .ToArray();
        var compilerCandidates = compilerDeclarations.Where(static item => item.IsFiniteCandidate)
            .Select(static item => new CgalDeclarationDisposition(
                item.Identity,
                item.Signature,
                item.Header,
                item.Kind,
                "unsupported",
                "compiler-discovered-direct-declaration-has-no-closed-profile-projection"));
        var candidates = selectedCandidates.Concat(compilerCandidates)
            .OrderBy(static item => item.Id, StringComparer.Ordinal)
            .ToArray();
        var admitted = candidates.Where(static item => item.Disposition == "admitted").ToArray();
        var unsupported = candidates.Where(static item => item.Disposition == "unsupported").ToArray();
        var toolchain = ResolveToolchain(installationRoot, profile.Triplet);
        if (options.RequireLockedToolchain)
        {
            ValidateToolchain(profile, toolchain);
        }

        var roots = profile.SelectedHeaders.ToHashSet(StringComparer.Ordinal);
        return new()
        {
            Sources = Array.AsReadOnly(installed.Select(header => new CgalSourceDisposition(
                header,
                GetSourceDisposition(header, roots, reachable)))
                .ToArray()),
            SourceDeclarations = Array.AsReadOnly(sourceDeclarations),
            Candidates = Array.AsReadOnly(candidates),
            Admitted = Array.AsReadOnly(admitted),
            Unsupported = Array.AsReadOnly(unsupported),
            ManagedArtifacts = CgalSemanticCatalog.CreateManagedArtifacts(admitted),
            NativeArtifacts = CgalSemanticCatalog.CreateNativeArtifacts(admitted),
            Toolchain = toolchain,
        };
    }

    private static string GetSourceDisposition(
        string header,
        HashSet<string> roots,
        HashSet<string> reachable)
    {
        if (roots.Contains(header))
        {
            return "profile-root";
        }

        return reachable.Contains(header) ? "reachable-dependency" : "not-reachable-from-finite-profile";
    }

    private static void ValidateProfile(CgalProfileManifest profile)
    {
        if (profile.SchemaVersion != 1)
        {
            throw new NotSupportedException($"Unsupported CGAL profile schema {profile.SchemaVersion}.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(profile.ProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.CgalVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.VcpkgBuiltinBaseline);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Triplet);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.KernelAlias);
        if (profile.SelectedHeaders.Count == 0 || profile.Declarations.Count == 0)
        {
            throw new InvalidOperationException("A finite CGAL profile requires headers and declarations.");
        }

        if (profile.SelectedHeaders.Distinct(StringComparer.Ordinal).Count() != profile.SelectedHeaders.Count
            || profile.Declarations.Select(static item => item.Id).Distinct(StringComparer.Ordinal).Count()
            != profile.Declarations.Count)
        {
            throw new InvalidOperationException("CGAL profile header and declaration identities must be unique.");
        }

        foreach (var declaration in profile.Declarations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.Id);
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.NativeSignature);
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.Header);
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.Kind);
            ArgumentException.ThrowIfNullOrWhiteSpace(declaration.Evidence);
        }
    }

    private static CgalDeclarationDisposition Classify(
        CgalProfileDeclaration declaration,
        string includeRoot,
        HashSet<string> reachableHeaders)
    {
        if (!reachableHeaders.Contains(declaration.Header))
        {
            return Result(declaration, "unsupported", "declaring-header-not-reachable");
        }

        if (CgalSemanticCatalog.IsSupported(declaration.Id))
        {
            return Result(declaration, "admitted", "compiler-closed-signature-and-provider-semantic-projection-proved");
        }

        var declaringSource = File.ReadAllText(Path.Combine(includeRoot, declaration.Header.Replace(
            '/',
            Path.DirectorySeparatorChar)));
        if (!declaringSource.Contains(declaration.Evidence, StringComparison.Ordinal))
        {
            return Result(declaration, "unsupported", $"source-evidence-not-found:{declaration.Evidence}");
        }

        return Result(declaration, "unsupported", "no-provider-semantic-projection");
    }

    private static CgalDeclarationDisposition Result(
        CgalProfileDeclaration declaration,
        string disposition,
        string proof)
    {
        return new(
            declaration.Id,
            declaration.NativeSignature,
            declaration.Header,
            declaration.Kind,
            disposition,
            proof);
    }

    private static CgalResolvedToolchain ResolveToolchain(in DirectoryPath installationRoot, string triplet)
    {
        var cgal = VcpkgHeaderInventory.ReadPackageStatus(installationRoot, triplet, "cgal");
        var gmp = VcpkgHeaderInventory.ReadPackageStatus(installationRoot, triplet, "gmp");
        var mpfr = VcpkgHeaderInventory.ReadPackageStatus(installationRoot, triplet, "mpfr");
        return new(
            cgal.FullVersion,
            cgal.Abi,
            gmp.FullVersion,
            gmp.Abi,
            mpfr.FullVersion,
            mpfr.Abi,
            ReadCMakeVersion(),
            triplet is "x64-linux" or "arm64-osx" ? "" : ReadMsvcToolsetVersion());
    }

    private static string ReadCMakeVersion()
    {
        var start = new ProcessStartInfo("cmake", "--version")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("CMake could not be started.");
        var firstLine = process.StandardOutput.ReadLine();
        process.WaitForExit();
        if (process.ExitCode != 0 || firstLine?.StartsWith("cmake version ", StringComparison.Ordinal) is not true)
        {
            throw new InvalidOperationException("CMake version could not be resolved.");
        }

        return firstLine["cmake version ".Length..].Trim();
    }

    private static string ReadMsvcToolsetVersion()
    {
        var selectedToolset = Environment.GetEnvironmentVariable("VCToolsInstallDir");
        if (!string.IsNullOrWhiteSpace(selectedToolset)
            && File.Exists(Path.Combine(selectedToolset, "bin", "Hostx64", "x64", "cl.exe")))
        {
            return Path.GetFileName(Path.TrimEndingDirectorySeparator(selectedToolset));
        }

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft Visual Studio");
        var compiler = Directory.EnumerateFiles(root, "cl.exe", SearchOption.AllDirectories)
            .Where(static path => path.Contains("\\VC\\Tools\\MSVC\\", StringComparison.OrdinalIgnoreCase)
                && path.Contains("\\bin\\Hostx64\\x64\\", StringComparison.OrdinalIgnoreCase))
            .OrderDescending(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("The x64 MSVC compiler was not found.");
        var match = MsvcToolsetPathRegex().Match(compiler);
        return match.Success
            ? match.Groups["version"].Value
            : throw new InvalidOperationException($"The MSVC toolset version could not be resolved from '{compiler}'.");
    }

    private static void ValidateToolchain(CgalProfileManifest profile, CgalResolvedToolchain actual)
    {
        if (actual.Cgal == profile.CgalVersion
            && actual.Gmp == profile.Toolchain.Gmp
            && actual.Mpfr == profile.Toolchain.Mpfr
            && actual.CMake == profile.Toolchain.Cmake
            && actual.Msvc == profile.Toolchain.Msvc)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Installed CGAL toolchain does not match finite profile '{profile.ProfileId}': "
            + $"expected CGAL {profile.CgalVersion}, GMP {profile.Toolchain.Gmp}, MPFR {profile.Toolchain.Mpfr}, "
            + $"CMake {profile.Toolchain.Cmake}, and MSVC toolset {profile.Toolchain.Msvc}; "
            + $"found CGAL {actual.Cgal}, GMP {actual.Gmp}, MPFR {actual.Mpfr}, CMake {actual.CMake}, "
            + $"and MSVC toolset {actual.Msvc}.");
    }

    [GeneratedRegex(
        @"[\\/]VC[\\/]Tools[\\/]MSVC[\\/](?<version>[^\\/]+)[\\/]bin[\\/]Hostx64[\\/]x64[\\/]cl\.exe$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MsvcToolsetPathRegex();
}