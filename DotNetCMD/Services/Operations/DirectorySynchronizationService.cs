using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DotNetCommander
{
    internal enum DirectorySyncDirection { None, LeftToRight, RightToLeft }
    internal sealed record DirectorySyncItem(DirectoryComparisonRow Row, DirectorySyncDirection Direction);
    internal sealed record DirectorySyncResult(int Completed, int Failed, bool Cancelled, IReadOnlyList<string> Messages);

    /// <summary>Executes explicitly selected copies through the shared operation queue.</summary>
    internal static class DirectorySynchronizationService
    {
        public static async Task<DirectorySyncResult> ExecuteAsync(string leftRoot, string rightRoot,
            IReadOnlyList<DirectorySyncItem> items, IProgress<string> progress, CancellationToken cancellationToken)
        {
            leftRoot = NormalizeRoot(leftRoot);
            rightRoot = NormalizeRoot(rightRoot);
            if (Overlaps(leftRoot, rightRoot)) throw new IOException(Language.getString("dcRootsOverlap"));
            int completed = 0, failed = 0;
            var messages = new List<string>();
            try
            {
                foreach (var item in items.Where(i => i.Direction != DirectorySyncDirection.None)
                    .OrderBy(i => i.Row.RelativePath.Count(c => c == Path.DirectorySeparatorChar)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = item.Direction == DirectorySyncDirection.LeftToRight ? item.Row.Left : item.Row.Right;
                    var target = item.Direction == DirectorySyncDirection.LeftToRight ? item.Row.Right : item.Row.Left;
                    string sourceRoot = item.Direction == DirectorySyncDirection.LeftToRight ? leftRoot : rightRoot;
                    string targetRoot = item.Direction == DirectorySyncDirection.LeftToRight ? rightRoot : leftRoot;
                    string relative = item.Row.RelativePath;
                    progress?.Report(relative);
                    try
                    {
                        if (source == null || item.Row.State == DirectoryComparisonState.Unknown || item.Row.State == DirectoryComparisonState.Conflict)
                            throw new IOException(Language.getString("dcCannotSync"));
                        string sourcePath = SafeCombine(sourceRoot, relative);
                        string destinationPath = SafeCombine(targetRoot, relative);
                        if (!string.Equals(source.FullPath, sourcePath, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(Language.getString("dcWrongSource"));
                        void Validate()
                        {
                            VerifyAncestors(sourcePath);
                            VerifyAncestors(destinationPath);
                            if (!DirectoryComparisonService.Matches(source)) throw new IOException(Language.getString("dcSourceChanged"));
                            if (target != null)
                            {
                                if (!string.Equals(target.FullPath, destinationPath, StringComparison.OrdinalIgnoreCase) || !DirectoryComparisonService.Matches(target))
                                    throw new IOException(Language.getString("dcTargetChanged"));
                            }
                            else if (PathExists(destinationPath)) throw new IOException(Language.getString("dcTargetAppeared"));
                        }
                        if (source.IsDirectory)
                        {
                            if (target != null) throw new IOException(Language.getString("dcFolderExists"));
                            await FileOperationQueue.Shared.EnqueueAsync(() =>
                            {
                                Validate();
                                string parent = Path.GetDirectoryName(destinationPath);
                                if (!Directory.Exists(parent)) throw new IOException(Language.getString("dcParentMissing"));
                                Directory.CreateDirectory(destinationPath);
                                return true;
                            }, cancellationToken);
                        }
                        else
                        {
                            if (target?.IsDirectory == true) throw new IOException(Language.getString("dcTargetFolder"));
                            var result = await FileOperationService.ExecuteGuardedCopyAsync(sourcePath, destinationPath,
                                target != null, Validate, null, cancellationToken);
                            if (result.RunResult == FileOperationRunResult.Cancelled) throw new OperationCanceledException(cancellationToken);
                            if (result.RunResult != FileOperationRunResult.Completed)
                                throw new IOException(result.Failures.FirstOrDefault()?.Exception.Message ?? Language.getString("dcCopyFailed"));
                        }
                        completed++;
                        messages.Add(relative + ": " + Language.getString("dcCopied"));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                    {
                        failed++;
                        messages.Add(relative + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new(completed, failed, true, messages);
            }
            return new(completed, failed, false, messages);
        }

        private static string NormalizeRoot(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        private static string Prefix(string root) => Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        private static bool Overlaps(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(Prefix(b), StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(Prefix(a), StringComparison.OrdinalIgnoreCase);

        private static string SafeCombine(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new IOException(Language.getString("dcBadRelative"));
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(Prefix(root), StringComparison.OrdinalIgnoreCase))
                throw new IOException(Language.getString("dcOutsideRoot"));
            return path;
        }

        private static bool PathExists(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static void VerifyAncestors(string path)
        {
            for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)); parent != null; parent = parent.Parent)
            {
                if (!parent.Exists) throw new IOException(Language.getString("dcParentUnavailable") + parent.FullName);
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(Language.getString("dcParentLink") + parent.FullName);
            }
        }
    }
}
