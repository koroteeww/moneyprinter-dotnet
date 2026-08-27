using MaterialFinderStudio.Configuration;
using MaterialFinderStudio.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class FfmpegCommandPlannerTests
{
    private static FfmpegCommandPlanner CreatePlanner(RenderOptions? options = null)
        => new(Microsoft.Extensions.Options.Options.Create(options ?? new RenderOptions()));

    private static PlannedScene Scene(int number, string image, string audio, double duration, string transition = "cut")
        => new(number, image, audio, duration, transition);

    private static string FilterGraphOf(FfmpegPlan plan)
        => plan.Arguments[plan.Arguments.ToList().IndexOf("-filter_complex") + 1];

    [Fact]
    public void TwoSceneCutPlanHasCorrectStructure()
    {
        var planner = CreatePlanner();
        var scenes = new[]
        {
            Scene(1, @"C:\imgs\a.jpg", @"C:\aud\a.mp3", 3.0),
            Scene(2, @"C:\imgs\b.jpg", @"C:\aud\b.mp3", 2.0)
        };

        var plan = planner.Plan(scenes, @"C:\out\video.mp4");

        Assert.Equal("-y", plan.Arguments[0]);

        // 2 image inputs + 2 audio inputs.
        var inputCount = plan.Arguments.Count(argument => argument == "-i");
        Assert.Equal(4, inputCount);

        // Images must NOT be looped: zoompan already generates the exact frame
        // count per scene, and looping would multiply the output length.
        Assert.DoesNotContain("-loop", plan.Arguments);

        var filterGraph = FilterGraphOf(plan);
        Assert.Contains("concat=n=2:v=1:a=1[vout][aout]", filterGraph);
        Assert.Contains("[v0][a0][v1][a1]", filterGraph);

        // Output flags present.
        Assert.Contains("-c:v", plan.Arguments);
        Assert.Contains("libx264", plan.Arguments);
        Assert.Contains("-pix_fmt", plan.Arguments);
        Assert.Contains("yuv420p", plan.Arguments);
        Assert.Contains("-movflags", plan.Arguments);
        Assert.Contains("+faststart", plan.Arguments);
        Assert.Contains("-shortest", plan.Arguments);
        Assert.Equal(@"C:\out\video.mp4", plan.Arguments[^1]);
    }

    [Fact]
    public void SceneDurationDrivesZoompanFrameCountAndOutputCap()
    {
        var planner = CreatePlanner(new RenderOptions { Fps = 30, ScenePaddingSeconds = 0.4 });

        // Segment 3.2 s + padding 0.4 s = 3.6 s scene; the caller (materializer)
        // adds the padding, so the planner receives 3.6 directly.
        var plan = planner.Plan(new[] { Scene(1, @"C:\i.jpg", @"C:\a.mp3", 3.6) }, @"C:\o.mp4");

        var filterGraph = FilterGraphOf(plan);
        // frames = round(3.6 * 30) = 108
        Assert.Contains("d=108", filterGraph);
        Assert.Contains(":fps=30", filterGraph);

        // Hard output duration cap matching the planned total duration.
        var tIndex = plan.Arguments.ToList().IndexOf("-t");
        Assert.True(tIndex > 0);
        Assert.Equal("3.600", plan.Arguments[tIndex + 1]);
        Assert.Equal(@"C:\o.mp4", plan.Arguments[^1]);
    }

    [Fact]
    public void FadeAddsFadeInFilter()
    {
        var planner = CreatePlanner(new RenderOptions { FadeDurationSeconds = 0.5 });
        var scenes = new[]
        {
            Scene(1, @"C:\a.jpg", @"C:\a.mp3", 2.0),
            Scene(2, @"C:\b.jpg", @"C:\b.mp3", 2.0, transition: "fade")
        };

        var plan = planner.Plan(scenes, @"C:\o.mp4");

        var chains = FilterGraphOf(plan).Split(';');
        Assert.DoesNotContain("fade=t=in", chains.First(part => part.EndsWith("[v0]", StringComparison.Ordinal)));
        Assert.Contains("fade=t=in:st=0:d=0.500", chains.First(part => part.EndsWith("[v1]", StringComparison.Ordinal)));
    }

    [Fact]
    public void TotalDurationIsSumOfScenes()
    {
        var planner = CreatePlanner();
        var scenes = new[]
        {
            Scene(1, @"C:\a.jpg", @"C:\a.mp3", 3.25),
            Scene(2, @"C:\b.jpg", @"C:\b.mp3", 2.5),
            Scene(3, @"C:\c.jpg", @"C:\c.mp3", 4.125)
        };

        var plan = planner.Plan(scenes, @"C:\o.mp4");

        Assert.Equal(9.875, plan.TotalDurationSeconds, precision: 3);
    }

    [Fact]
    public void PathsAreQuotedAndNeverInterpreted()
    {
        var planner = CreatePlanner();
        const string trickyImage = @"C:\temp dir\it's an 'image' name.jpg";
        const string trickyAudio = @"C:\audio folder\voice over's.mp3";

        var plan = planner.Plan(new[] { Scene(1, trickyImage, trickyAudio, 2.0) }, @"C:\out put\v.mp4");

        // Raw argument tokens must contain the paths verbatim — no escaping,
        // no mangling — because they go through ArgumentList, not a shell.
        Assert.Contains(trickyImage, plan.Arguments);
        Assert.Contains(trickyAudio, plan.Arguments);

        // The display command line wraps whitespace/quote-containing tokens.
        var commandLine = plan.ToCommandLine();
        Assert.Contains("\"" + trickyImage + "\"", commandLine);
        Assert.Contains("\"" + trickyAudio + "\"", commandLine);
    }

    [Fact]
    public void EmptyScenesThrows()
    {
        var planner = CreatePlanner();

        Assert.Throws<ArgumentException>(() => planner.Plan(Array.Empty<PlannedScene>(), @"C:\o.mp4"));
    }
}
