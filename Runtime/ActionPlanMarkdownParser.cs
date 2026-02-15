using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CodecksBacklog.Core
{
    public sealed class ActionPlanMarkdownParser
    {
        private static readonly Regex CheckboxRegex = new Regex(@"^(?<indent>\s*)-\s*\[(?<state>[xX ])\]\s*(?<text>.+)$", RegexOptions.Compiled);
        private static readonly Regex PhaseHeaderRegex = new Regex(@"^\s*##\s+Phase\s+(?<phase>[0-9]+(?:\.[0-9]+)?)\s*-\s*(?<title>.+?)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HeaderRegex = new Regex(@"^\s*#{2,3}\s+(?<title>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex BacklogKeyRegex = new Regex(@"<!--\s*backlog-key:(?<key>[^>]+?)\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BacklogStatusRegex = new Regex(@"<!--\s*backlog-status:(?<status>[^>]+?)\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex VisualStatusPrefixRegex = new Regex(@"^\[(?<status>✅|🟡|⬜|⏸️|⏸)\]\s*", RegexOptions.Compiled);

        private struct ParentFrame
        {
            public int indentWidth;
            public string externalKey;
        }

        public IReadOnlyList<BacklogItemSeed> Parse(string markdownText)
        {
            if (string.IsNullOrWhiteSpace(markdownText))
                return Array.Empty<BacklogItemSeed>();

            markdownText = RepairUtf8Mojibake(markdownText);
            var lines = markdownText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var hasCheckboxes = lines.Any(IsCheckboxLine);
            return hasCheckboxes
                ? ParseCheckboxItems(lines)
                : ParsePhaseItems(lines);
        }

        private static bool IsCheckboxLine(string line)
        {
            return CheckboxRegex.IsMatch(line);
        }

        private static IReadOnlyList<BacklogItemSeed> ParseCheckboxItems(IReadOnlyList<string> lines)
        {
            var currentSection = "action-plan";
            var currentSectionStatus = BacklogStatus.Unknown;
            var items = new List<BacklogItemSeed>();
            var indexBySlug = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var parents = new Stack<ParentFrame>();
            var nextSortIndex = 0;

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var headerMatch = HeaderRegex.Match(line);
                if (headerMatch.Success)
                {
                    var headerTitle = headerMatch.Groups["title"].Value;
                    currentSection = Slugify(headerTitle);
                    currentSectionStatus = BacklogStatusMapper.FromText(headerTitle);
                    parents.Clear();
                    continue;
                }

                var checkMatch = CheckboxRegex.Match(line);
                if (!checkMatch.Success)
                    continue;

                var indentWidth = CountIndentWidth(checkMatch.Groups["indent"].Value);
                while (parents.Count > 0 && indentWidth <= parents.Peek().indentWidth)
                    parents.Pop();

                var rawText = checkMatch.Groups["text"].Value.Trim();
                var extractedKey = RepairUtf8Mojibake(ExtractBacklogKey(rawText));
                var extractedStatus = ExtractBacklogStatus(rawText);
                var titleText = RepairUtf8Mojibake(NormalizeVisualStatusMarkers(StripBacklogKeyMarker(rawText)));
                var isDone = checkMatch.Groups["state"].Value != " ";
                var status = isDone
                    ? BacklogStatus.Done
                    : (extractedStatus != BacklogStatus.Unknown
                        ? extractedStatus
                        : (currentSectionStatus != BacklogStatus.Unknown && currentSectionStatus != BacklogStatus.Done
                            ? currentSectionStatus
                            : BacklogStatus.NotStarted));
                var body = RepairUtf8Mojibake(ExtractIndentedBody(lines, ref i));
                var externalKey = extractedKey;
                if (string.IsNullOrWhiteSpace(externalKey))
                {
                    var titleSlug = Slugify(titleText);
                    var scopedSlug = string.Format("{0}-{1}", currentSection, titleSlug);

                    if (!indexBySlug.TryGetValue(scopedSlug, out var sequence))
                        sequence = 0;

                    sequence++;
                    indexBySlug[scopedSlug] = sequence;
                    externalKey = string.Format("actionplan:{0}:{1}", scopedSlug, sequence);
                }

                var parentExternalKey = parents.Count > 0 ? (parents.Peek().externalKey ?? string.Empty) : string.Empty;
                nextSortIndex++;
                items.Add(new BacklogItemSeed
                {
                    externalKey = externalKey,
                    parentExternalKey = parentExternalKey,
                    title = titleText,
                    body = body,
                    source = "Backlog",
                    sourceStatusText = status.ToString(),
                    initialStatus = status,
                    sortIndex = nextSortIndex
                });

                parents.Push(new ParentFrame
                {
                    indentWidth = indentWidth,
                    externalKey = externalKey
                });
            }

            return items;
        }

        private static IReadOnlyList<BacklogItemSeed> ParsePhaseItems(IReadOnlyList<string> lines)
        {
            var items = new List<BacklogItemSeed>();

            for (var i = 0; i < lines.Count; i++)
            {
                var headerMatch = PhaseHeaderRegex.Match(lines[i]);
                if (!headerMatch.Success)
                    continue;

                var phaseId = headerMatch.Groups["phase"].Value.Trim();
                var title = RepairUtf8Mojibake(headerMatch.Groups["title"].Value.Trim());
                var sectionLines = new List<string>();
                var statusText = string.Empty;

                for (var j = i + 1; j < lines.Count; j++)
                {
                    if (PhaseHeaderRegex.IsMatch(lines[j]))
                        break;

                    var line = NormalizeVisualStatusMarkers(lines[j].Trim());
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    if (string.IsNullOrEmpty(statusText))
                    {
                        var mapped = BacklogStatusMapper.FromText(line);
                        if (mapped != BacklogStatus.Unknown)
                            statusText = line;
                    }

                    sectionLines.Add(line);
                }

                var mappedStatus = BacklogStatusMapper.FromText(statusText);
                if (mappedStatus == BacklogStatus.Unknown)
                    mappedStatus = BacklogStatus.NotStarted;

                var body = BuildPhaseBody(phaseId, sectionLines);
                var key = string.Format("actionplan:phase-{0}-{1}", phaseId, Slugify(title));

                items.Add(new BacklogItemSeed
                {
                    externalKey = key,
                    // Phase numbering already exists in the externalKey; keep the title human-friendly.
                    title = title,
                    body = body,
                    source = "ActionPlan",
                    sourceStatusText = statusText,
                    initialStatus = mappedStatus
                });
            }

            return items;
        }

        private static string BuildPhaseBody(string phaseId, IReadOnlyList<string> sectionLines)
        {
            var builder = new StringBuilder();
            builder.AppendLine(string.Format("Imported from ActionPlan phase {0}.", phaseId));
            builder.AppendLine();

            var maxLines = Math.Min(sectionLines.Count, 24);
            for (var i = 0; i < maxLines; i++)
            {
                builder.AppendLine(sectionLines[i]);
            }

            if (sectionLines.Count > maxLines)
            {
                builder.AppendLine();
                builder.AppendLine("(Truncated by importer.)");
            }

            return builder.ToString().TrimEnd();
        }

        private static string ExtractBacklogKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var match = BacklogKeyRegex.Match(text);
            return match.Success ? match.Groups["key"].Value.Trim() : string.Empty;
        }

        private static BacklogStatus ExtractBacklogStatus(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return BacklogStatus.Unknown;

            var match = BacklogStatusRegex.Match(text);
            if (!match.Success)
                return BacklogStatus.Unknown;

            var statusText = match.Groups["status"].Value.Trim();
            if (TryParseStatus(statusText, out var status) && status != BacklogStatus.Unknown)
                return status;

            return BacklogStatusMapper.FromText(statusText);
        }

        private static bool TryParseStatus(string statusText, out BacklogStatus status)
        {
            status = BacklogStatus.Unknown;
            if (string.IsNullOrWhiteSpace(statusText))
                return false;

            if (Enum.TryParse(statusText, true, out status))
                return true;

            var compact = statusText
                .Replace(" ", string.Empty)
                .Replace("-", string.Empty)
                .Replace("_", string.Empty);

            if (Enum.TryParse(compact, true, out status))
                return true;

            status = BacklogStatus.Unknown;
            return false;
        }

        private static string StripBacklogKeyMarker(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var stripped = BacklogKeyRegex.Replace(text, string.Empty);
            stripped = BacklogStatusRegex.Replace(stripped, string.Empty);
            return stripped.Trim();
        }

        private static string ExtractIndentedBody(IReadOnlyList<string> lines, ref int index)
        {
            if (lines == null || index < 0 || index >= lines.Count)
                return string.Empty;

            var bodyLines = new List<string>();
            var seenNonEmpty = false;

            for (var j = index + 1; j < lines.Count; j++)
            {
                var line = lines[j];
                if (CheckboxRegex.IsMatch(line))
                    break;

                var isIndented = line.StartsWith("  ", StringComparison.Ordinal) || line.StartsWith("\t", StringComparison.Ordinal);
                if (!isIndented && HeaderRegex.IsMatch(line))
                    break;

                if (string.IsNullOrWhiteSpace(line))
                {
                    if (seenNonEmpty)
                        bodyLines.Add(string.Empty);
                    index = j;
                    continue;
                }

                if (!isIndented)
                    break;

                bodyLines.Add(NormalizeVisualStatusMarkers(RemoveSingleIndentUnit(line)));
                seenNonEmpty = true;
                index = j;
            }

            return string.Join("\n", bodyLines).TrimEnd();
        }

        private static string RemoveSingleIndentUnit(string line)
        {
            if (string.IsNullOrEmpty(line))
                return string.Empty;

            if (line.StartsWith("\t", StringComparison.Ordinal))
                return line.Substring(1).TrimEnd();

            if (line.StartsWith("  ", StringComparison.Ordinal))
                return line.Substring(2).TrimEnd();

            return line.TrimEnd();
        }

        private static int CountIndentWidth(string indent)
        {
            if (string.IsNullOrEmpty(indent))
                return 0;

            var width = 0;
            for (var i = 0; i < indent.Length; i++)
            {
                switch (indent[i])
                {
                    case '\t':
                        width += 2;
                        break;
                    case ' ':
                        width++;
                        break;
                }
            }

            return width;
        }

        private static string Slugify(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return "item";

            var sb = new StringBuilder(input.Length);
            var previousDash = false;

            for (var i = 0; i < input.Length; i++)
            {
                var c = char.ToLowerInvariant(input[i]);
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                    previousDash = false;
                    continue;
                }

                if (previousDash)
                    continue;

                sb.Append('-');
                previousDash = true;
            }

            var slug = sb.ToString().Trim('-');
            return string.IsNullOrWhiteSpace(slug) ? "item" : slug;
        }

        private static string NormalizeVisualStatusMarkers(string line)
        {
            if (string.IsNullOrEmpty(line))
                return string.Empty;

            var normalized = VisualStatusPrefixRegex.Replace(line, match =>
            {
                var status = match.Groups["status"].Value;
                switch (status)
                {
                    case "✅":
                        return "Done ";
                    case "🟡":
                        return "In progress ";
                    case "⬜":
                        return "Not started ";
                    case "⏸️":
                    case "⏸":
                        return "Standby ";
                    default:
                        return string.Empty;
                }
            });

            normalized = normalized
                .Replace("[✅]", "Done")
                .Replace("[🟡]", "In progress")
                .Replace("[⬜]", "Not started")
                .Replace("[⏸️]", "Standby")
                .Replace("[⏸]", "Standby");

            normalized = CollapseDuplicateStatusPrefix(normalized, "Done");
            normalized = CollapseDuplicateStatusPrefix(normalized, "In progress");
            normalized = CollapseDuplicateStatusPrefix(normalized, "Not started");
            normalized = CollapseDuplicateStatusPrefix(normalized, "Standby");
            return normalized.TrimEnd();
        }

        private static string CollapseDuplicateStatusPrefix(string line, string status)
        {
            if (string.IsNullOrEmpty(line) || string.IsNullOrEmpty(status))
                return line ?? string.Empty;

            var duplicatePrefix = string.Concat(status, " ", status);
            if (line.StartsWith(duplicatePrefix, StringComparison.OrdinalIgnoreCase))
                return string.Concat(status, line.Substring(duplicatePrefix.Length));

            return line;
        }

        private static string RepairUtf8Mojibake(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;

            var looksLikeMojibake =
                text.IndexOf('\u00C3') >= 0 ||
                text.IndexOf('\u00C2') >= 0 ||
                text.IndexOf("\u00F0\u0178", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u20AC", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u0153", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("\u00E2\u00AC", StringComparison.Ordinal) >= 0 ||
                text.IndexOf('\uFFFD') >= 0;

            if (!looksLikeMojibake)
                return text;

            try
            {
                var bytes = Encoding.GetEncoding(28591).GetBytes(text);
                var repaired = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrEmpty(repaired) ? text : repaired;
            }
            catch
            {
                return text;
            }
        }
    }
}



