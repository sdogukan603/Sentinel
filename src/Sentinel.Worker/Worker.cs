
using Sentinel.Worker.Processing;

namespace Sentinel.Worker;

public sealed class Worker(
    ILogger<Worker> logger,
    JobProcessor jobProcessor) : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation("SENTINEL Worker started.");

        // ==================================================
        // POLLING MEKANÝZMASI
        // ==================================================
        //
        // Kuyruðu beþ saniyede bir kontrol ediyoruz.
        // Kontrolsüz bir while döngüsüyle PostgreSQL'e
        // saniyede binlerce sorgu atýp veritabanýnýn
        // anasýný aðlatmanýn hiçbir anlamý yok.
        //
        // PeriodicTimer asenkron bekleme saðlar.
        // Bekleme sýrasýnda thread'i bloke etmez.
        //
        // TODO: Polling interval konfigürasyona taþýnacak.
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(5));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    // ======================================
                    // EXECUTION DELEGATION
                    // ======================================
                    //
                    // Worker zamanlamadan sorumludur.
                    // JobProcessor execution'dan sorumludur.
                    //
                    // Claim, execution ve finalization
                    // mantýðýný tekrar buraya yazýp
                    // mimarinin içine sýçma amýna koyayým.
                    //
                    // Execution pipeline tek bir yerde
                    // bulunmalý ve baðýmsýz test edilebilmelidir.
                    //
                    // Await sayesinde bu Worker önceki iþi
                    // bitirmeden yeni bir iþ sahiplenmez.
                    //
                    // Sakýn await'i kaldýrýp kontrolsüz
                    // fire-and-forget execution baþlatma.
                    // Exception yönetimini ve shutdown
                    // mekanizmasýný sikmiþ olursun.
                    await jobProcessor.ProcessNextJobAsync(
                        stoppingToken);
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    // Host kapanýyor.
                    // Bu bir execution failure deðildir.
                    // Normal cancellation sinyalidir.
                    break;
                }
                catch (Exception exception)
                {
                    // ======================================
                    // WORKER FAULT ISOLATION
                    // ======================================
                    //
                    // JobProcessor tarafýndan dýþarýya
                    // iletilen altyapý hatalarýný yakala.
                    //
                    // PostgreSQL baðlantýsý kopabilir,
                    // DI çözümlemesi baþarýsýz olabilir
                    // veya finalization iþlemi patlayabilir.
                    //
                    // Tek bir operasyon yüzünden bütün
                    // Worker servisini öldürmenin hiçbir
                    // siktiðimin mantýðý yok.
                    //
                    // DÝKKAT:
                    // Exception yakalamak recovery deðildir.
                    // Sahiplenilmiþ iþler Running durumunda
                    // mahsur kalabilir.
                    //
                    // Lease ve crash recovery mekanizmalarý
                    // ileride bu problemi ele alacak.
                    logger.LogError(
                        exception,
                        "An error occurred during the worker cycle.");
                }
            }
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // PeriodicTimer beklerken host kapatýlmýþtýr.
            // Normal shutdown için Error log üretip
            // operatörün kafasýný sikmeye gerek yok.
        }

        logger.LogInformation("SENTINEL Worker stopped.");
    }
}
