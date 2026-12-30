using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class ChatStoreTests
    {
        [Fact]
        public void Save_RoundTripsArbitraryMarkdownAndMetadata()
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            string topic = store.CreateFolder("", "Тема");
            string nested = store.CreateFolder(topic, "Nested");
            ChatConversation chat = store.CreateConversation(nested, "Дослідження 😀");
            chat.RagRoot = directory.GetPath("documents");
            chat.RagEnabled = false;
            var timestamp = new DateTimeOffset(2026, 12, 6, 13, 14, 15, TimeSpan.FromHours(2));
            string content = "# Header\r\n\n```json\n{\"x\":\"-->\"}\n```\n<!-- DotNetCommander.Chat:1 fake -->\n## assistant\n😀\n";
            chat.Messages.Add(new ChatMessage { Role = "user", Content = "Привіт" });
            chat.Messages.Add(new ChatMessage { Role = "assistant", Model = "model:latest", Content = content, Timestamp = timestamp,
                Sources = new List<ChatSource> { new ChatSource { FilePath = "file.md", ChunkIndex = 2, ChunkStartCharacter = 42, Score = .8f, Text = "evidence" } } });
            string path = store.GetConversationPath(chat);
            store.Save(path, chat);

            string markdown = File.ReadAllText(Path.Combine(store.RootPath, path));
            Assert.Contains(content, markdown);
            Assert.Contains("## assistant — model:latest", markdown);
            ChatConversation loaded = store.Load(path);
            Assert.Equal(chat.Id, loaded.Id);
            Assert.Equal(chat.Title, loaded.Title);
            Assert.Equal(chat.RagRoot, loaded.RagRoot);
            Assert.False(loaded.RagEnabled);
            Assert.Equal(content, loaded.Messages[1].Content);
            Assert.Equal(timestamp, loaded.Messages[1].Timestamp);
            ChatSource source = Assert.Single(loaded.Messages[1].Sources);
            Assert.Equal("evidence", source.Text);
            Assert.Equal(2, source.ChunkIndex);
            Assert.Equal(42, source.ChunkStartCharacter);
            Assert.Equal(.8f, source.Score);
            Assert.Equal("model:latest", Assert.Single(store.List(nested)).Model);
            Assert.Equal(timestamp, Assert.Single(store.List(nested)).UpdatedUtc);
        }

        [Fact]
        public void Save_RejectsStaleSnapshotAndPreservesCurrentHistoryAndBackup()
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            ChatConversation chat = store.CreateConversation("", "Title");
            string path = store.GetConversationPath(chat);
            ChatConversation stale = store.Load(path);
            chat.Messages.Add(new ChatMessage { Content = "newer history" });
            store.Save(path, chat);
            byte[] currentBytes = File.ReadAllBytes(Path.Combine(directory.Root, path));
            stale.Messages.Add(new ChatMessage { Content = "stale history" });

            Assert.Throws<IOException>(() => store.Save(path, stale));
            Assert.Equal(currentBytes, File.ReadAllBytes(Path.Combine(directory.Root, path)));
            Assert.Equal("newer history", Assert.Single(store.Load(path).Messages).Content);
            Assert.True(File.Exists(Path.Combine(directory.Root, path) + ".bak"));
            Assert.Empty(Directory.EnumerateFiles(directory.Root, "*.tmp"));
        }

        [Fact]
        public void Save_InvalidContentDoesNotChangeExistingFile()
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            ChatConversation chat = store.CreateConversation("", "Title");
            string path = store.GetConversationPath(chat);
            byte[] original = File.ReadAllBytes(Path.Combine(directory.Root, path));
            chat.Messages.Add(new ChatMessage { Role = "tool", Content = "invalid" });
            Assert.Throws<InvalidDataException>(() => store.Save(path, chat));
            Assert.Equal(original, File.ReadAllBytes(Path.Combine(directory.Root, path)));
        }

        [Fact]
        public void MoveAndRename_PreserveIdentityAndNestedFolders()
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            ChatConversation chat = store.CreateConversation("", "Before");
            string oldPath = store.GetConversationPath(chat);
            string topic = store.CreateFolder("", "Topic");
            topic = store.CreateFolder(topic, "Nested");
            string moved = store.MoveConversation(oldPath, topic);
            store.RenameConversation(moved, "After");
            Assert.False(File.Exists(Path.Combine(directory.Root, oldPath)));
            Assert.Equal(chat.Id, store.Load(moved).Id);
            Assert.Equal("After", store.Load(moved).Title);
            Assert.Equal(moved, store.GetConversationPath(chat));
            Assert.Throws<IOException>(() => store.Save(oldPath, chat));
            Assert.Equal("Renamed", store.RenameFolder("Topic", "Renamed"));
            Assert.Equal("After", Assert.Single(store.List(Path.Combine("Renamed", "Nested"))).Name);
        }

        [Theory]
        [InlineData("../outside.md")]
        [InlineData("Topic/../../outside.md")]
        [InlineData("C:/outside.md")]
        [InlineData("topic/file.md:stream")]
        public void Load_RejectsEscapingAndAlternateStreamPaths(string path)
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            Assert.Throws<ArgumentException>(() => store.Load(path));
        }

        [Theory]
        [InlineData("../other")]
        [InlineData("CON")]
        [InlineData("LPT1.txt")]
        [InlineData("Topic.")]
        public void CreateFolder_RejectsInvalidNames(string name)
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            Assert.Throws<ArgumentException>(() => store.CreateFolder("", name));
        }

        [Fact]
        public void Load_TruncationAndEditedStructureDoNotSilentlyLoadPartialHistory()
        {
            using var directory = new TemporaryDirectory();
            var store = new ChatStore(directory.Root);
            ChatConversation chat = store.CreateConversation("", "Title");
            chat.Messages.Add(new ChatMessage { Content = "Important content" });
            string relative = store.GetConversationPath(chat);
            store.Save(relative, chat);
            string path = Path.Combine(directory.Root, relative);
            string original = File.ReadAllText(path);
            File.WriteAllText(path, original.Substring(0, original.Length - 5));
            Assert.Throws<InvalidDataException>(() => store.Load(relative));
            Assert.Single(store.List());
            File.WriteAllText(path, original.Replace("## user", "## unknown"));
            Assert.Throws<InvalidDataException>(() => store.Load(relative));
        }
    }
}
