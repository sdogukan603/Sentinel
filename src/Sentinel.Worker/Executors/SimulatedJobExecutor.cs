
using Sentinel.Core.Entities;
using Sentinel.Core.Interfaces;

namespace Sentinel.Worker.Executors;

public sealed class SimulatedJobExecutor(
    ILogger<SimulatedJobExecutor> logger) : IJobExecutor
{
    public async Task ExecuteAsync(
        Job job,
        CancellationToken cancellationToken)
    {
        // Null bir Job nesnesini yürütmeye çalýþmanýn
        // hiçbir mantýðý yok amýna koyayým.
        // Hatalý girdiyi execution baþlamadan reddet.
        ArgumentNullException.ThrowIfNull(job);

        // Host zaten kapanýyorsa yeni bir execution baþlatma.
        // Kapanmak üzere olan servise iþ yaptýrýp
        // yarým býrakmanýn hiçbir anlamý yok.
        cancellationToken.ThrowIfCancellationRequested();

        logger.LogInformation(
            "Executing job {JobId}: {JobName}",
            job.Id,
            job.Name);

        // Þimdilik gerçek bir test veya iþlem yürütmüyoruz.
        // Ýki saniyelik gecikmeyle execution sürecini
        // kontrollü olarak simüle ediyoruz.
        //
        // Sakýn Thread.Sleep kullanma.
        // Gereksiz yere thread'i bloke edip
        // thread pool'un anasýný aðlatma.
        //
        // Task.Delay cancellation token'ý destekler ve
        // bekleme sýrasýnda thread'i iþgal etmez.
        await Task.Delay(
            TimeSpan.FromSeconds(2),
            cancellationToken);

        // KONTROLLÜ FAILURE SIMULATION
        //
        // [FAIL] ile baþlayan iþler bilerek exception üretir.
        // Amacýmýz Worker'ýn exception yakalama ve
        // Running -> Failed geçiþini doðrulamaktýr.
        //
        // Burada rastgele exception üretmeye kalkma.
        // Deterministik test mekanizmasýnýn içine sýçarsýn.
        // Ayný girdi her seferinde ayný davranýþý üretmeli.
        //
        // Bu isim tabanlý kontrol geçici bir test mekanizmasýdýr.
        // Gerçek executor implementasyonunda kaldýrýlacaktýr.
        if (job.Name.StartsWith(
                "[FAIL]",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Simulated execution failure for job {job.Id}.");
        }

        // Bu noktaya ulaþtýysak simüle edilen execution
        // exception üretmeden tamamlanmýþtýr.
        //
        // DÝKKAT:
        // Burada job.Complete() çaðýrma amýna koyayým.
        // Executor'ýn görevi iþi yürütmektir.
        // Lifecycle ve persistence yönetimi Worker'a aittir.
        //
        // Sorumluluklarý birbirine karýþtýrýrsan
        // abstraction katmanýný sikmiþ olursun.
        logger.LogInformation(
            "Job execution finished. JobId: {JobId}",
            job.Id);
    }
}
