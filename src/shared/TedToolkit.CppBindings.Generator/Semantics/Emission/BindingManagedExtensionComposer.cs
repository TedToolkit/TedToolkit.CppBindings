// -----------------------------------------------------------------------
// <copyright file="BindingManagedExtensionComposer.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

using static TedToolkit.RoslynHelper.SourceComposer;
using static TedToolkit.RoslynHelper.SourceComposer<
    TedToolkit.CppBindings.Generator.Semantics.BindingManagedExtensionComposer>;

namespace TedToolkit.CppBindings.Generator.Semantics;

/// <summary>
/// Composes generated managed extension members for one normalized C++ record.
/// </summary>
/// <param name="record">The record whose operations are projected.</param>
/// <param name="profile">The provider emission profile.</param>
/// <param name="recordCatalog">The completed record catalog.</param>
/// <param name="nativeFunctionIndices">Native function-table slots.</param>
internal sealed class BindingManagedExtensionComposer(
    RecordModel record,
    BindingEmissionProfile profile,
    IReadOnlyDictionary<string, RecordModel>? recordCatalog,
    IReadOnlyDictionary<string, int>? nativeFunctionIndices)
{
    private readonly Dictionary<string, RecordModel> _parameterAdjustmentRecords = new(StringComparer.Ordinal);

    private readonly HashSet<MethodModel> _concreteParameterMethods = [];

    private bool? _usesGenericReceiver;

    private bool UsesGenericReceiver
    {
        get
        {
            return _usesGenericReceiver ??= recordCatalog?.Values.Any(candidate =>
                !ReferenceEquals(candidate, record)
                && TryGetInheritancePath(candidate, record, out _)) is true;
        }
    }

    /// <summary>
    /// Adds the applicable extension container to the generated namespace.
    /// </summary>
    /// <param name="nameSpace">The generated namespace.</param>
    /// <param name="concreteLayout">The layout that owns concrete constructor factories, if any.</param>
    internal void AddTo(NameSpace nameSpace, TypeDeclaration? concreteLayout = null)
    {
        ArgumentNullException.ThrowIfNull(nameSpace);
        var methods = record.MethodModels.Where(method =>
                ((concreteLayout is not null || record.TemplateProjection is not null)
                 && IsSupportedConstructor(method))
                || (method.Type is MethodModelType.NORMAL
                    && (method.ReturnType.Transport.FirstIndirection is TypeIndirectionKind.LValueReference
                        || (method.ReturnType.IsIntrusiveHandle
                            && method.ReturnType.Transport.Indirections.Count is 0)
                        || (method.ReturnType.IsRecord
                            && method.ReturnType.Transport.Indirections.Count is 0
                            && !method.ReturnType.IsIntrusiveHandle)
                        || (!method.ReturnType.IsRecord
                            && method.ReturnType.Transport.Indirections.Count is 0))))
            .ToArray();
        if (methods.Length is 0)
        {
            return;
        }

        PreserveDistinctOverloadSignatures(methods);
        var recordName = record.Type.CSharpTypeName;
        var extensionName = record.TemplateProjection?.FixedTypeName ?? recordName;
        var declaration = Class(extensionName + "Extensions").Static.Unsafe;
        declaration = profile.IsInternal ? declaration.Internal : declaration.Public;
        var hasExtensions = false;
        foreach (var method in methods)
        {
            if (method.Type is MethodModelType.NEW)
            {
                (concreteLayout ?? declaration).AddMember(ComposeConstructor(method, recordName));
                continue;
            }

            hasExtensions = true;
            declaration.AddMember(ComposeExtension(method, recordName, ReceiverKind.Default));
            if (!method.IsStatic && record.ObjectKind is NativeObjectKind.IntrusiveHandle)
            {
                declaration.AddMember(ComposeExtension(method, recordName, ReceiverKind.BorrowedHandle));
            }
            else if (!method.IsStatic && method.IsConst && record.ObjectKind is NativeObjectKind.Owned)
            {
                declaration.AddMember(ComposeExtension(method, recordName, ReceiverKind.BorrowedOwned));
            }
        }

        if (UsesGenericReceiver)
        {
            declaration.AddMember(ComposePointerAdjustment(record, "AdjustReceiver"));
        }

        foreach (var (helperName, parameterRecord) in _parameterAdjustmentRecords.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            declaration.AddMember(ComposePointerAdjustment(parameterRecord, helperName));
            concreteLayout?.AddMember(ComposePointerAdjustment(parameterRecord, helperName));
        }

        if (!hasExtensions && concreteLayout is not null)
        {
            return;
        }

        nameSpace.AddMember(declaration);
    }

    private bool IsSupportedConstructor(MethodModel method)
    {
        return method.Type is MethodModelType.NEW
               && !record.IsAbstract
               && (record.ObjectKind is NativeObjectKind.Value
                   || record.MethodModels.Any(static candidate => candidate.Type is MethodModelType.DELETE));
    }

    private Method ComposeConstructor(MethodModel method, string recordName)
    {
        var shape = new CallShape() { AllowGenericParameters = !_concreteParameterMethods.Contains(method), };
        foreach (var parameter in method.Parameters)
        {
            AddParameter(parameter, shape);
        }

        if (record.ObjectKind is not NativeObjectKind.IntrusiveHandle)
        {
            shape.NativeParameterTypes.Insert(0, recordName + "*");
            shape.NativeArguments.Insert(0, "__resultPointer");
        }

        AddErrorTransport(method, shape);
        var returnType = record.ObjectKind switch
        {
            NativeObjectKind.IntrusiveHandle => $"{profile.ManagedOwningIntrusiveHandle}<{recordName}>",
            NativeObjectKind.Owned => $"global::TedToolkit.CppBindings.Owned<{recordName}>",
            _ => recordName,
        };
        var declaration = Method("Create", ReturnType(new DataType(returnType))).Public.Static;
        AddPublicParameters(declaration, shape);
        declaration.AddStatement(new Custom(ComposeConstructorBody(method, recordName, shape)));
        return declaration;
    }

    private string ComposeConstructorBody(MethodModel method, string recordName, CallShape shape)
    {
        var prefix = ErrorDeclaration(method);
        if (record.ObjectKind is NativeObjectKind.IntrusiveHandle)
        {
            shape.NativeParameterTypes.Add(recordName + "*");
            var invocation = "var __result = " + Invoke(method.NativeExportName, shape.NativeParameterTypes, shape.NativeArguments);
            var statements = new List<string>() { invocation, };
            statements.AddRange(KeepAliveStatements(shape.ParameterOwners));
            AddErrorCheck(method, statements);
            statements.Add(
                $"return new {profile.ManagedOwningIntrusiveHandle}<{recordName}>(__result, "
                + $"(delegate* unmanaged[Cdecl]<{recordName}*, void>){GetNativeFunctionExpression(GetDeleteExportName())});");
            return prefix + ComposeFixedBlock(shape.Pins, statements);
        }

        if (record.ObjectKind is NativeObjectKind.Owned)
        {
            var result = "var __result = new global::TedToolkit.CppBindings.Owned<" + recordName + ">("
                         + $"(delegate* unmanaged[Cdecl]<{recordName}*, void>)"
                         + GetNativeFunctionExpression(GetDeleteExportName()) + ");";
            var invocation = InvokeVoid(method.NativeExportName, shape.NativeParameterTypes, shape.NativeArguments);
            var fixedStatements = new List<string>() { invocation, };
            fixedStatements.AddRange(KeepAliveStatements(shape.ParameterOwners));
            AddErrorCheck(method, fixedStatements);
            var fixedBlock = ComposeFixedBlock(
                PrependPin((recordName, "__resultPointer", "&__result.Value"), shape.Pins),
                fixedStatements);
            return prefix + JoinLines(
            [
                result,
                "var constructed = false;",
                "try",
                "{",
                Indent(fixedBlock, 4),
                "    constructed = true;",
                "    return __result;",
                "}",
                "finally",
                "{",
                "    if (!constructed)",
                "    {",
                "        global::System.GC.SuppressFinalize(__result);",
                "    }",
                "}",
            ]);
        }

        var valueStatements = new List<string>()
        {
            $"{recordName} __result = default;",
            $"{recordName}* __resultPointer = &__result;",
        };
        var valueInvocation = InvokeVoid(method.NativeExportName, shape.NativeParameterTypes, shape.NativeArguments);
        var valueCall = new List<string>() { valueInvocation, };
        valueCall.AddRange(KeepAliveStatements(shape.ParameterOwners));
        AddErrorCheck(method, valueCall);
        valueStatements.Add(ComposeFixedBlock(shape.Pins, valueCall));
        valueStatements.Add("return __result;");
        return prefix + JoinLines(valueStatements);
    }

    private Method ComposeExtension(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        if (method.ReturnType.Transport.FirstIndirection is TypeIndirectionKind.LValueReference)
        {
            return ComposeReferenceReturn(method, recordName, receiverKind);
        }

        if (method.ReturnType.IsIntrusiveHandle)
        {
            return ComposeHandleReturn(method, recordName, receiverKind);
        }

        return method.ReturnType.IsRecord
            ? ComposeRecordReturn(method, recordName, receiverKind)
            : ComposeScalarReturn(method, recordName, receiverKind);
    }

    private Method ComposeRecordReturn(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        if (recordCatalog is null
            || !recordCatalog.TryGetValue(method.ReturnType.CppValueTypeName, out var resultRecord))
        {
            throw new NotSupportedException(
                $"Record result '{method.ReturnType.CppValueTypeName}' has no completed model.");
        }

        var shape = CreateCallShape(method, recordName, receiverKind);
        var resultName = resultRecord.Type.CSharpTypeName;
        shape.NativeParameterTypes.Add(resultName + "*");
        shape.NativeArguments.Add("__resultPointer");
        AddErrorTransport(method, shape);
        var returnsOwnedValue = resultRecord.ObjectKind is NativeObjectKind.Owned or NativeObjectKind.IntrusiveHandle;
        var returnType = returnsOwnedValue
            ? $"global::TedToolkit.CppBindings.Owned<{resultName}>"
            : resultName;
        var declaration = CreateMethod(method, new DataType(returnType), shape);
        var callStatements = CreateRecordCallStatements(method, shape, receiverKind);
        if (returnsOwnedValue)
        {
            var destructorType = resultRecord.ObjectKind is NativeObjectKind.IntrusiveHandle
                ? MethodModelType.VALUE_DELETE
                : MethodModelType.DELETE;
            var destructor = resultRecord.MethodModels.FirstOrDefault(value => value.Type == destructorType)
                             ?? throw new NotSupportedException(
                                 $"Method '{record.Type.CppTypeName}::{method.MethodName}' returns nontrivial "
                                 + $"'{resultRecord.Type.CppTypeName}' by value, but that type has no callable destructor.");
            var fixedBlock = ComposeFixedBlock(
                PrependPin((resultName, "__resultPointer", "&__result.Value"), shape.Pins),
                callStatements);
            declaration.AddStatement(new Custom(ErrorDeclaration(method) + JoinLines(
            [
                $"var __result = new global::TedToolkit.CppBindings.Owned<{resultName}>("
                + $"(delegate* unmanaged[Cdecl]<{resultName}*, void>){GetNativeFunctionExpression(destructor.NativeExportName)});",
                "var constructed = false;",
                "try",
                "{",
                Indent(fixedBlock, 4),
                "    constructed = true;",
                "    return __result;",
                "}",
                "finally",
                "{",
                "    if (!constructed)",
                "    {",
                "        global::System.GC.SuppressFinalize(__result);",
                "    }",
                "}",
            ])));
            return declaration;
        }

        declaration.AddStatement(new Custom(ErrorDeclaration(method) + JoinLines(
        [
            $"{resultName} __result = default;",
            $"{resultName}* __resultPointer = &__result;",
            ComposeFixedBlock(shape.Pins, callStatements),
            "return __result;",
        ])));
        return declaration;
    }

    private List<string> CreateRecordCallStatements(
        MethodModel method,
        CallShape shape,
        ReceiverKind receiverKind)
    {
        var invocation = InvokeVoid(method.NativeExportName, shape.NativeParameterTypes, shape.NativeArguments);
        var statements = new List<string>() { invocation, };
        AddReceiverKeepAlive(method, receiverKind, statements);
        statements.AddRange(KeepAliveStatements(shape.ParameterOwners));
        AddErrorCheck(method, statements);
        return statements;
    }

    private Method ComposeHandleReturn(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        var shape = CreateCallShape(method, recordName, receiverKind);
        AddErrorTransport(method, shape);
        var elementType = method.ReturnType.IntrusiveHandleElementType;
        var declaration = CreateMethod(
            method,
            new DataType($"{profile.ManagedOwningIntrusiveHandle}<{elementType}>?"),
            shape);
        shape.NativeParameterTypes.Add(elementType + "*");
        var invocation = "var __result = "
                         + Invoke(method.NativeExportName, shape.NativeParameterTypes, shape.NativeArguments);
        var statements = new List<string>() { invocation, };
        AddReceiverKeepAlive(method, receiverKind, statements);
        statements.AddRange(KeepAliveStatements(shape.ParameterOwners));
        AddErrorCheck(method, statements);
        statements.Add("if (__result == null)\n{\n    return null;\n}");
        statements.Add(
            $"return new {profile.ManagedOwningIntrusiveHandle}<{elementType}>(__result, "
            + $"(delegate* unmanaged[Cdecl]<{elementType}*, void>)"
            + GetNativeFunctionExpression(NativeExportNameBuilder.GetIntrusiveReleaseName(
                method.ReturnType.IntrusiveHandleElementCppType)) + ");");
        declaration.AddStatement(new Custom(ErrorDeclaration(method) + ComposeFixedBlock(shape.Pins, statements)));
        return declaration;
    }

    private Method ComposeScalarReturn(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        var shape = CreateCallShape(method, recordName, receiverKind);
        AddErrorTransport(method, shape);
        var returnType = method.ReturnType.CSharpPublicType.ToCode();

        // C++ bool occupies one byte; upper return-register bits are unspecified.
        var nativeReturnType = returnType is "bool" ? "byte" : method.ReturnType.CSharpPInvokeType.ToCode();
        var declaration = CreateMethod(method, method.ReturnType.CSharpPublicType, shape);
        var invocation = Invoke(
            method.NativeExportName,
            shape.NativeParameterTypes.Append(nativeReturnType),
            shape.NativeArguments);
        var call = method.IsReturnVoid ? invocation : "var __result = " + invocation;
        var statements = new List<string>() { call, };
        AddReceiverKeepAlive(method, receiverKind, statements);
        statements.AddRange(KeepAliveStatements(shape.ParameterOwners));
        AddErrorCheck(method, statements);
        if (!method.IsReturnVoid)
        {
            var cast = string.Equals(returnType, nativeReturnType, StringComparison.Ordinal)
                ? ""
                : $"({returnType})";
            statements.Add(returnType is "bool" ? "return __result != 0;" : $"return {cast}__result;");
        }

        declaration.AddStatement(new Custom(ErrorDeclaration(method) + ComposeFixedBlock(shape.Pins, statements)));
        return declaration;
    }

    private Method ComposeReferenceReturn(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        var returnType = method.ReturnType.ManagedValueType;
        var returnTypeName = returnType.ToCode();
        var shape = CreateCallShape(method, recordName, receiverKind);
        AddErrorTransport(method, shape);
        var declaration = CreateMethod(
            method,
            method.ReturnType.Transport.ReferencedValueIsConst ? returnType.RefReadonly : returnType.Ref,
            shape);
        declaration.AddRootDescription(new DescriptionRemarks([
            new DescriptionText("The returned reference is borrowed from native storage. "
                                + "The caller must preserve the native owner and obey the original C++ invalidation rules."),
        ]));
        var invocation = "var __result = " + Invoke(
            method.NativeExportName,
            shape.NativeParameterTypes.Append(returnTypeName + "*"),
            shape.NativeArguments);
        var statements = new List<string>() { invocation, };
        AddReceiverKeepAlive(method, receiverKind, statements);
        statements.AddRange(KeepAliveStatements(shape.ParameterOwners));
        AddErrorCheck(method, statements);
        statements.Add("return ref *__result;");
        declaration.AddStatement(new Custom(ErrorDeclaration(method) + ComposeFixedBlock(shape.Pins, statements)));
        return declaration;
    }

    private Method CreateMethod(MethodModel method, DataType returnType, CallShape shape)
    {
        var declaration = Method(
            GetPublicMethodName(method, shape).ToValidIdentifier(),
            ReturnType(returnType)).Public.Static;
        AddPublicParameters(declaration, shape);
        AddReceiverTypeParameter(method, shape, declaration);
        return declaration;
    }

    private CallShape CreateCallShape(MethodModel method, string recordName, ReceiverKind receiverKind)
    {
        var shape = new CallShape() { AllowGenericParameters = !_concreteParameterMethods.Contains(method), };
        if (!method.IsStatic)
        {
            AddReceiver(recordName, method, receiverKind, shape);
        }

        foreach (var parameter in method.Parameters)
        {
            AddParameter(parameter, shape);
        }

        return shape;
    }

    private void AddReceiver(
        string recordName,
        MethodModel method,
        ReceiverKind receiverKind,
        CallShape shape)
    {
        var usesGenericReceiver = UsesGenericReceiver && receiverKind is not ReceiverKind.BorrowedOwned;
        shape.UsesGenericReceiver = usesGenericReceiver;
        var receiverType = usesGenericReceiver ? "TReceiver" : recordName;
        var receiverDataType = receiverKind switch
        {
            ReceiverKind.BorrowedHandle => new DataType($"{profile.ManagedBorrowedIntrusiveHandle}<{receiverType}>").In,
            ReceiverKind.BorrowedOwned => new DataType(recordName).In,
            _ => record.ObjectKind switch
            {
                NativeObjectKind.IntrusiveHandle => new DataType(
                    $"{profile.ManagedOwningIntrusiveHandle}<{receiverType}>"),
                NativeObjectKind.Owned => new DataType(
                    $"global::TedToolkit.CppBindings.Owned<{receiverType}>"),
                _ when usesGenericReceiver => new DataType(receiverType).Ref,
                _ when method.IsConst => new DataType(receiverType).In,
                _ => new DataType(receiverType).Ref,
            },
        };

        AddPublicParameter(shape, receiverDataType, "self", isReceiver: true);
        shape.NativeParameterTypes.Add(recordName + "*");
        shape.NativeArguments.Add(usesGenericReceiver ? "AdjustReceiver(selfPointer)" : "selfPointer");
        shape.Pins.Add((receiverType, "selfPointer",
            receiverKind is ReceiverKind.BorrowedHandle
            || (receiverKind is ReceiverKind.Default
                && record.ObjectKind is NativeObjectKind.IntrusiveHandle or NativeObjectKind.Owned)
                ? "&self.Value"
                : "&self"));
    }

    private void AddParameter(ParameterModel parameter, CallShape shape)
    {
        var parameterName = parameter.Name.ToValidIdentifier();
        var firstIndirection = parameter.Type.Transport.FirstIndirection;
        var isReference = firstIndirection is TypeIndirectionKind.LValueReference
            or TypeIndirectionKind.RValueReference;
        var isRecordValue = parameter.Type.IsRecordValue;
        if (!parameter.Type.IsIntrusiveHandle
            && parameter.Type.IsRecord
            && recordCatalog is not null
            && recordCatalog.TryGetValue(parameter.Type.CppValueTypeName, out var parameterRecord)
            && parameterRecord.ObjectKind is NativeObjectKind.Owned or NativeObjectKind.IntrusiveHandle)
        {
            var ownerTypeName = parameterRecord.Type.CSharpTypeName;
            var ownerName = parameterRecord.ObjectKind is NativeObjectKind.Owned
                ? "global::TedToolkit.CppBindings.Owned"
                : profile.ManagedOwningIntrusiveHandle;
            var parameterTypeName = ownerTypeName;
            var helperName = "AdjustParameter_" + ownerTypeName;
            var usesGenericParameter = shape.AllowGenericParameters
                                       && parameterRecord.ObjectKind is NativeObjectKind.Owned
                                       && firstIndirection is TypeIndirectionKind.PointerIndirection
                                       && GetDerivedRecords(parameterRecord).Length > 0;
            if (usesGenericParameter)
            {
                parameterTypeName = "TParameter" + shape.PublicTypeParameters.Count;
                shape.PublicTypeParameters.Add(new TypeParameter(parameterTypeName)
                    .AddUnmanagedConstraint()
                    .AddConstraint(new DataType(GetManagedInterfaceName(parameterRecord)))
                    .AddConstraint(new DataType("global::TedToolkit.CppBindings.ICppRaii")));
                _parameterAdjustmentRecords[helperName] = parameterRecord;
            }

            AddPublicParameter(shape, new DataType($"{ownerName}<{parameterTypeName}>"), parameterName);
            shape.NativeParameterTypes.Add(ownerTypeName + "*");
            var pointerName = parameterName + "Pointer";
            shape.NativeArguments.Add(usesGenericParameter ? helperName + "(" + pointerName + ")" : pointerName);
            shape.Pins.Add((parameterTypeName, pointerName, "&" + parameterName + ".Value"));
            shape.ParameterOwners.Add(parameterName);
            return;
        }

        if (isReference || isRecordValue)
        {
            var referencedType = parameter.Type.ManagedValueType;
            var referencedTypeName = referencedType.ToCode();
            var referencedDataType = parameter.Type.Transport.ReferencedValueIsConst || isRecordValue
                ? referencedType.In
                : referencedType.Ref;
            AddPublicParameter(shape, referencedDataType, parameterName);
            var pinvokeType = parameter.Type.CSharpPInvokeType.ToCode();
            shape.NativeParameterTypes.Add(pinvokeType is [.., '*'] ? pinvokeType : referencedTypeName + "*");
            var pointerName = parameterName + "Pointer";
            shape.NativeArguments.Add(pointerName);
            shape.Pins.Add((referencedTypeName, pointerName, "&" + parameterName));
            return;
        }

        var publicDataType = parameter.Type.CSharpPublicType;
        var publicType = publicDataType.ToCode();
        var nativeType = parameter.Type.CSharpPInvokeType.ToCode();
        if (firstIndirection is TypeIndirectionKind.PointerIndirection
            && publicDataType.StorageKind is not StorageKind.NONE)
        {
            var valueTypeName = parameter.Type.ManagedValueType.ToCode();
            AddPublicParameter(shape, publicDataType, parameterName);
            shape.NativeParameterTypes.Add(nativeType);
            var pointerName = parameterName + "Pointer";
            shape.NativeArguments.Add(pointerName);
            shape.Pins.Add((valueTypeName, pointerName, "&" + parameterName));
            return;
        }

        if (firstIndirection is TypeIndirectionKind.PointerIndirection
            && publicType is "global::System.ReadOnlySpan<byte>")
        {
            AddPublicParameter(shape, publicDataType, parameterName);
            shape.NativeParameterTypes.Add(nativeType);
            var pointerName = parameterName + "Pointer";
            shape.NativeArguments.Add(pointerName);
            shape.Pins.Add(("byte", pointerName, parameterName));
            return;
        }

        AddPublicParameter(shape, publicDataType, parameterName);
        shape.NativeParameterTypes.Add(nativeType);
        shape.NativeArguments.Add(string.Equals(publicType, nativeType, StringComparison.Ordinal)
            ? parameterName
            : $"({nativeType}){parameterName}");
    }

    private void PreserveDistinctOverloadSignatures(IEnumerable<MethodModel> methods)
    {
        // C# constraints cannot distinguish overloads that generalize different native base pointers.
        var signatures = methods.Select(method =>
        {
            var shape = new CallShape();
            foreach (var parameter in method.Parameters)
            {
                AddParameter(parameter, shape);
            }

            return (Method: method, Key: string.Join("|",
                method.Type, method.MethodName, method.IsStatic, shape.PublicTypeParameters.Count,
                string.Join(";", shape.PublicParameterSignatures)));
        });
        foreach (var group in signatures.GroupBy(static value => value.Key, StringComparer.Ordinal)
                     .Where(static group => group.Count() > 1))
        {
            _concreteParameterMethods.UnionWith(group.Select(static value => value.Method));
        }
    }

    private void AddReceiverTypeParameter(MethodModel method, CallShape shape, Method declaration)
    {
        if (method.IsStatic || !shape.UsesGenericReceiver)
        {
            return;
        }

        var parameter = new TypeParameter("TReceiver")
            .AddUnmanagedConstraint()
            .AddConstraint(new DataType(GetManagedInterfaceName(record)));
        if (record.ObjectKind is NativeObjectKind.IntrusiveHandle
            && record.Type.CSharpInterfaceName != profile.IntrusiveRootInterfaceName)
        {
            parameter.AddConstraint(new DataType(profile.ManagedIntrusiveRootInterface));
        }
        else if (record.ObjectKind is NativeObjectKind.Owned)
        {
            parameter.AddConstraint(new DataType("global::TedToolkit.CppBindings.ICppRaii"));
        }

        declaration.AddTypeParameter(parameter);
    }

    private Method ComposePointerAdjustment(RecordModel targetRecord, string helperName)
    {
        var recordName = targetRecord.Type.CSharpTypeName;
        var declaration = Method(
            helperName,
            ReturnType(new DataType(recordName + "*"))).Private.Static;
        declaration.AddTypeParameter(new TypeParameter("TReceiver")
            .AddUnmanagedConstraint()
            .AddConstraint(new DataType(GetManagedInterfaceName(targetRecord))));
        declaration.AddParameter(new Parameter(new DataType("TReceiver*"), "pointer"));
        var directReturn = $"if (typeof(TReceiver) == typeof({recordName}))\n"
                           + $"{{\n    return ({recordName}*)pointer;\n}}";
        var statements = new List<string>() { directReturn, };
        foreach (var derived in GetDerivedRecords(targetRecord))
        {
            if (!TryGetInheritancePath(derived, targetRecord, out var path))
            {
                continue;
            }

            var pointerExpression = $"({derived.Type.CSharpTypeName}*)pointer";
            foreach (var step in path)
            {
                if (step.Relation.PointerAdjustment is PointerAdjustmentKind.Identity)
                {
                    continue;
                }

                pointerExpression = "((delegate* unmanaged[Cdecl]<void*, void*>)"
                                    + GetNativeFunctionExpression(NativeExportNameBuilder.GetPointerAdjustmentName(
                                        step.Derived, step.Relation.Base))
                                    + $")({pointerExpression})";
            }

            pointerExpression = $"({recordName}*){pointerExpression}";

            statements.Add(
                $"if (typeof(TReceiver) == typeof({derived.Type.CSharpTypeName}))\n"
                + $"{{\n    return {pointerExpression};\n}}");
        }

        statements.Add(
            "throw new global::System.NotSupportedException("
            + $"$\"No native pointer adjustment is generated from {{typeof(TReceiver)}} to {recordName}.\");");
        declaration.AddStatement(new Custom(JoinLines(statements)));
        return declaration;
    }

    private string GetPublicMethodName(MethodModel method, CallShape shape)
    {
        if (!method.IsStatic || method.Parameters.Count is 0)
        {
            return method.MethodName;
        }

        var conflictsWithInstance = record.MethodModels.Any(candidate =>
            !candidate.IsStatic
            && string.Equals(candidate.MethodName, method.MethodName, StringComparison.Ordinal)
            && GetInstanceCallShapes(candidate).Any(candidateShape =>
                candidateShape.PublicParameterSignatures.SequenceEqual(shape.PublicParameterSignatures)));
        return conflictsWithInstance ? method.MethodName + "_1" : method.MethodName;
    }

    private IEnumerable<CallShape> GetInstanceCallShapes(MethodModel method)
    {
        var recordName = record.Type.CSharpTypeName;
        yield return CreateCallShape(method, recordName, ReceiverKind.Default);
        if (record.ObjectKind is NativeObjectKind.IntrusiveHandle)
        {
            yield return CreateCallShape(method, recordName, ReceiverKind.BorrowedHandle);
        }
        else if (method.IsConst && record.ObjectKind is NativeObjectKind.Owned)
        {
            yield return CreateCallShape(method, recordName, ReceiverKind.BorrowedOwned);
        }
    }

    private static void AddErrorTransport(MethodModel method, CallShape shape)
    {
        if (method.NoExceptions)
        {
            return;
        }

        shape.NativeParameterTypes.Add("global::TedToolkit.CppBindings.NativeError*");
        shape.NativeArguments.Add("&__error");
    }

    private static string ErrorDeclaration(MethodModel method)
    {
        return method.NoExceptions
            ? ""
            : "global::TedToolkit.CppBindings.NativeError __error = default;\n";
    }

    private void AddErrorCheck(MethodModel method, List<string> statements)
    {
        if (method.NoExceptions)
        {
            return;
        }

        statements.Add(
            profile.ManagedNativeErrorProjection + ".ThrowIfFailed(\n"
            + "    ref __error,\n"
            + "    (delegate* unmanaged[Cdecl]<global::TedToolkit.CppBindings.NativeError*, void>)"
            + GetNativeFunctionExpression(profile.NativeErrorClearExport) + ");");
    }

    private void AddReceiverKeepAlive(
        MethodModel method,
        ReceiverKind receiverKind,
        List<string> statements)
    {
        if (method.IsStatic || receiverKind is not ReceiverKind.Default
            || record.ObjectKind is not (NativeObjectKind.IntrusiveHandle or NativeObjectKind.Owned))
        {
            return;
        }

        statements.Add("global::System.GC.KeepAlive(self);");
    }

    private static IEnumerable<string> KeepAliveStatements(IEnumerable<string> owners)
    {
        return owners.Distinct(StringComparer.Ordinal).Select(static owner => $"global::System.GC.KeepAlive({owner});");
    }

    private static void AddPublicParameters(Method declaration, CallShape shape)
    {
        foreach (var parameter in shape.PublicParameters)
        {
            declaration.AddParameter(parameter);
        }

        foreach (var parameter in shape.PublicTypeParameters)
        {
            declaration.AddTypeParameter(parameter);
        }
    }

    private static void AddPublicParameter(
        CallShape shape,
        DataType type,
        string name,
        bool isReceiver = false)
    {
        var parameter = new Parameter(type, name);
        shape.PublicParameters.Add(isReceiver ? parameter.This : parameter);
        shape.PublicParameterSignatures.Add(ManagedParameterSignature.Create(type));
    }

    private string GetDeleteExportName()
    {
        return record.MethodModels.Single(static method => method.Type is MethodModelType.DELETE)
            .NativeExportName;
    }

    private string GetNativeFunctionExpression(string exportName)
    {
        if (nativeFunctionIndices is null || !nativeFunctionIndices.TryGetValue(exportName, out var index))
        {
            throw new InvalidOperationException($"Native function '{exportName}' has no function-table index.");
        }

        return $"global::{profile.CSharpNamespace}.NativeApi.GetFunction({index})";
    }

    private static string Invoke(
        string exportName,
        IEnumerable<string> nativeParameterTypes,
        IEnumerable<string> nativeArguments,
        Func<string, string>? resolveExport = null)
    {
        var target = resolveExport?.Invoke(exportName) ?? exportName;
        return "((delegate* unmanaged[Cdecl]<" + string.Join(", ", nativeParameterTypes) + ">)"
               + target + ")(" + string.Join(", ", nativeArguments) + ");";
    }

    private string Invoke(
        string exportName,
        IEnumerable<string> nativeParameterTypes,
        IEnumerable<string> nativeArguments)
    {
        return Invoke(exportName, nativeParameterTypes, nativeArguments, GetNativeFunctionExpression);
    }

    private string InvokeVoid(
        string exportName,
        IEnumerable<string> nativeParameterTypes,
        IEnumerable<string> nativeArguments)
    {
        return Invoke(exportName, nativeParameterTypes.Append("void"), nativeArguments);
    }

    private static string ComposeFixedBlock(
        IReadOnlyList<(string Type, string Name, string Expression)> pins,
        IEnumerable<string> statements)
    {
        var lines = pins.Select(static pin => $"fixed ({pin.Type}* {pin.Name} = {pin.Expression})")
            .Append("{")
            .Concat(statements.Select(static statement => Indent(statement, 4)))
            .Append("}");
        return JoinLines(lines);
    }

    private static List<(string Type, string Name, string Expression)> PrependPin(
        (string Type, string Name, string Expression) pin,
        List<(string Type, string Name, string Expression)> pins)
    {
        var result = new List<(string Type, string Name, string Expression)>(pins.Count + 1) { pin, };
        result.AddRange(pins);
        return result;
    }

    private RecordModel[] GetDerivedRecords(RecordModel targetRecord)
    {
        return recordCatalog?.Values
                   .Where(candidate => !ReferenceEquals(candidate, targetRecord)
                                       && TryGetInheritancePath(candidate, targetRecord, out _))
                   .OrderBy(static candidate => candidate.Type.CSharpTypeName, StringComparer.Ordinal)
                   .ToArray()
               ?? Array.Empty<RecordModel>();
    }

    private string GetManagedInterfaceName(RecordModel value)
    {
        return value.Type.CSharpInterfaceName == profile.IntrusiveRootInterfaceName
            ? profile.ManagedIntrusiveRootInterface
            : value.Type.CSharpInterfaceName;
    }

    private static bool TryGetInheritancePath(
        RecordModel derived,
        RecordModel target,
        out IReadOnlyList<(RecordModel Derived, BaseRelationModel Relation)> path)
    {
        foreach (var relation in derived.Bases.Where(static relation => relation.IsPublic))
        {
            if (ReferenceEquals(relation.Base, target))
            {
                path = [(derived, relation),];
                return true;
            }

            if (TryGetInheritancePath(relation.Base, target, out var tail))
            {
                path = [(derived, relation), .. tail,];
                return true;
            }
        }

        path = [];
        return false;
    }

    private static string JoinLines(IEnumerable<string> lines)
    {
        return string.Join("\n", lines);
    }

    private static string Indent(string value, int spaces)
    {
        var indentation = new string(' ', spaces);
        return indentation + value.Replace("\n", "\n" + indentation, StringComparison.Ordinal);
    }

    private enum ReceiverKind
    {
        Default = 0,

        BorrowedHandle = 1,

        BorrowedOwned = 2,
    }

    private sealed class CallShape
    {
        internal bool AllowGenericParameters { get; init; } = true;

        internal bool UsesGenericReceiver { get; set; }

        internal List<Parameter> PublicParameters { get; } = [];

        internal List<TypeParameter> PublicTypeParameters { get; } = [];

        internal List<ManagedParameterSignature> PublicParameterSignatures { get; } = [];

        internal List<string> NativeParameterTypes { get; } = [];

        internal List<string> NativeArguments { get; } = [];

        internal List<(string Type, string Name, string Expression)> Pins { get; } = [];

        internal List<string> ParameterOwners { get; } = [];
    }

    private readonly record struct ManagedParameterSignature(string TypeName, bool IsByReference)
    {
        internal static ManagedParameterSignature Create(DataType type)
        {
            var valueType = new DataType(type.Type)
            {
                IsArray = type.IsArray,
                PointCounter = type.PointCounter,
            };
            return new(valueType.ToCode(), type.StorageKind is not StorageKind.NONE);
        }
    }
}