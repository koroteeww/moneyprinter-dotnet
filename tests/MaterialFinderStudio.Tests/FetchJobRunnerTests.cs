using MaterialFinderStudio.BackgroundJobs;
using MaterialFinderStudio.Data;
using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MaterialFinderStudio.Tests;

public class FetchJobRunnerTests
{
    [Fact]
    public async Task FailedJobIsRetriedWithBackoff()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var callCount = 0;
        var runner = harness.CreateRunner(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                throw new InvalidOperationException("transient failure");
            }

            return Task.CompletedTask;
        });

        var job = await runner.EnqueueAsync(harness.TaskItemId, FetchJobKinds.GenerateSearchTerms, null);

        // First execution: handler throws -> back to Pending with future RunAfterUtc.
        await runner.ExecuteJobByIdAsync(job.Id);

        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusPending, stored.Status);
        Assert.Equal(1, stored.Attempts);
        Assert.True(stored.RunAfterUtc > DateTime.UtcNow);
        Assert.Contains("transient failure", stored.LastError);

        // Simulate time passage so the retry becomes due.
        await harness.SetRunAfterToPastAsync(job.Id);

        // Second execution: handler succeeds.
        await runner.ExecuteJobByIdAsync(job.Id);

        stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusSucceeded, stored.Status);
        Assert.Equal(2, stored.Attempts);
        Assert.NotNull(stored.FinishedAtUtc);
        Assert.Null(stored.LastError);
    }

    [Fact]
    public async Task PermanentFailureMarksRowFailed()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var runner = harness.CreateRunner(_ => throw new InvalidOperationException("always broken"));

        var job = await runner.EnqueueAsync(harness.TaskItemId, FetchJobKinds.SearchMaterials, new SearchMaterialsPayload(new[] { "pexels" }));

        for (var attempt = 0; attempt < job.MaxAttempts; attempt++)
        {
            await runner.ExecuteJobByIdAsync(job.Id);
            if (attempt < job.MaxAttempts - 1)
            {
                await harness.SetRunAfterToPastAsync(job.Id);
            }
        }

        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusFailed, stored.Status);
        Assert.Equal(job.MaxAttempts, stored.Attempts);
        Assert.NotNull(stored.FinishedAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(stored.LastError));
        Assert.Contains("always broken", stored.LastError);
    }

    [Fact]
    public async Task RunPendingRecoversRowsAfterRestart()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();

        // Simulate rows persisted by a previous process: two Pending jobs.
        var now = DateTime.UtcNow;
        var pendingA = NewPendingJob(harness.TaskItemId, now);
        var pendingB = NewPendingJob(harness.TaskItemId, now);
        harness.DbContext.FetchJobs.AddRange(pendingA, pendingB);
        await harness.DbContext.SaveChangesAsync();

        var callCount = 0;
        var runner = harness.CreateRunner(_ =>
        {
            callCount++;
            return Task.CompletedTask;
        });

        var reposted = await runner.RunPendingAsync(recoverRunningJobs: true);

        Assert.Equal(2, reposted);
        Assert.Equal(2, harness.Queue.PostedIds.Count);
        Assert.Contains(pendingA.Id, harness.Queue.PostedIds);
        Assert.Contains(pendingB.Id, harness.Queue.PostedIds);

        // The worker would now pick up each id; executing them must succeed.
        foreach (var jobId in harness.Queue.PostedIds.ToList())
        {
            await runner.ExecuteJobByIdAsync(jobId);
        }

        Assert.Equal(2, callCount);
        Assert.Equal(FetchJob.StatusSucceeded, await harness.GetJobStatusAsync(pendingA.Id));
        Assert.Equal(FetchJob.StatusSucceeded, await harness.GetJobStatusAsync(pendingB.Id));
    }

    [Fact]
    public async Task UnknownKindFailsTheJobNotTheWorker()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var runner = harness.CreateRealRunner();

        var job = await runner.EnqueueAsync(harness.TaskItemId, "nonsense", null);

        // Must not throw even though the kind is unknown.
        await runner.ExecuteJobByIdAsync(job.Id);

        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusFailed, stored.Status);
        Assert.Contains("nonsense", stored.LastError);
    }

    [Fact]
    public async Task ClaimedJobIsNotExecutedTwice()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var callCount = 0;
        var runner = harness.CreateRunner(_ =>
        {
            callCount++;
            return Task.CompletedTask;
        });

        var job = await runner.EnqueueAsync(harness.TaskItemId, FetchJobKinds.GenerateSearchTerms, null);

        // First delivery executes the job normally.
        await runner.ExecuteJobByIdAsync(job.Id);
        Assert.Equal(1, callCount);

        // Second delivery of the same id (duplicate queue post / poller re-post)
        // must be skipped because the job is no longer Pending.
        await runner.ExecuteJobByIdAsync(job.Id);

        Assert.Equal(1, callCount);
        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusSucceeded, stored.Status);
        Assert.Equal(1, stored.Attempts);
    }

    [Fact]
    public async Task PendingJobIsClaimable()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var now = DateTime.UtcNow;
        var job = NewPendingJob(harness.TaskItemId, now);
        harness.DbContext.FetchJobs.Add(job);
        await harness.DbContext.SaveChangesAsync();

        var claimed = await harness.CreateRealRunner().TryClaimAsync(job.Id, harness.DbContext, CancellationToken.None);

        Assert.True(claimed);
        harness.DbContext.ChangeTracker.Clear();
        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusRunning, stored.Status);
        Assert.Equal(1, stored.Attempts);
        Assert.NotNull(stored.StartedAtUtc);
    }

    [Fact]
    public async Task NonPendingJobIsNotClaimable()
    {
        using var harness = await FetchJobTestHarness.CreateAsync();
        var now = DateTime.UtcNow;
        var job = NewPendingJob(harness.TaskItemId, now);
        job.Status = FetchJob.StatusSucceeded;
        job.Attempts = 2;
        harness.DbContext.FetchJobs.Add(job);
        await harness.DbContext.SaveChangesAsync();

        var claimed = await harness.CreateRealRunner().TryClaimAsync(job.Id, harness.DbContext, CancellationToken.None);

        Assert.False(claimed);
        harness.DbContext.ChangeTracker.Clear();
        var stored = await harness.GetJobAsync(job.Id);
        Assert.Equal(FetchJob.StatusSucceeded, stored.Status);
        Assert.Equal(2, stored.Attempts);
        Assert.Null(stored.StartedAtUtc);
    }

    private static FetchJob NewPendingJob(Guid taskItemId, DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        TaskItemId = taskItemId,
        Kind = FetchJobKinds.GenerateSearchTerms,
        PayloadJson = "{}",
        Status = FetchJob.StatusPending,
        MaxAttempts = 3,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
        RunAfterUtc = now
    };

    /// <summary>
    /// Shared per-test infrastructure: SQLite database, DI scope factory,
    /// recording queue, and a TaskItem row that jobs can reference.
    /// </summary>
    private sealed class FetchJobTestHarness : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly ServiceProvider _provider;

        private FetchJobTestHarness(SqliteConnection connection, ServiceProvider provider, AppDbContext dbContext, RecordingQueue queue, Guid taskItemId)
        {
            _connection = connection;
            _provider = provider;
            DbContext = dbContext;
            Queue = queue;
            TaskItemId = taskItemId;
        }

        public AppDbContext DbContext { get; }

        public RecordingQueue Queue { get; }

        public Guid TaskItemId { get; }

        public static async Task<FetchJobTestHarness> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var services = new ServiceCollection();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            var provider = services.BuildServiceProvider();

            var scope = provider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await dbContext.Database.EnsureCreatedAsync();

            var taskItem = TestSupport.CreateTaskItem();
            dbContext.TaskItems.Add(taskItem);
            await dbContext.SaveChangesAsync();

            return new FetchJobTestHarness(connection, provider, dbContext, new RecordingQueue(), taskItem.Id);
        }

        public TestFetchJobRunner CreateRunner(Func<FetchJob, Task> handler)
            => new(ScopeFactory, Queue, handler);

        public FetchJobRunner CreateRealRunner()
            => new(ScopeFactory, Queue, NullLogger<FetchJobRunner>.Instance);

        private IServiceScopeFactory ScopeFactory =>
            _provider.GetRequiredService<IServiceScopeFactory>();

        public async Task<FetchJob> GetJobAsync(Guid jobId)
            => await DbContext.FetchJobs.AsNoTracking().SingleAsync(job => job.Id == jobId);

        public async Task<string?> GetJobStatusAsync(Guid jobId)
            => await DbContext.FetchJobs.AsNoTracking().Where(job => job.Id == jobId).Select(job => job.Status).SingleAsync();

        public async Task SetRunAfterToPastAsync(Guid jobId)
        {
            var job = await DbContext.FetchJobs.SingleAsync(candidate => candidate.Id == jobId);
            job.RunAfterUtc = DateTime.UtcNow.AddMinutes(-5);
            await DbContext.SaveChangesAsync();
        }

        public void Dispose()
        {
            DbContext.Dispose();
            _provider.Dispose();
            _connection.Dispose();
        }
    }

    private sealed class RecordingQueue : IBackgroundJobQueue
    {
        private readonly SemaphoreSlim _signal = new(0);

        public List<Guid> PostedIds { get; } = new();

        public ValueTask QueueAsync(BackgroundJobWorkItem request, CancellationToken cancellationToken = default)
        {
            lock (PostedIds)
            {
                PostedIds.Add(request.JobId);
            }

            _signal.Release();
            return ValueTask.CompletedTask;
        }

        public async ValueTask<BackgroundJobWorkItem> DequeueAsync(CancellationToken cancellationToken = default)
        {
            await _signal.WaitAsync(cancellationToken);
            lock (PostedIds)
            {
                var jobId = PostedIds[0];
                return new BackgroundJobWorkItem(jobId);
            }
        }
    }

    /// <summary>
    /// Runner subclass whose dispatch behaviour is controlled by the test;
    /// stands in for the real script/search-term/material handlers.
    /// </summary>
    private sealed class TestFetchJobRunner : FetchJobRunner
    {
        private readonly Func<FetchJob, Task> _handler;

        public TestFetchJobRunner(IServiceScopeFactory scopeFactory, IBackgroundJobQueue jobQueue, Func<FetchJob, Task> handler)
            : base(scopeFactory, jobQueue, NullLogger<FetchJobRunner>.Instance)
        {
            _handler = handler;
        }

        protected override Task DispatchAsync(FetchJob job, IServiceProvider scopedServices, CancellationToken cancellationToken)
            => _handler(job);
    }
}
