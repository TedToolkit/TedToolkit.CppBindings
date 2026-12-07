// -----------------------------------------------------------------------
// <copyright file="SemanticGenerationProvider.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Bases a generation provider on the shared semantic engine without prescribing provider policy.
/// </summary>
public abstract class SemanticGenerationProvider : IGenerationProvider
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SemanticGenerationProvider"/> class.
    /// </summary>
    /// <param name="semanticEngine">The shared engine configured with provider-owned policy.</param>
    protected SemanticGenerationProvider(BindingSemanticEngine semanticEngine)
    {
        ArgumentNullException.ThrowIfNull(semanticEngine);
        SemanticEngine = semanticEngine;
    }

    /// <summary>
    /// Gets the shared semantic engine configured for this provider.
    /// </summary>
    protected BindingSemanticEngine SemanticEngine { get; }

    /// <inheritdoc />
    public virtual IReadOnlyList<Type> PreparationModules
    {
        get
        {
            return Array.Empty<Type>();
        }
    }

    /// <inheritdoc />
    public Task<GenerationPlan> CreatePlanAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return CreatePlanCoreAsync(null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<GenerationPlan> CreatePlanAsync(
        in GenerationOptions options,
        in CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return CreatePlanCoreAsync(options, cancellationToken);
    }

    /// <summary>
    /// Creates provider roots, renderers, and native metadata for Shared normalization.
    /// </summary>
    /// <param name="cancellationToken">Cancellation for plan creation.</param>
    /// <returns>The provider model input; Shared constructs the completed generation plan.</returns>
    protected abstract Task<BindingProviderModel> CreateProviderModelAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Creates provider roots, renderers, and native metadata using the shared generation options.
    /// </summary>
    /// <param name="options">The shared configuration for this plan.</param>
    /// <param name="cancellationToken">Cancellation for plan creation.</param>
    /// <returns>The provider model input; Shared constructs the completed generation plan.</returns>
    /// <exception cref="NotSupportedException">
    /// A native library version was requested but this provider does not support version selection.
    /// </exception>
    protected virtual Task<BindingProviderModel> CreateProviderModelAsync(
        in GenerationOptions options,
        in CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.NativeLibraryVersion is not null)
        {
            throw new NotSupportedException(
                $"Provider '{GetType().FullName}' does not support exact native library version selection.");
        }

        return CreateProviderModelAsync(cancellationToken);
    }

    /// <summary>
    /// Validates that an optional requested native library version matches a finite profile's locked version.
    /// </summary>
    /// <param name="requestedVersion">The optionally requested version.</param>
    /// <param name="lockedVersionText">The profile's locked version text (optionally followed by <c>#port</c>).</param>
    /// <param name="libraryName">The native library display name.</param>
    /// <param name="profileId">The finite profile identifier.</param>
    /// <exception cref="InvalidOperationException">The requested version does not match the locked version.</exception>
    protected static void ValidateLockedVersion(
        Version? requestedVersion,
        string lockedVersionText,
        string libraryName,
        string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockedVersionText);
        var versionPart = lockedVersionText.Split('#', 2)[0];
        if (requestedVersion is null
            || (Version.TryParse(versionPart, out var profileVersion) && requestedVersion == profileVersion))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Requested {libraryName} {requestedVersion} does not match finite profile '{profileId}' "
            + $"version {lockedVersionText}.");
    }

    private async Task<GenerationPlan> CreatePlanCoreAsync(
        GenerationOptions? options,
        CancellationToken cancellationToken)
    {
        var providerModel = options is null
            ? await CreateProviderModelAsync(cancellationToken).ConfigureAwait(false)
            : await CreateProviderModelAsync(options, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(providerModel);
        cancellationToken.ThrowIfCancellationRequested();
        return options is { HasPublicHeaders: true, }
            ? SemanticEngine.CreatePlanWithHeaders(providerModel, options, cancellationToken)
            : SemanticEngine.CreatePlan(providerModel);
    }
}