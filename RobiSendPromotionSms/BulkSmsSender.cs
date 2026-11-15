using System.Diagnostics;
using System.Threading.Channels;

namespace RobiSendPromotionSms
{
    public class BulkSmsResult
    {
        public int Total { get; set; }
        public int Sent { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public int AlreadySentToday { get; set; }

        public int Batches { get; set; }

        public List<(string Msisdn, string Error)> Failures { get; } = new();
    }

    public class BulkSmsSender
    {
        public const int DefaultBatchSize = 1000000;
        public const int DefaultSmsPerSecond = 5;
        public const int DefaultWorkerCount = 30;

        public const int FailurePauseMs = 0;

        public static readonly TimeSpan DefaultBatchPause = TimeSpan.FromHours(2);

        private readonly SmsSender _sender;
        private readonly RobiDbContext _db;

        private int _sent;
        private int _failed;
        private long _pauseUntilMs;

        public BulkSmsSender(SmsSender sender, RobiDbContext db)
        {
            _sender = sender;
            _db = db;
        }

        public async Task<BulkSmsResult> SendToAllAsync(
            string message,
            string senderAddress = SmsSender.DefaultSenderAddress,
            int smsPerSecond = DefaultSmsPerSecond,
            int workerCount = DefaultWorkerCount,
            int batchSize = DefaultBatchSize,
            TimeSpan? batchPause = null,
            CancellationToken cancellationToken = default)
        {
            Console.WriteLine($"--------------------------- Application started ---------------------------");
            var allNumbers = await _db.GetNumbersByIdRangeAsync();
            var sentToday = await _db.GetNumbersSentTodayAsync();

            var numbers = allNumbers
                .Where(n => string.IsNullOrWhiteSpace(n) || !sentToday.Contains(SmsSender.NormalizeMsisdn(n)))
                .ToList();

            var result = new BulkSmsResult
            {
                Total = allNumbers.Count,
                AlreadySentToday = allNumbers.Count - numbers.Count
            };
            _sent = 0;
            _failed = 0;
            _pauseUntilMs = 0;

            Console.WriteLine($"{result.AlreadySentToday:N0} numbers already got sms today. Excluded.");
            Console.WriteLine($"Sending to {numbers.Count:N0} numbers with {workerCount} workers at {smsPerSecond} sms/sec...");

            var queue = Channel.CreateBounded<string>(smsPerSecond);
            var watch = Stopwatch.StartNew();

            using var reportCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var reporter = ReportProgressAsync(numbers.Count, watch, reportCts.Token);

            var producer = ProduceAsync(queue.Writer, numbers, result, smsPerSecond, batchSize, batchPause ?? DefaultBatchPause, cancellationToken);
            var workers = Enumerable.Range(1, workerCount)
                                    .Select(workerNo => RunWorkerAsync(workerNo, queue.Reader, message, senderAddress, result, cancellationToken))
                                    .ToList();

            await Task.WhenAll(workers.Append(producer));

            watch.Stop();
            reportCts.Cancel();
            try { await reporter; } catch (OperationCanceledException) { }

            result.Sent = _sent;
            result.Failed = _failed;

            Console.WriteLine($"Done: {result.Sent:N0} sent, {result.Failed:N0} failed, {result.Skipped:N0} skipped, {result.AlreadySentToday:N0} already sent today, in {Format(watch.Elapsed)}");
            Console.WriteLine($"--------------------------- Application Ended ---------------------------");
            return result;
        }

        private async Task ProduceAsync(
            ChannelWriter<string> writer,
            List<string> numbers,
            BulkSmsResult result,
            int smsPerSecond,
            int batchSize,
            TimeSpan batchPause,
            CancellationToken ct)
        {
            try
            {
                var secondStart = Environment.TickCount64;
                var queuedThisSecond = 0;
                var queuedInBatch = 0;
                var batchNo = 1;

                foreach (var number in numbers)
                {
                    if (string.IsNullOrWhiteSpace(number))
                    {
                        result.Skipped++;
                        continue;
                    }

                    if (batchSize > 0 && queuedInBatch == batchSize)
                    {
                        Console.WriteLine($"Batch {batchNo} completed. Pausing for {batchPause.TotalMinutes} minutes...");
                        await Task.Delay(batchPause, ct);
                        result.Batches++;
                        batchNo++;
                        queuedInBatch = 0;
                        queuedThisSecond = 0;
                        secondStart = Environment.TickCount64;
                    }

                    if (await WaitIfPausedAsync(ct))
                    {
                        queuedThisSecond = 0;
                        secondStart = Environment.TickCount64;
                    }

                    if (queuedThisSecond == smsPerSecond)
                    {
                        var waitMs = secondStart + 1000 - Environment.TickCount64;
                        if (waitMs > 0)
                        {
                            await Task.Delay((int)waitMs, ct);
                            secondStart += 1000;
                        }
                        else
                        {
                            secondStart = Environment.TickCount64;
                        }
                        queuedThisSecond = 0;
                    }

                    await writer.WriteAsync(number, ct);
                    queuedThisSecond++;
                    queuedInBatch++;
                }
            }
            finally
            {
                writer.Complete();
            }
        }

        private async Task RunWorkerAsync(
            int workerNo,
            ChannelReader<string> reader,
            string message,
            string senderAddress,
            BulkSmsResult result,
            CancellationToken ct)
        {
            while (await reader.WaitToReadAsync(ct))
            {
                await WaitIfPausedAsync(ct);

                if (!reader.TryRead(out var number))
                {
                    continue;
                }

                try
                {
                    await _sender.SendSms(number, message, senderAddress);
                    Interlocked.Increment(ref _sent);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _failed);
                    lock (result.Failures)
                    {
                        result.Failures.Add((number, ex.Message));
                    }
                    Console.WriteLine($"Worker {workerNo}: {number} failed: {ex.Message}");

                    var now = Environment.TickCount64;
                    var previous = Interlocked.Exchange(ref _pauseUntilMs, now + FailurePauseMs);
                    if (previous <= now)
                    {
                        Console.WriteLine($"Worker {workerNo} failed. All workers paused for {FailurePauseMs / 1000} sec...");
                    }
                }
            }
        }

        private async Task<bool> WaitIfPausedAsync(CancellationToken ct)
        {
            var paused = false;
            long waitMs;
            while ((waitMs = Interlocked.Read(ref _pauseUntilMs) - Environment.TickCount64) > 0)
            {
                paused = true;
                await Task.Delay((int)waitMs, ct);
            }
            return paused;
        }

        private async Task ReportProgressAsync(int total, Stopwatch watch, CancellationToken ct)
        {
            var seconds = 5;
            var lastDone = 0;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));

            while (await timer.WaitForNextTickAsync(ct))
            {
                var sent = Volatile.Read(ref _sent);
                var failed = Volatile.Read(ref _failed);
                var done = sent + failed;

                Console.WriteLine($"{done,9:N0} / {total:N0} | sent {sent:N0} | failed {failed:N0} | {(done - lastDone) / seconds,3} sms/sec | elapsed {Format(watch.Elapsed)}");
                lastDone = done;
            }
        }

        private static string Format(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
}
