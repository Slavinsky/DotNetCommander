using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class ChatEngineTests
    {
        [Fact]
        public async Task Stream_SendsMultipleTurnsAndReportsIncrementalMarkdown()
        {
            string body = "";
            using var client = new HttpClient(new FakeHandler(async (request, token) =>
            {
                body = await request.Content!.ReadAsStringAsync(token);
                return Response("{\"model\":\"actual:model\",\"message\":{\"content\":\"**Hello\"},\"done\":false}\n" +
                    "{\"message\":{\"content\":\" world**\"},\"done\":false}\n{\"done\":true}\n");
            }));
            using var engine = new ChatEngine("http://localhost:11434", client);
            var chat = new ChatConversation { Title = "Chat", Messages = new List<ChatMessage> {
                new ChatMessage { Content = "first question" },
                new ChatMessage { Role = "assistant", Content = "first answer", Model = "old:model" },
                new ChatMessage { Content = "second question" } } };
            var updates = new List<ChatStreamUpdate>();

            ChatMessage answer = await engine.StreamAsync(chat, "chosen:model", new InlineProgress(updates.Add), CancellationToken.None);

            Assert.Equal("**Hello world**", answer.Content);
            Assert.Equal("actual:model", answer.Model);
            Assert.Equal(new[] { "**Hello", " world**" }, updates.Where(item => item.Delta.Length > 0).Select(item => item.Delta));
            Assert.Equal(3, chat.Messages.Count);
            using JsonDocument json = JsonDocument.Parse(body);
            Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("chosen:model", json.RootElement.GetProperty("model").GetString());
            JsonElement messages = json.RootElement.GetProperty("messages");
            Assert.Equal(4, messages.GetArrayLength());
            Assert.Equal("first question", messages[1].GetProperty("content").GetString());
            Assert.Equal("first answer", messages[2].GetProperty("content").GetString());
            Assert.Equal("second question", messages[3].GetProperty("content").GetString());
        }

        [Fact]
        public async Task Stream_BoundsRequestHistoryAndPreservesStoredHistory()
        {
            string body = "";
            using var client = new HttpClient(new FakeHandler(async (request, token) =>
            {
                body = await request.Content!.ReadAsStringAsync(token);
                return Response("{\"message\":{\"content\":\"ok\"},\"done\":true}\n");
            }));
            using var engine = new ChatEngine("http://localhost", client);
            var chat = new ChatConversation();
            for (int index = 0; index < 101; index++)
                chat.Messages.Add(new ChatMessage { Role = index % 2 == 0 ? "user" : "assistant", Content = index + new string('x', 4000) });
            var updates = new List<ChatStreamUpdate>();
            await engine.StreamAsync(chat, "model", new InlineProgress(updates.Add), CancellationToken.None);
            using JsonDocument json = JsonDocument.Parse(body);
            JsonElement[] history = json.RootElement.GetProperty("messages").EnumerateArray().Skip(1).ToArray();
            Assert.True(history.Length <= ChatEngine.MaximumHistoryMessages);
            Assert.True(history.Sum(item => item.GetProperty("content").GetString()!.Length) <= ChatEngine.MaximumHistoryCharacters);
            Assert.Equal("user", history[0].GetProperty("role").GetString());
            Assert.StartsWith("100", history.Last().GetProperty("content").GetString());
            Assert.True(updates[0].HistoryTruncated);
            Assert.Equal(101, chat.Messages.Count);
            Assert.Equal(4001, chat.Messages[0].Content.Length);
        }

        [Fact]
        public async Task Stream_CancelDuringGenerationThrowsAndKeepsPartialDeltas()
        {
            using var cancellation = new CancellationTokenSource();
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Response(
                "{\"message\":{\"content\":\"partial\"},\"done\":false}\n{\"done\":true}\n"))));
            using var engine = new ChatEngine("http://localhost", client);
            string partial = "";
            var progress = new InlineProgress(update => { partial += update.Delta; if (update.Delta.Length > 0) cancellation.Cancel(); });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.StreamAsync(Question(), "model", progress, cancellation.Token));
            Assert.Equal("partial", partial);
        }

        [Theory]
        [InlineData("{\"message\":{\"content\":\"partial\"},\"done\":false}\n")]
        [InlineData("{\"done\":true}\n")]
        public async Task Stream_RejectsIncompleteOrEmptyAnswer(string stream)
        {
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Response(stream))));
            using var engine = new ChatEngine("http://localhost", client);
            await Assert.ThrowsAsync<InvalidDataException>(() => engine.StreamAsync(Question(), "model", null, CancellationToken.None));
        }

        [Fact]
        public async Task Stream_ReportsModelFailure()
        {
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Response("{\"error\":\"model missing\"}\n"))));
            using var engine = new ChatEngine("http://localhost", client);
            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StreamAsync(Question(), "model", null, CancellationToken.None));
            Assert.Contains("model missing", exception.Message);
        }

        [Fact]
        public async Task Stream_HttpFailureIncludesServerDiagnostic()
        {
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("model unavailable") })));
            using var engine = new ChatEngine("http://localhost", client);
            HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() => engine.StreamAsync(Question(), "model", null, CancellationToken.None));
            Assert.Contains("model unavailable", exception.Message);
        }

        [Fact]
        public async Task Stream_MissingRagRootFallsBackWithoutChangingPinnedSource()
        {
            using var directory = new TemporaryDirectory();
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Response("{\"message\":{\"content\":\"ordinary answer\"},\"done\":true}\n"))));
            using var engine = new ChatEngine("http://localhost", client);
            ChatConversation chat = Question();
            chat.RagRoot = directory.GetPath("unavailable");
            var updates = new List<ChatStreamUpdate>();
            await engine.StreamAsync(chat, "model", new InlineProgress(updates.Add), CancellationToken.None);
            Assert.Equal(ChatRagState.Unavailable, updates[0].RagState);
            Assert.Equal(directory.GetPath("unavailable"), chat.RagRoot);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Root));
        }

        [Fact]
        public async Task GetModels_FiltersEmbeddingOnlyAndRetainsLegacyModels()
        {
            const string catalog = "{\"models\":[{\"name\":\"embed\",\"capabilities\":[\"embedding\"]},{\"name\":\"chat\",\"capabilities\":[\"completion\"]},{\"name\":\"legacy\"},{\"name\":\"chat\"}]}";
            using var client = new HttpClient(new FakeHandler((_, _) => Task.FromResult(Response(catalog))));
            using var engine = new ChatEngine("http://localhost", client);
            IReadOnlyList<OllamaModelDescriptor> models = await engine.GetModelsAsync(CancellationToken.None);
            Assert.Equal(new[] { "chat", "legacy" }, models.Select(item => item.Name));
        }

        [Fact]
        public void BuildContext_FiltersIrrelevantAndBoundsActualCitedExcerpts()
        {
            var sources = new List<ChatSource>();
            string context = ChatEngine.BuildContext(new[] {
                new VectorSearchResult { FilePath = "irrelevant", Score = .1f, Text = "ignored" },
                new VectorSearchResult { FilePath = "relevant.md", ChunkIndex = 3, Score = .8f, Text = new string('x', 60000) }
            }, sources);
            ChatSource source = Assert.Single(sources);
            Assert.Equal("relevant.md", source.FilePath);
            Assert.True(context.Length <= 32 * 1024);
            Assert.Contains(source.Text, context);
            Assert.True(source.Text.Length < 60000);
            Assert.DoesNotContain("ignored", context);
        }

        private static ChatConversation Question() => new ChatConversation { Messages = new List<ChatMessage> { new ChatMessage { Content = "question" } } };
        private static HttpResponseMessage Response(string content) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/x-ndjson") };
        private sealed class FakeHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler;
            public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) { this.handler = handler; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handler(request, cancellationToken);
        }
        private sealed class InlineProgress : IProgress<ChatStreamUpdate>
        {
            private readonly Action<ChatStreamUpdate> report;
            public InlineProgress(Action<ChatStreamUpdate> report) { this.report = report; }
            public void Report(ChatStreamUpdate value) => report(value);
        }
    }
}
