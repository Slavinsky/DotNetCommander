using System;
using System.Text;

namespace DotNetCommander
{
    internal static class ChatTitle
    {
        internal static string FromText(string text, string fallback)
        {
            var result = new StringBuilder();
            int count = 0;
            foreach (string word in (text ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (result.Length + (result.Length == 0 ? 0 : 1) + word.Length > 32) break;
                if (result.Length > 0) result.Append(' ');
                result.Append(word);
                if (++count == 5) break;
            }
            return result.Length == 0 ? fallback : result.ToString();
        }
    }
}
