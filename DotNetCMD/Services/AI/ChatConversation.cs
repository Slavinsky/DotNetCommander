using System;
using System.Collections.Generic;

namespace DotNetCommander
{
    internal sealed class ChatConversation
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = string.Empty;
        public string RagRoot { get; set; } = string.Empty;
        public bool RagEnabled { get; set; } = true;
        public List<ChatMessage> Messages { get; set; } = new List<ChatMessage>();

        // Optimistic concurrency token. Saving a stale window must not replace newer history.
        public long Revision { get; set; }
    }

    internal sealed class ChatMessage
    {
        public string Role { get; set; } = "user";
        public string Content { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
        public List<ChatSource> Sources { get; set; } = new List<ChatSource>();
    }

    internal sealed class ChatSource
    {
        public string FilePath { get; set; } = string.Empty;
        public int ChunkIndex { get; set; }
        public int ChunkStartCharacter { get; set; }
        public float Score { get; set; }
        public string Text { get; set; } = string.Empty;
    }

    internal sealed class ChatStoreEntry
    {
        public string RelativePath { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool IsFolder { get; set; }
        public string Model { get; set; } = string.Empty;
        public DateTimeOffset UpdatedUtc { get; set; }
    }

    internal enum ChatRagState { Disabled, Ready, NoMatches, Unavailable }

    internal sealed class ChatStreamUpdate
    {
        public string Delta { get; set; } = string.Empty;
        public IReadOnlyList<ChatSource> Sources { get; set; } = Array.Empty<ChatSource>();
        public ChatRagState RagState { get; set; }
        public string Error { get; set; } = string.Empty;
        public bool HistoryTruncated { get; set; }
    }
}
