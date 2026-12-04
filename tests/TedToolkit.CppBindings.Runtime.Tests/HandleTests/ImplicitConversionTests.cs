// -----------------------------------------------------------------------
// <copyright file="ImplicitConversionTests.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using TedToolkit.CppBindings.Occt;

namespace TedToolkit.CppBindings.Runtime.Tests.HandleTests;

/// <summary>
/// Verifies non-owning conversions to the OCCT handle layout.
/// </summary>
internal sealed class ImplicitConversionTests
{
    /// <summary>
    /// Verifies that the borrow aliases native storage and the owner still releases it once.
    /// </summary>
    /// <returns>A task that completes when the aliasing and release assertions finish.</returns>
    [Test]
    public async Task Should_alias_the_owned_target_Async()
    {
        var observation = ObserveConversions();

        await Assert.That(observation.Value).IsEqualTo(19);
        await Assert.That(observation.ReleasesBeforeDispose).IsEqualTo(0);
        await Assert.That(observation.ReleasesAfterDispose).IsEqualTo(1);
    }

    /// <summary>
    /// Verifies that a disposed owner rejects a new borrow.
    /// </summary>
    /// <returns>A task that completes when the disposed-state assertion finishes.</returns>
    [Test]
    public async Task Should_reject_borrowing_after_disposal_Async()
    {
        await Assert.That(BorrowAfterDisposal).Throws<ObjectDisposedException>();
    }

    /// <summary>
    /// Verifies both conversions store the base address and Value restores the complete target.
    /// </summary>
    /// <returns>A task that completes when the native address assertions finish.</returns>
    [Test]
    public async Task Should_preserve_nonzero_native_base_offset_Async()
    {
        var observation = ObserveAdjustedAddresses();
        await Assert.That(observation).IsTrue();
    }

    private static unsafe bool ObserveAdjustedAddresses()
    {
        OffsetTarget target = default;
        using var owner = new Handle<OffsetTarget>(&target, &ReleaseOffsetTarget);
        handle<OffsetTarget> ownerView = owner;
        handle<OffsetTarget> pointerView = &target;
        var nativeBase = (nint)((byte*)&target + sizeof(long));
        return Unsafe.As<handle<OffsetTarget>, nint>(ref ownerView) == nativeBase
               && Unsafe.As<handle<OffsetTarget>, nint>(ref pointerView) == nativeBase
               && Unsafe.AreSame(ref ownerView.Value, ref target)
               && Unsafe.AreSame(ref pointerView.Value, ref target);
    }

    private static unsafe (int Value, int ReleasesBeforeDispose, int ReleasesAfterDispose) ObserveConversions()
    {
        var releaseCount = 0;
        using var owner = ControlledTransientFactory.Create(7, &releaseCount);
        handle<ControlledTransient> borrowed = owner;
        fixed (ControlledTransient* pointer = &borrowed.Value)
        {
            handle<ControlledTransient> pointerView = pointer;
            pointerView.Value.Value = 19;
        }

        var value = owner.Value.Value;
        var releasesBeforeDispose = releaseCount;
        owner.Dispose();
        return (value, releasesBeforeDispose, releaseCount);
    }

    private static unsafe void BorrowAfterDisposal()
    {
        var releaseCount = 0;
        using var owner = ControlledTransientFactory.Create(7, &releaseCount);
        owner.Dispose();
        _ = (handle<ControlledTransient>)owner;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl),])]
    private static unsafe void ReleaseOffsetTarget(OffsetTarget* target)
    {
        _ = target;
    }

    [StructLayout(LayoutKind.Sequential, Size = 16)]
    private struct OffsetTarget : IStandard_Transient
    {
        static long IStandard_Transient.GetNativeHandleBaseOffset()
        {
            return sizeof(long);
        }
    }
}