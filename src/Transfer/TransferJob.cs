using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Transfer;

/// <summary>One single-pass enumerator, one ordered consumer. Neither runs on the UI thread.</summary>
public sealed partial class TransferJob
{
    internal const int LookAhead = 131072;
    private readonly Settings settings;
    private readonly Meter meter;
    private readonly BlockingCollection<Work> queue = new(LookAhead);
    private readonly List<Issue> issues = new();
    private readonly ManualResetEventSlim running = new(true);
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource<Result> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object stateLock = new();
    private readonly Hooks? hooks;
    private IReadOnlyList<Entry>? retryInputs;
    private HashSet<string>? completedRetries;
    private string? fatal;
    private bool ended;

    // Deterministic gates for exercising slow media and the cross-volume path in the test assembly.
    internal sealed record Hooks(Action<string>? BeforeEnumeration = null, Action<long>? OnBytes = null,
        Action<Snapshot>? OnProcessed = null, bool ForceStaging = false, Action? AfterFileQueued = null,
        Action<Snapshot>? BeforeFileOperation = null);

    private TransferJob(Settings settings, Hooks? hooks)
    {
        this.settings = settings;
        this.hooks = hooks;
        meter = new Meter(settings);
    }

    public static TransferJob Start(Settings settings, IReadOnlyList<string> sources, string? destination) =>
        Start(settings, sources, destination, null);

    internal static TransferJob Start(Settings settings, IReadOnlyList<string> sources, string? destination, Hooks? hooks)
    {
        var job = new TransferJob(settings, hooks);
        job.Launch(() => job.Discover(sources, destination, null));
        return job;
    }

    public static TransferJob Retry(Settings settings, IReadOnlyList<Entry> entries) =>
        Retry(settings, entries, null);

    internal static TransferJob Retry(Settings settings, IReadOnlyList<Entry> entries, Hooks? hooks)
    {
        var job = new TransferJob(settings, hooks)
        {
            retryInputs = entries,
            completedRetries = new(Paths.Comparer)
        };
        job.Launch(() => job.Discover(null, null, entries));
        return job;
    }

    public Task<Result> Completion => completion.Task;
    public Snapshot Progress => meter.Read();

    public void Pause(bool paused)
    {
        lock (stateLock)
        {
            if (ended || stop.IsCancellationRequested) return;
            if (paused) running.Reset(); else running.Set();
            meter.Pause(paused);
        }
    }

    public void Cancel()
    {
        lock (stateLock)
        {
            if (ended) return;
            stop.Cancel();
            running.Set();
        }
    }

    private void Checkpoint()
    {
        stop.Token.ThrowIfCancellationRequested();
        running.Wait(stop.Token);
        stop.Token.ThrowIfCancellationRequested();
    }

    private void Launch(Action scan)
    {
        var consumer = new Thread(() =>
        {
            Task producer = Task.Factory.StartNew(() =>
            {
                try { scan(); meter.Scanned(); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception ex) { fatal = "項目の検索を続けられません。 " + ex.Message; }
                finally { queue.CompleteAdding(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            try
            {
                foreach (var work in queue.GetConsumingEnumerable(stop.Token))
                {
                    Checkpoint();
                    if (work.Step == Step.Block) ConsumeBlock(work.Packed!);
                    else Process(work);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { fatal = "処理を続けられません。 " + ex.Message; Cancel(); }
            finally
            {
                foreach (var folder in frames) folder.Dispose();
                producer.GetAwaiter().GetResult();
                lock (stateLock)
                {
                    ended = true;
                    bool cancelled = stop.IsCancellationRequested;
                    meter.Stop();
                    if (cancelled || fatal != null) RestoreInterruptedRetries();
                    queue.Dispose();
                    stop.Dispose();
                    running.Dispose();
                    completion.TrySetResult(new Result(Progress, issues, cancelled, fatal));
                }
            }
        }) { IsBackground = true, Name = "FastCopyGUI transfer" };
        consumer.SetApartmentState(ApartmentState.STA);
        consumer.Start();
    }

    private void RestoreInterruptedRetries()
    {
        if (retryInputs == null || completedRetries == null) return;
        foreach (var issue in issues) completedRetries.Add(issue.Source);
        string? partialFolder = frames.Count > 0 ? frames.Last().Entry.Source : null;
        foreach (var input in retryInputs)
        {
            if (!completedRetries.Add(input.Source)) continue;
            // A partially traversed folder can already have committed children.
            // Don't recursively retry the whole folder without inspection.
            bool partial = Paths.Comparer.Equals(input.Source, partialFolder);
            issues.Add(new Issue(partial ? input with { Scope = Scope.Manual } : input, Outcome.Skipped,
                partial ? "フォルダーの処理を途中で停止しました。完了済みの項目を確認してください。" :
                "再試行を途中で停止したため、この項目は処理されていません。"));
        }
    }

    private static bool IsItemError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or Win32Exception or COMException
        or System.Security.SecurityException;

    private static string Explain(Exception error)
    {
        int code = error is Win32Exception w ? w.NativeErrorCode : error.HResult & 0xffff;
        return error switch
        {
            FileNotFoundException or DirectoryNotFoundException => "ファイルまたはフォルダーが見つかりません。場所を確認してください。",
            UnauthorizedAccessException => "アクセスが拒否されました。権限や読み取り専用の設定を確認してください。",
            PathTooLongException => "名前かパスが長すぎます。短い場所や名前で再試行してください。",
            _ when code is 32 or 33 => "ほかのアプリが使用中です。ファイルを閉じて再試行してください。",
            _ when code == 5 => "アクセスできません。権限や読み取り専用の設定を確認してください。",
            _ when code is 112 or 39 => "空き容量が不足しています。空きを確保して再試行してください。",
            _ when code is 145 => "フォルダーに項目が残っています。中身を確認してください。",
            _ => error.Message
        };
    }
}
