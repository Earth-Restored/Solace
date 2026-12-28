using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Solace.Cli.Services;

internal static class JsonConfigMerger
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    public static bool TryMerge(string? baseJson, string userJson, string newJson, out string mergedJson)
    {
        mergedJson = "";

        JsonNode? userNode;
        JsonNode? newNode;
        JsonNode? baseNode = null;

        try
        {
            userNode = JsonNode.Parse(userJson, documentOptions: ParseOptions);
            newNode = JsonNode.Parse(newJson, documentOptions: ParseOptions);
            if (!string.IsNullOrWhiteSpace(baseJson))
            {
                baseNode = JsonNode.Parse(baseJson, documentOptions: ParseOptions);
            }
        }
        catch (JsonException)
        {
            return false;
        }

        var merged = MergeNode(baseNode, userNode, newNode);
        var formatted = merged?.ToJsonString(WriteOptions) ?? "null";

        var userComments = ExtractComments(userJson);
        var newComments = ExtractComments(newJson);
        var mergedComments = MergeComments(userComments, newComments);

        mergedJson = mergedComments.IsEmpty
            ? formatted
            : ReinjectComments(formatted, mergedComments);

        return true;
    }

    private static JsonNode? MergeNode(JsonNode? baseNode, JsonNode? userNode, JsonNode? newNode)
    {
        if (baseNode is not null && JsonNode.DeepEquals(userNode, baseNode))
        {
            return newNode?.DeepClone();
        }

        if (baseNode is not null && JsonNode.DeepEquals(newNode, baseNode))
        {
            return userNode?.DeepClone();
        }

        if (!AreSameJsonType(userNode, newNode))
        {
            return newNode?.DeepClone();
        }

        if (userNode is JsonObject userObj && newNode is JsonObject newObj)
        {
            return MergeObject(baseNode as JsonObject, userObj, newObj);
        }

        if (userNode is JsonArray userArr && newNode is JsonArray newArr)
        {
            return MergeArray(baseNode as JsonArray, userArr, newArr);
        }

        return userNode?.DeepClone();
    }

    private static JsonObject MergeObject(JsonObject? baseObj, JsonObject userObj, JsonObject newObj)
    {
        var result = new JsonObject();

        var processed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (key, newVal) in newObj)
        {
            processed.Add(key);

            var inUser = userObj.TryGetPropertyValue(key, out var userVal);
            JsonNode? baseVal = null;
            var inBase = baseObj is not null && baseObj.TryGetPropertyValue(key, out baseVal);

            if (inUser)
            {
                result[key] = MergeNode(baseVal, userVal, newVal);
            }
            else if (inBase)
            {
                // user removed key
                continue;
            }
            else
            {
                result[key] = newVal?.DeepClone();
            }
        }

        foreach (var (key, userVal) in userObj)
        {
            if (!processed.Add(key))
            {
                continue;
            }

            if (baseObj is not null && baseObj.ContainsKey(key))
            {
                // removed upstream
                continue;
            }

            result[key] = userVal?.DeepClone();
        }

        return result;
    }

    private static JsonArray MergeArray(JsonArray? baseArr, JsonArray userArr, JsonArray newArr)
    {
        if (HasIncompatibleElementType(userArr, newArr))
        {
            return (JsonArray)newArr.DeepClone();
        }

        if (baseArr is null)
        {
            return (JsonArray)userArr.DeepClone();
        }

        var resultItems = new List<JsonNode?>(userArr.Count);
        foreach (var item in userArr)
        {
            resultItems.Add(item?.DeepClone());
        }

        var newRemaining = new List<JsonNode?>(newArr.Count);
        foreach (var item in newArr)
        {
            newRemaining.Add(item);
        }

        var removedUpstream = new List<JsonNode?>();
        foreach (var baseItem in baseArr)
        {
            var matchIndex = FindDeepEqualIndex(newRemaining, baseItem);
            if (matchIndex >= 0)
            {
                newRemaining.RemoveAt(matchIndex);
            }
            else
            {
                removedUpstream.Add(baseItem);
            }
        }

        foreach (var removed in removedUpstream)
        {
            var index = FindDeepEqualIndex(resultItems, removed);
            if (index >= 0)
            {
                resultItems.RemoveAt(index);
            }
        }

        foreach (var added in newRemaining)
        {
            if (FindDeepEqualIndex(resultItems, added) < 0)
            {
                resultItems.Add(added?.DeepClone());
            }
        }

        var result = new JsonArray();
        foreach (var item in resultItems)
        {
            result.Add(item);
        }

        return result;
    }

    private static bool HasIncompatibleElementType(JsonArray userArr, JsonArray newArr)
    {
        if (userArr.Count is 0 || newArr.Count is 0)
        {
            return false;
        }

        var newFirst = newArr[0];
        var newUniform = true;
        for (var i = 1; i < newArr.Count; i++)
        {
            if (!AreSameJsonType(newFirst, newArr[i]))
            {
                newUniform = false;
                break;
            }
        }

        if (!newUniform)
        {
            return false;
        }

        foreach (var userItem in userArr)
        {
            if (AreSameJsonType(userItem, newFirst))
            {
                return false;
            }
        }

        return true;
    }

    private static int FindDeepEqualIndex(List<JsonNode?> list, JsonNode? target)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (JsonNode.DeepEquals(list[i], target))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool AreSameJsonType(JsonNode? a, JsonNode? b)
    {
        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return NormalizeKind(a.GetValueKind()) == NormalizeKind(b.GetValueKind());
    }

    private static JsonValueKind NormalizeKind(JsonValueKind kind)
        => kind is JsonValueKind.True or JsonValueKind.False
            ? JsonValueKind.True
            : kind;

    private sealed class CommentMap
    {
        public List<string> HeaderComments { get; } = [];
        public List<string> FooterComments { get; } = [];
        public Dictionary<string, List<string>> LeadingComments { get; } = [with(StringComparer.Ordinal)];
        public Dictionary<string, string> InlineComments { get; } = [with(StringComparer.Ordinal)];

        public bool IsEmpty
            => HeaderComments.Count is 0 &&
               FooterComments.Count is 0 &&
               LeadingComments.Count is 0 &&
               InlineComments.Count is 0;
    }

    private struct ContainerFrame
    {
        public bool IsArray;
        public string? CurrentProperty;
        public int ArrayIndex;
    }

    private static CommentMap ExtractComments(string json)
    {
        var map = new CommentMap();
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Allow,
            AllowTrailingCommas = true,
        });

        var stack = new List<ContainerFrame>();
        var pending = new List<string>();
        var rootStarted = false;
        var rootEnded = false;
        string? lastCompletedPropertyPath = null;
        var lastCompletedValueEnd = -1;

        while (reader.Read())
        {
            var tokenStart = (int)reader.TokenStartIndex;
            var tokenEnd = (int)reader.BytesConsumed;

            if (reader.TokenType is JsonTokenType.Comment)
            {
                var rawComment = Encoding.UTF8.GetString(bytes, tokenStart, tokenEnd - tokenStart).Trim();
                if (rawComment.Length is 0)
                {
                    continue;
                }

                if (!rootStarted)
                {
                    map.HeaderComments.Add(rawComment);
                }
                else if (rootEnded)
                {
                    map.FooterComments.Add(rawComment);
                }
                else if (lastCompletedPropertyPath is not null
                    && lastCompletedValueEnd >= 0
                    && !ContainsNewline(bytes, lastCompletedValueEnd, tokenStart))
                {
                    map.InlineComments[lastCompletedPropertyPath] = rawComment;
                }
                else
                {
                    pending.Add(rawComment);
                }

                continue;
            }

            if (!rootStarted)
            {
                rootStarted = true;
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    AdvanceArrayIndexIfNeeded(stack);
                    stack.Add(new ContainerFrame { IsArray = false });
                    lastCompletedPropertyPath = null;
                    lastCompletedValueEnd = -1;
                    pending.Clear();
                    break;

                case JsonTokenType.StartArray:
                    AdvanceArrayIndexIfNeeded(stack);
                    stack.Add(new ContainerFrame { IsArray = true, ArrayIndex = -1 });
                    lastCompletedPropertyPath = null;
                    lastCompletedValueEnd = -1;
                    pending.Clear();
                    break;

                case JsonTokenType.PropertyName:
                    {
                        var propName = reader.GetString() ?? "";
                        var top = stack[^1];
                        top.CurrentProperty = propName;
                        stack[^1] = top;

                        var path = BuildPath(stack);
                        if (pending.Count > 0)
                        {
                            map.LeadingComments[path] = [.. pending];
                            pending.Clear();
                        }

                        lastCompletedPropertyPath = null;
                        lastCompletedValueEnd = -1;
                        break;
                    }

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    pending.Clear();
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    if (stack.Count is 0)
                    {
                        rootEnded = true;
                        lastCompletedPropertyPath = null;
                        lastCompletedValueEnd = -1;
                    }
                    else if (!stack[^1].IsArray && stack[^1].CurrentProperty is not null)
                    {
                        lastCompletedPropertyPath = BuildPath(stack);
                        lastCompletedValueEnd = tokenEnd;
                    }
                    else
                    {
                        lastCompletedPropertyPath = null;
                        lastCompletedValueEnd = -1;
                    }

                    break;

                default:
                    AdvanceArrayIndexIfNeeded(stack);
                    if (stack.Count > 0 && !stack[^1].IsArray && stack[^1].CurrentProperty is not null)
                    {
                        lastCompletedPropertyPath = BuildPath(stack);
                        lastCompletedValueEnd = tokenEnd;
                    }
                    else
                    {
                        lastCompletedPropertyPath = null;
                        lastCompletedValueEnd = -1;
                    }

                    pending.Clear();
                    break;
            }
        }

        return map;
    }

    private static CommentMap MergeComments(CommentMap userComments, CommentMap newComments)
    {
        var merged = new CommentMap();

        merged.HeaderComments.AddRange(userComments.HeaderComments.Count > 0
            ? userComments.HeaderComments
            : newComments.HeaderComments);

        merged.FooterComments.AddRange(userComments.FooterComments.Count > 0
            ? userComments.FooterComments
            : newComments.FooterComments);

        foreach (var (path, list) in newComments.LeadingComments)
        {
            merged.LeadingComments[path] = [.. list];
        }

        foreach (var (path, list) in userComments.LeadingComments)
        {
            merged.LeadingComments[path] = [.. list];
        }

        foreach (var (path, comment) in newComments.InlineComments)
        {
            merged.InlineComments[path] = comment;
        }

        foreach (var (path, comment) in userComments.InlineComments)
        {
            merged.InlineComments[path] = comment;
        }

        return merged;
    }

    private static string ReinjectComments(string formattedJson, CommentMap comments)
    {
        var bytes = Encoding.UTF8.GetBytes(formattedJson);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        var stack = new List<ContainerFrame>();
        var insertions = new List<(int ByteOffset, int Order, string Text)>();
        var order = 0;

        while (reader.Read())
        {
            var tokenStart = (int)reader.TokenStartIndex;
            var tokenEnd = (int)reader.BytesConsumed;

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    AdvanceArrayIndexIfNeeded(stack);
                    stack.Add(new ContainerFrame { IsArray = false });
                    break;

                case JsonTokenType.StartArray:
                    AdvanceArrayIndexIfNeeded(stack);
                    stack.Add(new ContainerFrame { IsArray = true, ArrayIndex = -1 });
                    break;

                case JsonTokenType.PropertyName:
                    {
                        var propName = reader.GetString() ?? "";
                        var top = stack[^1];
                        top.CurrentProperty = propName;
                        stack[^1] = top;

                        var path = BuildPath(stack);
                        if (comments.LeadingComments.TryGetValue(path, out var leading))
                        {
                            var lineStart = FindLineStart(bytes, tokenStart);
                            var indent = Encoding.UTF8.GetString(bytes, lineStart, tokenStart - lineStart);
                            var sb = new StringBuilder();
                            foreach (var comment in leading)
                            {
                                sb.Append(indent).Append(comment).Append(Environment.NewLine);
                            }

                            insertions.Add((lineStart, order++, sb.ToString()));
                        }

                        break;
                    }

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    if (stack.Count > 0)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    if (stack.Count > 0 && !stack[^1].IsArray && stack[^1].CurrentProperty is not null)
                    {
                        var path = BuildPath(stack);
                        if (comments.InlineComments.TryGetValue(path, out var inlineComment))
                        {
                            var lineEnd = FindLineEnd(bytes, tokenEnd);
                            insertions.Add((lineEnd, order++, " " + inlineComment));
                        }
                    }

                    break;

                default:
                    AdvanceArrayIndexIfNeeded(stack);
                    if (stack.Count > 0 && !stack[^1].IsArray && stack[^1].CurrentProperty is not null)
                    {
                        var path = BuildPath(stack);
                        if (comments.InlineComments.TryGetValue(path, out var inlineComment))
                        {
                            var lineEnd = FindLineEnd(bytes, tokenEnd);
                            insertions.Add((lineEnd, order++, " " + inlineComment));
                        }
                    }

                    break;
            }
        }

        insertions.Sort(static (a, b) =>
        {
            var cmp = a.ByteOffset.CompareTo(b.ByteOffset);
            return cmp is not 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        var output = new StringBuilder(formattedJson.Length + 256);

        foreach (var header in comments.HeaderComments)
        {
            output.Append(header).Append(Environment.NewLine);
        }

        var cursor = 0;
        foreach (var (byteOffset, _, text) in insertions)
        {
            if (byteOffset > cursor)
            {
                output.Append(Encoding.UTF8.GetString(bytes, cursor, byteOffset - cursor));
                cursor = byteOffset;
            }

            output.Append(text);
        }

        if (cursor < bytes.Length)
        {
            output.Append(Encoding.UTF8.GetString(bytes, cursor, bytes.Length - cursor));
        }

        foreach (var footer in comments.FooterComments)
        {
            output.Append(Environment.NewLine).Append(footer);
        }

        return output.ToString();
    }

    private static void AdvanceArrayIndexIfNeeded(List<ContainerFrame> stack)
    {
        if (stack.Count > 0 && stack[^1].IsArray)
        {
            var top = stack[^1];
            top.ArrayIndex++;
            stack[^1] = top;
        }
    }

    private static string BuildPath(List<ContainerFrame> stack)
    {
        var sb = new StringBuilder();
        foreach (var frame in stack)
        {
            if (frame.IsArray)
            {
                sb.Append('[').Append(frame.ArrayIndex).Append(']');
            }
            else if (frame.CurrentProperty is not null)
            {
                if (sb.Length > 0)
                {
                    sb.Append('/');
                }

                sb.Append(frame.CurrentProperty);
            }
        }

        return sb.ToString();
    }

    private static bool ContainsNewline(byte[] bytes, int start, int end)
    {
        for (var i = start; i < end && i < bytes.Length; i++)
        {
            if (bytes[i] is (byte)'\n' or (byte)'\r')
            {
                return true;
            }
        }

        return false;
    }

    private static int FindLineStart(byte[] bytes, int offset)
    {
        var i = offset;
        while (i > 0 && bytes[i - 1] is not (byte)'\n' and not (byte)'\r')
        {
            i--;
        }

        return i;
    }

    private static int FindLineEnd(byte[] bytes, int offset)
    {
        var i = offset;
        while (i < bytes.Length && bytes[i] is not (byte)'\n' and not (byte)'\r')
        {
            i++;
        }

        return i;
    }
}
