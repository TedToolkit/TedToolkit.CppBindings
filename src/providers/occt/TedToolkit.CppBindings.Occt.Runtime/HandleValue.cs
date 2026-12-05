// -----------------------------------------------------------------------
// <copyright file="HandleValue.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TedToolkit.CppBindings.Occt;

/// <summary>
/// Represents the exact-layout, non-owning view of an OCCT <c>opencascade::handle&lt;T&gt;</c> value.
/// </summary>
/// <typeparam name="T">The pointed-to unmanaged native record.</typeparam>
/// <remarks>
/// This value neither retains nor releases its target. Any reference obtained through
/// <see cref="Value"/> remains subject to the original native handle owner's lifetime and
/// invalidation rules.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
[SuppressMessage(
    "Performance",
    "CA1815:Override equals and operator equals on value types",
    Justification = "This type is a native layout view rather than a comparable managed value.")]
#pragma warning disable SA1300, SA1649
public readonly unsafe struct handle<T>
#pragma warning restore SA1300, SA1649
    where T : unmanaged
{
    private readonly T* _value;

    private handle(T* value)
    {
        _value = value;
    }

    /// <summary>
    /// Gets a non-owning reference to the pointed-to native object.
    /// </summary>
    /// <value>The native object referenced by this handle value.</value>
    public ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            return ref *_value;
        }
    }

    /// <summary>
    /// Borrows the native target identified by a reference.
    /// </summary>
    /// <param name="value">A reference to a live native target at a stable address.</param>
    /// <returns>A non-owning view of the original target.</returns>
    /// <remarks>
    /// Pass a <c>ref</c> or <c>ref readonly</c> alias of the native target. The conversion stores
    /// the address without copying the target, pinning managed storage beyond the conversion, or extending
    /// its lifetime. Keep the target alive at the same address throughout use of the view.
    /// For use as an OCCT intrusive handle, the target must have a native
    /// <c>Standard_Transient</c> base at offset zero.
    /// </remarks>
    [SuppressMessage(
        "Usage",
        "CA2225:Operator overloads have named alternates",
        Justification = "The conversion directly supplies the native handle argument.")]
    public static implicit operator handle<T>(in T value)
    {
        fixed (T* target = &value)
        {
            return new(target);
        }
    }

    /// <summary>
    /// Borrows the target at a native address.
    /// </summary>
    /// <param name="value">The native target address, or null for an empty handle.</param>
    /// <returns>A non-owning view of the target.</returns>
    /// <remarks>
    /// The caller must keep the target alive at the same address throughout use of the view.
    /// For use as an OCCT intrusive handle, a non-null target must have a native
    /// <c>Standard_Transient</c> base at offset zero.
    /// </remarks>
    [SuppressMessage(
        "Usage",
        "CA2225:Operator overloads have named alternates",
        Justification = "The conversion directly supplies the pointer-sized native handle layout.")]
    public static implicit operator handle<T>(T* value)
    {
        return new(value);
    }
}