using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CodecksBacklog.Core;

namespace CodecksBacklog.Editor.Adapters
{
    public sealed class BacklogMarkdownFile
    {
        private const string Indent = "  ";
        private static readonly Regex SectionHeaderRegex = new Regex(@"^##\s+(Backlog|In Progress|Standby|Done)\s*$", RegexOptions.Compiled);
        private static readonly Regex TopLevelPhaseRegex = new Regex(@"^- \[[ xX]\]\s+.*<!--\s*backlog-key:(?<key>actionplan:phase-[^>\s]+)[^>]*-->.*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex TopLevelTaskRegex = new Regex(@"^- \[[ xX]\]\s+", RegexOptions.Compiled);
        private static readonly Regex IndentedBulletRegex = new Regex(@"^ {2}-\s+(?<rest>.+)$", RegexOptions.Compiled);
        private static readonly Regex IndentedCheckboxRegex = new Regex(@"^ {2}-\s*\[(?<state>[ xX])\]\s*(?<rest>.+)$", RegexOptions.Compiled);
        private static readonly Regex BacklogKeyRegex = new Regex(@"<!--\s*backlog-key:(?<key>[^>]+?)\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BacklogStatusRegex = new Regex(@"<!--\s*backlog-status:(?<status>[^>]+?)\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex TotalGlobalLineRegex = new Regex(@"^\s*Total global:\s*\*\*\d+.*\*\*\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SubTotalLineRegex = new Regex(@"^\s*Sous-total:\s*\*\*\d+.*\*\*\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AnySectionHeaderRegex = new Regex(@"^##\s+(?<name>.+?)\s*$", RegexOptions.Compiled);
        private static readonly Regex AnyCheckboxRegex = new Regex(@"^\s*-\s\[( |x|X)\]\s", RegexOptions.Compiled);

        public void Write(string path, IReadOnlyList<BacklogItemRecord> items)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Backlog path is empty.");

            var fileName = Path.GetFileName(path.Trim());
            if (string.Equals(fileName, "ActionPlan.md", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Refusing to overwrite ActionPlan.md. Configure a Backlog.md path before using Write Backlog.");
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            var markdown = BuildMarkdown(items);
            markdown = RepairUtf8Mojibake(markdown);
            File.WriteAllText(path, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public int NormalizeInPlace(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("Backlog path is empty.");
            if (!File.Exists(path))
                throw new FileNotFoundException("Backlog file not found.", path);

            var original = File.ReadAllText(path, new UTF8Encoding(false));
            original = RepairUtf8Mojibake(original);
            var normalized = NormalizeText(original);
            if (!string.Equals(original, normalized, StringComparison.Ordinal))
                File.WriteAllText(path, normalized, new UTF8Encoding(false));

            var count = 0;
            var lines = normalized.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("- [ ] ") || lines[i].Contains("- [x] "))
                    count++;
            }

            return count;
        }

        public string NormalizeText(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown))
                return "# Backlog\n";

            var normalized = RepairUtf8Mojibake(markdown);
            normalized = normalized.Replace("\r\n", "\n").Replace('\r', '\n');
            normalized = ReorderCoreSections(normalized);
            normalized = NormalizePhaseBodies(normalized);
            normalized = RefreshTaskTotals(normalized);

            ValidateCheckboxIndentation(normalized);
            return normalized.TrimEnd() + "\n";
        }

        public static string BuildMarkdown(IReadOnlyList<BacklogItemRecord> items)
        {
            var builder = new StringBuilder();
            builder.AppendLine("# Backlog");
            builder.AppendLine();
            builder.AppendLine("This file is the lightweight task list used by the editor backlog tools:");
            builder.AppendLine();
            builder.AppendLine("- GitHub Backlog System");
            builder.AppendLine("- Codecks Backlog System");
            builder.AppendLine();
            builder.AppendLine("Rules:");
            builder.AppendLine();
            builder.AppendLine("- One task per checkbox line: `- [ ] ...` or `- [x] ...`");
            builder.AppendLine("- Sub-tasks: indent a checkbox line by 2 spaces per level.");
            builder.AppendLine("- Optional: add a multi-line description under the task by indenting lines with 2 spaces.");
            builder.AppendLine("- Optional: stable id marker (managed by the tools): `<!-- backlog-key:... -->`");
            builder.AppendLine("- Optional: explicit status marker (managed by the tools): `<!-- backlog-status:InProgress -->`");
            builder.AppendLine("- Sections (`##`) can be used to suggest an initial status for unchecked items:");
            builder.AppendLine("  - `Backlog`, `Todo`, `Not Started`");
            builder.AppendLine("  - `In Progress`");
            builder.AppendLine("  - `Standby`, `Blocked`, `On Hold`");
            builder.AppendLine("  - `Done` (ideally with `[x]`)");
            builder.AppendLine();

            var tree = BuildTree(items);

            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            WriteSection(builder, "In Progress", tree, written, BacklogStatus.InProgress);
            WriteSection(builder, "Done", tree, written, BacklogStatus.Done);
            WriteSection(builder, "Standby", tree, written, BacklogStatus.Standby);
            WriteSection(builder, "Backlog", tree, written, BacklogStatus.NotStarted);

            var markdown = builder.ToString().TrimEnd();
            markdown = RepairUtf8Mojibake(markdown);
            return markdown + "\n";
        }

        private sealed class BacklogTree
        {
            public readonly Dictionary<BacklogStatus, List<BacklogItemRecord>> rootsByStatus =
                new Dictionary<BacklogStatus, List<BacklogItemRecord>>();
            public readonly Dictionary<string, List<BacklogItemRecord>> childrenByParent =
                new Dictionary<string, List<BacklogItemRecord>>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, BacklogItemRecord> byKey =
                new Dictionary<string, BacklogItemRecord>(StringComparer.OrdinalIgnoreCase);
        }

        private static BacklogTree BuildTree(IReadOnlyList<BacklogItemRecord> items)
        {
            var tree = new BacklogTree();
            if (items == null)
                return tree;

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                    continue;

                tree.byKey[item.externalKey] = item;
            }

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || string.IsNullOrWhiteSpace(item.externalKey))
                    continue;

                var parentKey = item.parentExternalKey ?? string.Empty;
                parentKey = parentKey.Trim();
                var hasKnownParent = !string.IsNullOrWhiteSpace(parentKey) && tree.byKey.ContainsKey(parentKey);

                if (hasKnownParent)
                {
                    if (!tree.childrenByParent.TryGetValue(parentKey, out var children))
                    {
                        children = new List<BacklogItemRecord>();
                        tree.childrenByParent[parentKey] = children;
                    }

                    children.Add(item);
                    continue;
                }

                var status = NormalizeStatus(item.localStatus);
                if (!tree.rootsByStatus.TryGetValue(status, out var roots))
                {
                    roots = new List<BacklogItemRecord>();
                    tree.rootsByStatus[status] = roots;
                }

                roots.Add(item);
            }

            return tree;
        }

        private static BacklogStatus NormalizeStatus(BacklogStatus status)
        {
            switch (status)
            {
                case BacklogStatus.InProgress:
                case BacklogStatus.Standby:
                case BacklogStatus.Done:
                    return status;
                case BacklogStatus.NotStarted:
                case BacklogStatus.Unknown:
                default:
                    return BacklogStatus.NotStarted;
            }
        }

        private static void WriteSection(StringBuilder builder, string title, BacklogTree tree, HashSet<string> written, BacklogStatus status)
        {
            builder.AppendLine("## " + title);
            builder.AppendLine();

            if (tree.rootsByStatus.TryGetValue(status, out var list))
            {
                list.Sort(CompareForMarkdown);
                for (var i = 0; i < list.Count; i++)
                {
                    WriteItemTree(builder, tree, list[i], 0, written);
                }
            }

            builder.AppendLine();
        }

        private static int CompareForMarkdown(BacklogItemRecord left, BacklogItemRecord right)
        {
            if (ReferenceEquals(left, right))
                return 0;
            if (left == null)
                return 1;
            if (right == null)
                return -1;

            var leftHas = left.sortIndex > 0;
            var rightHas = right.sortIndex > 0;
            if (leftHas && rightHas)
            {
                var index = left.sortIndex.CompareTo(right.sortIndex);
                if (index != 0)
                    return index;
            }
            else if (leftHas)
            {
                return -1;
            }
            else if (rightHas)
            {
                return 1;
            }

            var result = string.Compare(left.title, right.title, StringComparison.OrdinalIgnoreCase);
            if (result != 0)
                return result;

            return string.Compare(left.externalKey, right.externalKey, StringComparison.OrdinalIgnoreCase);
        }

        private static void WriteItemTree(
            StringBuilder builder,
            BacklogTree tree,
            BacklogItemRecord item,
            int depth,
            HashSet<string> written)
        {
            if (item == null)
                return;

            var key = item.externalKey ?? string.Empty;
            if (string.IsNullOrWhiteSpace(key))
                return;
            if (written != null && written.Contains(key))
                return;

            if (written != null)
                written.Add(key);

            var title = SanitizeInlineText(item.title);
            if (string.IsNullOrWhiteSpace(title))
                title = item.externalKey ?? "Task";

            var checkbox = item.localStatus == BacklogStatus.Done ? "x" : " ";
            var indentPrefix = BuildIndent(depth);
            builder.Append(indentPrefix).Append("- [").Append(checkbox).Append("] ").Append(title);

            if (!string.IsNullOrWhiteSpace(item.externalKey))
                builder.Append(" <!-- backlog-key:").Append(item.externalKey.Trim()).Append(" -->");

            var markerStatus = NormalizeStatus(item.localStatus);
            builder.Append(" <!-- backlog-status:").Append(markerStatus).Append(" -->");

            builder.AppendLine();

            WriteBody(builder, item.body, indentPrefix + Indent);

            if (tree != null && tree.childrenByParent.TryGetValue(key, out var children) && children != null)
            {
                children.Sort(CompareForMarkdown);
                for (var i = 0; i < children.Count; i++)
                {
                    WriteItemTree(builder, tree, children[i], depth + 1, written);
                }
            }
        }

        private static void WriteBody(StringBuilder builder, string body, string indentPrefix)
        {
            if (builder == null || string.IsNullOrWhiteSpace(body))
                return;

            var normalized = body.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            var lines = normalized.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i] ?? string.Empty;
                builder.Append(indentPrefix).AppendLine(line.TrimEnd());
            }
        }

        private static string BuildIndent(int depth)
        {
            if (depth <= 0)
                return string.Empty;

            var builder = new StringBuilder(depth * 2);
            for (var i = 0; i < depth; i++)
                builder.Append(Indent);

            return builder.ToString();
        }

        private static string SanitizeInlineText(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            return value
                .Replace("\r\n", " ")
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
        }

        private static string ReorderCoreSections(string markdown)
        {
            var lines = markdown.Split('\n');
            var sections = new List<(string name, int start)>();
            for (var i = 0; i < lines.Length; i++)
            {
                var match = SectionHeaderRegex.Match(lines[i]);
                if (!match.Success)
                    continue;

                sections.Add((match.Groups[1].Value, i));
            }

            if (sections.Count == 0)
                return markdown;

            sections.Sort((a, b) => a.start.CompareTo(b.start));
            var firstSectionLine = sections[0].start;
            var prefix = JoinLines(lines, 0, firstSectionLine).TrimEnd();

            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < sections.Count; i++)
            {
                var start = sections[i].start;
                var end = i + 1 < sections.Count ? sections[i + 1].start : lines.Length;
                var block = JoinLines(lines, start, end).TrimEnd();
                byName[sections[i].name] = block;
            }

            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                builder.AppendLine(prefix);
                builder.AppendLine();
            }

            AppendSectionIfPresent(builder, byName, "In Progress");
            AppendSectionIfPresent(builder, byName, "Done");
            AppendSectionIfPresent(builder, byName, "Standby");
            AppendSectionIfPresent(builder, byName, "Backlog");

            return builder.ToString().TrimEnd() + "\n";
        }

        private static void AppendSectionIfPresent(StringBuilder builder, Dictionary<string, string> byName, string name)
        {
            if (!byName.TryGetValue(name, out var block) || string.IsNullOrWhiteSpace(block))
                return;

            builder.AppendLine(block);
            builder.AppendLine();
        }

        private static string NormalizePhaseBodies(string markdown)
        {
            var lines = new List<string>(markdown.Split('\n'));
            var result = new List<string>(lines.Count);
            var sequenceByParentAndSlug = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var inPhase = false;
            var parentKey = string.Empty;
            var contextStatus = "notstarted";

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var phaseMatch = TopLevelPhaseRegex.Match(line);

                if (phaseMatch.Success)
                {
                    inPhase = true;
                    parentKey = phaseMatch.Groups["key"].Value.Trim();
                    contextStatus = "notstarted";
                    result.Add(line);
                    continue;
                }

                if (inPhase && TopLevelTaskRegex.IsMatch(line))
                {
                    inPhase = false;
                    parentKey = string.Empty;
                    contextStatus = "notstarted";
                }

                if (!inPhase)
                {
                    result.Add(line);
                    continue;
                }

                var trimmed = line.Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    result.Add(line);
                    continue;
                }

                if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                    continue;
                if (string.Equals(trimmed, "---", StringComparison.Ordinal))
                    continue;

                if (TryParseContextStatus(trimmed, out var parsedContext))
                {
                    contextStatus = parsedContext;
                    continue;
                }

                var checkboxMatch = IndentedCheckboxRegex.Match(line);
                if (checkboxMatch.Success)
                {
                    var rebuilt = RebuildIndentedCheckboxLine(
                        checkboxMatch.Groups["state"].Value,
                        checkboxMatch.Groups["rest"].Value,
                        parentKey,
                        contextStatus,
                        sequenceByParentAndSlug);

                    if (!string.IsNullOrWhiteSpace(rebuilt))
                        result.Add(rebuilt);
                    continue;
                }

                var bulletMatch = IndentedBulletRegex.Match(line);
                if (bulletMatch.Success)
                {
                    var rebuilt = ConvertIndentedBulletToCheckbox(
                        bulletMatch.Groups["rest"].Value,
                        parentKey,
                        contextStatus,
                        sequenceByParentAndSlug);

                    if (!string.IsNullOrWhiteSpace(rebuilt))
                        result.Add(rebuilt);
                    continue;
                }

                result.Add(line);
            }

            return string.Join("\n", result).TrimEnd() + "\n";
        }

        private static string RebuildIndentedCheckboxLine(
            string stateToken,
            string rest,
            string parentKey,
            string contextStatus,
            Dictionary<string, int> sequenceByParentAndSlug)
        {
            var existingKey = ExtractBacklogKey(rest);
            var explicitStatus = ExtractBacklogStatus(rest);
            var text = StripMarkers(rest).Trim();

            var status = string.Equals(stateToken, "x", StringComparison.OrdinalIgnoreCase) ? "done" : "notstarted";
            if (!string.Equals(status, "done", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(explicitStatus))
                    status = explicitStatus;
                else if (TryExtractStatusPrefix(text, out var fromPrefix, out var withoutPrefix))
                {
                    status = fromPrefix;
                    text = withoutPrefix;
                }
                else
                {
                    status = contextStatus;
                }
            }

            if (string.IsNullOrWhiteSpace(existingKey))
                existingKey = BuildChildKey(parentKey, text, sequenceByParentAndSlug);

            var isDone = string.Equals(status, "done", StringComparison.OrdinalIgnoreCase);
            var builder = new StringBuilder();
            builder.Append("  - [").Append(isDone ? "x" : " ").Append("] ").Append(text);
            if (!string.IsNullOrWhiteSpace(existingKey))
                builder.Append(" <!-- backlog-key:").Append(existingKey).Append(" -->");

            if (!isDone)
            {
                var marker = StatusToMarker(status);
                if (!string.IsNullOrWhiteSpace(marker))
                    builder.Append(" <!-- backlog-status:").Append(marker).Append(" -->");
            }

            return builder.ToString();
        }

        private static string ConvertIndentedBulletToCheckbox(
            string rest,
            string parentKey,
            string contextStatus,
            Dictionary<string, int> sequenceByParentAndSlug)
        {
            var text = StripMarkers(rest).Trim();
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            if (text.EndsWith(":", StringComparison.Ordinal))
                return "  " + text;

            var status = contextStatus;
            if (TryExtractStatusPrefix(text, out var fromPrefix, out var withoutPrefix))
            {
                status = fromPrefix;
                text = withoutPrefix;
            }

            var key = BuildChildKey(parentKey, text, sequenceByParentAndSlug);
            var isDone = string.Equals(status, "done", StringComparison.OrdinalIgnoreCase);

            var builder = new StringBuilder();
            builder.Append("  - [").Append(isDone ? "x" : " ").Append("] ").Append(text);
            builder.Append(" <!-- backlog-key:").Append(key).Append(" -->");

            if (!isDone)
            {
                var marker = StatusToMarker(status);
                if (!string.IsNullOrWhiteSpace(marker))
                    builder.Append(" <!-- backlog-status:").Append(marker).Append(" -->");
            }

            return builder.ToString();
        }

        private static bool TryParseContextStatus(string trimmed, out string status)
        {
            status = "notstarted";
            var value = trimmed.Trim();
            if (value.EndsWith(":", StringComparison.Ordinal))
                value = value.Substring(0, value.Length - 1).Trim();

            return TryExtractStatusPrefix(value, out status, out _);
        }

        private static bool TryExtractStatusPrefix(string text, out string status, out string withoutPrefix)
        {
            status = "notstarted";
            withoutPrefix = text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            var value = text.Trim();
            if (value.StartsWith("Done ", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "Done", StringComparison.OrdinalIgnoreCase))
            {
                status = "done";
                withoutPrefix = StripPrefix(value, "Done");
                return true;
            }

            if (value.StartsWith("In progress ", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "In progress", StringComparison.OrdinalIgnoreCase))
            {
                status = "inprogress";
                withoutPrefix = StripPrefix(value, "In progress");
                return true;
            }

            if (value.StartsWith("Standby ", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "Standby", StringComparison.OrdinalIgnoreCase))
            {
                status = "standby";
                withoutPrefix = StripPrefix(value, "Standby");
                return true;
            }

            if (value.StartsWith("Not started ", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "Not started", StringComparison.OrdinalIgnoreCase))
            {
                status = "notstarted";
                withoutPrefix = StripPrefix(value, "Not started");
                return true;
            }

            if (value.StartsWith("Remaining", StringComparison.OrdinalIgnoreCase))
            {
                status = "notstarted";
                withoutPrefix = "Remaining";
                return true;
            }

            return false;
        }

        private static string StripPrefix(string value, string prefix)
        {
            if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(prefix))
                return value ?? string.Empty;

            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return value;

            var sliced = value.Substring(prefix.Length).TrimStart();
            return string.IsNullOrWhiteSpace(sliced) ? prefix : sliced;
        }

        private static string ExtractBacklogKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var match = BacklogKeyRegex.Match(text);
            return match.Success ? match.Groups["key"].Value.Trim() : string.Empty;
        }

        private static string ExtractBacklogStatus(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var match = BacklogStatusRegex.Match(text);
            if (!match.Success)
                return string.Empty;

            var raw = match.Groups["status"].Value.Trim();
            if (string.Equals(raw, "InProgress", StringComparison.OrdinalIgnoreCase))
                return "inprogress";
            if (string.Equals(raw, "Standby", StringComparison.OrdinalIgnoreCase))
                return "standby";
            if (string.Equals(raw, "Done", StringComparison.OrdinalIgnoreCase))
                return "done";
            if (string.Equals(raw, "NotStarted", StringComparison.OrdinalIgnoreCase))
                return "notstarted";

            return string.Empty;
        }

        private static string StripMarkers(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var value = BacklogKeyRegex.Replace(text, string.Empty);
            value = BacklogStatusRegex.Replace(value, string.Empty);
            return value.Trim();
        }

        private static string BuildChildKey(
            string parentKey,
            string text,
            Dictionary<string, int> sequenceByParentAndSlug)
        {
            var slug = Slugify(text);
            var baseKey = string.IsNullOrWhiteSpace(parentKey)
                ? "actionplan:sub"
                : parentKey.Trim() + ":sub";
            var seed = baseKey + ":" + slug;

            if (!sequenceByParentAndSlug.TryGetValue(seed, out var seq))
                seq = 0;
            seq++;
            sequenceByParentAndSlug[seed] = seq;

            return seed + ":" + seq;
        }

        private static string StatusToMarker(string status)
        {
            if (string.Equals(status, "inprogress", StringComparison.OrdinalIgnoreCase))
                return "InProgress";
            if (string.Equals(status, "standby", StringComparison.OrdinalIgnoreCase))
                return "Standby";
            if (string.Equals(status, "done", StringComparison.OrdinalIgnoreCase))
                return "Done";
            return string.Empty;
        }

        private static string Slugify(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return "task";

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

            var value = sb.ToString().Trim('-');
            return string.IsNullOrWhiteSpace(value) ? "task" : value;
        }

        private static void ValidateCheckboxIndentation(string markdown)
        {
            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var marker = line.IndexOf("- [", StringComparison.Ordinal);
                if (marker < 0)
                    continue;

                var indent = 0;
                while (indent < line.Length && line[indent] == ' ')
                    indent++;

                if (indent == marker && (indent % 2 != 0))
                {
                    throw new InvalidOperationException(string.Format(
                        "Invalid checkbox indentation at line {0}: use multiples of 2 spaces.",
                        i + 1));
                }
            }
        }

        private static string JoinLines(string[] lines, int start, int endExclusive)
        {
            if (lines == null || lines.Length == 0 || start >= endExclusive)
                return string.Empty;

            var safeStart = Math.Max(0, start);
            var safeEnd = Math.Min(lines.Length, endExclusive);
            var builder = new StringBuilder();
            for (var i = safeStart; i < safeEnd; i++)
            {
                builder.AppendLine(lines[i]);
            }

            return builder.ToString();
        }

        private static string RefreshTaskTotals(string markdown)
        {
            var rawLines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var lines = new List<string>(rawLines.Length);
            for (var i = 0; i < rawLines.Length; i++)
            {
                var line = rawLines[i] ?? string.Empty;
                if (TotalGlobalLineRegex.IsMatch(line))
                    continue;
                if (SubTotalLineRegex.IsMatch(line))
                    continue;
                lines.Add(line);
            }

            var sections = new List<(string name, int start, int count)>();
            for (var i = 0; i < lines.Count; i++)
            {
                var match = AnySectionHeaderRegex.Match(lines[i]);
                if (!match.Success)
                    continue;
                sections.Add((match.Groups["name"].Value.Trim(), i, 0));
            }

            if (sections.Count == 0)
                return string.Join("\n", lines).TrimEnd() + "\n";

            for (var s = 0; s < sections.Count; s++)
            {
                var start = sections[s].start + 1;
                var end = s + 1 < sections.Count ? sections[s + 1].start - 1 : lines.Count - 1;
                var count = 0;
                for (var i = start; i <= end; i++)
                {
                    if (i < 0 || i >= lines.Count)
                        continue;
                    if (AnyCheckboxRegex.IsMatch(lines[i]))
                        count++;
                }

                sections[s] = (sections[s].name, sections[s].start, count);
            }

            var total = 0;
            for (var s = 0; s < sections.Count; s++)
                total += sections[s].count;

            var byStart = new Dictionary<int, int>();
            for (var s = 0; s < sections.Count; s++)
                byStart[sections[s].start] = sections[s].count;

            var result = new List<string>(lines.Count + sections.Count * 3 + 3);
            var firstSectionStart = sections[0].start;
            var globalInserted = false;

            for (var i = 0; i < lines.Count; i++)
            {
                if (!globalInserted && i == firstSectionStart)
                {
                    if (result.Count > 0 && !string.IsNullOrWhiteSpace(result[result.Count - 1]))
                        result.Add(string.Empty);
                    result.Add(string.Format("Total global: **{0} taches**", total));
                    result.Add(string.Empty);
                    globalInserted = true;
                }

                var current = lines[i];
                result.Add(current);

                if (!byStart.TryGetValue(i, out var sectionCount))
                    continue;

                result.Add(string.Empty);
                result.Add(string.Format("Sous-total: **{0} taches**", sectionCount));
                result.Add(string.Empty);

                if (i + 1 < lines.Count && string.IsNullOrWhiteSpace(lines[i + 1]))
                    i++;
            }

            return string.Join("\n", result).TrimEnd() + "\n";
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



