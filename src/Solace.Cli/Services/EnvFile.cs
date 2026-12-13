using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace Solace.Cli.Services;

internal sealed class EnvFile
{
    private abstract class Node;

    private sealed class KeyNode(string key, string? value, string? comment)
        : Node
    {
        public string Key { get; } = key;
        public string? Value { get; set; } = value;
        public string? Comment { get; set; } = comment;
    }

    private sealed class RawNode(string content)
        : Node
    {
        public string Content { get; } = content;
    }

    private static readonly string[] NewLines = ["\r\n", "\n"];

    private readonly List<Node> _nodes = [];
    private readonly Dictionary<string, KeyNode> _keyNodes = [with(StringComparer.Ordinal)];

    public IEnumerable<string> Keys => _keyNodes.Keys;

    public static async Task<EnvFile> LoadOrCreateAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return new EnvFile();
        }

        using var reader = File.OpenText(filePath);
        return await ParseAsync(reader, cancellationToken);
    }

    public static async Task<EnvFile> ParseAsync(TextReader reader, CancellationToken cancellationToken = default)
    {
        var env = new EnvFile();
        var pendingComments = new List<string>();
        var pendingRawLines = new List<string>();

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            var trimmed = line.Trim();

            if (trimmed.StartsWith('#'))
            {
                pendingComments.Add(ExtractCommentText(line));
                pendingRawLines.Add(line);
            }
            else if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushPendingCommentsAsRaw(env, pendingRawLines, pendingComments);
                env._nodes.Add(new RawNode(line));
            }
            else if (trimmed.Contains('='))
            {
                var eqIndex = trimmed.IndexOf('=');
                var key = trimmed.AsSpan(0, eqIndex).Trim().ToString();
                var rawVal = trimmed.AsSpan(eqIndex + 1).Trim();
                var val = UnquoteEnvValue(rawVal);

                var comment = pendingComments.Count > 0
                    ? string.Join(Environment.NewLine, pendingComments)
                    : null;

                pendingComments.Clear();
                pendingRawLines.Clear();

                var keyNode = new KeyNode(key, val, comment);
                env._nodes.Add(keyNode);
                env._keyNodes[key] = keyNode;
            }
            else
            {
                FlushPendingCommentsAsRaw(env, pendingRawLines, pendingComments);
                env._nodes.Add(new RawNode(line));
            }
        }

        FlushPendingCommentsAsRaw(env, pendingRawLines, pendingComments);
        return env;
    }

    public bool TryGet(string key, [NotNullWhen(true)] out string? value)
    {
        if (_keyNodes.TryGetValue(key, out var node) && node.Value is not null)
        {
            value = node.Value;
            return true;
        }

        value = null;
        return false;
    }

    public string? GetOrDefault(string key, string? defaultValue = null)
        => TryGet(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : defaultValue;

    public void SetIfEmpty(string key, string? value, string? comment = null)
    {
        ref var node = ref CollectionsMarshal.GetValueRefOrAddDefault(_keyNodes, key, out var exists);
        if (!exists)
        {
            node = new KeyNode(key, value, comment);
            _nodes.Add(node);
            return;
        }

        Debug.Assert(node is not null);

        if (string.IsNullOrWhiteSpace(node.Value))
        {
            node.Value = value;
        }

        if (string.IsNullOrWhiteSpace(node.Comment) && !string.IsNullOrWhiteSpace(comment))
        {
            node.Comment = comment;
        }
    }

    public void Set(string key, string value, string? comment = null, bool overwriteComment = false)
    {
        if (_keyNodes.TryGetValue(key, out var existing))
        {
            existing.Value = value;
            if (comment is not null && (string.IsNullOrEmpty(existing.Comment) || overwriteComment))
            {
                existing.Comment = comment;
            }
        }
        else
        {
            var node = new KeyNode(key, value, comment);
            _nodes.Add(node);
            _keyNodes[key] = node;
        }
    }

    public bool Remove(string key)
    {
        if (_keyNodes.TryGetValue(key, out var node))
        {
            _keyNodes.Remove(key);
            _nodes.Remove(node);
            return true;
        }

        return false;
    }

    public async Task SaveAsync(string filePath, CancellationToken cancellationToken = default)
        => await File.WriteAllTextAsync(filePath, ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);

    public override string ToString()
    {
        var builder = new StringBuilder();

        foreach (var node in _nodes)
        {
            if (node is RawNode raw)
            {
                builder.AppendLine(raw.Content);
            }
            else if (node is KeyNode keyNode)
            {
                if (!string.IsNullOrEmpty(keyNode.Comment))
                {
                    var lines = keyNode.Comment.Split(NewLines, StringSplitOptions.None);
                    foreach (var commentLine in lines)
                    {
                        builder.AppendLine($"# {commentLine}");
                    }
                }

                builder.AppendLine($"{keyNode.Key}={FormatEnvironmentValue(keyNode.Value)}");
            }
        }

        return builder.ToString();
    }

    private static void FlushPendingCommentsAsRaw(EnvFile env, List<string> rawLines, List<string> comments)
    {
        foreach (var raw in rawLines)
        {
            env._nodes.Add(new RawNode(raw));
        }

        rawLines.Clear();
        comments.Clear();
    }

    private static string ExtractCommentText(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith('#'))
        {
            var trimmedSpan = trimmed.AsSpan()[1..];
            if (trimmedSpan.StartsWith(' '))
            {
                trimmedSpan = trimmedSpan[1..];
            }

            trimmed = trimmedSpan.ToString();
        }

        return trimmed;
    }

    private static string UnquoteEnvValue(ReadOnlySpan<char> value)
    {
        if (value.Length >= 2)
        {
            if (value[0] is '\'' && value[^1] is '\'')
            {
                return value[1..^1].ToString();
            }

            if (value[0] is '"' && value[^1] is '"')
            {
                return value[1..^1].ToString();
            }
        }

        return value.ToString();
    }

    private static string FormatEnvironmentValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var needsQuoting = value.Contains('$', StringComparison.Ordinal) ||
            value.Contains('#', StringComparison.Ordinal) ||
            value.Any(char.IsWhiteSpace);

        if (!needsQuoting)
        {
            return value;
        }

        if (!value.Contains('\'', StringComparison.Ordinal))
        {
            return $"'{value}'";
        }

        var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("$", "$$", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }
}
