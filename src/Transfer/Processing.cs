using Microsoft.Win32.SafeHandles;

namespace Transfer;

public sealed partial class TransferJob
{
    private sealed class Frame(Entry entry) : IDisposable
    {
        public Entry Entry = entry;
        public bool Blocked;
        public int BlockedIssue = -1, SkipsBefore;
        public bool Incomplete;
        public bool HadChildren;
        public SafeFileHandle? Source, Destination;
        public void Dispose()
        {
            Destination?.Dispose();
            Source?.Dispose();
        }
    }

    private readonly Stack<Frame> frames = new();

    private void Process(Work work)
    {
        if (work.Step == Step.Leave)
        {
            Leave(work.Error);
            return;
        }
        Entry item = work.Entry;
        bool root = frames.Count == 0;
        if (!root)
        {
            Frame parent = frames.Peek();
            parent.HadChildren = true;
            if (parent.Blocked)
            {
                // One actionable error represents an inaccessible subtree.
                if (work.Step == Step.Enter) frames.Push(new Frame(item) { Blocked = true });
                meter.Finish(Outcome.Skipped, work.Size);
                work.Gate?.TrySetResult(false);
                return;
            }
            string name = item.Source;
            item = item with
            {
                Source = Path.Combine(parent.Entry.Source, name),
                Target = parent.Entry.Target is string output ? Path.Combine(output, name) : null
            };
        }
        meter.Start(item.Source, work.Size);
        if (work.Step == Step.Problem)
        {
            Finish(item, Outcome.Failed, work.Size, work.Error!);
            return;
        }
        Frame? next = work.Step == Step.Enter ? new Frame(item) : null;
        try
        {
            if (root)
            {
                Paths.CheckChain(item.Source);
                if (item.Target != null && item.Scope != Scope.EmptyDirectory)
                    Paths.EnsureFolder(Path.GetDirectoryName(item.Target)!);
            }
            if (settings.Operation != Operation.Copy)
            {
                item = NativeFiles.Observe(item);
                if (next != null) next.Entry = item;
            }
            else
            {
                var attributes = File.GetAttributes(item.Source);
                Paths.RejectLink(attributes);
                if (attributes.HasFlag(FileAttributes.Directory) != item.IsDirectory)
                    throw new ChangedItemException();
            }
            if (item.Scope == Scope.EmptyDirectory)
            {
                if (!item.IsDirectory.GetValueOrDefault() || settings.Operation is not (Operation.Move or Operation.Delete))
                    throw new IOException("空フォルダーの削除はこの操作では実行できません。");
                NativeFiles.DeleteObserved(item);
                Finish(item, Outcome.Success, 0);
                return;
            }

            bool replace = false;
            if (item.Target is string target && Paths.Attributes(target) is { } existing)
            {
                bool isDir = item.IsDirectory == true;
                if (settings.Collision == Collision.KeepBoth || item.RequireNewName)
                {
                    item = item with { Target = Paths.Unused(target, isDir) };
                    if (next != null) next.Entry = item;
                }
                else
                {
                    Paths.RejectLink(existing);
                    if (isDir != existing.HasFlag(FileAttributes.Directory))
                        throw new IOException("同じ名前で種類の異なる項目があります。別名で残してください。");
                    if (!isDir && settings.Collision == Collision.Skip)
                    {
                        Finish(item, Outcome.Skipped, work.Size, "同名ファイルがあるため、既存の内容を残しました。");
                        return;
                    }
                    if (!isDir) replace = true;
                }
            }
            Checkpoint();
            if (next != null)
            {
                if (work.Gate != null && settings.Operation == Operation.Move && hooks?.ForceStaging != true &&
                    Paths.SameRoot(item.Source, item.Target!) && !Directory.Exists(item.Target))
                {
                    NativeFiles.Observe(item);
                    try
                    {
                        Directory.Move(item.Source, item.Target!);
                        Finish(item, Outcome.Success, 0);
                        return;
                    }
                    catch (Exception ex) when (IsItemError(ex) && Directory.Exists(item.Source) &&
                        !Directory.Exists(item.Target))
                    {
                        // Locked descendant or volume boundary: work through the
                        // remaining entries individually, retaining failed items.
                    }
                }
                next.Source = NativeFiles.PinDirectory(item.Source);
                if (item.Target != null)
                {
                    Directory.CreateDirectory(item.Target);
                    next.Destination = NativeFiles.PinDirectory(item.Target);
                }
                frames.Push(next);
                work.Gate?.TrySetResult(true);
                return;
            }

            hooks?.BeforeFileOperation?.Invoke(Progress);
            // Release the producer at dispatch, not on completion of a large file.
            work.Gate?.TrySetResult(true);
            switch (settings.Operation)
            {
                case Operation.Recycle:
                    NativeFiles.Observe(item);
                    RecycleBin.Send(item.Source);
                    break;
                case Operation.Delete:
                    NativeFiles.DeleteObserved(item);
                    break;
                case Operation.Copy:
                case Operation.Move:
                    NativeFiles.Transfer(item, item.Target!, settings.Operation == Operation.Move, replace,
                        work.Size, Checkpoint, n => { meter.Bytes(n); hooks?.OnBytes?.Invoke(n); },
                        hooks?.ForceStaging == true);
                    break;
                default: throw new InvalidOperationException("未対応の操作です。");
            }
            Finish(item, Outcome.Success, work.Size);
        }
        catch (Exception ex) when (IsItemError(ex))
        {
            if (next != null)
            {
                next.Dispose();
                if (work.Gate == null)
                {
                    next.Blocked = true;
                    next.BlockedIssue = issues.Count;
                    next.SkipsBefore = Progress.Skipped;
                    frames.Push(next);
                }
            }
            if (ex is CopyCommittedException or ChangedItemException) item = item with { Scope = Scope.Manual };
            string message = Explain(ex);
            if (next != null && work.Gate != null)
                message += " 中身は検索せず、フォルダーごと残しました。";
            Finish(item, Outcome.Failed, work.Size, message);
        }
        finally
        {
            work.Gate?.TrySetResult(false);
        }
    }

    private void Leave(string? error)
    {
        Frame frame = frames.Pop();
        frame.Dispose();
        if (frame.Blocked)
        {
            if (frame.BlockedIssue >= 0 && Progress.Skipped > frame.SkipsBefore)
            {
                int n = Progress.Skipped - frame.SkipsBefore;
                var issue = issues[frame.BlockedIssue];
                issues[frame.BlockedIssue] = issue with { Reason = issue.Reason + $" 配下の {n:N0} 件もスキップしました。" };
            }
            if (frames.Count != 0) frames.Peek().Incomplete = true;
            return;
        }

        Entry item = frame.Entry;
        meter.Start(item.Source, 0);
        if (error != null)
        {
            // A partially listed directory must not replay completed children.
            if (frame.HadChildren) item = item with { Scope = Scope.Manual };
            Finish(item, Outcome.Failed, 0, "フォルダーの列挙に失敗しました。 " + error);
            return;
        }
        if (settings.Operation is Operation.Move or Operation.Delete)
        {
            item = item with { Scope = Scope.EmptyDirectory };
            if (frame.Incomplete)
            {
                Finish(item, Outcome.Skipped, 0, "未処理の項目があるため元のフォルダーを残しました。");
                return;
            }
            try
            {
                NativeFiles.DeleteObserved(item);
            }
            catch (Exception ex) when (IsItemError(ex))
            {
                if (ex is ChangedItemException) item = item with { Scope = Scope.Manual };
                Finish(item, Outcome.Failed, 0, Explain(ex));
                return;
            }
        }
        Finish(item, Outcome.Success, 0);
    }

    private void Finish(Entry item, Outcome outcome, long size, string? reason = null)
    {
        if (frames.Count == 0) completedRetries?.Add(item.Source);
        if (outcome != Outcome.Success)
        {
            if (frames.Count > 0) frames.Peek().Incomplete = true;
            if (settings.Operation != Operation.Copy && item.Original == null)
            {
                item = item with { Scope = Scope.Manual };
                reason += " 元の項目を特定できません。確認して選び直してください。";
            }
            issues.Add(new Issue(item, outcome, reason!));
        }
        meter.Finish(outcome, size);
        hooks?.OnProcessed?.Invoke(Progress);
    }
}
