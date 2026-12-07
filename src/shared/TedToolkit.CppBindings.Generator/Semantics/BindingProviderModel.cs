// -----------------------------------------------------------------------
// <copyright file="BindingProviderModel.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.ObjectModel;

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Supplies provider roots, supplemental emitters, and native metadata for Shared normalization.
/// </summary>
public sealed class BindingProviderModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BindingProviderModel"/> class with copied inputs.
    /// </summary>
    /// <param name="declarations">Candidate declarations including roots and their dependencies.</param>
    /// <param name="enums">Normalized enum declarations emitted by Shared.</param>
    /// <param name="emissionProfile">Finite provider policy consumed by Shared's paired emitters.</param>
    /// <param name="managedSources">Provider-specific supplemental managed sources.</param>
    /// <param name="nativeSources">Provider-specific supplemental native sources.</param>
    /// <param name="nativeExports">Provider-wide native exports not owned by one declaration.</param>
    /// <param name="managedSourceStemEmitter">The registered emitter used for managed source stems.</param>
    /// <param name="nativeSourceStemEmitter">The registered emitter used for native source stems.</param>
    /// <param name="nativeProject">The native build-file renderer, when required.</param>
    /// <param name="finiteProfileApis">Finite profile APIs emitted from explicit shared transport semantics.</param>
    public BindingProviderModel(
        IEnumerable<BindingDeclaration> declarations,
        IEnumerable<EnumModel> enums,
        BindingEmissionProfile emissionProfile,
        IEnumerable<BindingSourceDefinition> managedSources,
        IEnumerable<BindingSourceDefinition> nativeSources,
        IEnumerable<string> nativeExports,
        string managedSourceStemEmitter,
        string nativeSourceStemEmitter,
        BindingNativeProject? nativeProject,
        IEnumerable<BindingFiniteProfileApi>? finiteProfileApis = null)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        ArgumentNullException.ThrowIfNull(enums);
        ArgumentNullException.ThrowIfNull(emissionProfile);
        ArgumentNullException.ThrowIfNull(managedSources);
        ArgumentNullException.ThrowIfNull(nativeSources);
        ArgumentNullException.ThrowIfNull(nativeExports);
        ArgumentException.ThrowIfNullOrWhiteSpace(managedSourceStemEmitter);
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeSourceStemEmitter);
        Declarations = Copy(declarations);
        Enums = Copy(enums);
        EmissionProfile = emissionProfile.Snapshot();
        ManagedSources = Copy(managedSources);
        NativeSources = Copy(nativeSources);
        NativeExports = Copy(nativeExports);
        ManagedSourceStemEmitter = managedSourceStemEmitter;
        NativeSourceStemEmitter = nativeSourceStemEmitter;
        NativeProject = nativeProject;
        FiniteProfileApis = Copy((finiteProfileApis ?? []).Select(SnapshotFiniteProfileApi));
    }

    /// <summary>
    /// Gets candidate declarations including roots and their dependencies.
    /// </summary>
    public IReadOnlyList<BindingDeclaration> Declarations { get; }

    /// <summary>
    /// Gets normalized enum declarations emitted by Shared.
    /// </summary>
    public IReadOnlyList<EnumModel> Enums { get; }

    /// <summary>
    /// Gets finite provider policy consumed by Shared's paired emitters.
    /// </summary>
    public BindingEmissionProfile EmissionProfile { get; }

    /// <summary>
    /// Gets provider-specific supplemental managed sources.
    /// </summary>
    public IReadOnlyList<BindingSourceDefinition> ManagedSources { get; }

    /// <summary>
    /// Gets provider-specific supplemental native sources.
    /// </summary>
    public IReadOnlyList<BindingSourceDefinition> NativeSources { get; }

    /// <summary>
    /// Gets provider-wide native exports not owned by one declaration.
    /// </summary>
    public IReadOnlyList<string> NativeExports { get; }

    /// <summary>
    /// Gets the registered emitter used for managed source stems.
    /// </summary>
    public string ManagedSourceStemEmitter { get; }

    /// <summary>
    /// Gets the registered emitter used for native source stems.
    /// </summary>
    public string NativeSourceStemEmitter { get; }

    /// <summary>
    /// Gets the native build-file renderer, when required.
    /// </summary>
    public BindingNativeProject? NativeProject { get; }

    /// <summary>
    /// Gets finite profile APIs emitted from explicit shared buffer, ownership, and result semantics.
    /// </summary>
    public IReadOnlyList<BindingFiniteProfileApi> FiniteProfileApis { get; }

    private static BindingFiniteProfileApi SnapshotFiniteProfileApi(BindingFiniteProfileApi source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new(
            source.ManagedRelativePath,
            source.NativeRelativePath,
            Copy(source.Statuses.Select(static value => value with { Members = Copy(value.Members), })),
            Copy(source.ValueTypes.Select(static value => value with { Fields = Copy(value.Fields), })),
            Copy(source.Owners),
            Copy(source.OwnedResults),
            Copy(source.CompositeResults.Select(static value => value with
            {
                Fields = Copy(value.Fields),
                ComputedProperties = value.ComputedProperties is null ? null : Copy(value.ComputedProperties),
            })),
            Copy(source.Operations.Select(SnapshotOperation)),
            source.NativePreamble,
            source.NativeUnknownExceptionMessage,
            Copy(source.NativeExportOrder),
            Copy(source.AdditionalNativeExports)) { HeaderProfile = source.HeaderProfile?.Snapshot(), };
    }

    private static BindingFiniteOperationDefinition SnapshotOperation(BindingFiniteOperationDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source switch
        {
            BindingBufferOwnerOperationDefinition value => value with { Buffers = Copy(value.Buffers), },
            BindingCompositeOperationDefinition value => value with { Owners = Copy(value.Owners), Values = Copy(value.Values), },
            BindingOwnedOperationDefinition value => value with { Owners = Copy(value.Owners), Values = Copy(value.Values), },
            BindingScalarOperationDefinition value => value with { Owners = Copy(value.Owners), Values = Copy(value.Values), },
            BindingFreeFunctionDefinition value => value with { Parameters = Copy(value.Parameters), },
            BindingTwoPhaseOperationDefinition value => value with { Buffers = Copy(value.Buffers), },
            _ => throw new ArgumentException($"Unsupported finite operation '{source.GetType().Name}'.", nameof(source)),
        };
    }

    private static ReadOnlyCollection<T> Copy<T>(IEnumerable<T> source)
    {
        return Array.AsReadOnly(source.ToArray());
    }
}