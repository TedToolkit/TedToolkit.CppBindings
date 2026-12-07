// -----------------------------------------------------------------------
// <copyright file="ClangCommentProjector.cs" company="TedToolkit">
// Copyright (c) TedToolkit. All rights reserved.
// Licensed under the LGPL-3.0 license. See COPYING, COPYING.LESSER file in the project root for full license information.
// </copyright>
// -----------------------------------------------------------------------

using System.Collections.ObjectModel;

using ClangSharp.Interop;

using TedToolkit.RoslynHelper;
using TedToolkit.RoslynHelper.Syntaxes;

namespace TedToolkit.CppBindings.Generator.Clang;

/// <summary>
/// Projects parsed libclang documentation comments into RoslynHelper XML documentation items.
/// </summary>
internal static class ClangCommentProjector
{
    /// <summary>
    /// Projects the parsed documentation comment attached to a Clang cursor.
    /// </summary>
    /// <param name="cursor">The Clang cursor.</param>
    /// <returns>The projected comment items.</returns>
    internal static CommentProjection Project(CXCursor cursor)
    {
        var comment = cursor.ParsedComment;
        if (comment.Kind is CXCommentKind.CXComment_Null || comment.IsWhitespace)
        {
            return CommentProjection.Empty;
        }

        var descriptionItems = new List<IRootDescriptionItem>();
        var parameterDescriptionItems = new Dictionary<string, IReadOnlyList<IDescriptionItem>>(StringComparer.Ordinal);
        var returnTypeDescriptionItems = new List<IDescriptionItem>();
        var hasSummary = false;

        foreach (var child in GetChildren(comment).Where(static item => !item.IsWhitespace))
        {
            switch (child.Kind)
            {
                case CXCommentKind.CXComment_Paragraph:
                    AppendDescription(ToParagraphItems(child));
                    break;

                case CXCommentKind.CXComment_BlockCommand:
                    ProjectBlockCommand(child);
                    break;

                case CXCommentKind.CXComment_ParamCommand:
                    var parameterName = ToSafeString(child.ParamCommandComment_ParamName);
                    var paramItems = ToBodyItems(child);
                    if (parameterName.Length is not 0 && paramItems.Count is not 0)
                    {
                        parameterDescriptionItems[parameterName] = paramItems;
                    }

                    break;

                default:
                    AppendDescription(ToBodyItems(child));
                    break;
            }
        }

        return new()
        {
            DescriptionItems = descriptionItems,
            ParameterDescriptionItems =
                new ReadOnlyDictionary<string, IReadOnlyList<IDescriptionItem>>(parameterDescriptionItems),
            ReturnTypeDescriptionItems = returnTypeDescriptionItems,
        };

        void ProjectBlockCommand(CXComment block)
        {
            var items = ToBodyItems(block);
            if (items.Count is 0)
            {
                return;
            }

            switch (ToSafeString(block.BlockCommandComment_CommandName))
            {
                case "brief":
                case "short":
                    descriptionItems.Add(new DescriptionSummary(items));
                    hasSummary = true;
                    break;

                case "remark":
                case "remarks":
                case "details":
                case "note":
                    descriptionItems.Add(new DescriptionRemarks(items));
                    break;

                case "return":
                case "returns":
                case "result":
                    returnTypeDescriptionItems.AddRange(items);
                    break;

                default:
                    AppendDescription(items);
                    break;
            }
        }

        void AppendDescription(List<IDescriptionItem> items)
        {
            if (items.Count is 0)
            {
                return;
            }

            descriptionItems.Add(hasSummary ? new DescriptionRemarks(items) : new DescriptionSummary(items));
            hasSummary = true;
        }
    }

    private static IEnumerable<CXComment> GetChildren(CXComment comment)
    {
        for (uint i = 0; i < comment.NumChildren; i++)
        {
            yield return comment.GetChild(i);
        }
    }

    private static List<IDescriptionItem> ToBodyItems(CXComment comment)
    {
        return GetChildren(comment)
            .Where(static child => child.Kind is CXCommentKind.CXComment_Paragraph)
            .Select(ToParagraphItems)
            .FirstOrDefault(static items => items.Count is not 0)
            ?? ToParagraphItems(comment);
    }

    private static List<IDescriptionItem> ToParagraphItems(CXComment comment)
    {
        return GetChildren(comment)
            .Select(ToItem)
            .OfType<IDescriptionItem>()
            .ToList();
    }

    private static IDescriptionItem? ToItem(CXComment comment)
    {
        if (comment.IsWhitespace)
        {
            return null;
        }

        return comment.Kind switch
        {
            CXCommentKind.CXComment_Text => ToDescriptionText(comment.TextComment_Text),
            CXCommentKind.CXComment_InlineCommand => ToInlineItem(comment),
            CXCommentKind.CXComment_Paragraph => ToParagraphItems(comment) is { Count: > 0, } items
                ? new DescriptionPara(items)
                : null,
            CXCommentKind.CXComment_VerbatimBlockCommand => ToVerbatimBlockItem(comment),
            CXCommentKind.CXComment_VerbatimLine => ToDescriptionText(comment.VerbatimLineComment_Text),
            CXCommentKind.CXComment_VerbatimBlockLine => ToDescriptionText(comment.VerbatimBlockLineComment_Text),
            _ => null,
        };
    }

    private static IDescriptionItem? ToInlineItem(CXComment comment)
    {
        var items = Enumerable.Range(0, checked((int)comment.InlineCommandComment_NumArgs))
            .Select(index => ToDescriptionText(comment.InlineCommandComment_GetArgText((uint)index)))
            .OfType<IDescriptionItem>()
            .ToList();
        if (items.Count is 0)
        {
            return ToDescriptionText(comment.InlineCommandComment_CommandName);
        }

        return comment.InlineCommandComment_RenderKind switch
        {
            CXCommentInlineCommandRenderKind.CXCommentInlineCommandRenderKind_Bold => new DescriptionBold(items),
            CXCommentInlineCommandRenderKind.CXCommentInlineCommandRenderKind_Monospaced => new DescriptionCode(false, items),
            CXCommentInlineCommandRenderKind.CXCommentInlineCommandRenderKind_Emphasized => new DescriptionItalic(items),
            _ => items.Count is 1 ? items[0] : new DescriptionPara(items),
        };
    }

    private static DescriptionCode? ToVerbatimBlockItem(CXComment comment)
    {
        var items = GetChildren(comment)
            .Select(static child => child.Kind switch
            {
                CXCommentKind.CXComment_VerbatimBlockLine => ToDescriptionText(child.VerbatimBlockLineComment_Text),
                CXCommentKind.CXComment_Text => ToDescriptionText(child.TextComment_Text),
                _ => null,
            })
            .OfType<IDescriptionItem>()
            .ToList();
        return items.Count is 0 ? null : new DescriptionCode(true, items);
    }

    private static DescriptionText? ToDescriptionText(CXString text)
    {
        var value = ToSafeString(text);
        return value.Length is 0 ? null : new DescriptionText(value);
    }

    private static string ToSafeString(CXString text)
    {
        return text.ToString().Trim();
    }
}