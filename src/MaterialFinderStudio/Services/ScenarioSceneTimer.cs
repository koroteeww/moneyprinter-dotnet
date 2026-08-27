namespace MaterialFinderStudio.Services;

/// <summary>
/// One timed slice of a voiceover segment's audio, bound to one scenario scene.
/// Start/end are absolute positions inside the segment's mp3 file.
/// </summary>
public sealed record TimedAudioSlice(int SceneIndex, double StartSeconds, double EndSeconds)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
}

/// <summary>
/// Pure deterministic timing for scenario scenes (slice: multi-image per segment).
/// Converts ordered scene weights plus the MEASURED audio duration of a voiceover
/// segment into contiguous time slices. LLM output never supplies seconds — only
/// relative weights (text part lengths); all arithmetic happens here so the total
/// always equals the real audio duration and A/V stays in sync.
/// </summary>
public static class ScenarioSceneTimer
{
    private const double Epsilon = 0.0005;

    /// <summary>
    /// Decides whether per-scene textParts are trustworthy enough to weight the
    /// audio slices. Usable only when EVERY scene quotes a part and the parts,
    /// concatenated, reproduce the segment narration (compared as letters/digits
    /// only — LLM quoting quirks like curly quotes or boundary whitespace must
    /// not disqualify otherwise-correct parts). Anything else → equal split.
    /// </summary>
    public static bool AreTextPartsUsable(string segmentText, IReadOnlyList<string?> textParts)
    {
        if (textParts.Count == 0 || textParts.Any(part => string.IsNullOrWhiteSpace(part)))
        {
            return false;
        }

        var reconstructed = Normalize(string.Concat(textParts.Select(part => part!.Trim())));
        var original = Normalize(segmentText);

        return reconstructed.Length > 0
            && string.Equals(reconstructed, original, StringComparison.Ordinal);

        static string Normalize(string text) => new(text.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>
    /// Splits <paramref name="segmentDurationSeconds"/> into one slice per weight.
    /// Weights are proportional shares (e.g. character counts of each scene's
    /// narration part); non-positive or missing weights fall back to equal split.
    /// Every resulting slice is at least <paramref name="minSceneDurationSeconds"/>
    /// long: slices that would be shorter are raised to the minimum and the excess
    /// is taken proportionally from longer slices. Fails (never throws) when the
    /// minimums cannot fit into the segment duration at all.
    /// </summary>
    public static bool TrySlice(
        double segmentDurationSeconds,
        IReadOnlyList<double> weights,
        double minSceneDurationSeconds,
        out IReadOnlyList<TimedAudioSlice> slices,
        out string? error)
    {
        slices = Array.Empty<TimedAudioSlice>();
        error = null;

        if (!double.IsFinite(segmentDurationSeconds) || segmentDurationSeconds <= 0)
        {
            error = $"Segment duration must be positive, got {segmentDurationSeconds}.";
            return false;
        }

        if (weights.Count == 0)
        {
            error = "At least one scene weight is required.";
            return false;
        }

        // A lone scene always covers the whole segment: the minimum applies to
        // splits WITHIN a segment, and a short segment cannot be split further.
        if (weights.Count == 1)
        {
            slices = new[] { new TimedAudioSlice(0, 0, Math.Round(segmentDurationSeconds, 3)) };
            return true;
        }

        if (minSceneDurationSeconds * weights.Count > segmentDurationSeconds + Epsilon)
        {
            error =
                $"Cannot fit {weights.Count} scenes of at least {minSceneDurationSeconds:F2}s " +
                $"into a {segmentDurationSeconds:F2}s segment. Lower MinSceneDurationSeconds " +
                "or generate fewer scenes for this segment.";
            return false;
        }

        var effectiveWeights = weights.Select(weight => double.IsFinite(weight) && weight > 0 ? weight : 0d).ToList();
        if (effectiveWeights.All(weight => weight <= 0))
        {
            effectiveWeights = Enumerable.Repeat(1d, weights.Count).ToList();
        }

        var totalWeight = effectiveWeights.Sum();
        var durations = effectiveWeights
            .Select(weight => weight / totalWeight * segmentDurationSeconds)
            .ToList();

        // Single-pass minimum enforcement: raise every too-short slice to the
        // minimum and take the deficit proportionally from the surplus of the
        // longer slices. Donors keep >= min because they give up at most their
        // entire surplus above min.
        var deficitTotal = 0d;
        var donorSurplus = new double[durations.Count];
        var capacity = 0d;

        for (var i = 0; i < durations.Count; i++)
        {
            if (durations[i] < minSceneDurationSeconds - Epsilon)
            {
                deficitTotal += minSceneDurationSeconds - durations[i];
                durations[i] = minSceneDurationSeconds;
            }
            else
            {
                donorSurplus[i] = durations[i] - minSceneDurationSeconds;
                capacity += donorSurplus[i];
            }
        }

        if (deficitTotal > Epsilon)
        {
            for (var i = 0; i < durations.Count; i++)
            {
                if (donorSurplus[i] <= 0)
                {
                    continue;
                }

                durations[i] -= donorSurplus[i] / capacity * deficitTotal;
            }
        }

        // Final guard against floating point drift at the boundaries.
        for (var i = 0; i < durations.Count; i++)
        {
            if (durations[i] < minSceneDurationSeconds - Epsilon)
            {
                error = $"Scene {i} would be {durations[i]:F2}s, below the configured minimum of {minSceneDurationSeconds:F2}s.";
                return false;
            }
        }

        var result = new List<TimedAudioSlice>(durations.Count);
        var cursor = 0d;
        for (var i = 0; i < durations.Count; i++)
        {
            var end = i == durations.Count - 1 ? segmentDurationSeconds : cursor + durations[i];
            result.Add(new TimedAudioSlice(i, Math.Round(cursor, 3), Math.Round(end, 3)));
            cursor = end;
        }

        slices = result;
        return true;
    }
}
