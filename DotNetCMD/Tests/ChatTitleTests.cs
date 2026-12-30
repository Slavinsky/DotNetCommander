using Xunit;

namespace DotNetCommander.Tests
{
    public sealed class ChatTitleTests
    {
        [Theory]
        [InlineData("one two three four five six", "one two three four five")]
        [InlineData("  перше\nдруге   третє ", "перше друге третє")]
        [InlineData("12345678901234567890123456789012 next", "12345678901234567890123456789012")]
        [InlineData("123456789012345678901234567890123 next", "New chat")]
        [InlineData("", "New chat")]
        public void InitialTitleUsesWholeWordsWithinLimit(string message, string expected)
        {
            Assert.Equal(expected, ChatTitle.FromText(message, "New chat"));
        }
    }
}

