using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class TextDiffAlgorithmTests
    {
        [Fact]
        public void Myers_AlignsAfterInsertion()
        {
            var result = new MyersTextDiffAlgorithm().Compare(
                new[] { "a", "b", "c" }, new[] { "a", "new", "b", "c" }, default);
            Assert.Equal(new[] { TextEditKind.Equal, TextEditKind.Insert, TextEditKind.Equal, TextEditKind.Equal },
                result.Select(edit => edit.Kind));
            Assert.Equal(1, result[2].LeftIndex);
            Assert.Equal(2, result[2].RightIndex);
        }

        [Fact]
        public void Myers_ProducesCompleteScriptForDifferentAndEmptyInputs()
        {
            var algorithm = new MyersTextDiffAlgorithm();
            Assert.Empty(algorithm.Compare(Array.Empty<string>(), Array.Empty<string>(), default));
            var result = algorithm.Compare(new[] { "left" }, new[] { "right" }, default);
            Assert.Contains(result, edit => edit.Kind == TextEditKind.Delete && edit.LeftIndex == 0);
            Assert.Contains(result, edit => edit.Kind == TextEditKind.Insert && edit.RightIndex == 0);
        }

        [Fact]
        public void Myers_RespectsCancellation()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                new MyersTextDiffAlgorithm().Compare(new[] { "x" }, new[] { "y" }, cancellation.Token));
        }

        [Fact]
        public void Anchors_ForcePairingWithoutDeclaringDifferentTextEqual()
        {
            var result = TextDiffCoordinator.Compare(new MyersTextDiffAlgorithm(),
                new[] { "a", "left", "z" }, new[] { "a", "right", "z" },
                new[] { new TextDiffAnchor(1, 1) }, default);
            Assert.Equal(TextEditKind.Anchored, result[1].Kind);
            Assert.Equal(1, result[1].LeftIndex);
            Assert.Equal(1, result[1].RightIndex);
        }

        [Fact]
        public void Anchors_RejectCrossingPairs()
        {
            Assert.Throws<ArgumentException>(() => TextDiffCoordinator.Compare(
                new MyersTextDiffAlgorithm(), new[] { "a", "b" }, new[] { "a", "b" },
                new[] { new TextDiffAnchor(0, 1), new TextDiffAnchor(1, 0) }, default));
        }

        [Fact]
        public void Classic_ReportsPositionalFallbackForLargeInputs()
        {
            var algorithm = new ClassicTextDiffAlgorithm();
            var left = Enumerable.Repeat("a", 1500).ToArray();
            var right = Enumerable.Repeat("a", 1500).ToArray();
            var result = algorithm.Compare(left, right, default);
            Assert.True(algorithm.UsedPositionalFallback);
            Assert.Equal(1500, result.Count);
        }

        [Fact]
        public void Classic_RemembersFallbackAcrossAnchoredSegments()
        {
            var algorithm = new ClassicTextDiffAlgorithm();
            var left = Enumerable.Repeat("a", 1502).ToArray();
            var right = Enumerable.Repeat("a", 1502).ToArray();
            TextDiffCoordinator.Compare(algorithm, left, right, new[] { new TextDiffAnchor(1500, 1500) }, default);
            Assert.True(algorithm.UsedPositionalFallback);
        }

        [Fact]
        public void Presentation_AnchoredDifferentLinesRemainModified()
        {
            var left = new[] { "same", "left", "end" };
            var right = new[] { "same", "right", "end" };
            var edits = TextDiffCoordinator.Compare(new MyersTextDiffAlgorithm(), left, right,
                new[] { new TextDiffAnchor(1, 1) }, default);
            var rows = TextComparisonPresentation.CreateRows(edits, left, right);
            Assert.Equal(TextEditKind.Modified, rows[1].Kind);
            Assert.Equal(1, rows[1].LeftIndex);
            Assert.Equal(1, rows[1].RightIndex);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Algorithms_PreserveEachInputExactlyOnce(bool myers)
        {
            string[] left = { "", "repeat", "left", "repeat", "end" };
            string[] right = { "", "repeat", "new", "right", "repeat", "end" };
            ITextDiffAlgorithm algorithm = myers ? new MyersTextDiffAlgorithm() : new ClassicTextDiffAlgorithm();
            var edits = TextDiffCoordinator.Compare(algorithm, left, right,
                new[] { new TextDiffAnchor(4, 5) }, default);
            Assert.Equal(Enumerable.Range(0, left.Length), edits.Where(e => e.LeftIndex.HasValue).Select(e => e.LeftIndex.Value));
            Assert.Equal(Enumerable.Range(0, right.Length), edits.Where(e => e.RightIndex.HasValue).Select(e => e.RightIndex.Value));
        }

        [Fact]
        public void Statistics_WriteOnlyMetricFieldsAndClear()
        {
            string path = Path.Combine(Path.GetTempPath(), "dnc-comparison-test-" + Guid.NewGuid().ToString("N"), "metrics.jsonl");
            try
            {
                TextComparisonStatistics.Append(new TextComparisonMetric
                {
                    AppVersion = "1.0", Algorithm = "myers", Outcome = "success", Reason = "none", LeftBytes = 4
                }, path);
                string content = File.ReadAllText(path);
                Assert.Contains("\"Algorithm\":\"myers\"", content);
                Assert.DoesNotContain("FileName", content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Path", content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Contents", content, StringComparison.OrdinalIgnoreCase);
                TextComparisonStatistics.Clear(path);
                Assert.False(File.Exists(path));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                string directory = Path.GetDirectoryName(path);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
        }

        [Fact]
        public void InputLimits_RejectTooLongLinesAndTooManyLinesBeforeSplitting()
        {
            Assert.Equal(1, TextComparisonLimits.CountLines(new string('x', 16_384), 2, default));
            Assert.Throws<TextComparisonLimitException>(() => TextComparisonLimits.CountLines(new string('x', 16_385), 2, default));
            Assert.Equal(2, TextComparisonLimits.CountLines("one\n", 2, default));
            Assert.Throws<TextComparisonLimitException>(() => TextComparisonLimits.CountLines("one\n", 1, default));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => TextComparisonLimits.CountLines(string.Empty, 1, cancellation.Token));
        }
    }
}
