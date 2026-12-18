using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DotNetCommander
{
    internal enum DirectoryComparisonMethod { Metadata, Size, Content }
    internal enum DirectoryComparisonState { OnlyLeft, OnlyRight, MetadataMatch, SizeMatch, ContentMatch, Different, Directory, Conflict, Unknown }

    internal sealed record DirectoryComparisonOptions(string LeftRoot, string RightRoot, bool Recursive, DirectoryComparisonMethod Method, TimeSpan TimeTolerance,
        string IncludeMasks = "*", string ExcludeMasks = "", IReadOnlySet<string> SelectedNames = null);
    internal sealed record DirectoryEntrySnapshot(string FullPath, bool IsDirectory, long Length, DateTime LastWriteUtc, FileAttributes Attributes);
    internal sealed record DirectoryComparisonRow(string RelativePath, DirectoryEntrySnapshot Left, DirectoryEntrySnapshot Right, DirectoryComparisonState State, string Reason);
    internal sealed record DirectoryComparisonResult(IReadOnlyList<DirectoryComparisonRow> Rows, bool Complete);

    /// <summary>Read-only comparison. Incomplete directory enumeration never proves absence.</summary>
    internal static class DirectoryComparisonService
    {
        private sealed class Scan
        {
            public Dictionary<string, DirectoryEntrySnapshot> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Uncertain { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        public static Task<DirectoryComparisonResult> CompareAsync(DirectoryComparisonOptions options, IProgress<string> progress, CancellationToken cancellationToken)
        {
            return Task.Run(() => Compare(options, progress, cancellationToken));
        }

        private static DirectoryComparisonResult Compare(DirectoryComparisonOptions options, IProgress<string> progress, CancellationToken token)
        {
            if (options.TimeTolerance < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options.TimeTolerance));
            string leftRoot = Path.GetFullPath(options.LeftRoot);
            string rightRoot = Path.GetFullPath(options.RightRoot);
            if (SameRoot(leftRoot, rightRoot))
                throw new ArgumentException(Language.getString("dcSameRoots"));
            if (!Directory.Exists(leftRoot) || !Directory.Exists(rightRoot))
                throw new DirectoryNotFoundException(Language.getString("dcRootsMissing"));

            Scan left = new Scan();
            Scan right = new Scan();
            var rows = new List<DirectoryComparisonRow>();
            try
            {
                ScanDirectory(leftRoot, "", options, left, progress, token);
                ScanDirectory(rightRoot, "", options, right, progress, token);
                var paths = left.Entries.Keys.Concat(right.Entries.Keys).Concat(left.Errors.Keys).Concat(right.Errors.Keys)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
                foreach (string path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    left.Entries.TryGetValue(path, out var l);
                    right.Entries.TryGetValue(path, out var r);
                    if (IsUncertain(left, path) || IsUncertain(right, path))
                    {
                        left.Errors.TryGetValue(path, out string le);
                        right.Errors.TryGetValue(path, out string re);
                        rows.Add(new(path, l, r, DirectoryComparisonState.Unknown, le ?? re ?? Language.getString("dcParentUnknown")));
                    }
                    else if (l == null || r == null)
                        rows.Add(new(path, l, r, l == null ? DirectoryComparisonState.OnlyRight : DirectoryComparisonState.OnlyLeft, Language.getString("dcOneSide")));
                    else if (l.IsDirectory != r.IsDirectory)
                        rows.Add(new(path, l, r, DirectoryComparisonState.Conflict, Language.getString("dcTypeConflict")));
                    else if (l.IsDirectory)
                        rows.Add(new(path, l, r, DirectoryComparisonState.Directory, Language.getString("dcBothDirectories")));
                    else
                        rows.Add(CompareFiles(path, l, r, options, token));
                }
                return new(rows, true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return new(rows, false);
            }
        }

        internal static bool SameRoot(string left, string right) => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

        private static void ScanDirectory(string root, string relative, DirectoryComparisonOptions options, Scan scan, IProgress<string> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string directory = Path.Combine(root, relative);
            progress?.Report(directory);
            try
            {
                FileAttributes rootAttributes = File.GetAttributes(directory);
                if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(Language.getString("dcNoLinks"));
                foreach (string path in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    string child = Path.Combine(relative, Path.GetFileName(path));
                    if (relative.Length == 0 && options.SelectedNames != null && !options.SelectedNames.Contains(Path.GetFileName(path)))
                        continue;
                    try
                    {
                        FileAttributes attributes = File.GetAttributes(path);
                        bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                        if (!isDirectory && !Included(Path.GetFileName(path), options.IncludeMasks, options.ExcludeMasks))
                            continue;
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            scan.Uncertain.Add(child);
                            scan.Errors[child] = Language.getString("dcLinkExcluded");
                            continue;
                        }
                        var info = isDirectory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
                        var entry = new DirectoryEntrySnapshot(path, isDirectory, isDirectory ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc, attributes);
                        if (!scan.Entries.TryAdd(child, entry))
                        {
                            scan.Uncertain.Add(child);
                            scan.Errors[child] = Language.getString("dcCaseCollision");
                            continue;
                        }
                        if (isDirectory && options.Recursive)
                            ScanDirectory(root, child, options, scan, progress, token);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        scan.Uncertain.Add(child);
                        scan.Errors[child] = ex.Message;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                scan.Uncertain.Add(relative);
                scan.Errors[relative] = ex.Message;
            }
        }

        private static bool Included(string name, string include, string exclude)
        {
            bool Matches(string patterns) => (patterns ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));
            return (string.IsNullOrWhiteSpace(include) || Matches(include)) && !Matches(exclude);
        }

        private static bool IsUncertain(Scan scan, string path)
        {
            return scan.Uncertain.Any(prefix => prefix.Length == 0 || path.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        private static DirectoryComparisonRow CompareFiles(string path, DirectoryEntrySnapshot left, DirectoryEntrySnapshot right, DirectoryComparisonOptions options, CancellationToken token)
        {
            bool sameSize = left.Length == right.Length;
            bool sameTime = (left.LastWriteUtc - right.LastWriteUtc).Duration() <= options.TimeTolerance;
            if (options.Method == DirectoryComparisonMethod.Metadata)
                return new(path, left, right, sameSize && sameTime ? DirectoryComparisonState.MetadataMatch : DirectoryComparisonState.Different, sameSize && sameTime ? Language.getString("dcMetaMatch") : Language.getString("dcMetaDifferent"));
            if (options.Method == DirectoryComparisonMethod.Size)
                return new(path, left, right, sameSize ? DirectoryComparisonState.SizeMatch : DirectoryComparisonState.Different, sameSize ? Language.getString("dcSizeMatch") : Language.getString("dcSizeDifferent"));
            if (!sameSize)
                return new(path, left, right, DirectoryComparisonState.Different, Language.getString("dcContentSize"));
            try
            {
                bool equal = ContentsEqual(left.FullPath, right.FullPath, token);
                if (!Matches(left) || !Matches(right))
                    return new(path, left, right, DirectoryComparisonState.Unknown, Language.getString("dcChangedDuring"));
                return new(path, left, right, equal ? DirectoryComparisonState.ContentMatch : DirectoryComparisonState.Different,
                    equal ? (sameTime ? Language.getString("dcContentMatch") : Language.getString("dcContentMatchTime")) : Language.getString("dcContentDifferent"));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return new(path, left, right, DirectoryComparisonState.Unknown, ex.Message);
            }
        }

        internal static bool Matches(DirectoryEntrySnapshot expected)
        {
            FileAttributes attributes = File.GetAttributes(expected.FullPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || attributes != expected.Attributes)
                return false;
            FileSystemInfo info = expected.IsDirectory ? new DirectoryInfo(expected.FullPath) : new FileInfo(expected.FullPath);
            return info.Exists && info.LastWriteTimeUtc == expected.LastWriteUtc
                && (expected.IsDirectory || ((FileInfo)info).Length == expected.Length);
        }

        private static bool ContentsEqual(string left, string right, CancellationToken token)
        {
            using var a = new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            using var b = new FileStream(right, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            byte[] ab = new byte[65536], bb = new byte[65536];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int n = a.Read(ab, 0, ab.Length);
                int offset = 0;
                while (offset < n)
                {
                    int read = b.Read(bb, offset, n - offset);
                    if (read == 0) return false;
                    offset += read;
                }
                if (!ab.AsSpan(0, n).SequenceEqual(bb.AsSpan(0, n))) return false;
                if (n == 0) return b.ReadByte() == -1;
            }
        }
    }
}
