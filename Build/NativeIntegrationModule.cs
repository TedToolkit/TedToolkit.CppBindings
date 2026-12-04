// -----------------------------------------------------------------------
// <copyright file="NativeIntegrationModule.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using ModularPipelines.Attributes;
using ModularPipelines.Configuration;
using ModularPipelines.Context;
using ModularPipelines.Modules;

using TedToolkit.ModularPipelines.Constants;
using TedToolkit.ModularPipelines.Modules;

/// <summary>
/// Builds and executes native integration fixtures and the isolated four-provider package gate.
/// </summary>
[DependsOn<DotnetBuildModule>]
public sealed class NativeIntegrationModule(PipelineFiles files) : CompileCheckModule<bool>
{
    /// <inheritdoc />
    protected override ModuleConfiguration Configure()
    {
        return ModuleConfiguration.Create().WithTimeout(TimeSpan.FromHours(6)).WithRetryCount(0).Build();
    }

    /// <inheritdoc />
    protected override async Task<bool> ExecuteAsync(
        IModuleContext context,
        CancellationToken cancellationToken)
    {
        var repositoryRoot = files.Solution.Directory
            ?? throw new InvalidOperationException("The repository root could not be resolved.");
        var sourceDirectory = Path.Combine(repositoryRoot.FullName, "tests", "native", "handle-fixtures");
        var buildDirectory = Path.Combine(repositoryRoot.FullName, "output", "tests", "handle-fixtures");
        var configureArguments = new List<string>()
        {
            "--fresh", "-S", sourceDirectory, "-B", buildDirectory, "-DVCPKG_APPLOCAL_DEPS=OFF",
        };
        if (OperatingSystem.IsWindows())
        {
            configureArguments.AddRange(["-G", "Visual Studio 18 2026", "-A", "x64",]);
            var toolset = Environment.GetEnvironmentVariable("CPPBINDINGS_MSVC_TOOLSET");
            if (!string.IsNullOrEmpty(toolset))
            {
                configureArguments.AddRange(["-T", $"version={toolset}",]);
            }

            var installation = Environment.GetEnvironmentVariable("VCPKG_VISUAL_STUDIO_PATH");
            if (!string.IsNullOrEmpty(installation))
            {
                configureArguments.Add($"-DCMAKE_GENERATOR_INSTANCE={installation}");
            }
        }

        await BuildProcess.RunAsync(
                "cmake",
                configureArguments,
                repositoryRoot.FullName,
                cancellationToken)
            .ConfigureAwait(false);
        await BuildProcess.RunAsync(
                "cmake",
                ["--build", buildDirectory, "--config", "Release",],
                repositoryRoot.FullName,
                cancellationToken)
            .ConfigureAwait(false);
        await BuildProcess.RunAsync(
                "ctest",
                ["--test-dir", buildDirectory, "-C", "Release", "--output-on-failure",],
                repositoryRoot.FullName,
                cancellationToken)
            .ConfigureAwait(false);

        if (OperatingSystem.IsWindows())
        {
            var reportName = $"bg-{Guid.NewGuid():N}"[..11];
            var reportDirectory = Environment.GetEnvironmentVariable("CPPBINDINGS_WINDOWS_ISOLATION_REPORT")
                ?? Path.Combine(repositoryRoot.FullName, "out", "verification", reportName);
            await BuildProcess.RunAsync(
                    "pwsh",
                    [
                        "-NoProfile",
                        "-File",
                        Path.Combine(repositoryRoot.FullName, "Build", "VerifyNativePackageIsolation.ps1"),
                        "-ReportDirectory",
                        reportDirectory,
                        "-Providers",
                        "Occt,Cgal,Manifold,Fcl",
                    ],
                    repositoryRoot.FullName,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return true;
    }
}
