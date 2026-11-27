using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DxfDiffPlugin
{
    internal static class MTextContent
    {
        private const string InlineParameters = "AaCcFfHhQqTtWwp";

        internal static string Parse(string contents, out string formatting)
        {
            contents = contents ?? string.Empty;
            var text = new StringBuilder(contents.Length);
            var format = new StringBuilder();
            var groups = new Stack<(int Length, int Position)>();
            for (int i = 0; i < contents.Length; i++)
            {
                char current = contents[i];
                if (current == '{')
                {
                    groups.Push((format.Length, text.Length));
                    continue;
                }
                if (current == '}' && groups.Count > 0)
                {
                    var group = groups.Pop();
                    if (format.Length != group.Length)
                        format.Append('@').Append(group.Position).Append("..").Append(text.Length).Append('}');
                    continue;
                }
                if (current != '\\' || i + 1 == contents.Length)
                {
                    if (current != '\r' || i + 1 >= contents.Length || contents[i + 1] != '\n')
                        text.Append(current);
                    continue;
                }

                char code = contents[++i];
                if (code == '\\' || code == '{' || code == '}') text.Append(code);
                else if (code == '~') text.Append(' ');
                else if (code == 'P' || code == 'X') text.Append('\n');
                else if ("LlOoKk".IndexOf(code) >= 0)
                    format.Append('@').Append(text.Length).Append(code).Append(';');
                else if (code == 'U' && i + 5 < contents.Length && contents[i + 1] == '+'
                    && ushort.TryParse(contents.Substring(i + 2, 4), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out ushort character))
                {
                    text.Append((char)character);
                    i += 5;
                }
                else if (code == 'S' || InlineParameters.IndexOf(code) >= 0)
                {
                    int end = FindTerminator(contents, i + 1);
                    if (end < 0)
                    {
                        text.Append('\\').Append(code);
                        continue;
                    }
                    string value = contents.Substring(i + 1, end - i - 1);
                    format.Append('@').Append(text.Length).Append(code);
                    if (code == 'S')
                        text.Append(value.Replace('#', '/').Replace('^', ' '));
                    format.Append(value).Append(';');
                    i = end;
                }
                else
                    text.Append('\\').Append(code);
            }
            formatting = format.ToString();
            return text.ToString();
        }

        private static int FindTerminator(string value, int start)
        {
            for (int i = start; i < value.Length; i++)
            {
                if (value[i] == ';') return i;
                if (value[i] == '\\' && i + 1 < value.Length) i++;
            }
            return -1;
        }
    }
}
