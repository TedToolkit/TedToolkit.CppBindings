// -----------------------------------------------------------------------
// <copyright file="ImplicitConversionTests.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Runtime.CompilerServices;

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
    /// Verifies that reference and pointer views alias unmanaged storage without a transient marker.
    /// </summary>
    /// <returns>A task that completes when the aliasing assertion finishes.</returns>
    [Test]
    public async Task Should_alias_unmanaged_storage_without_a_transient_marker_Async()
    {
        await Assert.That(AliasesUnmarkedTarget()).IsTrue();
    }

    /// <summary>
    /// Verifies that converting a native reference preserves its address.
    /// </summary>
    /// <returns>A task that completes when the reference and mutation assertions finish.</returns>
    [Test]
    public async Task Should_borrow_the_original_native_reference_Async()
    {
        var observation = ObserveReferenceConversion();

        await Assert.That(observation.AliasesTarget).IsTrue();
        await Assert.That(observation.OwnerValue).IsEqualTo(23);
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

    private static unsafe (bool AliasesTarget, int OwnerValue) ObserveReferenceConversion()
    {
        var releaseCount = 0;
        using var owner = ControlledTransientFactory.Create(7, &releaseCount);
        ref readonly var target = ref owner.Value;
        handle<ControlledTransient> borrowed = target;
        borrowed.Value.Value = 23;

        return (Unsafe.AreSame(ref Unsafe.AsRef(in target), ref borrowed.Value), owner.Value.Value);
    }

    private static unsafe bool AliasesUnmarkedTarget()
    {
        var target = 7;
        handle<int> referenceView = target;
        handle<int> pointerView = &target;
        return Unsafe.AreSame(ref target, ref referenceView.Value)
            && Unsafe.AreSame(ref target, ref pointerView.Value);
    }

    private static unsafe void BorrowAfterDisposal()
    {
        var releaseCount = 0;
        using var owner = ControlledTransientFactory.Create(7, &releaseCount);
        owner.Dispose();
        _ = (handle<ControlledTransient>)owner;
    }
}