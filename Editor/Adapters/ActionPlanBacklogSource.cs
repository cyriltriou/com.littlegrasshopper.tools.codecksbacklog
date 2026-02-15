using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CodecksBacklog.Core;

namespace CodecksBacklog.Editor.Adapters
{
    public sealed class ActionPlanBacklogSource
    {
        private readonly ActionPlanMarkdownParser parser = new ActionPlanMarkdownParser();

        public IReadOnlyList<BacklogItemSeed> Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new FileNotFoundException("ActionPlan path is empty.");

            if (!File.Exists(path))
                throw new FileNotFoundException("ActionPlan file not found.", path);

            var markdown = File.ReadAllText(path, new UTF8Encoding(false));
            markdown = RepairUtf8Mojibake(markdown);
            return parser.Parse(markdown);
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



