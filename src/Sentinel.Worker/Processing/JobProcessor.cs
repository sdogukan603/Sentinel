
using Sentinel.Core.Entities;
using Sentinel.Core.Interfaces;
using Sentinel.Core.Results;
using Sentinel.Core.Services;

namespace Sentinel.Worker.Processing;

public sealed class JobProcessor(
    ILogger<JobProcessor> logger,
    IServiceScopeFactory scopeFactory)
{
    public async Task<bool> ProcessNextJobAsync(
        CancellationToken cancellationToken)
    {
        // ==================================================
        // AÞAMA 0: CANCELLATION KONTROLÜ
        // ==================================================
        //
        // Host kapanmaya baþlamýþsa yeni iþ sahiplenme.
        // Daha yürütmeye baþlamadan yarým býrakacaðýmýz
        // iþleri Running durumuna geçirip kuyruðun
        // anasýný aðlatmanýn hiçbir anlamý yok.
        cancellationToken.ThrowIfCancellationRequested();

        Job? job;

        // ==================================================
        // AÞAMA 1: ATOMÝK JOB CLAIM
        // ==================================================
        //
        // Claim iþlemi kendi baðýmsýz scope'u içerisinde
        // gerçekleþtirilir.
        //
        // PostgreSQL repository katmaný transaction ve
        // FOR UPDATE SKIP LOCKED mekanizmasýný kullanýr.
        //
        // Sakýn burada GetAll() çaðýrýp Pending durumundaki
        // ilk iþi seçmeye kalkma amýna koyayým.
        //
        // Birden fazla Worker ayný anda çalýþýrken ayný
        // iþi sahiplenebilir. Bu da duplicate execution
        // problemine neden olur.
        //
        // Claim iþleminin atomik olmasý sistemin temel
        // concurrency garantilerinden biridir.
        using (var claimScope = scopeFactory.CreateScope())
        {
            var jobService = claimScope.ServiceProvider
                .GetRequiredService<JobService>();

            job = jobService.TryClaimNextPendingJob();
        }

        if (job is null)
        {
            // Kuyruk boþsa false döndür.
            //
            // Boþ kuyruk bir sistem arýzasý deðildir.
            // Exception fýrlatýp veya Error loglayýp
            // gözlemleme altyapýsýnýn içine sýçma.
            logger.LogDebug("No pending jobs available.");

            return false;
        }

        logger.LogInformation(
            "Job claimed successfully. " +
            "JobId: {JobId}, Name: {JobName}",
            job.Id,
            job.Name);

        // ==================================================
        // AÞAMA 2: EXECUTION
        // ==================================================
        //
        // Claim scope'u artýk dispose edildi.
        // Execution boyunca claim transaction'ý açýk deðil.
        //
        // Uzun süren iþler sýrasýnda gereksiz transaction
        // veya satýr kilidi tutarak PostgreSQL'in
        // anasýný aðlatmayacaðýz.
        //
        // Executor yalnýzca iþi yürütmekle sorumludur.
        // Lifecycle yönetimi JobProcessor'a aittir.
        Exception? executionException = null;

        using (var executionScope = scopeFactory.CreateScope())
        {
            var executor = executionScope.ServiceProvider
                .GetRequiredService<IJobExecutor>();

            try
            {
                await executor.ExecuteAsync(
                    job,
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                // Cancellation ile execution failure
                // ayný siktiðimin þeyleri deðildir.
                //
                // Host kapanýrken yarýda kesilen bir iþin
                // gerçek sonucunu henüz bilmiyoruz.
                //
                // Bu nedenle iþi Failed olarak iþaretlemiyoruz.
                // Þimdilik Running durumunda kalacak.
                //
                // TODO: Lease expiration ve crash recovery
                // mekanizmalarý bu durumu yönetecek.
                logger.LogWarning(
                    "Job execution interrupted by shutdown. " +
                    "JobId: {JobId}",
                    job.Id);

                throw;
            }
            catch (Exception exception)
            {
                // Executor kaynaklý hata izole edilir.
                //
                // Tek bir iþin baþarýsýz olmasý bütün
                // execution motorunu öldürmemelidir.
                executionException = exception;

                logger.LogError(
                    exception,
                    "Job execution failed. JobId: {JobId}",
                    job.Id);
            }
        }

        // ==================================================
        // AÞAMA 3: FINALIZATION
        // ==================================================
        //
        // Yeni scope ve yeni DbContext kullanýyoruz.
        //
        // Claim sýrasýnda elde edilen entity artýk
        // veritabanýnýn güncel durumunu temsil etmeyebilir.
        //
        // Eski entity'yi doðrudan attach edip kafana göre
        // UPDATE atarak concurrency korumasýný sikme.
        //
        // JobService üzerinden güncel durum kontrolü
        // ve transaction tabanlý state transition yapýlýr.
        using var finalizationScope =
            scopeFactory.CreateScope();

        var finalizationService = finalizationScope
            .ServiceProvider
            .GetRequiredService<JobService>();

        // KRÝTÝK MÝMARÝ KURAL:
        //
        // Finalization, executor try-catch bloðunun
        // kesinlikle dýþýnda kalmalýdýr.
        //
        // Ýþ baþarýyla yürütülmüþ olabilir fakat
        // PostgreSQL baðlantýsý sonuç kaydedilirken
        // kopmuþ olabilir.
        //
        // Bu durumda Complete() exception'ýný yakalayýp
        // Fail() çaðýrýrsan execution sonucunun
        // doðruluðunun içine sýçmýþ olursun.
        //
        // Execution failure ve persistence failure
        // birbirinden tamamen farklý hata kategorileridir.
        var result = executionException is null
            ? finalizationService.Complete(job.Id)
            : finalizationService.Fail(job.Id);

        if (result.Status != JobOperationStatus.Success)
        {
            // Ýþin mevcut durumu finalization iþlemine
            // izin vermiyor veya iþ artýk bulunamýyor.
            //
            // Baþarýsýz bir state transition'ý baþarýlý
            // gibi loglayýp operatöre yalan söyleme.
            logger.LogError(
                "Job finalization rejected. " +
                "JobId: {JobId}, Result: {Result}",
                job.Id,
                result.Status);

            return true;
        }

        logger.LogInformation(
            "Job finalized successfully. " +
            "JobId: {JobId}, Status: {Status}",
            job.Id,
            result.Job?.Status);

        // true: Kuyruktan bir iþ sahiplenildi ve
        // iþleme giriþiminde bulunuldu.
        //
        // DÝKKAT:
        // true dönmesi iþin Completed olduðu anlamýna
        // gelmez amýna koyayým.
        //
        // Ýþ Failed olabilir veya finalization iþlemi
        // geçersiz durum nedeniyle reddedilmiþ olabilir.
        //
        // false yalnýzca kuyruðun boþ olduðunu belirtir.
        return true;
    }
}
