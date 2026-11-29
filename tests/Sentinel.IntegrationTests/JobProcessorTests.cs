
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sentinel.Core.Entities;
using Sentinel.Core.Enums;
using Sentinel.Core.Interfaces;
using Sentinel.Core.Services;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Repositories;
using Sentinel.Worker.Processing;
using Xunit;

namespace Sentinel.IntegrationTests;

[Collection("PostgreSQL")]
public sealed class JobProcessorTests
{
    [Fact]
    public async Task ProcessNextJob_SuccessfulExecution_ShouldCompleteJob()
    {
        var options = TestDatabase.CreateOptions();

        var services = new ServiceCollection();

        services.AddLogging();

        services.AddScoped<SentinelDbContext>(
            _ => new SentinelDbContext(options));

        services.AddScoped<IJobRepository, PostgresJobRepository>();
        services.AddScoped<JobService>();
        services.AddScoped<IJobExecutor, SuccessfulExecutor>();
        services.AddSingleton<JobProcessor>();

        // Scope validation açýk olmalý.
        //
        // Singleton içerisine yanlýþlýkla scoped dependency
        // enjekte edilirse test sýrasýnda yakalayalým.
        // Hatalý DI mimarisini production ortamýna taþýyýp
        // sistemin anasýný aðlatmanýn anlamý yok.
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        var job = new Job("Automated Successful Execution Test");

        try
        {
            using (var setupContext = new SentinelDbContext(options))
            {
                // Processor kuyruktaki en eski Pending iþi alýr.
                // Önceden kalmýþ Pending iþler varsa testimizin
                // hangi iþi iþleyeceði belirsiz hale gelir.
                //
                // Baþka iþlerin içine sýçýp onlarý silmek yerine
                // test ön koþulunu açýkça doðruluyoruz.
                Assert.False(
                    await setupContext.Jobs.AnyAsync(
                        x => x.Status == JobStatus.Pending),
                    "Test database must not contain pending jobs.");

                var repository =
                    new PostgresJobRepository(setupContext);

                repository.Add(job);
            }

            var processor =
                provider.GetRequiredService<JobProcessor>();

            // Worker baþlatmýyoruz.
            // Beþ saniyelik polling süresini beklemiyoruz.
            //
            // Test etmek istediðimiz þey zamanlayýcý deðil,
            // execution orchestration mekanizmasýdýr.
            var processed = await processor.ProcessNextJobAsync(
                CancellationToken.None);

            Assert.True(processed);

            // DÝKKAT:
            // processed == true olmasý iþin baþarýyla
            // tamamlandýðý anlamýna gelmez amýna koyayým.
            //
            // Gerçek sonucu baðýmsýz DbContext üzerinden
            // PostgreSQL'den okuyarak doðrulamak zorundayýz.
            using var verificationContext =
                new SentinelDbContext(options);

            var storedJob = await verificationContext.Jobs
                .AsNoTracking()
                .SingleAsync(x => x.Id == job.Id);

            Assert.Equal(JobStatus.Completed, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
            Assert.NotNull(storedJob.CompletedAtUtc);

            Assert.True(
                storedJob.CompletedAtUtc.Value >=
                storedJob.StartedAtUtc.Value);
        }
        finally
        {
            // Test baþarýsýz olsa bile oluþturduðumuz
            // kaydý temizlemek zorundayýz.
            //
            // Sakýn bütün jobs tablosunu silmeye kalkma.
            // Yalnýzca bu testin oluþturduðu kaydý temizle.
            // Diðer testlerin verilerinin içine sýçma.
            using var cleanupContext =
                new SentinelDbContext(options);

            await cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ProcessNextJob_FailedExecution_ShouldFailJob()
    {
        var options = TestDatabase.CreateOptions();

        var services = new ServiceCollection();

        services.AddLogging();

        services.AddScoped<SentinelDbContext>(
            _ => new SentinelDbContext(options));

        services.AddScoped<IJobRepository, PostgresJobRepository>();
        services.AddScoped<JobService>();
        services.AddScoped<IJobExecutor, FailingExecutor>();
        services.AddSingleton<JobProcessor>();

        // DI lifetime doðrulamalarýný kapatma.
        // Singleton içerisine scoped dependency sokup
        // uygulamanýn dependency yönetiminin anasýný sikme.
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        var job = new Job("Automated Failed Execution Test");

        try
        {
            using (var setupContext = new SentinelDbContext(options))
            {
                // Test kuyruðunda baþka Pending iþler varsa
                // processor yanlýþ iþi sahiplenebilir.
                //
                // Böyle bir durumda bütün tabloyu silip
                // veritabanýnýn içine sýçmak yerine
                // testin ön koþulunu doðruluyoruz.
                Assert.False(
                    await setupContext.Jobs.AnyAsync(
                        x => x.Status == JobStatus.Pending),
                    "Test database must not contain pending jobs.");

                var repository =
                    new PostgresJobRepository(setupContext);

                repository.Add(job);
            }

            var processor =
                provider.GetRequiredService<JobProcessor>();

            // Executor bilerek exception fýrlatacak.
            //
            // Bu exception JobProcessor tarafýndan
            // yakalanmalý ve Failed state transition
            // gerçekleþtirilmelidir.
            //
            // Exception buraya kadar ulaþýrsa test baþarýsýz
            // olacaktýr. Beklediðimiz davranýþ bu deðil.
            var processed = await processor.ProcessNextJobAsync(
                CancellationToken.None);

            // true, iþin sahiplenildiðini ifade eder.
            // Ýþin baþarýlý olduðunu ifade etmez.
            // Bu iki kavramý birbirine karýþtýrma amýna koyayým.
            Assert.True(processed);

            // Baðýmsýz DbContext kullanýyoruz.
            //
            // Change tracker içerisindeki entity durumuna
            // bakýp persistence doðrulamasý yaptýðýný sanma.
            // Gerçek sonucu PostgreSQL'den okumak zorundayýz.
            using var verificationContext =
                new SentinelDbContext(options);

            var storedJob = await verificationContext.Jobs
                .AsNoTracking()
                .SingleAsync(x => x.Id == job.Id);

            Assert.Equal(JobStatus.Failed, storedJob.Status);
            Assert.NotNull(storedJob.StartedAtUtc);
            Assert.NotNull(storedJob.CompletedAtUtc);

            // Baþarýsýz iþler de terminal state'e ulaþýr.
            // Bu nedenle tamamlanma timestamp'i bulunmalýdýr.
            //
            // CompletedAtUtc ismi yalnýzca baþarýlý iþleri
            // temsil etmiyor; iþin sonuçlandýrýldýðý zamaný
            // temsil ediyor.
            Assert.True(
                storedJob.CompletedAtUtc.Value >=
                storedJob.StartedAtUtc.Value);
        }
        finally
        {
            // Test patlasa bile kendi oluþturduðumuz kaydý
            // temizlemek zorundayýz.
            //
            // WHERE koþulunu kaldýrýp diðer testlerin
            // verilerinin anasýný aðlatma.
            using var cleanupContext =
                new SentinelDbContext(options);

            await cleanupContext.Jobs
                .Where(x => x.Id == job.Id)
                .ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task ProcessNextJob_ExecutionFailure_ShouldNotPreventSubsequentJobs()
    {
        var options = TestDatabase.CreateOptions();

        var services = new ServiceCollection();

        services.AddLogging();

        services.AddScoped<SentinelDbContext>(
            _ => new SentinelDbContext(options));

        services.AddScoped<IJobRepository, PostgresJobRepository>();
        services.AddScoped<JobService>();
        services.AddScoped<IJobExecutor, ConditionalExecutor>();
        services.AddSingleton<JobProcessor>();

        // Her zamanki gibi DI doðrulamalarýný açýk tutuyoruz.
        // Lifetime uyuþmazlýklarýnýn production ortamýnda
        // sistemin anasýný aðlatmasýný istemiyoruz.
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        // Üç farklý execution senaryosu oluþturuyoruz.
        //
        // Job 1: Baþarýlý.
        // Job 2: Bilerek baþarýsýz.
        // Job 3: Baþarýlý.
        //
        // Ýkinci iþin baþarýsýzlýðý üçüncü iþin
        // yürütülmesini kesinlikle engellememelidir.
        var jobs = new[]
        {
            new Job("Isolation Test - Before"),
            new Job("[FAIL] Isolation Test - Exception"),
            new Job("Isolation Test - After")
        };

        var jobIds = jobs.Select(x => x.Id).ToArray();

        try
        {
            using (var setupContext = new SentinelDbContext(options))
            {
                // Kuyrukta baþka Pending iþler bulunmamalý.
                //
                // Processor yanlýþ iþi sahiplenirse testin
                // deterministik davranýþýnýn anasýný sikeriz.
                //
                // Baþka kayýtlarý silmek yerine ön koþulu doðrula.
                Assert.False(
                    await setupContext.Jobs.AnyAsync(
                        x => x.Status == JobStatus.Pending),
                    "Test database must not contain pending jobs.");
            }

            var processor =
                provider.GetRequiredService<JobProcessor>();

            foreach (var job in jobs)
            {
                // Ýþleri sýrayla ekleyip iþliyoruz.
                //
                // Burada FIFO algoritmasýný deðil, execution
                // hatalarýnýn izolasyonunu test ediyoruz.
                //
                // Timestamp sýralamasý gibi ilgisiz deðiþkenleri
                // teste dahil edip ortalýðýn içine sýçma.
                using (var setupContext = new SentinelDbContext(options))
                {
                    var repository =
                        new PostgresJobRepository(setupContext);

                    repository.Add(job);
                }

                // Bütün iþler ayný JobProcessor instance'ý
                // tarafýndan iþleniyor.
                //
                // Ýkinci iþ bilerek baþarýsýz olacak.
                // Buna raðmen üçüncü iþin yürütülmesi gerekiyor.
                //
                // Herhangi bir execution exception dýþarý
                // sýzarsa test baþarýsýz olacaktýr.
                var processed = await processor.ProcessNextJobAsync(
                    CancellationToken.None);

                Assert.True(processed);
            }

            // Üç iþin de gerçek durumunu baðýmsýz bir
            // DbContext üzerinden PostgreSQL'den okuyoruz.
            //
            // Bellekteki entity nesnelerine bakýp persistence
            // doðrulamasý yaptýðýný sanma amýna koyayým.
            using var verificationContext =
                new SentinelDbContext(options);

            var storedJobs = await verificationContext.Jobs
                .AsNoTracking()
                .Where(x => jobIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id);

            Assert.Equal(3, storedJobs.Count);

            // KRÝTÝK DOÐRULAMA
            //
            // Bir iþin baþarýsýz olmasý bütün execution
            // pipeline'ýnýn anasýný sikmemelidir.
            //
            // Gerçek sonuçlarý PostgreSQL üzerinden doðrula.
            Assert.Equal(
                JobStatus.Completed,
                storedJobs[jobs[0].Id].Status);

            Assert.Equal(
                JobStatus.Failed,
                storedJobs[jobs[1].Id].Status);

            Assert.Equal(
                JobStatus.Completed,
                storedJobs[jobs[2].Id].Status);

            // Baþarýlý veya baþarýsýz olmasý fark etmeksizin
            // her iþ terminal state'e ulaþmýþ olmalýdýr.
            //
            // Timestamp alanlarýnýn tutarlýlýðýný da
            // her iþ için ayrý ayrý kontrol ediyoruz.
            foreach (var storedJob in storedJobs.Values)
            {
                Assert.NotNull(storedJob.StartedAtUtc);
                Assert.NotNull(storedJob.CompletedAtUtc);

                Assert.True(
                    storedJob.CompletedAtUtc.Value >=
                    storedJob.StartedAtUtc.Value);
            }
        }
        finally
        {
            // Test baþarýsýz olsa bile kendi kayýtlarýmýzý
            // temizlemek zorundayýz.
            //
            // WHERE koþulunu kaldýrýp bütün veritabanýnýn
            // anasýný aðlatma.
            //
            // Yalnýzca bu test tarafýndan oluþturulan
            // üç kaydýn silinmesine izin veriyoruz.
            using var cleanupContext =
                new SentinelDbContext(options);

            await cleanupContext.Jobs
                .Where(x => jobIds.Contains(x.Id))
                .ExecuteDeleteAsync();
        }
    }

    private sealed class SuccessfulExecutor : IJobExecutor
    {
        public Task ExecuteAsync(
            Job job,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(job);

            cancellationToken.ThrowIfCancellationRequested();

            // Bu executor deterministik olarak baþarýlýdýr.
            //
            // Gerçek execution davranýþýný simüle etmek için
            // iki saniye beklememize gerek yok.
            //
            // Test paketini gereksiz Task.Delay çaðrýlarýyla
            // doldurup regresyon süresinin anasýný aðlatma.
            return Task.CompletedTask;
        }
    }

    private sealed class FailingExecutor : IJobExecutor
    {
        public Task ExecuteAsync(
            Job job,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(job);

            cancellationToken.ThrowIfCancellationRequested();

            // KONTROLLÜ HATA ENJEKSÝYONU
            //
            // Bu executor'ýn baþarýsýz olmasý bir bug deðil,
            // testin doðrudan amacýdýr.
            //
            // Rastgele exception üretip deterministik
            // test davranýþýnýn içine sýçma.
            //
            // Task.FromException kullanarak faulted Task
            // döndürüyoruz. Böylece JobProcessor'ýn await
            // sýrasýnda oluþan execution hatasýný doðru
            // þekilde yakaladýðýný doðrulayacaðýz.
            return Task.FromException(
                new InvalidOperationException(
                    "Intentional execution failure for integration test."));
        }
    }

    private sealed class ConditionalExecutor : IJobExecutor
    {
        public Task ExecuteAsync(
            Job job,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(job);

            cancellationToken.ThrowIfCancellationRequested();

            // DETERMINISTIC FAILURE INJECTION
            //
            // Yalnýzca [FAIL] öneki taþýyan iþler baþarýsýz olur.
            //
            // Rastgele exception üretip test paketinin
            // anasýný sikmenin hiçbir mühendislik deðeri yok.
            //
            // Ayný girdi her çalýþtýrmada ayný davranýþý
            // üretmelidir.
            if (job.Name.StartsWith(
                    "[FAIL]",
                    StringComparison.Ordinal))
            {
                return Task.FromException(
                    new InvalidOperationException(
                        "Intentional failure for isolation test."));
            }

            return Task.CompletedTask;
        }
    }
}
