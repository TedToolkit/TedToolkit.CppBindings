// -----------------------------------------------------------------------
// <copyright file="ClangTranslationUnitParser.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ClangSharp;
using ClangSharp.Interop;

using Microsoft.Extensions.Logging;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Parses in-memory C++ relay translation units with Clang and validates diagnostics uniformly.
/// </summary>
public static class ClangTranslationUnitParser
{
    /// <summary>
    /// Parses an in-memory C++ source file, optionally logs diagnostics, and throws if Clang reports errors.
    /// </summary>
    /// <param name="fileName">The synthetic relay source filename.</param>
    /// <param name="content">The source contents to parse.</param>
    /// <param name="commandLineArgs">The compiler arguments passed to libclang.</param>
    /// <param name="flags">The libclang translation-unit parse flags.</param>
    /// <param name="errorPrefix">The exception message prefix when parsing fails.</param>
    /// <param name="logger">An optional logger receiving all Clang diagnostics.</param>
    /// <returns>A parsed <see cref="TranslationUnit"/> and its owning <see cref="CXIndex"/> handle.</returns>
    /// <exception cref="InvalidOperationException">Clang reported one or more error or fatal diagnostics.</exception>
    public static ParsedTranslationUnit Parse(
        string fileName,
        string content,
        in ReadOnlySpan<string> commandLineArgs,
        CXTranslationUnit_Flags flags = CXTranslationUnit_Flags.CXTranslationUnit_None,
        string errorPrefix = "Clang parsing failed.",
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);
        using var unsaved = CXUnsavedFile.Create(fileName, content);
        var index = CXIndex.Create();
        try
        {
            var rawUnit = CXTranslationUnit.Parse(index, fileName, commandLineArgs, [unsaved,], flags);
            var unit = TranslationUnit.GetOrCreate(rawUnit);
            var errors = CollectDiagnostics(rawUnit, logger);
            if (errors.Count > 0)
            {
                unit.Dispose();
                index.Dispose();
                throw new InvalidOperationException(
                    errorPrefix + Environment.NewLine + string.Join(Environment.NewLine, errors));
            }

            return new(index, unit);
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    private static List<string> CollectDiagnostics(CXTranslationUnit translationUnit, ILogger? logger)
    {
        var errors = new List<string>();
        for (uint index = 0; index < translationUnit.NumDiagnostics; index++)
        {
            using var diagnostic = translationUnit.GetDiagnostic(index);
            var message = diagnostic.Format(CXDiagnostic.DefaultDisplayOptions).ToString();
            switch (diagnostic.Severity)
            {
#pragma warning disable CA1848
                case CXDiagnosticSeverity.CXDiagnostic_Ignored:
                    if (logger?.IsEnabled(LogLevel.Debug) is true)
                    {
                        logger.LogDebug("{ClangDiagnostic}", message);
                    }

                    break;

                case CXDiagnosticSeverity.CXDiagnostic_Note:
                    if (logger?.IsEnabled(LogLevel.Information) is true)
                    {
                        logger.LogInformation("{ClangDiagnostic}", message);
                    }

                    break;

                case CXDiagnosticSeverity.CXDiagnostic_Warning:
                    if (logger?.IsEnabled(LogLevel.Warning) is true)
                    {
                        logger.LogWarning("{ClangDiagnostic}", message);
                    }

                    break;

                case CXDiagnosticSeverity.CXDiagnostic_Error:
                    if (logger?.IsEnabled(LogLevel.Error) is true)
                    {
                        logger.LogError("{ClangDiagnostic}", message);
                    }

                    errors.Add(message);
                    break;

                case CXDiagnosticSeverity.CXDiagnostic_Fatal:
                    if (logger?.IsEnabled(LogLevel.Critical) is true)
                    {
                        logger.LogCritical("{ClangDiagnostic}", message);
                    }

                    errors.Add(message);
                    break;
#pragma warning restore CA1848
            }
        }

        return errors;
    }
}