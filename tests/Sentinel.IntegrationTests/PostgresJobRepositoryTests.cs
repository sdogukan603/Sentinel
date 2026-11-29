using Microsoft.EntityFrameworkCore;
using Sentinel.Core.Entities;
using Sentinel.Core.Enums;
using Sentinel.Core.Results;
using Sentinel.Core.Services;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Repositories;
using Xunit;

namespace Sentinel.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class PostgresJobRepositoryTests
{
    [Fact]
    public void Add_ShouldPersistJobAcrossDbContexts()
    {
        var options = TestDatabase.CreateOptions();

        var job = new Job("PostgreSQL persistence test");

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);
                repository.Add(job);
            }

            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);
                var storedJob = repository.GetById(job.Id);

                Assert.NotNull(storedJob);
                Assert.Equal(job.Id, storedJob.Id);
                Assert.Equal(job.Name, storedJob.Name);
                Assert.Equal(job.Status, storedJob.Status);
                Assert.Equal(
    job.CreatedAtUtc,
    storedJob.CreatedAtUtc,
    TimeSpan.FromMicroseconds(1));
            }
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(storedJob => storedJob.Id == job.Id)
                .ExecuteDelete();
        }
    }
   [Fact]
public void StateTransitions_ShouldPersistAcrossDbContexts()
{
    var options = TestDatabase.CreateOptions();

    var job = new Job("Persistence State Transition Test");

    try
    {
        // 1. Görevi PostgreSQL'e kaydet.
        using (var context = new SentinelDbContext(options))
        {
            var repository = new PostgresJobRepository(context);
            repository.Add(job);
        }

        // 2. Farklı bir DbContext ile görevi başlat.
        using (var context = new SentinelDbContext(options))
        {
            var service = new JobService(
                new PostgresJobRepository(context));

            var result = service.Start(job.Id);

            Assert.Equal(
                JobOperationStatus.Success,
                result.Status);
        }

        // 3. Yeni bir DbContext ile Running durumunu doğrula.
        using (var context = new SentinelDbContext(options))
        {
            var repository = new PostgresJobRepository(context);
            var storedJob = repository.GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Running, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
        }

        // 4. Başka bir DbContext ile görevi tamamla.
        using (var context = new SentinelDbContext(options))
        {
            var service = new JobService(
                new PostgresJobRepository(context));

            var result = service.Complete(job.Id);

            Assert.Equal(
                JobOperationStatus.Success,
                result.Status);
        }

        // 5. Son DbContext ile Completed durumunu doğrula.
        using (var context = new SentinelDbContext(options))
        {
            var repository = new PostgresJobRepository(context);
            var storedJob = repository.GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Completed, storedJob.Status);
            Assert.NotNull(storedJob.CompletedAtUtc);
        }
    }
    finally
    {
        // Test verisini temizle.
        using var cleanupContext = new SentinelDbContext(options);

        cleanupContext.Jobs
            .Where(x => x.Id == job.Id)
            .ExecuteDelete();
    }
}
    [Fact]
    public void FailedOperation_ShouldNotLeakChangesIntoLaterSave()
    {
        var options = TestDatabase.CreateOptions();

        var job = new Job("Failed Operation Isolation Test");
        var unrelatedJob = new Job("Unrelated Job");

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);

                repository.Add(job);

                // İşlem nesneyi değiştiriyor fakat başarısız sonuç dönüyor.
                var result = repository.TryExecute(job.Id, currentJob =>
                {
                    currentJob.Start();

                    return new JobOperationResult(
                        JobOperationStatus.InvalidState);
                });

                Assert.Equal(
                    JobOperationStatus.InvalidState,
                    result.Status);

                repository.Add(unrelatedJob);

                // Önceki başarısız işlem veritabanına sızmamalı.
            }

            using (var verificationContext = new SentinelDbContext(options))
            {
                var repository =
                    new PostgresJobRepository(verificationContext);

                var storedJob = repository.GetById(job.Id);

                Assert.NotNull(storedJob);
                Assert.Equal(JobStatus.Pending, storedJob.Status);
                Assert.Null(storedJob.StartedAtUtc);
            }
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(x =>
                    x.Id == job.Id ||
                    x.Id == unrelatedJob.Id)
                .ExecuteDelete();
        }
    }
    [Fact]
    public async Task ConcurrentStart_ShouldAllowOnlyOneSuccessfulTransition()
    {
        var options = TestDatabase.CreateOptions();

        var job = new Job("Concurrent Start Test");

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                new PostgresJobRepository(context).Add(job);
            }

            using var startGate = new ManualResetEventSlim(false);
            using var readyGate = new CountdownEvent(2);

            Task<JobOperationResult> StartTask() => Task.Run(() =>
            {
                using var context = new SentinelDbContext(options);
                var service = new JobService(
                    new PostgresJobRepository(context));

                readyGate.Signal();
                startGate.Wait();

                return service.Start(job.Id);
            });

            var firstTask = StartTask();
            var secondTask = StartTask();

            try
            {
                Assert.True(
                    readyGate.Wait(TimeSpan.FromSeconds(10)),
                    "Both workers should be ready.");
            }
            finally
            {
                startGate.Set();
            }

            var results = await Task.WhenAll(firstTask, secondTask);

            Assert.Single(
                results,
                result => result.Status == JobOperationStatus.Success);

            Assert.Single(
                results,
                result => result.Status == JobOperationStatus.InvalidState);

            using var verificationContext = new SentinelDbContext(options);
            var storedJob = new PostgresJobRepository(verificationContext)
                .GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Running, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDelete();
        }
    }


    [Fact]
    public void ClaimNextPendingJob_ShouldPersistRunningState()
    {
        var options = TestDatabase.CreateOptions();
        var job = new Job("Claim Persistence Test");

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                new PostgresJobRepository(context).Add(job);
            }

            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);

                var claimed = repository.TryClaimNextPendingJob();

                Assert.NotNull(claimed);
                Assert.Equal(job.Id, claimed.Id);
                Assert.Equal(JobStatus.Running, claimed.Status);
                Assert.NotNull(claimed.StartedAtUtc);
            }

            using var verificationContext =
                new SentinelDbContext(options);

            var storedJob = new PostgresJobRepository(
                verificationContext).GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Running, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDelete();
        }
    }

    [Fact]
    public void ClaimNextPendingJob_EmptyQueue_ShouldReturnNull()
    {
        var options = TestDatabase.CreateOptions();

        using var context = new SentinelDbContext(options);

        var repository = new PostgresJobRepository(context);

        Assert.Null(repository.TryClaimNextPendingJob());
    }

    [Fact]
    public void ClaimNextPendingJob_ShouldReturnOldestPendingJob()
    {
        var options = TestDatabase.CreateOptions();

        var first = new Job("FIFO First Job");
        var second = new Job("FIFO Second Job");

        var ids = new[] { first.Id, second.Id };

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);

                repository.Add(second);
                repository.Add(first);
            }

            using var claimContext = new SentinelDbContext(options);

            var expectedId = claimContext.Jobs
                .AsNoTracking()
                .Where(job => ids.Contains(job.Id))
                .OrderBy(job => job.CreatedAtUtc)
                .ThenBy(job => job.Id)
                .Select(job => job.Id)
                .First();

            var claimed = new PostgresJobRepository(
                claimContext).TryClaimNextPendingJob();

            Assert.NotNull(claimed);
            Assert.Equal(expectedId, claimed.Id);
            Assert.Equal(JobStatus.Running, claimed.Status);
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(job => ids.Contains(job.Id))
                .ExecuteDelete();
        }
    }

    [Fact]
    public void ClaimNextPendingJob_ShouldSkipNonPendingJobs()
    {
        var options = TestDatabase.CreateOptions();

        var running = new Job("Running Job");
        running.Start();

        var completed = new Job("Completed Job");
        completed.Start();
        completed.Complete();

        var failed = new Job("Failed Job");
        failed.Start();
        failed.Fail();

        var cancelled = new Job("Cancelled Job");
        cancelled.Cancel();

        var pending = new Job("Pending Job");

        var jobs = new[]
        {
        running,
        completed,
        failed,
        cancelled,
        pending
    };

        var ids = jobs.Select(job => job.Id).ToArray();

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                var repository = new PostgresJobRepository(context);

                foreach (var job in jobs)
                {
                    repository.Add(job);
                }
            }

            using var claimContext = new SentinelDbContext(options);

            var claimRepository =
                new PostgresJobRepository(claimContext);

            var claimed = claimRepository.TryClaimNextPendingJob();

            Assert.NotNull(claimed);
            Assert.Equal(pending.Id, claimed.Id);
            Assert.Equal(JobStatus.Running, claimed.Status);

            Assert.Null(claimRepository.TryClaimNextPendingJob());
        }
        finally
        {
            using var cleanupContext = new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(job => ids.Contains(job.Id))
                .ExecuteDelete();
        }
    }


    [Fact]
    public async Task ConcurrentClaim_ShouldAllowOnlyOneWorkerToClaimJob()
    {
        var options = TestDatabase.CreateOptions();
        var job = new Job("Concurrent PostgreSQL Claim");

        const int workerCount = 20;

        try
        {
            using (var context = new SentinelDbContext(options))
            {
                new PostgresJobRepository(context).Add(job);
            }

            using var startGate = new ManualResetEventSlim(false);
            using var readyGate = new CountdownEvent(workerCount);

            var tasks = Enumerable.Range(0, workerCount)
                .Select(_ => Task.Factory.StartNew(
                    () =>
                    {
                        using var context =
                            new SentinelDbContext(options);

                        var repository =
                            new PostgresJobRepository(context);

                        readyGate.Signal();
                        startGate.Wait();

                        return repository.TryClaimNextPendingJob();
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default))
                .ToArray();

            bool allReady;

            try
            {
                allReady = readyGate.Wait(
                    TimeSpan.FromSeconds(30));
            }
            finally
            {
                startGate.Set();
            }

            var results = await Task.WhenAll(tasks);

            Assert.True(allReady, "Workers were not ready in time.");

            var claimed = Assert.Single(results.OfType<Job>());

            Assert.Equal(job.Id, claimed.Id);
            Assert.Equal(JobStatus.Running, claimed.Status);

            Assert.Equal(
                workerCount - 1,
                results.Count(result => result is null));

            using var verificationContext =
                new SentinelDbContext(options);

            var storedJob = new PostgresJobRepository(
                verificationContext).GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Running, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
        }
        finally
        {
            using var cleanupContext =
                new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDelete();
        }
    }

    [Fact]
    public async Task ClaimNextPendingJob_ShouldSkipLockedRow()
    {
        var options = TestDatabase.CreateOptions();

        var first = new Job("Locked Job A");
        var second = new Job("Locked Job B");

        var ids = new[] { first.Id, second.Id };

        try
        {

            using (var context = new SentinelDbContext(options))
            {
                var setupRepository =
                    new PostgresJobRepository(context);

                setupRepository.Add(first);
                setupRepository.Add(second);
            }


            using var lockContext =
                new SentinelDbContext(options);

            var orderedIds = lockContext.Jobs
                .AsNoTracking()
                .Where(job => ids.Contains(job.Id))
                .OrderBy(job => job.CreatedAtUtc)
                .ThenBy(job => job.Id)
                .Select(job => job.Id)
                .ToArray();

            using var transaction =
                lockContext.Database.BeginTransaction();

            var lockedJob = lockContext.Jobs
                .FromSqlInterpolated(
                    $"SELECT * FROM jobs WHERE id = {orderedIds[0]} FOR UPDATE")
                .AsEnumerable()
                .Single();

            Assert.Equal(JobStatus.Pending, lockedJob.Status);

            var claimTask = Task.Run(() =>
            {
                using var claimContext =
                    new SentinelDbContext(options);

                claimContext.Database.SetCommandTimeout(5);

                return new PostgresJobRepository(claimContext)
                    .TryClaimNextPendingJob();
            });

            var claimed = await claimTask;

            Assert.NotNull(claimed);
            Assert.Equal(orderedIds[1], claimed.Id);
            Assert.Equal(JobStatus.Running, claimed.Status);

            transaction.Rollback();

            using var verificationContext =
                new SentinelDbContext(options);

            var repository =
                new PostgresJobRepository(verificationContext);

            var skippedJob = repository.GetById(orderedIds[0]);

            Assert.NotNull(skippedJob);
            Assert.Equal(JobStatus.Pending, skippedJob.Status);
            Assert.Null(skippedJob.StartedAtUtc);

            var nextClaimed = repository.TryClaimNextPendingJob();

            Assert.NotNull(nextClaimed);
            Assert.Equal(orderedIds[0], nextClaimed.Id);
        }
        finally
        {
            using var cleanupContext =
                new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(job => ids.Contains(job.Id))
                .ExecuteDelete();
        }
    }


    [Fact]
    public void FailJob_ShouldPersistFailedStateAcrossDbContexts()
    {
        var options = TestDatabase.CreateOptions();

        var job = new Job("Failure Persistence Test");

        try
        {
            using (var setupContext = new SentinelDbContext(options))
            {
                var setupRepository =
                    new PostgresJobRepository(setupContext);

                setupRepository.Add(job);
            }

            using (var startContext = new SentinelDbContext(options))
            {
                var startService = new JobService(
                    new PostgresJobRepository(startContext));

                var startResult = startService.Start(job.Id);

                Assert.Equal(
                    JobOperationStatus.Success,
                    startResult.Status);
            }

            using (var failContext = new SentinelDbContext(options))
            {
                var failService = new JobService(
                    new PostgresJobRepository(failContext));

                var failResult = failService.Fail(job.Id);

                Assert.Equal(
                    JobOperationStatus.Success,
                    failResult.Status);
            }

            using var verificationContext =
                new SentinelDbContext(options);

            var verificationRepository =
                new PostgresJobRepository(verificationContext);

            var storedJob =
                verificationRepository.GetById(job.Id);

            Assert.NotNull(storedJob);
            Assert.Equal(JobStatus.Failed, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
            Assert.NotNull(storedJob.CompletedAtUtc);

            Assert.True(
                storedJob.CompletedAtUtc.Value >=
                storedJob.StartedAtUtc.Value);
        }
        finally
        {
            using var cleanupContext =
                new SentinelDbContext(options);

            cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDelete();
        }
    }


}
