// Copyright (c) Richasy. All rights reserved.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using Bilibili.App.Dynamic.V2;
using Richasy.BiliKernel.Adapters;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.BiliKernel.Models.Moment;
using Richasy.BiliKernel.Models.User;

namespace Richasy.BiliKernel.Services.Moment.Core;

internal static class MomentAdapter
{
    public static MomentInformation ToMomentInformation(this DynamicItem item)
    {
        var modules = item.Modules;
        var userModule = modules.Where(p => p.ModuleType == DynModuleType.ModuleAuthor).FirstOrDefault()?.ModuleAuthor;
        var descModule = modules.Where(p => p.ModuleType == DynModuleType.ModuleDesc).FirstOrDefault()?.ModuleDesc;
        var mainModule = modules.Where(p => p.ModuleType == DynModuleType.ModuleDynamic).FirstOrDefault()?.ModuleDynamic;
        var dataModule = modules.Where(p => p.ModuleType == DynModuleType.ModuleStat).FirstOrDefault()?.ModuleStat;

        if (mainModule is null)
        {
            return default;
        }

        UserProfile user = default;
        string tip = default;
        EmoteText description = default;
        MomentCommunityInformation communityInfo = default;
        var momentId = item.Extend.DynIdStr;
        var replyType = GetReplyTypeFromDynamicType(item.CardType);
        var replyId = replyType == CommentTargetType.Moment
            ? momentId
            : mainModule.ModuleItemCase == ModuleDynamic.ModuleItemOneofCase.DynPgc
                ? mainModule.DynPgc.Aid.ToString()
                : item.Extend.BusinessId;
        var momentType = GetMomentItemType(mainModule);
        var momentData = GetMomentContent(mainModule);
        if (userModule != null)
        {
            var author = userModule.Author;
            user = UserAdapterBase.CreateUserProfile(author.Mid, author.Name, author.Face, 64d);
            tip = userModule.PtimeLabelText;
        }
        else
        {
            var forwardUserModule = modules.Where(p => p.ModuleType == DynModuleType.ModuleAuthorForward).FirstOrDefault()?.ModuleAuthorForward;
            if (forwardUserModule != null)
            {
                var name = forwardUserModule.Title.FirstOrDefault()?.Text ?? "--";
                user = UserAdapterBase.CreateUserProfile(forwardUserModule.Uid, name, forwardUserModule.FaceUrl, 48d);
                tip = forwardUserModule.PtimeLabelText;
            }
        }

        if (descModule != null)
        {
            description = descModule.ToEmoteText();
        }

        var opus = modules.Select(p => p.ModuleOpusSummary).FirstOrDefault(p => p is not null)
            ?? item.Extend.OpusSummary;
        if (opus?.Summary?.Text?.Nodes.Count > 0)
        {
            var emotes = description?.Emotes is not null
                ? new Dictionary<string, BiliImage>(description.Emotes)
                : new Dictionary<string, BiliImage>();
            var titleText = BuildOpusParagraphText(opus.Title, emotes);
            var summaryText = BuildOpusParagraphText(opus.Summary, emotes);
            var hasTitle = !string.IsNullOrWhiteSpace(titleText);
            var lines = new List<string>();

            if (hasTitle)
            {
                lines.Add(titleText.Trim());
            }

            if (!string.IsNullOrWhiteSpace(summaryText))
            {
                var trimmedSummary = summaryText.Trim();
                if (!lines.Any(existing => string.Equals(existing, trimmedSummary, StringComparison.Ordinal)))
                {
                    lines.Add(trimmedSummary);
                }
            }

            if (!hasTitle && !string.IsNullOrWhiteSpace(description?.Text))
            {
                var descTrimmed = description.Text.Trim();
                var summaryCombined = string.Join("\n", lines);
                // B 站 gRPC 动态常同时下发 ModuleDesc 与无标题的 ModuleOpusSummary：
                // 前者保留原始 URL（如 https://b23.tv/...），后者常把链接折叠为“网页链接”，
                // 因此先做链接与空白归一化再判定是否重复，避免正文被拼接两次.
                if (TryMergeDescAndSummary(descTrimmed, summaryCombined, out var merged))
                {
                    lines.Clear();
                    lines.Add(merged);
                }
                else
                {
                    lines.Insert(0, descTrimmed);
                }
            }

            description = new EmoteText(string.Join("\n", lines), emotes.Count > 0 ? emotes : null);
        }

        if (dataModule != null)
        {
            communityInfo = new MomentCommunityInformation(
                momentId,
                dataModule.Like,
                dataModule.Reply,
                dataModule.LikeInfo?.IsLike ?? false);
        }

        return new MomentInformation(
            momentId,
            user,
            tip,
            communityInfo,
            replyType,
            replyId,
            momentType,
            momentData,
            description);
    }

    /// <summary>
    /// 将动态的描述模块 <see cref="ModuleDesc"/> 转换为表情文本.
    /// </summary>
    /// <param name="description">动态的描述模块.</param>
    /// <returns><see cref="EmoteText"/>.</returns>
    public static EmoteText ToEmoteText(this ModuleDesc description)
    {
        var text = description.Text;
        var descs = description.Desc;
        var emoteDict = new Dictionary<string, BiliImage>();

        // 判断是否有表情存在.
        if (descs.Count > 0 && descs.Any(p => p.Type == DescType.Emoji))
        {
            foreach (var item in (IEnumerable<Description>)descs.Where(p => p.Type == DescType.Emoji && !string.IsNullOrEmpty(p.Uri)))
            {
                var t = item.Text;
                if (!emoteDict.ContainsKey(t))
                {
                    emoteDict.Add(t, item.Uri.ToImage());
                }
            }
        }
        else
        {
            emoteDict = null;
        }

        return new EmoteText(text, emoteDict);
    }

    public static MomentInformation ToMomentInformation(this MdlDynForward forward)
    {
        var item = forward.Item;
        return item.ToMomentInformation();
    }

    private static CommentTargetType GetReplyTypeFromDynamicType(DynamicType type)
    {
        return type switch
        {
            DynamicType.Forward or
            DynamicType.Word or
            DynamicType.Live => CommentTargetType.Moment,
            DynamicType.Draw => CommentTargetType.Album,
            DynamicType.Av or
            DynamicType.Pgc or
            DynamicType.UgcSeason or
            DynamicType.Medialist => CommentTargetType.Video,
            DynamicType.Courses or
            DynamicType.CoursesSeason => CommentTargetType.Course,
            DynamicType.Article => CommentTargetType.Article,
            DynamicType.Music => CommentTargetType.Music,
            _ => CommentTargetType.None,
        };
    }

    private static MomentItemType GetMomentItemType(ModuleDynamic dynamic)
    {
        return dynamic == null
            ? MomentItemType.PlainText
            : dynamic.Type switch
            {
                ModuleDynamicType.MdlDynArchive => dynamic.DynArchive.IsPGC
                    ? MomentItemType.Pgc
                    : MomentItemType.Video,
                ModuleDynamicType.MdlDynPgc => MomentItemType.Pgc,
                ModuleDynamicType.MdlDynForward => MomentItemType.Forward,
                ModuleDynamicType.MdlDynDraw => MomentItemType.Image,
                ModuleDynamicType.MdlDynArticle => MomentItemType.Article,
                _ => MomentItemType.Unsupported,
            };
    }

    private static readonly Regex UrlPattern = new(@"https?://[^\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex LeadingTopicPattern = new(@"^(?:#[^#\r\n]+#\s*)+", RegexOptions.Compiled);
    private const string LinkPlaceholder = "\u0001L\u0001";

    private static string BuildOpusParagraphText(Paragraph? paragraph, Dictionary<string, BiliImage> emotes)
    {
        if (paragraph?.Text is null)
        {
            return string.Empty;
        }

        return string.Concat(paragraph.Text.Nodes.Select(node =>
        {
            string value;
            if (node.Link is not null)
            {
                // 若节点 raw_text 本身是 http(s) 链接，优先保留原始 URL（既方便 EmoteTextBlock 可点击，也与 ModuleDesc 一致）.
                if (!string.IsNullOrEmpty(node.RawText)
                    && (node.RawText.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || node.RawText.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    value = node.RawText;
                }
                else
                {
                    value = node.Link.ShowText?.Words ?? node.RawText ?? node.Link.Link ?? string.Empty;
                }
            }
            else
            {
                value = node.Word?.Words ?? node.Emote?.RawText?.Words ?? node.RawText ?? string.Empty;
            }

            if (node.Emote is { EmoteUrl.Length: > 0 } emote && !string.IsNullOrEmpty(value))
            {
                emotes[value] = emote.EmoteUrl.ToImage();
            }

            return value;
        }));
    }

    private static bool TryMergeDescAndSummary(string descTrimmed, string summaryCombined, out string merged)
    {
        merged = descTrimmed;
        if (string.IsNullOrWhiteSpace(summaryCombined))
        {
            return true;
        }

        var normDesc = NormalizeForDedup(descTrimmed);
        var normSummary = NormalizeForDedup(summaryCombined);
        if (normSummary.Length == 0)
        {
            return true;
        }

        var normDescNoEllipsis = normDesc.TrimEnd('…', '.', ' ');
        var normSummaryNoEllipsis = normSummary.TrimEnd('…', '.', ' ');
        var descTruncated = normDesc.EndsWith('…') || normDesc.EndsWith("...", StringComparison.Ordinal);
        var summaryTruncated = normSummary.EndsWith('…') || normSummary.EndsWith("...", StringComparison.Ordinal);

        if (normDesc == normSummary)
        {
            // 两者归一化后完全等价：优先保留 ModuleDesc（保留原始 URL 与换行）.
            merged = descTrimmed;
            return true;
        }

        if (normSummaryNoEllipsis.Length > 0 && normDesc.Contains(normSummaryNoEllipsis, StringComparison.Ordinal))
        {
            merged = summaryTruncated || normDesc.Length >= normSummary.Length ? descTrimmed : summaryCombined;
            return true;
        }

        if (normDescNoEllipsis.Length > 0 && normSummary.Contains(normDescNoEllipsis, StringComparison.Ordinal))
        {
            merged = descTruncated || normSummary.Length > normDesc.Length ? summaryCombined : descTrimmed;
            return true;
        }

        // 剥离开头话题标签后比较有效正文：应对一边有 #话题# 或链接显示文本差异（如“网页链接” vs 标题）的情况.
        var isDuplicate = HasHighLineOverlap(descTrimmed, summaryCombined)
            || HasHighPrefixOverlap(normDescNoEllipsis, normSummaryNoEllipsis);
        if (!isDuplicate)
        {
            return false;
        }

        if (descTruncated && !summaryTruncated)
        {
            merged = summaryCombined;
        }
        else if (!summaryTruncated && normSummary.Length > normDesc.Length * 1.15)
        {
            merged = summaryCombined;
        }
        else
        {
            merged = descTrimmed;
        }

        return true;
    }

    private static string NormalizeForDedup(string text)
    {
        var unified = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        unified = UrlPattern.Replace(unified, LinkPlaceholder);
        unified = unified.Replace("网页链接", LinkPlaceholder, StringComparison.Ordinal);
        unified = WhitespacePattern.Replace(unified, " ").Trim();
        return unified;
    }

    private static bool HasHighLineOverlap(string desc, string summary)
    {
        var descLines = ExtractComparableLines(desc);
        var summaryLines = ExtractComparableLines(summary);
        if (descLines.Count == 0 || summaryLines.Count == 0)
        {
            return false;
        }

        var summarySet = new HashSet<string>(summaryLines, StringComparer.Ordinal);
        var matched = descLines.Count(summarySet.Contains);
        var minCount = Math.Min(descLines.Count, summaryLines.Count);
        return matched > 0 && (double)matched / minCount >= 0.5;
    }

    private static List<string> ExtractComparableLines(string text)
    {
        var result = new List<string>();
        foreach (var rawLine in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var normalized = NormalizeForDedup(rawLine);
            if (normalized.Length >= 4)
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    private static bool HasHighPrefixOverlap(string normDesc, string normSummary)
    {
        var a = LeadingTopicPattern.Replace(normDesc, string.Empty).Trim();
        var b = LeadingTopicPattern.Replace(normSummary, string.Empty).Trim();
        var minLen = Math.Min(a.Length, b.Length);
        if (minLen < 8)
        {
            return false;
        }

        var common = 0;
        while (common < minLen && a[common] == b[common])
        {
            common++;
        }

        return (double)common / minLen >= 0.6;
    }

    private static object? GetMomentContent(ModuleDynamic dynamic)
    {
        if (dynamic == null)
        {
            return null;
        }

        if (dynamic.Type == ModuleDynamicType.MdlDynPgc)
        {
            return dynamic.DynPgc.ToEpisodeInformation();
        }
        else if (dynamic.Type == ModuleDynamicType.MdlDynArchive)
        {
            return dynamic.DynArchive.IsPGC
                ? dynamic.DynArchive.ToEpisodeInformation()
                : dynamic.DynArchive.ToVideoInformation();
        }
        else if (dynamic.Type == ModuleDynamicType.MdlDynForward)
        {
            return dynamic.DynForward.ToMomentInformation();
        }
        else if (dynamic.Type == ModuleDynamicType.MdlDynDraw)
        {
            return dynamic.DynDraw.Items.Select(p =>
            {
                var image = p.Src.ToImage();
                image.Width = p.Width;
                image.Height = p.Height;
                return image;
            }).ToList();
        }
        else if (dynamic.Type == ModuleDynamicType.MdlDynArticle)
        {
            return dynamic.DynArticle.ToArticleInformation();
        }

        return null;
    }
}
