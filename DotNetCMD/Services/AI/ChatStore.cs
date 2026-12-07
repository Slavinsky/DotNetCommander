using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace DotNetCommander
{
    /// <summary>
    /// Version-one Markdown chat storage. The first line carries base64-encoded JSON metadata;
    /// message bodies remain ordinary Markdown. Metadata records UTF-16 body lengths, so code
    /// fences, headings and comment delimiters inside a message round-trip without escaping.
    /// </summary>
    internal sealed class ChatStore
    {
        private const string Header = "<!-- DotNetCommander.Chat:1 ";
        private const string HeaderEnd = " -->\n";
        private const int MaximumFileBytes = 32 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public ChatStore(string rootPath = null)
        {
            RootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotNetCommander", "Chats")));
        }

        public string RootPath { get; }

        public IReadOnlyList<ChatStoreEntry> List(string relativeFolder = "")
        {
            string folder = Resolve(relativeFolder);
            if (!Directory.Exists(folder)) return Array.Empty<ChatStoreEntry>();
            var entries = new List<ChatStoreEntry>();
            foreach (string path in Directory.EnumerateDirectories(folder))
            {
                if (IsReparse(path)) continue;
                entries.Add(new ChatStoreEntry { RelativePath = Relative(path), Name = Path.GetFileName(path),
                    IsFolder = true, UpdatedUtc = Directory.GetLastWriteTimeUtc(path) });
            }
            foreach (string path in Directory.EnumerateFiles(folder, "*.md"))
            {
                if (IsReparse(path)) continue;
                try
                {
                    ChatConversation conversation = Load(Relative(path));
                    entries.Add(new ChatStoreEntry { RelativePath = Relative(path), Name = conversation.Title,
                        Model = conversation.Messages.LastOrDefault(item => item.Role == "assistant")?.Model ?? string.Empty,
                        UpdatedUtc = conversation.Messages.Count == 0 ? File.GetLastWriteTimeUtc(path) : conversation.Messages[conversation.Messages.Count - 1].Timestamp });
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is JsonException || ex is FormatException || ex is ArgumentException)
                {
                    // A damaged/imported document must not hide the remaining conversations.
                    LogService.LogException("ChatStore.List", ex);
                    entries.Add(new ChatStoreEntry { RelativePath = Relative(path), Name = Path.GetFileNameWithoutExtension(path),
                        UpdatedUtc = File.GetLastWriteTimeUtc(path) });
                }
            }
            return entries.OrderByDescending(item => item.IsFolder).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public string CreateFolder(string folder, string name)
        {
            ValidateName(name);
            using var gate = LockStore();
            string parent = Resolve(folder);
            if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
            string path = Resolve(Path.Combine(folder, name));
            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("A topic with this name already exists.");
            Directory.CreateDirectory(path);
            return Relative(path);
        }

        public string RenameFolder(string relativePath, string name)
        {
            ValidateName(name);
            using var gate = LockStore();
            string source = Resolve(relativePath);
            if (string.Equals(source, RootPath, StringComparison.OrdinalIgnoreCase)) throw new IOException("Cannot rename the chat storage root.");
            string target = Resolve(Path.Combine(Path.GetDirectoryName(relativePath) ?? string.Empty, name));
            Directory.Move(source, target);
            return Relative(target);
        }

        public ChatConversation CreateConversation(string folder, string title)
        {
            ValidateTitle(title);
            var conversation = new ChatConversation { Title = title.Trim() };
            Save(Path.Combine(folder, conversation.Id + ".md"), conversation);
            return conversation;
        }

        public ChatConversation Load(string relativePath)
        {
            string path = ResolveDocument(relativePath);
            if (new FileInfo(path).Length > MaximumFileBytes) throw new InvalidDataException("Chat document exceeds the size limit.");
            string text = File.ReadAllText(path, Utf8);
            if (!text.StartsWith(Header, StringComparison.Ordinal)) throw new InvalidDataException("Unrecognized chat document.");
            int end = text.IndexOf(HeaderEnd, Header.Length, StringComparison.Ordinal);
            if (end < 0) throw new InvalidDataException("Incomplete chat metadata.");
            Metadata metadata = JsonSerializer.Deserialize<Metadata>(Convert.FromBase64String(text.Substring(Header.Length, end - Header.Length)))
                ?? throw new InvalidDataException("Missing chat metadata.");
            if (metadata.Conversation == null || metadata.Lengths == null || metadata.Conversation.Messages == null ||
                metadata.Lengths.Count != metadata.Conversation.Messages.Count)
                throw new InvalidDataException("Invalid chat message metadata.");
            ChatConversation conversation = metadata.Conversation;
            int offset = end + HeaderEnd.Length;
            Consume(text, ref offset, TitleHeading(conversation.Title));
            for (int index = 0; index < conversation.Messages.Count; index++)
            {
                ChatMessage message = conversation.Messages[index];
                if (message == null) throw new InvalidDataException("Invalid chat message.");
                Consume(text, ref offset, MessageHeading(message));
                int length = metadata.Lengths[index];
                if (length < 0 || length > text.Length - offset) throw new InvalidDataException("Truncated chat message.");
                message.Content = text.Substring(offset, length);
                offset += length;
                Consume(text, ref offset, "\n\n");
            }
            if (offset != text.Length) throw new InvalidDataException("Unexpected trailing chat data.");
            ValidateConversation(conversation);
            return conversation;
        }

        /// <summary>Flushes a new snapshot before atomic publication, retaining the prior snapshot as .bak.</summary>
        public void Save(string relativePath, ChatConversation conversation)
        {
            ValidateConversation(conversation);
            using var gate = LockStore();
            string path = ResolveDocument(relativePath);
            if (!Directory.Exists(Path.GetDirectoryName(path))) throw new DirectoryNotFoundException(Path.GetDirectoryName(path));
            bool exists = File.Exists(path);
            RejectReparse(path + ".bak");
            if (exists)
            {
                ChatConversation current = Load(relativePath);
                if (current.Id != conversation.Id || current.Revision != conversation.Revision)
                    throw new IOException("This conversation was changed in another window. Reopen it before saving.");
            }
            else if (conversation.Revision != 0)
            {
                throw new IOException("This conversation was moved or renamed. Reopen it before saving.");
            }
            long previousRevision = conversation.Revision;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                conversation.Revision = checked(previousRevision + 1);
                byte[] bytes = Utf8.GetBytes(Serialize(conversation));
                if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("Chat document exceeds the size limit.");
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                if (exists) File.Replace(temporary, path, path + ".bak", true);
                else File.Move(temporary, path);
            }
            catch
            {
                conversation.Revision = previousRevision;
                throw;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        public void RenameConversation(string relativePath, string title)
        {
            ValidateTitle(title);
            ChatConversation conversation = Load(relativePath);
            conversation.Title = title.Trim();
            Save(relativePath, conversation);
        }

        public string MoveConversation(string relativePath, string targetFolder)
        {
            using var gate = LockStore();
            string source = ResolveDocument(relativePath);
            string folder = Resolve(targetFolder);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            string target = ResolveDocument(Path.Combine(targetFolder, Path.GetFileName(source)));
            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) return Relative(source);
            File.Move(source, target);
            // .bak is recovery data; moving it is best effort and never replaces an existing backup.
            if (File.Exists(source + ".bak") && !File.Exists(target + ".bak"))
            {
                try { File.Move(source + ".bak", target + ".bak"); }
                catch (IOException ex) { LogService.LogException("ChatStore.MoveBackup", ex); }
            }
            return Relative(target);
        }

        public string GetConversationPath(ChatConversation conversation)
        {
            ValidateConversation(conversation);
            Resolve(string.Empty);
            if (!Directory.Exists(RootPath)) throw new FileNotFoundException("Conversation is not saved.");
            var pending = new Stack<string>();
            pending.Push(RootPath);
            while (pending.Count > 0)
            {
                string folder = pending.Pop();
                string candidate = Path.Combine(folder, conversation.Id + ".md");
                if (File.Exists(candidate) && !IsReparse(candidate)) return Relative(candidate);
                foreach (string child in Directory.EnumerateDirectories(folder))
                    if (!IsReparse(child)) pending.Push(child);
            }
            throw new FileNotFoundException("Conversation is not saved.");
        }

        private FileStream LockStore()
        {
            Resolve(string.Empty);
            Directory.CreateDirectory(RootPath);
            string gatePath = Resolve(".store.lock");
            return new FileStream(gatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private string ResolveDocument(string relativePath)
        {
            string path = Resolve(relativePath);
            if (!string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A chat document must use the .md extension.", nameof(relativePath));
            return path;
        }

        private string Resolve(string relativePath)
        {
            relativePath ??= string.Empty;
            if (Path.IsPathRooted(relativePath)) throw new ArgumentException("A storage-relative path is required.", nameof(relativePath));
            string[] segments = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in segments)
                if (segment == "." || segment == ".." || segment.Contains(':')) throw new ArgumentException("Invalid storage path.", nameof(relativePath));
            string path = Path.GetFullPath(Path.Combine(RootPath, relativePath));
            string prefix = RootPath + Path.DirectorySeparatorChar;
            if (!path.Equals(RootPath, StringComparison.OrdinalIgnoreCase) && !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Path escapes the chat storage.", nameof(relativePath));
            string current = RootPath;
            RejectReparse(current);
            foreach (string segment in segments)
            {
                current = Path.Combine(current, segment);
                RejectReparse(current);
            }
            return path;
        }

        private string Relative(string path) => Path.GetRelativePath(RootPath, path);
        private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        private static void RejectReparse(string path)
        {
            try
            {
                if (IsReparse(path)) throw new IOException("Chat storage cannot traverse symbolic links or junctions.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void ValidateName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.TrimEnd('.') != name || name.Length > 120 ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name == "." || name == ".." || name.StartsWith('.'))
                throw new ArgumentException("Invalid topic name.", nameof(name));
            string stem = name.Split('.')[0];
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Reserved topic name.", nameof(name));
        }

        private static void ValidateTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title) || title.Length > 500) throw new ArgumentException("A title of at most 500 characters is required.", nameof(title));
        }

        private static void ValidateConversation(ChatConversation conversation)
        {
            ArgumentNullException.ThrowIfNull(conversation);
            ValidateTitle(conversation.Title);
            if (!Guid.TryParseExact(conversation.Id, "N", out _) || conversation.Revision < 0 || conversation.Messages == null || conversation.Messages.Count > 100000)
                throw new InvalidDataException("Invalid chat identity or messages.");
            foreach (ChatMessage message in conversation.Messages)
                if (message == null || (message.Role != "user" && message.Role != "assistant" && message.Role != "system") ||
                    message.Content == null || message.Sources == null || message.Sources.Any(source => source == null || !float.IsFinite(source.Score)))
                    throw new InvalidDataException("Invalid chat message.");
        }

        private static string Serialize(ChatConversation conversation)
        {
            // Metadata excludes bodies, keeping the visible Markdown authoritative and avoiding duplication.
            var metadata = new Metadata { Conversation = new ChatConversation { Id = conversation.Id, Title = conversation.Title,
                RagRoot = conversation.RagRoot, RagEnabled = conversation.RagEnabled, Revision = conversation.Revision,
                Messages = conversation.Messages.Select(item => new ChatMessage { Role = item.Role, Model = item.Model,
                    Timestamp = item.Timestamp, Sources = item.Sources }).ToList() },
                Lengths = conversation.Messages.Select(item => item.Content.Length).ToList() };
            var output = new StringBuilder(Header).Append(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(metadata)))
                .Append(HeaderEnd).Append(TitleHeading(conversation.Title));
            foreach (ChatMessage message in conversation.Messages)
                output.Append(MessageHeading(message)).Append(message.Content).Append("\n\n");
            return output.ToString();
        }

        private static string TitleHeading(string title) => "# " + SingleLine(title) + "\n\n";
        private static string MessageHeading(ChatMessage message) => "## " + SingleLine(message.Role) +
            (string.IsNullOrEmpty(message.Model) ? string.Empty : " — " + SingleLine(message.Model)) +
            " (" + message.Timestamp.ToString("O", System.Globalization.CultureInfo.InvariantCulture) + ")\n\n";
        private static string SingleLine(string value) => (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        private static void Consume(string text, ref int offset, string expected)
        {
            if (offset > text.Length || !text.AsSpan(offset).StartsWith(expected.AsSpan(), StringComparison.Ordinal))
                throw new InvalidDataException("Chat Markdown structure does not match its metadata.");
            offset += expected.Length;
        }

        private sealed class Metadata
        {
            public ChatConversation Conversation { get; set; }
            public List<int> Lengths { get; set; }
        }
    }
}
