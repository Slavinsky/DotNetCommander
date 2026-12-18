using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace DotNetCommander
{
    internal sealed class TextComparisonLimitException : Exception { }

    internal static class TextComparisonLimits
    {
        public const long MaxBytesPerFile = 16L * 1024 * 1024;
        public const int MaxCombinedLines = 200_000;
        public const int MaxLineCharacters = 16_384;

        public static int CountLines(string text, int availableLines, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(text);
            int lines = 1, lineLength = 0;
            if (availableLines < 1) throw new TextComparisonLimitException();
            for (int i = 0; i < text.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                if (text[i] == '\n')
                {
                    if (++lines > availableLines) throw new TextComparisonLimitException();
                    lineLength = 0;
                }
                else if (++lineLength > MaxLineCharacters) throw new TextComparisonLimitException();
            }
            token.ThrowIfCancellationRequested();
            return lines;
        }
    }

    internal readonly record struct TextComparisonRow(int? LeftIndex, int? RightIndex, TextEditKind Kind);

    internal static class TextComparisonPresentation
    {
        // Preserve the original Classic rule: only an adjacent deletion followed by an insertion is paired.
        public static List<TextComparisonRow> CreateRows(IReadOnlyList<TextEdit> edits, string[] left, string[] right)
        {
            var result = new List<TextComparisonRow>(edits.Count);
            for (int i = 0; i < edits.Count; i++)
            {
                TextEdit current = edits[i];
                if (current.Kind == TextEditKind.Delete && i + 1 < edits.Count && edits[i + 1].Kind == TextEditKind.Insert)
                {
                    result.Add(new TextComparisonRow(current.LeftIndex, edits[++i].RightIndex, TextEditKind.Modified));
                    continue;
                }
                TextEditKind kind = current.Kind == TextEditKind.Anchored
                    ? (string.Equals(left[current.LeftIndex.Value], right[current.RightIndex.Value], StringComparison.Ordinal)
                        ? TextEditKind.Equal : TextEditKind.Modified)
                    : current.Kind;
                result.Add(new TextComparisonRow(current.LeftIndex, current.RightIndex, kind));
            }
            return result;
        }
    }

    internal sealed class TextComparisonMetric
    {
        public int Schema { get; set; } = 1;
        public string AppVersion { get; set; }
        public string Algorithm { get; set; }
        public string AlgorithmVersion { get; set; } = "1";
        public long LeftBytes { get; set; }
        public long RightBytes { get; set; }
        public int LeftLines { get; set; }
        public int RightLines { get; set; }
        public long PreparationMs { get; set; }
        public long ComparisonMs { get; set; }
        public long DisplayMs { get; set; }
        public int Modified { get; set; }
        public int LeftOnly { get; set; }
        public int RightOnly { get; set; }
        public string Outcome { get; set; }
        public string Reason { get; set; }
    }

    internal static class TextComparisonStatistics
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private static readonly object Sync = new object();
        public static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DotNetCommander", "text-comparison-statistics.jsonl");

        public static void Append(TextComparisonMetric metric) => Append(metric, PathName);

        internal static void Append(TextComparisonMetric metric, string path)
        {
            // Whitelisted numeric and enum-like fields only; never serialize paths or exception messages.
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string line = JsonSerializer.Serialize(metric) + Environment.NewLine;
                if (File.Exists(path) && new FileInfo(path).Length + System.Text.Encoding.UTF8.GetByteCount(line) > MaxBytes)
                    File.WriteAllText(path, string.Empty);
                File.AppendAllText(path, line);
            }
        }

        public static void Clear() => Clear(PathName);

        internal static void Clear(string path)
        {
            lock (Sync)
                if (File.Exists(path)) File.Delete(path);
        }
    }
}
