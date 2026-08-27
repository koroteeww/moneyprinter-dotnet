using System.Text.Json;

namespace MaterialFinderStudio.Services;

/// <summary>
/// Pure C# string logic — no LLM involvement. Scene JSON is expected to be a
/// JSON array of strings or of objects with a text-like property; anything
/// else falls back to paragraph splitting.
/// </summary>
public sealed class ScriptSegmenter : IScriptSegmenter
{
    private static readonly string[] SceneTextPropertyNames = ["text", "content", "narration", "scene"];

    public IReadOnlyList<ScriptSegment> Segment(
        string scriptText,
        string? scenesJson,
        int maxCharactersPerSegment,
        int minCharactersPerSegment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptText);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharactersPerSegment);

        var scenes = TryParseScenes(scenesJson);
        if (scenes.Count > 0)
        {
            return scenes
                .Select((text, index) => new ScriptSegment(index + 1, index, text))
                .ToList();
        }

        var paragraphs = SplitParagraphs(scriptText);
        var pieces = new List<string>();

        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length > maxCharactersPerSegment)
            {
                pieces.AddRange(SplitLongParagraph(paragraph, maxCharactersPerSegment));
            }
            else
            {
                pieces.Add(paragraph);
            }
        }

        var merged = MergeTinyPieces(pieces, minCharactersPerSegment);
        return merged
            .Select((text, index) => new ScriptSegment(0, index, text))
            .ToList();
    }

    private static List<string> SplitParagraphs(string scriptText)
    {
        return scriptText
            .Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
    }

    private static IEnumerable<string> SplitLongParagraph(string paragraph, int maxCharacters)
    {
        var sentences = System.Text.RegularExpressions.Regex.Split(paragraph, @"(?<=[.!?…])\s+")
            .Where(s => s.Length > 0)
            .ToList();

        var chunk = new List<string>();
        var chunkLength = 0;

        foreach (var sentence in sentences)
        {
            if (sentence.Length > maxCharacters)
            {
                // Flush what we have before the oversized sentence...
                if (chunk.Count > 0)
                {
                    yield return string.Join(" ", chunk);
                    chunk.Clear();
                    chunkLength = 0;
                }

                // ...then hard-split the oversized sentence on word boundaries.
                foreach (var part in HardSplitOnWords(sentence, maxCharacters))
                {
                    yield return part;
                }

                continue;
            }

            if (chunkLength > 0 && chunkLength + 1 + sentence.Length > maxCharacters)
            {
                yield return string.Join(" ", chunk);
                chunk.Clear();
                chunkLength = 0;
            }

            chunk.Add(sentence);
            chunkLength += (chunkLength > 0 ? 1 : 0) + sentence.Length;
        }

        if (chunk.Count > 0)
        {
            yield return string.Join(" ", chunk);
        }
    }

    private static IEnumerable<string> HardSplitOnWords(string sentence, int maxCharacters)
    {
        var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var current = new List<string>();
        var currentLength = 0;

        foreach (var word in words)
        {
            if (currentLength > 0 && currentLength + 1 + word.Length > maxCharacters)
            {
                yield return string.Join(" ", current);
                current.Clear();
                currentLength = 0;
            }

            current.Add(word);
            currentLength += (currentLength > 0 ? 1 : 0) + word.Length;
        }

        if (current.Count > 0)
        {
            yield return string.Join(" ", current);
        }
    }

    private static List<string> MergeTinyPieces(List<string> pieces, int minCharacters)
    {
        if (minCharacters <= 1)
        {
            return pieces;
        }

        var result = new List<string>();
        var buffer = new List<string>();
        var bufferLength = 0;

        void Flush()
        {
            if (buffer.Count == 0)
            {
                return;
            }

            result.Add(string.Join("\n\n", buffer));
            buffer.Clear();
            bufferLength = 0;
        }

        foreach (var piece in pieces)
        {
            buffer.Add(piece);
            bufferLength += (bufferLength > 0 ? 2 : 0) + piece.Length;

            if (bufferLength >= minCharacters)
            {
                Flush();
            }
        }

        Flush();
        return result;
    }

    private static List<string> TryParseScenes(string? scenesJson)
    {
        if (string.IsNullOrWhiteSpace(scenesJson))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(scenesJson);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scenes", out var nested))
            {
                root = nested;
            }

            if (root.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var scenes = new List<string>();
            foreach (var element in root.EnumerateArray())
            {
                var text = ExtractSceneText(element);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    scenes.Add(text.Trim());
                }
            }

            return scenes;
        }
        catch (JsonException)
        {
            // Malformed scene JSON must never break segmentation; fall back to
            // plain paragraph splitting.
            return [];
        }
    }

    private static string? ExtractSceneText(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.Object:
                foreach (var propertyName in SceneTextPropertyNames)
                {
                    if (element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String)
                    {
                        return value.GetString();
                    }
                }

                return null;
            default:
                return null;
        }
    }
}
