// -----------------------------------------------------------------------
// <copyright file="HandleValue.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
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
    where T : unmanaged, IStandard_Transient
{
    private static readonly long NativeBaseOffset =
        typeof(T).GetCustomAttribute<NativeHandleLayoutAttribute>()?.BaseOffset ?? 0;

    private readonly byte* _value;

    private handle(T* value)
    {
        _value = value is null ? null : (byte*)value + GetNativeHandleBaseOffset();
    }

    /// <summary>
    /// Borrows the native target of a managed owner.
    /// </summary>
    /// <param name="owner">The live owner of the target.</param>
    /// <returns>A non-owning view of the same native target.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="owner"/> has been disposed.</exception>
    /// <exception cref="NotSupportedException">The native handle base has no fixed offset.</exception>
    /// <remarks>
    /// Keep <paramref name="owner"/> alive and undisposed through the last use of the view and
    /// its copies. Use a <c>using</c> scope enclosing the call, or
    /// <see cref="GC.KeepAlive(object)"/> after the last use when lifetime is managed elsewhere.
    /// Synchronize with any concurrent disposal.
    /// </remarks>
    [SuppressMessage(
        "Usage",
        "CA2225:Operator overloads have named alternates",
        Justification = "The native handle carrier exposes the conversion directly for in parameters.")]
    public static implicit operator handle<T>(Handle<T> owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return new(owner.GetLivePointer());
    }

    /// <summary>
    /// Projects a native target pointer into the OCCT handle layout.
    /// </summary>
    /// <param name="value">The address of a live native target, or null for an empty handle.</param>
    /// <returns>A non-owning view of the target.</returns>
    /// <exception cref="NotSupportedException">The native handle base has no fixed offset.</exception>
    /// <remarks>
    /// A non-null address must refer to an actual native <typeparamref name="T"/> object.
    /// The caller must keep that address stable and its target alive through every use of the
    /// view and its copies.
    /// </remarks>
    [SuppressMessage(
        "Usage",
        "CA2225:Operator overloads have named alternates",
        Justification = "The unsafe pointer conversion directly represents the native handle storage.")]
    public static implicit operator handle<T>(T* value)
    {
        return new(value);
    }

    /// <summary>
    /// Gets a non-owning reference to the pointed-to native object.
    /// </summary>
    /// <value>The native object referenced by this handle value.</value>
    /// <exception cref="NotSupportedException">The native handle base has no fixed offset.</exception>
    public ref T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            return ref *(_value is null ? null : (T*)(_value - GetNativeHandleBaseOffset()));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long GetNativeHandleBaseOffset()
    {
        if (NativeBaseOffset < 0)
        {
            throw new NotSupportedException("The native handle target has no fixed Standard_Transient base offset.");
        }

        return NativeBaseOffset;
    }
}