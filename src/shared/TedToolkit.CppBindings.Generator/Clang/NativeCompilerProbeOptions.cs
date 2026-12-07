// -----------------------------------------------------------------------
// <copyright file="NativeCompilerProbeOptions.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using TedToolkit.CppBindings.Generator.Semantics;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Configures compilation, runtime execution, and record completion for <see cref="NativeCompilerProbe"/>.
/// </summary>
public sealed record NativeCompilerProbeOptions
{
    /// <summary>
    /// Gets the temporary directory prefix used for the probe build.
    /// </summary>
    public string TempDirectoryPrefix { get; init; } = "TedToolkit.CppBindings.Probe.";

    /// <summary>
    /// Gets optional library-specific C++ preamble lines inserted before record headers in <c>probe.cpp</c>.
    /// </summary>
    public string Preamble { get; init; } = "";

    /// <summary>
    /// Gets the C++ language standard version (for example <c>17</c> or <c>20</c>).
    /// </summary>
    public int CppVersion { get; init; } = 17;

    /// <summary>
    /// Gets the target runtime identifier (for example <c>win-x64</c>, <c>linux-x64</c>, or <c>osx-arm64</c>).
    /// </summary>
    public string RuntimeIdentifier { get; init; } = "win-x64";

    /// <summary>
    /// Gets the include directories passed to the native compiler on Windows.
    /// </summary>
    public IReadOnlyList<string> IncludeDirectories { get; init; } = [];

    /// <summary>
    /// Gets additional compiler command-line arguments.
    /// </summary>
    public IReadOnlyList<string> CommandLineArgs { get; init; } = [];

    /// <summary>
    /// Gets native link library files passed to the compiler on Windows.
    /// </summary>
    public IReadOnlyList<string> WindowsLinkLibraries { get; init; } = [];

    /// <summary>
    /// Gets an optional directory prepended to <c>PATH</c> when running the Windows probe executable.
    /// </summary>
    public string? WindowsRuntimeBinDirectory { get; init; }

    /// <summary>
    /// Gets an optional CMake project definition used to compile the probe on Unix platforms.
    /// </summary>
    public BindingCMakeProjectDefinition? UnixCMakeDefinition { get; init; }

    /// <summary>
    /// Gets the vcpkg root directory used by the Unix CMake toolchain, when applicable.
    /// </summary>
    public string? VcpkgRoot { get; init; }

    /// <summary>
    /// Gets the vcpkg triplet used by the Unix CMake toolchain, when applicable.
    /// </summary>
    public string? Triplet { get; init; }

    /// <summary>
    /// Gets the set of native export names to exclude after probe completion.
    /// </summary>
    public IReadOnlySet<string>? UnsupportedNativeExports { get; init; }

    /// <summary>
    /// Gets an optional predicate controlling whether an implicit <c>DELETE</c> wrapper may be synthesized for an owned record.
    /// </summary>
    public Func<RecordModel, bool>? CanGenerateImplicitDestructor { get; init; }

    /// <summary>
    /// Gets an optional predicate controlling whether an implicit <c>VALUE_DELETE</c> wrapper may be synthesized for an intrusive-handle record.
    /// </summary>
    public Func<RecordModel, string, bool>? CanGenerateImplicitValueDestructor { get; init; }
}