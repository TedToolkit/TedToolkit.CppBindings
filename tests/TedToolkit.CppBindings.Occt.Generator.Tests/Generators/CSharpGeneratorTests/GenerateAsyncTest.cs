// -----------------------------------------------------------------------
// <copyright file="GenerateAsyncTest.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.Options;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.CppBindings.Occt.Generator.Generators;
using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Occt.Generator.Tests.Generators.CSharpGeneratorTests;

/// <summary>
/// Verifies Shared managed emitter output under the OCCT semantic profile.
/// </summary>
internal sealed class GenerateAsyncTest
{
    /// <summary>
    /// Verifies a concrete layout declares its own native construction factory.
    /// </summary>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    public async Task Should_put_create_on_concrete_layout_Async()
    {
        var record = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels =
            [
                new FieldModel()
                {
                    DescriptionItems = [],
                    Name = "value",
                    Offset = 0,
                    Size = 8,
                    Alignment = 8,
                    Type = new()
                    {
                        CppTypeName = "double",
                        CSharpPInvokeType = DataType.Double,
                        CSharpPublicType = DataType.Double,
                    },
                },
            ],
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    ReturnTypeDescriptionItems = [],
                    IsConst = false,
                    IsStatic = false,
                    MethodName = "New",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = new()
                    {
                        CppTypeName = "void",
                        CSharpPInvokeType = DataType.Void,
                        CSharpPublicType = DataType.Void,
                    },
                    Type = MethodModelType.NEW,
                },
            ],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            ObjectKind = NativeObjectKind.Value,
            Size = 8,
            Alignment = 8,
            SourceHeader = "Point.hxx",
            Type = new()
            {
                CppTypeName = "Point",
                CSharpPInvokeType = new("Point"),
                CSharpPublicType = new("Point"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(
                record, CreateOptions("LayoutProbe"), nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var root = await CSharpSyntaxTree.ParseText(code).GetRootAsync().ConfigureAwait(false);
        var declarations = root.DescendantNodes().ToArray();
        var layout = declarations.OfType<StructDeclarationSyntax>().Single();

        await Assert.That(layout.Members.OfType<MethodDeclarationSyntax>()
            .Any(static method => method.Identifier.ValueText == "Create")).IsTrue();
        await Assert.That(declarations.OfType<ClassDeclarationSyntax>().Any()).IsFalse();
        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check()
                    {
                        global::System.Func<Point> factory = Point.Create;
                        return factory is not null;
                    }
                }
            }
            """;
        await LayoutTests.AssertCompiledStorageAsync(code, Probe, "LayoutProbe.Point").ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies omitted native base interfaces do not erase the proved intrusive handle constraint.
    /// </summary>
    /// <param name="publicBase">Whether the relation is public but the base is not emitted.</param>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Should_preserve_handle_constraint_when_base_interface_is_not_emitted_Async(bool publicBase)
    {
        static RecordModel CreateRecord(string name)
        {
            return new()
            {
                DescriptionItems = [],
                FieldModels = [],
                MethodModels = [],
                IsAbstract = false,
                UsesIntrusiveReferenceCounting = true,
                ObjectKind = NativeObjectKind.IntrusiveHandle,
                Size = 8,
                Alignment = 8,
                SourceHeader = "test.hxx",
                Type = new() { CppTypeName = name, CSharpPInvokeType = new(name), CSharpPublicType = new(name), },
            };
        }

        var hidden = CreateRecord("HiddenBase");
        var record = CreateRecord("Storage");
        record.Bases =
        [
            new()
            {
                Base = hidden, IsPublic = publicBase, IsVirtual = false,
                PointerAdjustment = PointerAdjustmentKind.Identity,
            },
        ];
        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal) { ["Storage"] = record, };
        var code = await OcctEmitterFactory.Managed(record, CreateOptions("LayoutProbe"), catalog)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        const string Probe = """
            namespace LayoutProbe
            {
                public static class Probe
                {
                    public static bool Check()
                    {
                        return typeof(TedToolkit.CppBindings.Occt.Handle<Storage>).IsClass
                            && typeof(TedToolkit.CppBindings.Occt.IStandard_Transient).IsAssignableFrom(typeof(Storage));
                    }
                }
            }
            """;
        await LayoutTests.AssertCompiledStorageAsync(code, Probe).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies transient operations support both owning and borrowed handle receivers.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_generate_owning_and_borrowed_handle_receiver_overloads_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var record = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "lock",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "Geom_Curve.hxx",
            Type = new()
            {
                CppTypeName = "Geom_Curve",
                CSharpPInvokeType = new("Geom_Curve"),
                CSharpPublicType = new("Geom_Curve"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(record, CreateOptions(), nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code.Split("public static bool @lock(", StringSplitOptions.None).Length - 1).IsEqualTo(2);
        await Assert.That(code).Contains("this global::TedToolkit.CppBindings.Occt.Handle<Geom_Curve> self");
        await Assert.That(code).Contains("this in global::TedToolkit.CppBindings.Occt.handle<Geom_Curve> self");
        await Assert.That(code).Contains("NativeApi.GetFunction(");
        await Assert.That(code).DoesNotContain("lockCore");
        await Assert.That(code).DoesNotContain("ICppOwner");
        await Assert.That(code.Split("GC.KeepAlive(self);", StringSplitOptions.None).Length - 1).IsEqualTo(1);
        await Assert.That(code.Split("NativeApi.GetFunction(0)", StringSplitOptions.None).Length - 1).IsEqualTo(2);
        await Assert.That(code).DoesNotContain("TReceiver");
    }

    /// <summary>
    /// Verifies only an actual inheritance reuse surface introduces a non-copying generic receiver.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_use_ref_generic_receiver_only_for_inherited_operations_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var baseRecord = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "Read",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Value,
            Size = 4,
            SourceHeader = "Base.hxx",
            Type = new()
            {
                CppTypeName = "Base",
                CSharpPInvokeType = new("Base"),
                CSharpPublicType = new("Base"),
            },
        };
        var derivedRecord = new RecordModel()
        {
            Bases =
            [
                new BaseRelationModel()
                {
                    Base = baseRecord,
                    IsVirtual = false,
                    PointerAdjustment = PointerAdjustmentKind.Identity,
                },
            ],
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels = [],
            ObjectKind = NativeObjectKind.Value,
            Size = 4,
            SourceHeader = "Derived.hxx",
            Type = new()
            {
                CppTypeName = "Derived",
                CSharpPInvokeType = new("Derived"),
                CSharpPublicType = new("Derived"),
            },
        };
        NativeExportNameBuilder.Assign(baseRecord);
        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal)
        {
            [baseRecord.Type.CppTypeName] = baseRecord,
            [derivedRecord.Type.CppTypeName] = derivedRecord,
        };

        var code = await OcctEmitterFactory.Managed(
                baseRecord,
                CreateOptions(),
                catalog,
                CreateFunctionIndices(baseRecord, derivedRecord))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("public static bool Read<");
        await Assert.That(code).Contains("TReceiver>(");
        await Assert.That(code).Contains("this ref TReceiver self");
        await Assert.That(code).DoesNotContain("this in TReceiver self");
    }

    /// <summary>
    /// Verifies mixed inheritance paths do not require an ungenerated intermediate managed type.
    /// </summary>
    /// <returns>A task that completes when the generated source has been compiled.</returns>
    [Test]
    public async Task Should_skip_unmanaged_intermediate_types_in_pointer_adjustments_Async()
    {
        static RecordModel CreateRecord(string name)
        {
            return new()
            {
                DescriptionItems = [],
                Bases = [],
                FieldModels = [],
                IsAbstract = false,
                UsesIntrusiveReferenceCounting = false,
                MethodModels = [],
                ObjectKind = NativeObjectKind.Value,
                Size = 4,
                Alignment = 4,
                SourceHeader = name + ".hxx",
                Type = new()
                {
                    CppTypeName = name,
                    CSharpPInvokeType = new(name),
                    CSharpPublicType = new(name),
                    IsRecord = true,
                },
            };
        }

        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var baseRecord = CreateRecord("Base");
        baseRecord.MethodModels =
        [
            new()
            {
                DescriptionItems = [],
                IsConst = true,
                IsStatic = false,
                MethodName = "Read",
                NoExceptions = true,
                Parameters = [],
                ReturnType = boolType,
                ReturnTypeDescriptionItems = [],
                Type = MethodModelType.NORMAL,
            },
        ];
        var hiddenIntermediate = CreateRecord("HiddenIntermediate");
        hiddenIntermediate.Bases =
        [
            new()
            {
                Base = baseRecord,
                IsPublic = true,
                IsVirtual = false,
                PointerAdjustment = PointerAdjustmentKind.NativeAdjust,
            },
        ];
        var derivedRecord = CreateRecord("Derived");
        derivedRecord.Bases =
        [
            new()
            {
                Base = hiddenIntermediate,
                IsPublic = true,
                IsVirtual = false,
                PointerAdjustment = PointerAdjustmentKind.Identity,
            },
        ];
        NativeExportNameBuilder.Assign(baseRecord);
        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal)
        {
            [baseRecord.Type.CppTypeName] = baseRecord,
            [derivedRecord.Type.CppTypeName] = derivedRecord,
        };
        var indices = CreateFunctionIndices(baseRecord, hiddenIntermediate, derivedRecord);
        var baseCode = await OcctEmitterFactory.Managed(baseRecord, CreateOptions("LayoutProbe"), catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var derivedCode = await OcctEmitterFactory.Managed(derivedRecord, CreateOptions("LayoutProbe"), catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check() => typeof(Derived).IsValueType;
                }
            }
            """;

        await Assert.That(baseCode).Contains("delegate* unmanaged[Cdecl]<void*, void*>");
        await Assert.That(baseCode).DoesNotContain("HiddenIntermediate");
        await LayoutTests.AssertCompiledStorageAsync(baseCode + derivedCode, Probe, "LayoutProbe.Derived")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies an owning OCCT handle result preserves the native null state.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_generate_nullable_owning_handle_value_returns_Async()
    {
        var handleType = new TypeModel()
        {
            CppTypeName = "opencascade::handle<Standard_Type>",
            CppValueTypeName = "opencascade::handle<Standard_Type>",
            CSharpPInvokeType = new("global::TedToolkit.CppBindings.Occt.handle<Standard_Type>"),
            CSharpPublicType = new("global::TedToolkit.CppBindings.Occt.handle<Standard_Type>"),
            IsIntrusiveHandle = true,
            IsRecord = true,
            IntrusiveHandleElementCppType = "Standard_Type",
            IntrusiveHandleElementType = "Standard_Type",
        };
        var record = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "DynamicType",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = handleType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "Standard_Transient.hxx",
            Type = new()
            {
                CppTypeName = "Standard_Transient",
                CSharpPInvokeType = new("Standard_Transient"),
                CSharpPublicType = new("Standard_Transient"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var indices = CreateFunctionIndices(record);
        indices["Standard_Type_Release"] = indices.Count;
        var code = await OcctEmitterFactory.Managed(record, CreateOptions(), nativeFunctionIndices: indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("Handle<Standard_Type>? DynamicType(");
        await Assert.That(code).Contains("if (__result == null)");
        await Assert.That(code).Contains("return null;");
        await Assert.That(code).Contains("NativeApi.GetFunction(");
    }

    /// <summary>
    /// Verifies borrowed reference results preserve their C++ constness without copying.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_generate_borrowed_reference_returns_without_copying_Async()
    {
        var constReference = CreateReferenceType(valueIsConst: true);
        var mutableReference = CreateReferenceType(valueIsConst: false);
        var record = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels =
            [
                CreateReferenceMethod("Pole", constReference, noExceptions: false),
                CreateReferenceMethod("ChangePole", mutableReference, noExceptions: true),
            ],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "Curve.hxx",
            Type = new()
            {
                CppTypeName = "Curve",
                CSharpPInvokeType = new("Curve"),
                CSharpPublicType = new("Curve"),
            },
        };
        NativeExportNameBuilder.Assign(record);
        var generator = OcctEmitterFactory.Managed(
            record,
            CreateOptions(),
            nativeFunctionIndices: CreateFunctionIndices(record));

        var code = await generator.GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("public static ref readonly gp_Pnt2d Pole(");
        await Assert.That(code).Contains("public static ref gp_Pnt2d ChangePole(");
        await Assert.That(code).Contains("this global::TedToolkit.CppBindings.Occt.Handle<Curve> self");
        await Assert.That(code).DoesNotContain("ref readonly ref readonly");
        await Assert.That(code).DoesNotContain("Owned<gp_Pnt2d>");
        await Assert.That(code).DoesNotContain("new gp_Pnt2d");
        await Assert.That(code).Contains("return ref *__result;");
    }

    /// <summary>
    /// Verifies ref-readonly pointer parameters pin the unmodified element type in generated C#.
    /// </summary>
    /// <returns>A task that completes when the generated source has been compiled.</returns>
    [Test]
    public async Task Should_generate_valid_fixed_pointer_for_ref_readonly_pointer_parameter_Async()
    {
        var voidType = new TypeModel()
        {
            CppTypeName = "void",
            CSharpPInvokeType = DataType.Void,
            CSharpPublicType = DataType.Void,
        };
        var constPointer = new TypeModel()
        {
            CppTypeName = "const int*",
            CppValueTypeName = "int",
            CSharpPInvokeType = DataType.Int.Pointer,
            CSharpPublicType = DataType.Int.RefReadonly,
            Transport = new(
                valueIsConst: true,
                [new(TypeIndirectionKind.PointerIndirection, IsConstQualified: false),]),
        };
        var record = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = true,
                    MethodName = "Read",
                    NoExceptions = true,
                    Parameters = [new() { DescriptionItems = [], Name = "value", Type = constPointer, },],
                    ReturnType = voidType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Value,
            Size = 1,
            Alignment = 1,
            SourceHeader = "Storage.hxx",
            Type = new()
            {
                CppTypeName = "Storage",
                CSharpPInvokeType = new("Storage"),
                CSharpPublicType = new("Storage"),
            },
        };
        NativeExportNameBuilder.Assign(record);
        var code = await OcctEmitterFactory.Managed(
                record,
                CreateOptions("LayoutProbe"),
                nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check() => true;
                }
            }
            """;

        await Assert.That(code).Contains("ref readonly int @value");
        await Assert.That(code).Contains("fixed (int* @valuePointer = &@value)");
        await Assert.That(code).DoesNotContain("fixed (readonly int*");
        await LayoutTests.AssertCompiledStorageAsync(code, Probe).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies method comments are projected into generated C# documentation.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_generate_method_summary_parameter_and_return_comments_Async()
    {
        var intType = new TypeModel()
        {
            CppTypeName = "int",
            CSharpPInvokeType = DataType.Int,
            CSharpPublicType = DataType.Int,
        };

        var record = new RecordModel()
        {
            DescriptionItems = [new DescriptionSummary(new DescriptionText("Point wrapper.")),],
            Bases = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            SourceHeader = "gp_Pnt2d.hxx",
            Size = 16,
            Type = new()
            {
                CppTypeName = "gp_Pnt2d",
                CSharpPInvokeType = new("gp_Pnt2d"),
                CSharpPublicType = new("gp_Pnt2d"),
            },
            FieldModels =
                [
                    new FieldModel()
                    {
                        DescriptionItems = [],
                        Offset = 8,
                        Size = 4,
                        Alignment = 4,
                        Name = "myValue",
                        Type = intType,
                    },
                ],
            MethodModels =
                [
                    new MethodModel()
                    {
                        DescriptionItems =
                        [
                            new DescriptionSummary(new DescriptionText("Returns the coordinate of range theIndex.")),
                            new DescriptionRemarks(new DescriptionText("Raises OutOfRange if theIndex != {1, 2}.")),
                        ],
                        ReturnTypeDescriptionItems = [new DescriptionText("Coordinate value."),],
                        NoExceptions = false,
                        IsConst = false,
                        IsStatic = false,
                        ReturnType = intType,
                        MethodName = "Coord",
                        Type = MethodModelType.NORMAL,
                        Parameters =
                        [
                            new ParameterModel()
                            {
                                DescriptionItems = [new DescriptionText("Coordinate index."),],
                                Type = intType,
                                Name = "params",
                            },
                        ],
                    },
                ],
        };
        NativeExportNameBuilder.Assign(record);
        var generator = OcctEmitterFactory.Managed(
            record,
            CreateOptions(),
            nativeFunctionIndices: CreateFunctionIndices(record));

        var code = await generator.GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("Point wrapper.");
        await Assert.That(code).Contains("public static int Coord(");
        await Assert.That(code).Contains("this ref gp_Pnt2d self");
        await Assert.That(code).Contains("int @params");
        await Assert.That(code).Contains("NativeApi.GetFunction(");
        await Assert.That(code).Contains("LayoutKind.Sequential");
        await Assert.That(code).DoesNotContain("FieldOffset");
        await Assert.That(code).Contains("public unsafe struct gp_Pnt2d :");
        await Assert.That(code).Contains("Igp_Pnt2d");
        await Assert.That(code).Contains("public unsafe interface Igp_Pnt2d");
        await Assert.That(code).Contains("private fixed byte __padding0[8];");
        await Assert.That(code).Contains("public int myValue;");
    }

    /// <summary>
    /// Verifies a static helper and an instance operation remain callable when C# ref-kind rules collide.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_number_static_method_when_its_csharp_signature_collides_with_an_instance_method_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var matrixReference = new TypeModel()
        {
            CppTypeName = "const Matrix &",
            CppValueTypeName = "Matrix",
            CSharpPInvokeType = new("Matrix*"),
            CSharpPublicType = new("Matrix"),
            IsRecord = true,
            Transport = new(
                valueIsConst: true,
                [new(TypeIndirectionKind.LValueReference, IsConstQualified: false),]),
        };
        ParameterModel Parameter(string name)
        {
            return new()
            {
                DescriptionItems = [],
                Name = name,
                Type = matrixReference,
            };
        }

        var record = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = true,
                    MethodName = "Multiply",
                    NoExceptions = true,
                    Parameters = [Parameter("left"), Parameter("right"),],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = false,
                    MethodName = "Multiply",
                    NoExceptions = true,
                    Parameters = [Parameter("right"),],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Value,
            Size = 8,
            SourceHeader = "Matrix.hxx",
            Type = new()
            {
                CppTypeName = "Matrix",
                CSharpPInvokeType = new("Matrix"),
                CSharpPublicType = new("Matrix"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(record, CreateOptions(), nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("public static bool Multiply_1(");
        await Assert.That(code).Contains("in Matrix left");
        await Assert.That(code).Contains("public static bool Multiply(");
        await Assert.That(code).Contains("this ref Matrix self");
        await Assert.That(code.Split("in Matrix right", StringSplitOptions.None).Length - 1).IsEqualTo(2);
    }

    /// <summary>
    /// Verifies a static intrusive-handle parameter is renamed when it collides with a borrowed receiver overload.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_number_static_method_when_handle_parameter_collides_with_borrowed_receiver_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var handleReference = new TypeModel()
        {
            CppTypeName = "const intrusive_handle<ProgressSink> &",
            CppValueTypeName = "intrusive_handle<ProgressSink>",
            CSharpPInvokeType = new("global::TedToolkit.CppBindings.Occt.handle<ProgressSink>"),
            CSharpPublicType = new("global::TedToolkit.CppBindings.Occt.handle<ProgressSink>"),
            IsIntrusiveHandle = true,
            IsRecord = true,
            IntrusiveHandleElementCppType = "ProgressSink",
            IntrusiveHandleElementType = "ProgressSink",
            Transport = new(
                valueIsConst: true,
                [new(TypeIndirectionKind.LValueReference, IsConstQualified: false),]),
        };
        var record = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = true,
                    MethodName = "Start",
                    NoExceptions = true,
                    Parameters =
                    [
                        new ParameterModel()
                        {
                            DescriptionItems = [],
                            Name = "progress",
                            Type = handleReference,
                        },
                    ],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "Start",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "ProgressSink.hxx",
            Type = new()
            {
                CppTypeName = "ProgressSink",
                CSharpPInvokeType = new("ProgressSink"),
                CSharpPublicType = new("ProgressSink"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(
                record, CreateOptions(), nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("public static bool Start_1(");
        await Assert.That(code).Contains("in global::TedToolkit.CppBindings.Occt.handle<ProgressSink> progress");
        await Assert.That(code).Contains(
            "this global::TedToolkit.CppBindings.Occt.Handle<ProgressSink> self");
        await Assert.That(code).Contains(
            "this in global::TedToolkit.CppBindings.Occt.handle<ProgressSink> self");
    }

    /// <summary>
    /// Verifies mixed template projections emit one generic layout and exact closed native operations.
    /// </summary>
    /// <returns>A task that completes when the assertion sequence has finished.</returns>
    [Test]
    public async Task Should_generate_generic_layout_with_fixed_native_specialization_Async()
    {
        var valueType = new TypeModel()
        {
            CppTypeName = "double",
            CSharpPInvokeType = DataType.Double,
            CSharpPublicType = DataType.Double,
        };
        var record = new RecordModel()
        {
            TemplateProjection = new()
            {
                FixedTypeName = "Buffer_double_4_void",
                NativeTemplateName = "Buffer",
                NativeTypePattern = "Buffer<TValue, 4, void>",
                FamilyName = "Buffer_4_void",
                DeclarationTypeName = "Buffer_4_void<TValue>",
                ClosedTypeName = "Buffer_4_void<double>",
                Arguments =
                [
                    new()
                    {
                        ParameterName = "TValue",
                        NativeArgument = "double",
                        ClosedCSharpType = "double",
                        Kind = TemplateArgumentProjectionKind.Generic,
                    },
                    new()
                    {
                        ParameterName = "Size",
                        NativeArgument = "4",
                        Kind = TemplateArgumentProjectionKind.Fixed,
                    },
                    new()
                    {
                        ParameterName = "TPolicy",
                        NativeArgument = "void",
                        Kind = TemplateArgumentProjectionKind.Fixed,
                    },
                ],
            },
            DescriptionItems = [],
            FieldModels =
            [
                new()
                {
                    Alignment = 8,
                    CppTemplateType = "TValue",
                    CSharpTemplateType = "TValue",
                    DescriptionItems = [],
                    Name = "Value",
                    Offset = 0,
                    Size = 8,
                    Type = valueType,
                },
            ],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = false,
                    MethodName = "New",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = new()
                    {
                        CppTypeName = "void",
                        CSharpPInvokeType = DataType.Void,
                        CSharpPublicType = DataType.Void,
                    },
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NEW,
                },
                new()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = false,
                    MethodName = "Clear",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = new()
                    {
                        CppTypeName = "void",
                        CSharpPInvokeType = new("void"),
                        CSharpPublicType = new("void"),
                    },
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Value,
            Size = 8,
            SourceHeader = "Buffer.hxx",
            Type = new()
            {
                CppTypeName = "Buffer<double, 4, void>",
                CSharpPInvokeType = new("Buffer_4_void<double>"),
                CSharpPublicType = new("Buffer_4_void<double>"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(record, CreateOptions(), nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains("public unsafe struct Buffer_4_void<");
        await Assert.That(code).Contains("where TValue: unmanaged");
        await Assert.That(code).Contains("public TValue Value;");
        await Assert.That(code).DoesNotContain("Size = 8");
        await Assert.That(code).Contains("class Buffer_double_4_voidExtensions");
        await Assert.That(code).Contains("public static Buffer_4_void<double> Create(");
        await Assert.That(code).Contains("public static void Clear(");
        await Assert.That(code).Contains("this ref Buffer_4_void<double> self");
        var root = await CSharpSyntaxTree.ParseText(code).GetRootAsync().ConfigureAwait(false);
        var extensions = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
        await Assert.That(extensions.Members.OfType<MethodDeclarationSyntax>()
            .Any(static method => method.Identifier.ValueText == "Create")).IsTrue();
    }

    /// <summary>
    /// Verifies owned parameters use their actual runtime and slots use the selected output namespace.
    /// </summary>
    /// <param name="kind">The native ownership category.</param>
    /// <param name="owner">The fully qualified owner type.</param>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    [Arguments(NativeObjectKind.Owned, "global::TedToolkit.CppBindings.Owned")]
    [Arguments(NativeObjectKind.IntrusiveHandle, "global::TedToolkit.CppBindings.Occt.Handle")]
    public async Task Should_separate_runtime_parameter_identity_from_generated_namespace_Async(
        NativeObjectKind kind,
        string owner)
    {
        var type = new TypeModel()
        {
            CppTypeName = "Resource",
            CppValueTypeName = "Resource",
            CSharpPInvokeType = new("Resource"),
            CSharpPublicType = new("Resource"),
            IsRecord = true,
        };
        var record = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = kind is NativeObjectKind.IntrusiveHandle,
            ObjectKind = kind,
            Size = 8,
            SourceHeader = "Resource.hxx",
            Type = type,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "Consume",
                    NoExceptions = true,
                    Parameters = [new() { DescriptionItems = [], Name = "other", Type = type, },],
                    ReturnType = new() { CppTypeName = "int", CSharpPInvokeType = DataType.Int, CSharpPublicType = DataType.Int, },
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
        };
        NativeExportNameBuilder.Assign(record);
        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal) { ["Resource"] = record, };
        var code = await OcctEmitterFactory.Managed(
                record, CreateOptions("Independent.Generated"), catalog, CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(code).Contains(owner + "<Resource> other");
        await Assert.That(code).Contains("global::Independent.Generated.NativeApi.GetFunction(");
        await Assert.That(code).DoesNotContain("global::TedToolkit.CppBindings.Occt.NativeApi");
        await Assert.That(code).DoesNotContain("global::TedToolkit.CppBindings.Occt.Owned");
    }

    /// <summary>
    /// Verifies custom namespaces keep generic root receiver constraints bound to the runtime interface.
    /// </summary>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    public async Task Should_use_runtime_root_interface_for_custom_namespace_generic_receivers_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var root = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels =
            [
                new()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "IsAlive",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "Standard_Transient.hxx",
            Type = new()
            {
                CppTypeName = "Standard_Transient",
                CSharpPInvokeType = new("Standard_Transient"),
                CSharpPublicType = new("Standard_Transient"),
            },
        };
        var derived = new RecordModel()
        {
            Bases =
            [
                new()
                {
                    Base = root,
                    IsPublic = true,
                    IsVirtual = false,
                    PointerAdjustment = PointerAdjustmentKind.Identity,
                },
            ],
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = true,
            MethodModels = [],
            ObjectKind = NativeObjectKind.IntrusiveHandle,
            Size = 8,
            SourceHeader = "Derived.hxx",
            Type = new()
            {
                CppTypeName = "Derived",
                CSharpPInvokeType = new("Derived"),
                CSharpPublicType = new("Derived"),
            },
        };
        NativeExportNameBuilder.Assign(root);
        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal)
        {
            [root.Type.CppTypeName] = root,
            [derived.Type.CppTypeName] = derived,
        };

        var rootCode = await OcctEmitterFactory.Managed(
                root,
                CreateOptions("Independent.Generated"),
                catalog,
                CreateFunctionIndices(root, derived))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var derivedCode = await OcctEmitterFactory.Managed(
                derived,
                CreateOptions("Independent.Generated"),
                catalog,
                CreateFunctionIndices(root, derived))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var code = rootCode + derivedCode;
        const string Probe = """
            global using System;

            namespace Independent.Generated
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }
            }

            namespace LayoutProbe
            {
                public static class Probe
                {
                    public static bool Check() =>
                        typeof(TedToolkit.CppBindings.Occt.IStandard_Transient)
                            .IsAssignableFrom(typeof(Independent.Generated.Standard_Transient));
                }
            }
            """;

        await Assert.That(code).Contains(
            "where TReceiver: unmanaged, global::TedToolkit.CppBindings.Occt.IStandard_Transient");
        await Assert.That(code).DoesNotContain("where TReceiver: unmanaged, IStandard_Transient");
        await LayoutTests.AssertCompiledStorageAsync(
            code,
            Probe,
            "Independent.Generated.Standard_Transient").ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies internal generation does not expose interfaces or extensions with internal record signatures.
    /// </summary>
    /// <returns>A task representing the assertions.</returns>
    [Test]
    public async Task Should_keep_all_record_api_internal_when_internal_generation_is_requested_Async()
    {
        var record = new RecordModel()
        {
            DescriptionItems = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "Read",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = new()
                    {
                        CppTypeName = "bool",
                        CSharpPInvokeType = DataType.Bool,
                        CSharpPublicType = DataType.Bool,
                    },
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Value,
            Size = 8,
            SourceHeader = "Storage.hxx",
            Type = new()
            {
                CppTypeName = "Storage",
                CSharpPInvokeType = new("Storage"),
                CSharpPublicType = new("Storage"),
            },
        };
        NativeExportNameBuilder.Assign(record);

        var code = await OcctEmitterFactory.Managed(
                record,
                CreateOptions("LayoutProbe", isInternal: true),
                nativeFunctionIndices: CreateFunctionIndices(record))
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check() =>
                        !typeof(Storage).IsPublic
                        && !typeof(IStorage).IsPublic
                        && !typeof(StorageExtensions).IsPublic;
                }
            }
            """;

        await Assert.That(code).Contains("internal unsafe struct Storage");
        await Assert.That(code).Contains("internal unsafe interface IStorage");
        await Assert.That(code).Contains("internal static unsafe class StorageExtensions");
        await LayoutTests.AssertCompiledStorageAsync(code, Probe).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies const methods on <c>Owned&lt;T&gt;</c> records emit both owning and borrowed
    /// <c>this in T self</c> extension overloads while non-const methods remain owning-only.
    /// </summary>
    /// <returns>A task that completes when the assertions finish.</returns>
    [Test]
    public async Task Should_generate_owning_and_borrowed_overloads_for_owned_const_methods_Async()
    {
        var voidType = new TypeModel()
        {
            CppTypeName = "void",
            CSharpPInvokeType = DataType.Void,
            CSharpPublicType = DataType.Void,
        };
        var trsfRecord = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels = [],
            ObjectKind = NativeObjectKind.Value,
            Size = 8,
            Alignment = 8,
            SourceHeader = "gp_Trsf.hxx",
            Type = new()
            {
                CppTypeName = "gp_Trsf",
                CSharpPInvokeType = new("gp_Trsf"),
                CSharpPublicType = new("gp_Trsf"),
            },
        };
        var trsfRefType = new TypeModel()
        {
            CppTypeName = "const gp_Trsf &",
            CppValueTypeName = "gp_Trsf",
            CSharpPInvokeType = new DataType("gp_Trsf").Pointer,
            CSharpPublicType = new DataType("gp_Trsf").RefReadonly,
            IsRecord = true,
            Transport = new(
                true,
                [new(TypeIndirectionKind.LValueReference, IsConstQualified: false),]),
        };
        var locationRefType = new TypeModel()
        {
            CppTypeName = "const TopLoc_Location &",
            CppValueTypeName = "TopLoc_Location",
            CSharpPInvokeType = new DataType("TopLoc_Location").Pointer,
            CSharpPublicType = new DataType("TopLoc_Location").RefReadonly,
            IsRecord = true,
            Transport = new(
                true,
                [new(TypeIndirectionKind.LValueReference, IsConstQualified: false),]),
        };
        var locationRecord = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "Transformation",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = trsfRefType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = false,
                    MethodName = "Reset",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = voidType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = false,
                    IsStatic = true,
                    MethodName = "Transformation",
                    NoExceptions = true,
                    Parameters =
                    [
                        new ParameterModel()
                        {
                            DescriptionItems = [],
                            Name = "other",
                            Type = locationRefType,
                        },
                    ],
                    ReturnType = trsfRefType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Owned,
            Size = 8,
            Alignment = 8,
            SourceHeader = "TopLoc_Location.hxx",
            Type = new()
            {
                CppTypeName = "TopLoc_Location",
                CSharpPInvokeType = new("TopLoc_Location"),
                CSharpPublicType = new("TopLoc_Location"),
            },
        };
        NativeExportNameBuilder.Assign(trsfRecord);
        NativeExportNameBuilder.Assign(locationRecord);

        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal)
        {
            ["gp_Trsf"] = trsfRecord,
            ["TopLoc_Location"] = locationRecord,
        };
        var indices = CreateFunctionIndices(trsfRecord, locationRecord);
        var options = CreateOptions("LayoutProbe");
        var trsfCode = await OcctEmitterFactory.Managed(trsfRecord, options, catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var locationCode = await OcctEmitterFactory.Managed(locationRecord, options, catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(locationCode.Split("public static ref readonly gp_Trsf Transformation(", StringSplitOptions.None).Length - 1)
            .IsEqualTo(2);
        await Assert.That(locationCode).Contains("this global::TedToolkit.CppBindings.Owned<TopLoc_Location> self");
        await Assert.That(locationCode).Contains("this in TopLoc_Location self");
        await Assert.That(locationCode.Split("public static void Reset(", StringSplitOptions.None).Length - 1)
            .IsEqualTo(1);
        await Assert.That(locationCode).Contains("fixed (TopLoc_Location* selfPointer = &self)");
        await Assert.That(locationCode.Split("GC.KeepAlive(self);", StringSplitOptions.None).Length - 1).IsEqualTo(2);

        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check() => true;

                    public static ref readonly gp_Trsf CallBorrowed(in TopLoc_Location location)
                    {
                        return ref location.Transformation();
                    }

                    public static ref readonly gp_Trsf CallOwned(
                        global::TedToolkit.CppBindings.Owned<TopLoc_Location> location)
                    {
                        return ref location.Transformation();
                    }
                }
            }
            """;
        await LayoutTests.AssertCompiledStorageAsync(trsfCode + "\n" + locationCode, Probe, "LayoutProbe.TopLoc_Location")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies const methods on an <c>Owned&lt;T&gt;</c> base record emit a concrete
    /// <c>this in Base self</c> borrowed overload (avoiding CS8338 on generic <c>in</c> receivers).
    /// </summary>
    /// <returns>A task that completes when the assertions finish.</returns>
    [Test]
    public async Task Should_generate_concrete_borrowed_in_overload_for_owned_base_const_methods_Async()
    {
        var boolType = new TypeModel()
        {
            CppTypeName = "bool",
            CSharpPInvokeType = DataType.Bool,
            CSharpPublicType = DataType.Bool,
        };
        var baseRecord = new RecordModel()
        {
            DescriptionItems = [],
            Bases = [],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels =
            [
                new MethodModel()
                {
                    DescriptionItems = [],
                    IsConst = true,
                    IsStatic = false,
                    MethodName = "IsNull",
                    NoExceptions = true,
                    Parameters = [],
                    ReturnType = boolType,
                    ReturnTypeDescriptionItems = [],
                    Type = MethodModelType.NORMAL,
                },
            ],
            ObjectKind = NativeObjectKind.Owned,
            Size = 8,
            Alignment = 8,
            SourceHeader = "TopoDS_Shape.hxx",
            Type = new()
            {
                CppTypeName = "TopoDS_Shape",
                CSharpPInvokeType = new("TopoDS_Shape"),
                CSharpPublicType = new("TopoDS_Shape"),
            },
        };
        var derivedRecord = new RecordModel()
        {
            DescriptionItems = [],
            Bases =
            [
                new BaseRelationModel()
                {
                    Base = baseRecord,
                    IsPublic = true,
                    IsVirtual = false,
                    PointerAdjustment = PointerAdjustmentKind.Identity,
                },
            ],
            FieldModels = [],
            IsAbstract = false,
            UsesIntrusiveReferenceCounting = false,
            MethodModels = [],
            ObjectKind = NativeObjectKind.Owned,
            Size = 8,
            Alignment = 8,
            SourceHeader = "TopoDS_Face.hxx",
            Type = new()
            {
                CppTypeName = "TopoDS_Face",
                CSharpPInvokeType = new("TopoDS_Face"),
                CSharpPublicType = new("TopoDS_Face"),
            },
        };
        NativeExportNameBuilder.Assign(baseRecord);
        NativeExportNameBuilder.Assign(derivedRecord);

        var catalog = new Dictionary<string, RecordModel>(StringComparer.Ordinal)
        {
            ["TopoDS_Shape"] = baseRecord,
            ["TopoDS_Face"] = derivedRecord,
        };
        var indices = CreateFunctionIndices(baseRecord, derivedRecord);
        var options = CreateOptions("LayoutProbe");
        var baseCode = await OcctEmitterFactory.Managed(baseRecord, options, catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);
        var derivedCode = await OcctEmitterFactory.Managed(derivedRecord, options, catalog, indices)
            .GenerateAsync(CancellationToken.None).ConfigureAwait(false);

        await Assert.That(baseCode).Contains("public static bool IsNull<");
        await Assert.That(baseCode).Contains("this global::TedToolkit.CppBindings.Owned<TReceiver> self");
        await Assert.That(baseCode).Contains("public static bool IsNull(");
        await Assert.That(baseCode).Contains("this in TopoDS_Shape self");
        await Assert.That(baseCode).DoesNotContain("this in TReceiver self");

        const string Probe = """
            namespace LayoutProbe
            {
                internal static unsafe class NativeApi
                {
                    internal static nint GetFunction(int index) => 0;
                }

                public static class Probe
                {
                    public static bool Check() => true;

                    public static bool CallBorrowed(in TopoDS_Shape shape)
                    {
                        return shape.IsNull();
                    }

                    public static bool CallOwnedDerived(
                        global::TedToolkit.CppBindings.Owned<TopoDS_Face> face)
                    {
                        return face.IsNull();
                    }
                }
            }
            """;
        await LayoutTests.AssertCompiledStorageAsync(baseCode + "\n" + derivedCode, Probe, "LayoutProbe.TopoDS_Shape")
            .ConfigureAwait(false);
    }

    private static IOptions<OcctGenerationOptions> CreateOptions(
        string cSharpNamespace = "TedToolkit.CppBindings.Occt",
        bool isInternal = false)
    {
        return Microsoft.Extensions.Options.Options.Create(new OcctGenerationOptions()
        {
            DeclOptions = [],
            CSharpFolder = new(Path.GetTempPath()),
            CppFolder = new(Path.GetTempPath()),
            CSharpNamespace = cSharpNamespace,
            IsInternal = isInternal,
        });
    }

    private static Dictionary<string, int> CreateFunctionIndices(params RecordModel[] records)
    {
        return NativeExportInventory.GetExports(records, ["NativeError_Clear",])
            .Select(static (export, index) => (export, index))
            .ToDictionary(static value => value.export, static value => value.index, StringComparer.Ordinal);
    }

    private static TypeModel CreateReferenceType(bool valueIsConst)
    {
        var publicType = new DataType("gp_Pnt2d");
        return new()
        {
            CppTypeName = valueIsConst ? "const gp_Pnt2d &" : "gp_Pnt2d &",
            CppValueTypeName = "gp_Pnt2d",
            CSharpPInvokeType = new DataType("gp_Pnt2d").Pointer,
            CSharpPublicType = valueIsConst ? publicType.RefReadonly : publicType.Ref,
            IsRecord = true,
            Transport = new(
                valueIsConst,
                [new(TypeIndirectionKind.LValueReference, IsConstQualified: false),]),
        };
    }

    private static MethodModel CreateReferenceMethod(
        string name,
        TypeModel returnType,
        bool noExceptions)
    {
        return new()
        {
            DescriptionItems = [],
            IsConst = true,
            IsStatic = false,
            MethodName = name,
            NoExceptions = noExceptions,
            Parameters = [],
            ReturnType = returnType,
            ReturnTypeDescriptionItems = [],
            Type = MethodModelType.NORMAL,
        };
    }
}