using MaterialFinderStudio.ViewModels.Tasks;
using Xunit;

namespace MaterialFinderStudio.Tests;

/// <summary>
/// Pipeline strip state computation (slice B8): pure functions over the
/// TaskDetailsVm collections, no database required.
/// </summary>
public class TaskDetailsVmTests
{
    [Fact]
    public void PipelineStepStatesComputedCorrectly_EmptyTask()
    {
        var vm = new TaskDetailsVm();

        var steps = vm.GetPipelineSteps();

        Assert.Equal(6, steps.Count);
        Assert.All(steps, step => Assert.Equal(PipelineStepState.NotStarted, step.State));
        Assert.Equal(["Script", "Search Terms", "Materials", "Voiceover", "Scenario", "Render"], steps.Select(s => s.Name).ToArray());
    }

    [Fact]
    public void PipelineStepStatesComputedCorrectly_ScriptAndVoiceover()
    {
        var vm = new TaskDetailsVm
        {
            ScriptDrafts = [new ScriptDraftVm()],
            VoiceoverSegments =
            [
                new VoiceoverSegmentVm { Status = "Synthesized" },
                new VoiceoverSegmentVm { Status = "Synthesized" }
            ]
        };

        var steps = vm.GetPipelineSteps();

        Assert.Equal(PipelineStepState.Done, steps.Single(s => s.Name == "Script").State);
        Assert.Equal(PipelineStepState.Done, steps.Single(s => s.Name == "Voiceover").State);
        Assert.Equal(PipelineStepState.NotStarted, steps.Single(s => s.Name == "Materials").State);
        Assert.Equal(PipelineStepState.NotStarted, steps.Single(s => s.Name == "Render").State);
    }

    [Fact]
    public void PipelineStepStatesComputedCorrectly_FullChain()
    {
        var assetId = Guid.NewGuid();
        var vm = new TaskDetailsVm
        {
            ScriptDrafts = [new ScriptDraftVm()],
            SearchQueries = [new SearchQueryEditVm()],
            MaterialAssets = [new MaterialAssetVm { ReviewStatus = "Approved" }],
            VoiceoverSegments = [new VoiceoverSegmentVm { Status = "Synthesized" }],
            Scenario = new ScenarioVm { Status = "Valid" },
            VideoRenders = [new VideoRenderVm { Status = "Succeeded" }]
        };

        var steps = vm.GetPipelineSteps();

        Assert.All(steps, step => Assert.Equal(PipelineStepState.Done, step.State));
    }

    [Fact]
    public void PipelineStepStatesComputedCorrectly_FailedVoiceoverAndInvalidScenario()
    {
        var vm = new TaskDetailsVm
        {
            ScriptDrafts = [new ScriptDraftVm()],
            VoiceoverSegments =
            [
                new VoiceoverSegmentVm { Status = "Synthesized" },
                new VoiceoverSegmentVm { Status = "Failed" }
            ],
            Scenario = new ScenarioVm { Status = "Invalid" }
        };

        var steps = vm.GetPipelineSteps();

        Assert.Equal(PipelineStepState.Failed, steps.Single(s => s.Name == "Voiceover").State);
        Assert.Equal(PipelineStepState.Failed, steps.Single(s => s.Name == "Scenario").State);
    }

    [Fact]
    public void PipelineStepStates_ComputedFromJobHistoryWhenNothingProducedYet()
    {
        var vm = new TaskDetailsVm
        {
            FetchJobs =
            [
                new FetchJobVm { Kind = "generate-script", Status = "Failed" },
                new FetchJobVm { Kind = "search-materials", Status = "Running" }
            ]
        };

        var steps = vm.GetPipelineSteps();

        Assert.Equal(PipelineStepState.Failed, steps.Single(s => s.Name == "Script").State);
        Assert.Equal(PipelineStepState.InProgress, steps.Single(s => s.Name == "Materials").State);
        Assert.Equal(PipelineStepState.NotStarted, steps.Single(s => s.Name == "Search Terms").State);
    }

    [Fact]
    public void PipelineStepStates_RenderFollowsLatestRenderRow()
    {
        var vm = new TaskDetailsVm
        {
            VideoRenders =
            [
                new VideoRenderVm { Status = "Failed" },
                new VideoRenderVm { Status = "Succeeded" }
            ]
        };

        var steps = vm.GetPipelineSteps();

        // Newest row first: the latest attempt decides the step state.
        Assert.Equal(PipelineStepState.Failed, steps.Single(s => s.Name == "Render").State);
    }

    [Fact]
    public void HasScriptAndHasValidScenarioReflectCollections()
    {
        var empty = new TaskDetailsVm();
        Assert.False(empty.HasScript);
        Assert.False(empty.HasValidScenario);

        var full = new TaskDetailsVm
        {
            ScriptDrafts = [new ScriptDraftVm()],
            Scenario = new ScenarioVm { Status = "Valid" }
        };
        Assert.True(full.HasScript);
        Assert.True(full.HasValidScenario);
    }
}
