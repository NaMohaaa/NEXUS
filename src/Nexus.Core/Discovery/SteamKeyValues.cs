using System.Text;

namespace Nexus.Core.Discovery;

/// <summary>Valve's text format of .vdf and .acf files: "key" "value" pairs and "key" { … } blocks.</summary>
public sealed class SteamKeyValues
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SteamKeyValues> _children = new(StringComparer.OrdinalIgnoreCase);

    public string? this[string key] => _values.GetValueOrDefault(key);
    public IReadOnlyDictionary<string, SteamKeyValues> Children => _children;
    public SteamKeyValues? Child(string key) => _children.GetValueOrDefault(key);

    /// <summary>Reads as much as is well-formed; a truncated file yields what came before the damage.</summary>
    public static SteamKeyValues Parse(string text)
    {
        var root = new SteamKeyValues();
        var stack = new Stack<SteamKeyValues>();
        stack.Push(root);
        string? key = null;
        var position = 0;
        while (Next(text, ref position) is var (token, isBrace))
        {
            if (isBrace && token == "{")
            {
                var child = new SteamKeyValues();
                if (key is not null) stack.Peek()._children[key] = child;
                stack.Push(child);
                key = null;
            }
            else if (isBrace)
            {
                if (stack.Count > 1) stack.Pop();
                key = null;
            }
            else if (key is null) key = token;
            else
            {
                stack.Peek()._values.TryAdd(key, token);
                key = null;
            }
        }
        return root;
    }

    private static (string Token, bool IsBrace)? Next(string text, ref int at)
    {
        while (at < text.Length)
        {
            var c = text[at];
            if (c is '{' or '}')
            {
                at++;
                return (c.ToString(), true);
            }
            if (c == '/' && at + 1 < text.Length && text[at + 1] == '/')
            {
                while (at < text.Length && text[at] != '\n') at++;
                continue;
            }
            if (c == '"')
            {
                var value = new StringBuilder();
                for (at++; at < text.Length && text[at] != '"'; at++)
                {
                    if (text[at] == '\\' && at + 1 < text.Length) at++;
                    value.Append(text[at]);
                }
                at++;
                return (value.ToString(), false);
            }
            if (char.IsWhiteSpace(c) || c == '\uFEFF') at++;
            else
            {
                var start = at;
                while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('{' or '}' or '"')) at++;
                return (text[start..at], false);
            }
        }
        return null;
    }
}
