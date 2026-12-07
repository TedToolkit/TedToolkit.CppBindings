// -----------------------------------------------------------------------
// <copyright file="ClangMethodProjector.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Text;
using System.Text.RegularExpressions;

using ClangSharp;
using ClangSharp.Interop;

using TedToolkit.CppBindings.Generator.Semantics;
using TedToolkit.RoslynHelper;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Projects C++ methods, constructors, destructors, operators, and default-argument overloads into <see cref="MethodModel"/> instances.
/// </summary>
/// <param name="policy">The library record policy.</param>
/// <param name="isDefined">Predicate verifying whether a Clang type is publicly defined for projection.</param>
/// <param name="projectType">Callback that resolves and registers a Clang type into a <see cref="TypeModel"/>.</param>
internal sealed class ClangMethodProjector(
    ClangRecordPolicy policy,
    Func<ClangSharp.Type, bool> isDefined,
    Func<ClangSharp.Type, TypeModel> projectType)
{
    private static readonly Regex RefQualifierRegex = new(
        @"\)\s*(?:const\s*)?(?:volatile\s*)?(&&|&)(?:\s*noexcept)?$");

    private readonly Dictionary<string, byte[]> _sourceFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Projects all eligible methods of a C++ record, resolving const-overloads and default-argument expansions.
    /// </summary>
    /// <param name="record">The Clang record declaration.</param>
    /// <param name="cppTypeName">The canonical C++ type name of the record.</param>
    /// <returns>The projected method models.</returns>
    internal MethodModel[] ProjectMethods(CXXRecordDecl record, string cppTypeName)
    {
        return record.Methods
            .Where(method => ShouldIncludeMethod(method, record.IsAbstract))
            .GroupBy(GetMethodSignatureKey)
            .Select(static methods => methods.OrderBy(GetConstQualificationWeight).First())
            .Select(ToModel)
            .SelectMany(ExpandDefaultArgumentOverloads)
            .GroupBy(GetProjectedMethodSignatureKey)
            .Select(SelectProjectedOverload)
            .Where(method => IsInstantiableTemplateMember(record, cppTypeName, method))
            .ToArray();
    }

    private MethodModel ToModel(CXXMethodDecl method)
    {
        var commentProjection = method.ToCommentProjection();
        return new()
        {
            DescriptionItems = commentProjection.DescriptionItems,
            ReturnTypeDescriptionItems = commentProjection.ReturnTypeDescriptionItems,
            ReturnType = projectType(method.ReturnType),
            ReturnSelf = IsCompoundAssignmentOperator(method),
            MethodName = GetMethodName(method),
            NativeMethodName = method.Name,
            Type = GetMethodType(method),
            Parameters = method.Parameters
                .Select((parameter, index) => ToParameterModel(parameter, index, commentProjection))
                .ToArray(),
            OverloadPriority = method.Parameters.Count,
            NoExceptions = method.Type is FunctionProtoType fpt && fpt.ExceptionSpecType.IsNoExcept(),
            IsConst = method.IsConst,
            IsVolatile = method.Type.AsString.Contains(" volatile", StringComparison.Ordinal),
            RefQualifier = GetRefQualifier(method.Type.AsString),
            IsStatic = method.IsStatic,
        };
    }

    private ParameterModel ToParameterModel(
        ParmVarDecl parameterDecl,
        int parameterIndex,
        CommentProjection methodCommentProjection)
    {
        methodCommentProjection.ParameterDescriptionItems.TryGetValue(parameterDecl.Name, out var descriptionItems);
        var type = projectType(parameterDecl.Type);
        return new()
        {
            CppDefaultValue = GetCppDefaultValue(parameterDecl),
            DescriptionItems = descriptionItems ?? [],
            Type = type,
            IsPlacementAllocator = type.IsIntrusiveHandle
                && !string.IsNullOrEmpty(policy.PlacementAllocatorTypeHint)
                && type.IntrusiveHandleElementCppType.Contains(
                    policy.PlacementAllocatorTypeHint,
                    StringComparison.Ordinal),
            Name = string.IsNullOrEmpty(parameterDecl.Name) ? $"value{parameterIndex}" : parameterDecl.Name,
        };
    }

    private bool ShouldIncludeMethod(CXXMethodDecl method, bool isAbstract)
    {
        return (method is CXXConstructorDecl or CXXDestructorDecl || isDefined(method.ReturnType))
            && method.Parameters.All(p => ShouldIncludeParameter(p, method.IsOverloadedOperator))
            && method.Access is CX_CXXAccessSpecifier.CX_CXXPublic
            && !method.IsDeleted
            && !method.IsUnavailable
            && !method.IsInvalidDecl
            && method.OverloadedOperator is not (CX_OverloadedOperatorKind.CX_OO_Call or CX_OverloadedOperatorKind.CX_OO_Equal)
            && !IsOperatorNewOrDelete(method)
            && (!isAbstract || method is not (CXXConstructorDecl or CXXDestructorDecl));
    }

    private bool ShouldIncludeParameter(ParmVarDecl parameter, bool allowUnnamed)
    {
        return isDefined(parameter.Type)
            && (allowUnnamed || !string.IsNullOrEmpty(parameter.Name))
            && !RequiresDeletedCopyForByValuePassing(parameter.Type);
    }

    private bool IsInstantiableTemplateMember(CXXRecordDecl record, string cppTypeName, MethodModel method)
    {
        if (method.NativeMethodName is "operator[]"
            && cppTypeName.StartsWith("std::shared_ptr<", StringComparison.Ordinal)
            && record is ClassTemplateSpecializationDecl { TemplateArgs: [var element,], }
            && element.Kind is CXTemplateArgumentKind.CXTemplateArgumentKind_Type
            && element.AsType.CanonicalType is not ArrayType)
        {
            return false;
        }

        return policy.IsInstantiableTemplateMember?.Invoke(record, cppTypeName, method) ?? true;
    }

    private string? GetCppDefaultValue(ParmVarDecl parameter)
    {
        if (parameter.DefaultArg is { } defaultArgument)
        {
            return ReadSourceRange(defaultArgument.Extent)?.Trim();
        }

        var parameterSource = ReadSourceRange(parameter.SourceRange);
        if (parameterSource is null)
        {
            return null;
        }

        var assignmentIndex = FindDefaultAssignment(parameterSource);
        return assignmentIndex < 0 ? null : parameterSource[(assignmentIndex + 1)..].Trim();
    }

    private string? ReadSourceRange(CXSourceRange range)
    {
        range.Start.GetFileLocation(out var startFile, out _, out _, out var startOffset);
        range.End.GetFileLocation(out var endFile, out _, out _, out var endOffset);
        var fileName = startFile.Name.CString;
        if (string.IsNullOrEmpty(fileName)
            || !string.Equals(fileName, endFile.Name.CString, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(fileName)
            || endOffset <= startOffset)
        {
            return null;
        }

        if (!_sourceFiles.TryGetValue(fileName, out var source))
        {
            source = File.ReadAllBytes(fileName);
            _sourceFiles.Add(fileName, source);
        }

        return Encoding.UTF8.GetString(source, checked((int)startOffset), checked((int)(endOffset - startOffset)))
            .Trim();
    }

    private static MethodModelType GetMethodType(CXXMethodDecl method)
    {
        return method switch
        {
            CXXConstructorDecl => MethodModelType.NEW,
            CXXDestructorDecl => MethodModelType.DELETE,
            CXXConversionDecl conversionDecl => conversionDecl.IsExplicit
                ? MethodModelType.EXPLICIT
                : MethodModelType.IMPLICIT,
            _ when method.IsOverloadedOperator => MethodModelType.OPERATOR,
            _ => MethodModelType.NORMAL,
        };
    }

    private static string GetMethodName(CXXMethodDecl method)
    {
        return GetMethodType(method) switch
        {
            MethodModelType.NEW => "New",
            MethodModelType.DELETE => "Delete",
            MethodModelType.IMPLICIT => "Implicit",
            MethodModelType.EXPLICIT => "Explicit",
            MethodModelType.OPERATOR => method.OverloadedOperator switch
            {
                CX_OverloadedOperatorKind.CX_OO_Invalid => "unknown",
                CX_OverloadedOperatorKind.CX_OO_Plus => "+",
                CX_OverloadedOperatorKind.CX_OO_Minus => "-",
                CX_OverloadedOperatorKind.CX_OO_Star => "*",
                CX_OverloadedOperatorKind.CX_OO_Slash => "/",
                CX_OverloadedOperatorKind.CX_OO_Percent => "%",
                CX_OverloadedOperatorKind.CX_OO_Caret => "^",
                CX_OverloadedOperatorKind.CX_OO_Amp => "&",
                CX_OverloadedOperatorKind.CX_OO_Pipe => "|",
                CX_OverloadedOperatorKind.CX_OO_Tilde => "~",
                CX_OverloadedOperatorKind.CX_OO_Exclaim => "!",
                CX_OverloadedOperatorKind.CX_OO_Less => "<",
                CX_OverloadedOperatorKind.CX_OO_Greater => ">",
                CX_OverloadedOperatorKind.CX_OO_PlusEqual => "+=",
                CX_OverloadedOperatorKind.CX_OO_MinusEqual => "-=",
                CX_OverloadedOperatorKind.CX_OO_StarEqual => "*=",
                CX_OverloadedOperatorKind.CX_OO_SlashEqual => "/=",
                CX_OverloadedOperatorKind.CX_OO_PercentEqual => "%=",
                CX_OverloadedOperatorKind.CX_OO_CaretEqual => "^=",
                CX_OverloadedOperatorKind.CX_OO_AmpEqual => "&=",
                CX_OverloadedOperatorKind.CX_OO_PipeEqual => "|=",
                CX_OverloadedOperatorKind.CX_OO_LessLess => "<<",
                CX_OverloadedOperatorKind.CX_OO_GreaterGreater => ">>",
                CX_OverloadedOperatorKind.CX_OO_LessLessEqual => "<<=",
                CX_OverloadedOperatorKind.CX_OO_GreaterGreaterEqual => ">>=",
                CX_OverloadedOperatorKind.CX_OO_EqualEqual => "==",
                CX_OverloadedOperatorKind.CX_OO_ExclaimEqual => "!=",
                CX_OverloadedOperatorKind.CX_OO_LessEqual => "<=",
                CX_OverloadedOperatorKind.CX_OO_GreaterEqual => ">=",
                CX_OverloadedOperatorKind.CX_OO_Spaceship => "<=>",
                CX_OverloadedOperatorKind.CX_OO_AmpAmp => "&&",
                CX_OverloadedOperatorKind.CX_OO_PipePipe => "||",
                CX_OverloadedOperatorKind.CX_OO_PlusPlus => "++",
                CX_OverloadedOperatorKind.CX_OO_MinusMinus => "--",
                CX_OverloadedOperatorKind.CX_OO_Comma => ",",
                CX_OverloadedOperatorKind.CX_OO_Arrow => "->",
                CX_OverloadedOperatorKind.CX_OO_Subscript => "[]",
                _ => throw new ArgumentOutOfRangeException(
                    nameof(method),
                    method.OverloadedOperator,
                    "Unsupported overloaded operator kind."),
            },
            _ => method.Name.ToValidCSharpName(),
        };
    }

    private static string GetMethodSignatureKey(CXXMethodDecl method)
    {
        var methodType = GetMethodType(method);
        var parts = new List<string>() { methodType.ToString(), GetMethodName(method), };
        if (methodType is MethodModelType.IMPLICIT or MethodModelType.EXPLICIT)
        {
            parts.Add(method.ReturnType.ToPInvokeDataType().ToCode());
        }

        parts.AddRange(method.Parameters.Select(static p => p.Type.ToPInvokeDataType().ToCode()));
        return string.Join("|", parts);
    }

    private static int GetConstQualificationWeight(CXXMethodDecl method)
    {
        return (method.IsConst ? 1 : 0)
            + CountConstQualifier(method.ReturnType)
            + method.Parameters.Sum(static p => CountConstQualifier(p.Type));
    }

    private static int CountConstQualifier(ClangSharp.Type type)
    {
        var count = 0;
        for (var current = type; ;)
        {
            if (current.IsLocalConstQualified)
            {
                count++;
                current = current.Desugar;
                continue;
            }

            if (current is PointerType or LValueReferenceType or RValueReferenceType)
            {
                current = current.PointeeType;
                continue;
            }

            return count;
        }
    }

    private static IEnumerable<MethodModel> ExpandDefaultArgumentOverloads(MethodModel method)
    {
        yield return method;
        if (method.Type is not MethodModelType.NEW)
        {
            yield break;
        }

        var requiredCount = method.Parameters.Count;
        while (requiredCount > 0 && method.Parameters[requiredCount - 1].CppDefaultValue is not null)
        {
            requiredCount--;
        }

        for (var count = requiredCount; count < method.Parameters.Count; count++)
        {
            yield return CloneMethod(
                method,
                method.Parameters.Take(count).ToArray(),
                method.Parameters.Skip(count).Select(static p => p.CppDefaultValue!).ToArray());
        }
    }

    private static MethodModel SelectProjectedOverload(IEnumerable<MethodModel> methods)
    {
        var candidates = methods.ToArray();
        var selected = candidates.OrderByDescending(static method => method.OverloadPriority).First();
        return candidates.Length > 1 || selected.NativeDefaultArguments.Count is 0
            ? selected
            : CloneMethod(selected, selected.Parameters, []);
    }

    private static MethodModel CloneMethod(
        MethodModel source,
        IReadOnlyList<ParameterModel> parameters,
        IReadOnlyList<string> nativeDefaultArguments)
    {
        return new()
        {
            DescriptionItems = source.DescriptionItems,
            ReturnTypeDescriptionItems = source.ReturnTypeDescriptionItems,
            NativeDefaultArguments = nativeDefaultArguments,
            OverloadPriority = source.OverloadPriority,
            NativeExportName = source.NativeExportName,
            NativeMethodName = source.NativeMethodName,
            NoExceptions = source.NoExceptions,
            IsConst = source.IsConst,
            IsVolatile = source.IsVolatile,
            RefQualifier = source.RefQualifier,
            IsStatic = source.IsStatic,
            ReturnType = source.ReturnType,
            ReturnSelf = source.ReturnSelf,
            MethodName = source.MethodName,
            Type = source.Type,
            Parameters = parameters,
        };
    }

    private static string GetRefQualifier(string functionType)
    {
        var match = RefQualifierRegex.Match(functionType);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string GetProjectedMethodSignatureKey(MethodModel method)
    {
        return string.Join("|",
        [
            method.Type.ToString(),
            method.MethodName,
            method.ReturnType.CSharpPublicType.ToCode(),
            .. method.Parameters.Select(static parameter => parameter.Type.CSharpPublicType.ToCode()),
        ]);
    }

    private static int FindDefaultAssignment(string parameterSource)
    {
        var depth = 0;
        for (var index = 0; index < parameterSource.Length; index++)
        {
            var c = parameterSource[index];
            if (c is '(' or '[' or '{' or '<')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' or '>')
            {
                depth--;
            }
            else if (c is '=' && depth is 0
                     && (index is 0 || parameterSource[index - 1] is not ('!' or '<' or '>' or '='))
                     && (index + 1 >= parameterSource.Length || parameterSource[index + 1] is not '='))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool RequiresDeletedCopyForByValuePassing(ClangSharp.Type type)
    {
        type = type.CanonicalType;
        while (type.IsLocalConstQualified)
        {
            type = type.Desugar.CanonicalType;
        }

        if (type is PointerType or LValueReferenceType or RValueReferenceType
            || type.AsCXXRecordDecl?.Definition is not { } record)
        {
            return false;
        }

        var copyConstructors = record.Methods
            .OfType<CXXConstructorDecl>()
            .Where(static ctor => ctor.IsCopyConstructor)
            .ToArray();
        return copyConstructors.Length is 0
            ? record.HasUserDeclaredMoveOperation
            : !copyConstructors.Any(static ctor =>
                ctor.Access is CX_CXXAccessSpecifier.CX_CXXPublic
                && !ctor.IsDeleted
                && !ctor.IsUnavailable
                && !ctor.IsInvalidDecl);
    }

    private static bool IsOperatorNewOrDelete(CXXMethodDecl method)
    {
        return method.IsOverloadedOperator
            && method.OverloadedOperator is CX_OverloadedOperatorKind.CX_OO_New
                or CX_OverloadedOperatorKind.CX_OO_Delete
                or CX_OverloadedOperatorKind.CX_OO_Array_New
                or CX_OverloadedOperatorKind.CX_OO_Array_Delete;
    }

    private static bool IsCompoundAssignmentOperator(CXXMethodDecl method)
    {
        return method.IsOverloadedOperator
            && method.OverloadedOperator is CX_OverloadedOperatorKind.CX_OO_PlusEqual
                or CX_OverloadedOperatorKind.CX_OO_MinusEqual
                or CX_OverloadedOperatorKind.CX_OO_StarEqual
                or CX_OverloadedOperatorKind.CX_OO_SlashEqual
                or CX_OverloadedOperatorKind.CX_OO_PercentEqual
                or CX_OverloadedOperatorKind.CX_OO_CaretEqual
                or CX_OverloadedOperatorKind.CX_OO_AmpEqual
                or CX_OverloadedOperatorKind.CX_OO_PipeEqual
                or CX_OverloadedOperatorKind.CX_OO_LessLessEqual
                or CX_OverloadedOperatorKind.CX_OO_GreaterGreaterEqual;
    }
}