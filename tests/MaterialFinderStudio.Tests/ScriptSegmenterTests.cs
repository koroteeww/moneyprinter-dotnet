using MaterialFinderStudio.Services;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class ScriptSegmenterTests
{
    private readonly ScriptSegmenter _segmenter = new();

    [Fact]
    public void SplitsLongParagraphOnSentenceBoundaries()
    {
        // Build a ~900-char paragraph out of short sentences.
        var sentence = "The stadium roared as the striker buried the ball into the top corner. ";
        var paragraph = string.Concat(Enumerable.Repeat(sentence, 13)); // ~936 chars
        Assert.True(paragraph.Length > 850);

        var segments = _segmenter.Segment(paragraph, scenesJson: null, maxCharactersPerSegment: 400, minCharactersPerSegment: 200);

        Assert.True(segments.Count > 1, "expected the long paragraph to be split into multiple segments");
        foreach (var segment in segments)
        {
            Assert.True(segment.Text.Length <= 400, $"segment exceeded limit: {segment.Text.Length}");
            Assert.Matches(@"[.!?…]$|^\S.+\.$", segment.Text);
            Assert.EndsWith(".", segment.Text);
        }

        Assert.Equal(0, segments[0].SceneNumber);
        Assert.Equal(string.Join(" ", segments.Select(s => s.Text)).Replace("  ", " "), paragraph.Trim().Replace("  ", " "));
    }

    [Fact]
    public void MergesTinyParagraphs()
    {
        var p1 = new string('a', 80) + ".";
        var p2 = new string('b', 80) + ".";
        var p3 = new string('c', 80) + ".";
        var script = $"{p1}\n\n{p2}\n\n{p3}";

        var segments = _segmenter.Segment(script, scenesJson: null, maxCharactersPerSegment: 4000, minCharactersPerSegment: 200);

        var segment = Assert.Single(segments);
        Assert.Equal(0, segment.SceneNumber);
        Assert.Equal(0, segment.OrderIndex);
        Assert.Contains(p1, segment.Text);
        Assert.Contains(p2, segment.Text);
        Assert.Contains(p3, segment.Text);
    }

    [Fact]
    public void UsesScenesWhenPresent()
    {
        const string scenesJson = """
            [
              { "text": "Opening scene narration about the World Cup." },
              { "text": "Middle scene describing the group stage drama." },
              { "text": "Closing scene teasing the final." }
            ]
            """;

        var segments = _segmenter.Segment("ignored full text", scenesJson, maxCharactersPerSegment: 4000, minCharactersPerSegment: 200);

        Assert.Equal(3, segments.Count);
        Assert.Equal([1, 2, 3], segments.Select(s => s.SceneNumber));
        Assert.Equal([0, 1, 2], segments.Select(s => s.OrderIndex));
        Assert.StartsWith("Opening scene", segments[0].Text);
        Assert.StartsWith("Middle scene", segments[1].Text);
        Assert.StartsWith("Closing scene", segments[2].Text);
    }
}
