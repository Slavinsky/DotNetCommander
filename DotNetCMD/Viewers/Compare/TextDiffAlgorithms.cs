using System;
using System.Collections.Generic;
using System.Threading;

namespace DotNetCommander
{
    internal enum TextEditKind { Equal, Delete, Insert, Modified, Anchored }

    internal readonly record struct TextEdit(TextEditKind Kind, int? LeftIndex, int? RightIndex);

    internal interface ITextDiffAlgorithm
    {
        string Id { get; }
        IReadOnlyList<TextEdit> Compare(string[] left, string[] right, CancellationToken cancellationToken);
    }

    internal interface ITextDiffFallbackInfo
    {
        bool UsedFallback { get; }
        string FallbackResourceKey { get; }
        string FallbackReason { get; }
    }

    internal sealed record TextDiffAlgorithmDescriptor(string Id, string DisplayName, string Version, Func<ITextDiffAlgorithm> Create)
    {
        public override string ToString() => DisplayName;
    }

    internal static class TextDiffAlgorithmRegistry
    {
        private static readonly TextDiffAlgorithmDescriptor[] Algorithms =
        {
            new TextDiffAlgorithmDescriptor("classic", "Classic", "1", () => new ClassicTextDiffAlgorithm()),
            new TextDiffAlgorithmDescriptor("myers", "Myers", "1", () => new MyersTextDiffAlgorithm())
        };
        public static IReadOnlyList<TextDiffAlgorithmDescriptor> All => Array.AsReadOnly(Algorithms);
        public static TextDiffAlgorithmDescriptor Default => Algorithms[0];
        public static TextDiffAlgorithmDescriptor Find(string id) =>
            Array.Find(Algorithms, item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    internal readonly record struct TextDiffAnchor(int LeftIndex, int RightIndex);
    internal sealed class TextDiffLimitException : Exception { }

    internal sealed class ClassicTextDiffAlgorithm : ITextDiffAlgorithm, ITextDiffFallbackInfo
    {
        private const long MaxCells = 2_000_000;
        public string Id => "classic";
        public bool UsedPositionalFallback { get; private set; }
        public bool UsedFallback => UsedPositionalFallback;
        public string FallbackResourceKey => "compareFallback";
        public string FallbackReason => "positional_fallback";

        public IReadOnlyList<TextEdit> Compare(string[] left, string[] right, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            cancellationToken.ThrowIfCancellationRequested();
            bool fallback = (long)left.Length * right.Length > MaxCells;
            UsedPositionalFallback |= fallback;
            var result = new List<TextEdit>();
            if (fallback)
            {
                for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (i >= left.Length) result.Add(new TextEdit(TextEditKind.Insert, null, i));
                    else if (i >= right.Length) result.Add(new TextEdit(TextEditKind.Delete, i, null));
                    else result.Add(new TextEdit(string.Equals(left[i], right[i], StringComparison.Ordinal)
                        ? TextEditKind.Equal : TextEditKind.Modified, i, i));
                }
                return result;
            }

            var matrix = new int[left.Length + 1, right.Length + 1];
            for (int i = left.Length - 1; i >= 0; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int j = right.Length - 1; j >= 0; j--)
                    matrix[i, j] = string.Equals(left[i], right[j], StringComparison.Ordinal)
                        ? matrix[i + 1, j + 1] + 1 : Math.Max(matrix[i + 1, j], matrix[i, j + 1]);
            }
            int x = 0, y = 0;
            while (x < left.Length && y < right.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(left[x], right[y], StringComparison.Ordinal))
                    result.Add(new TextEdit(TextEditKind.Equal, x++, y++));
                else if (matrix[x + 1, y] >= matrix[x, y + 1])
                    result.Add(new TextEdit(TextEditKind.Delete, x++, null));
                else
                    result.Add(new TextEdit(TextEditKind.Insert, null, y++));
            }
            while (x < left.Length) result.Add(new TextEdit(TextEditKind.Delete, x++, null));
            while (y < right.Length) result.Add(new TextEdit(TextEditKind.Insert, null, y++));
            return result;
        }
    }

    internal static class TextDiffCoordinator
    {
        public static IReadOnlyList<TextEdit> Compare(
            ITextDiffAlgorithm algorithm, string[] left, string[] right,
            IReadOnlyList<TextDiffAnchor> anchors, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(algorithm);
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            ArgumentNullException.ThrowIfNull(anchors);
            int lastLeft = -1, lastRight = -1;
            foreach (TextDiffAnchor anchor in anchors)
            {
                if (anchor.LeftIndex <= lastLeft || anchor.RightIndex <= lastRight ||
                    anchor.LeftIndex >= left.Length || anchor.RightIndex >= right.Length)
                    throw new ArgumentException("Anchors must be in range and ordered on both sides.", nameof(anchors));
                lastLeft = anchor.LeftIndex;
                lastRight = anchor.RightIndex;
            }

            var result = new List<TextEdit>();
            int leftStart = 0, rightStart = 0;
            for (int i = 0; i <= anchors.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int leftEnd = i == anchors.Count ? left.Length : anchors[i].LeftIndex;
                int rightEnd = i == anchors.Count ? right.Length : anchors[i].RightIndex;
                var leftPart = new string[leftEnd - leftStart];
                var rightPart = new string[rightEnd - rightStart];
                Array.Copy(left, leftStart, leftPart, 0, leftPart.Length);
                Array.Copy(right, rightStart, rightPart, 0, rightPart.Length);
                foreach (TextEdit edit in algorithm.Compare(leftPart, rightPart, cancellationToken))
                    result.Add(new TextEdit(edit.Kind,
                        edit.LeftIndex.HasValue ? edit.LeftIndex.Value + leftStart : null,
                        edit.RightIndex.HasValue ? edit.RightIndex.Value + rightStart : null));
                if (i < anchors.Count)
                {
                    // Paired anchors retain both original indices, even if their text differs.
                    result.Add(new TextEdit(TextEditKind.Anchored, leftEnd, rightEnd));
                    leftStart = leftEnd + 1;
                    rightStart = rightEnd + 1;
                }
            }
            return result;
        }
    }

    // Myers shortest edit script. The trace budget bounds the worst-case memory cost.
    internal sealed class MyersTextDiffAlgorithm : ITextDiffAlgorithm
    {
        private const long MaxTraceCells = 4_000_000;
        public string Id => "myers";

        public IReadOnlyList<TextEdit> Compare(string[] left, string[] right, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(left);
            ArgumentNullException.ThrowIfNull(right);
            int n = left.Length, m = right.Length;
            int max = checked(n + m);
            if (max > 1_000_000)
                throw new TextDiffLimitException();
            int offset = max + 1;
            int[] v = new int[checked(2 * max + 3)];
            var trace = new List<int[]>();
            long cells = 0;
            for (int d = 0; d <= max; d++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                cells += 2L * d + 1;
                if (cells > MaxTraceCells)
                    throw new TextDiffLimitException();
                var snapshot = new int[2 * d + 1];
                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])
                        ? v[offset + k + 1] : v[offset + k - 1] + 1;
                    int y = x - k;
                    while (x < n && y < m && string.Equals(left[x], right[y], StringComparison.Ordinal))
                    {
                        x++; y++;
                        if ((x & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                    }
                    v[offset + k] = x;
                    snapshot[k + d] = x;
                    if (x >= n && y >= m)
                    {
                        trace.Add(snapshot);
                        return Backtrack(trace, n, m);
                    }
                }
                trace.Add(snapshot);
            }
            throw new InvalidOperationException("Text comparison failed to find an edit path.");
        }

        private static IReadOnlyList<TextEdit> Backtrack(List<int[]> trace, int x, int y)
        {
            var edits = new List<TextEdit>();
            for (int d = trace.Count - 1; d > 0; d--)
            {
                int k = x - y;
                int[] previous = trace[d - 1];
                int previousD = d - 1;
                int previousK = k == -d || (k != d && previous[k - 1 + previousD] < previous[k + 1 + previousD])
                    ? k + 1 : k - 1;
                int previousX = previous[previousK + previousD];
                int previousY = previousX - previousK;
                while (x > previousX && y > previousY)
                    edits.Add(new TextEdit(TextEditKind.Equal, --x, --y));
                if (x == previousX)
                    edits.Add(new TextEdit(TextEditKind.Insert, null, --y));
                else
                    edits.Add(new TextEdit(TextEditKind.Delete, --x, null));
            }
            while (x > 0 && y > 0)
                edits.Add(new TextEdit(TextEditKind.Equal, --x, --y));
            edits.Reverse();
            return edits;
        }
    }
}
