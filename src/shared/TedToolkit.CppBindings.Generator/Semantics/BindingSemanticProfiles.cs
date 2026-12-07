// -----------------------------------------------------------------------
// <copyright file="BindingSemanticProfiles.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Provides reusable semantic policies and engine factories shared across binding providers.
/// </summary>
public static class BindingSemanticProfiles
{
    /// <summary>
    /// Gets the standard emitter key for managed source file stems.
    /// </summary>
    public const string ManagedSourceStem = "managed-source-stem";

    /// <summary>
    /// Gets the standard emitter key for native source file stems.
    /// </summary>
    public const string NativeSourceStem = "native-source-stem";

    /// <summary>
    /// Creates a standard semantic engine configured with reusable type, layout, template, and file-stem policies.
    /// </summary>
    /// <param name="typeProjection">Projects native type names to managed type names.</param>
    /// <param name="layoutAdmission">Admits or rejects native layouts.</param>
    /// <param name="templateAdmission">Admits or rejects template declarations.</param>
    /// <param name="managedStem">Emits managed source file stems.</param>
    /// <param name="nativeStem">Emits native source file stems.</param>
    /// <returns>The configured semantic engine.</returns>
    public static BindingSemanticEngine Create(
        Func<CppTypeDescriptor, BindingTypeProjection>? typeProjection = null,
        Func<BindingLayoutDescriptor, BindingAdmission>? layoutAdmission = null,
        Func<BindingTemplateDescriptor, BindingAdmission>? templateAdmission = null,
        Func<string, string>? managedStem = null,
        Func<string, string>? nativeStem = null)
    {
        var typeRules = typeProjection is null
            ? new IBindingTypeRule[] { new DelegateTypeRule(static type => new(type.NativeName, type.NativeName)), }
            : [new DelegateTypeRule(typeProjection),];
        var layout = new DelegateLayoutPolicy(layoutAdmission ?? AdmitManagedAlignment);
        var template = new DelegateTemplatePolicy(templateAdmission ?? AdmitClosedTemplates);
        var managedEmitter = new DelegateEmitterPrimitive(
            ManagedSourceStem,
            managedStem ?? DefaultSourceStem);
        var nativeEmitter = new DelegateEmitterPrimitive(
            NativeSourceStem,
            nativeStem ?? DefaultSourceStem);
        return new(typeRules, layout, template, [managedEmitter, nativeEmitter,]);
    }

    /// <summary>
    /// Creates a semantic engine for finite-API providers that emit no separate record declarations.
    /// </summary>
    /// <param name="admitAllLayouts">Whether to admit layouts instead of rejecting them.</param>
    /// <param name="closedTemplateRejectionReason">Optional custom rejection reason for open templates.</param>
    /// <returns>The configured semantic engine.</returns>
    public static BindingSemanticEngine CreateFinite(
        bool admitAllLayouts = true,
        string? closedTemplateRejectionReason = null)
    {
        if (!admitAllLayouts)
        {
            return new(
                [],
                new DelegateLayoutPolicy(static _ => BindingAdmission.Reject("No declaration layouts.")),
                new DelegateTemplatePolicy(static _ => BindingAdmission.Reject("No template declarations.")),
                []);
        }

        return Create(
            layoutAdmission: static _ => BindingAdmission.Admitted,
            templateAdmission: template => template.IsClosed
                ? BindingAdmission.Admitted
                : BindingAdmission.Reject(closedTemplateRejectionReason
                    ?? "Only closed templates are admitted."));
    }

    /// <summary>
    /// Admits layouts whose native alignment is supported directly by managed sequential structs (1, 2, 4, or 8).
    /// </summary>
    /// <param name="layout">The native layout descriptor.</param>
    /// <returns>The admission decision.</returns>
    public static BindingAdmission AdmitManagedAlignment(BindingLayoutDescriptor layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.Alignment is 1 or 2 or 4 or 8
            ? BindingAdmission.Admitted
            : BindingAdmission.Reject(
                $"Native alignment {layout.Alignment} is not supported by managed storage.");
    }

    /// <summary>
    /// Admits only closed template specializations.
    /// </summary>
    /// <param name="template">The template descriptor.</param>
    /// <returns>The admission decision.</returns>
    public static BindingAdmission AdmitClosedTemplates(BindingTemplateDescriptor template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.IsClosed
            ? BindingAdmission.Admitted
            : BindingAdmission.Reject("Only explicit closed template instances are admitted.");
    }

    /// <summary>
    /// Admits templates whose native arguments all have non-whitespace spellings.
    /// </summary>
    /// <param name="template">The template descriptor.</param>
    /// <returns>The admission decision.</returns>
    public static BindingAdmission AdmitStableTemplateArguments(BindingTemplateDescriptor template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Arguments.Any(string.IsNullOrWhiteSpace)
            ? BindingAdmission.Reject("Template arguments must have stable native spellings.")
            : BindingAdmission.Admitted;
    }

    /// <summary>
    /// Replaces C++ scope separators (<c>::</c>) with underscores for portable file stems.
    /// </summary>
    /// <param name="value">The raw type or group name.</param>
    /// <returns>The normalized file stem.</returns>
    public static string DefaultSourceStem(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Replace("::", "_", StringComparison.Ordinal);
    }

    private sealed class DelegateTypeRule(Func<CppTypeDescriptor, BindingTypeProjection> project) : IBindingTypeRule
    {
        public bool TryResolve(CppTypeDescriptor type, out BindingTypeProjection? projection)
        {
            projection = project(type);
            return true;
        }
    }

    private sealed class DelegateLayoutPolicy(Func<BindingLayoutDescriptor, BindingAdmission> admit) : IBindingLayoutPolicy
    {
        public BindingAdmission Admit(BindingLayoutDescriptor layout)
        {
            return admit(layout);
        }
    }

    private sealed class DelegateTemplatePolicy(Func<BindingTemplateDescriptor, BindingAdmission> admit) : IBindingTemplatePolicy
    {
        public BindingAdmission Admit(BindingTemplateDescriptor template)
        {
            return admit(template);
        }
    }

    private sealed class DelegateEmitterPrimitive(string name, Func<string, string> emit) : IBindingEmitterPrimitive
    {
        public string Name
        {
            get
            {
                return name;
            }
        }

        public string Emit(string value)
        {
            return emit(value);
        }
    }
}