// -----------------------------------------------------------------------
// <copyright file="WindowsToolchainCompatibilityTests.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the MIT license. See LICENSE file in the project root for full license information.
// -----------------------------------------------------------------------

using ClangSharp.Interop;

namespace TedToolkit.CppBindings.Windows.Generation.Tool.Tests;

/// <summary>
/// Verifies the bundled Clang parser against the Windows toolchain before provider generation.
/// </summary>
internal sealed class WindowsToolchainCompatibilityTests
{
    /// <summary>
    /// Verifies the bundled parser can compile a standard library header in C++20 mode.
    /// </summary>
    /// <returns>A task that completes when the assertion finishes.</returns>
    [Test]
    public async Task Should_parse_the_selected_msvc_standard_library_Async()
    {
        const string relayName = "toolchain-check.cpp";
        using var relay = CXUnsavedFile.Create(relayName, "#include <vector>\nstd::vector<int> values;");
        using var index = CXIndex.Create();
        using var unit = CXTranslationUnit.Parse(
            index, relayName, ["-x", "c++", "-std=c++20",], [relay,], CXTranslationUnit_Flags.CXTranslationUnit_None);
        var errors = new List<string>();
        for (uint position = 0; position < unit.NumDiagnostics; position++)
        {
            using var diagnostic = unit.GetDiagnostic(position);
            if (diagnostic.Severity is CXDiagnosticSeverity.CXDiagnostic_Error or CXDiagnosticSeverity.CXDiagnostic_Fatal)
            {
                using var message = diagnostic.Format(CXDiagnostic.DefaultDisplayOptions);
                errors.Add(message.ToString());
            }
        }

        await Assert.That(string.Join(Environment.NewLine, errors)).IsEmpty();
    }
}