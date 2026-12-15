namespace Transfer;

public sealed partial class TransferJob
{
    private enum Step { Item, Enter, Leave, Problem, Block }

    // Children carry only the leaf name. The consumer maintains the actual
    // destination stack, including any directory names chosen on collision.
    private readonly record struct Work(Step Step, Entry Entry, long Size = 0, string? Error = null,
        TaskCompletionSource<bool>? Gate = null, byte[]? Packed = null);

    // Written only on the discovery thread. Do not let a burst of enumeration
    // starve the first file while the consumer is waiting for a CPU time slice.
    private bool firstDispatched;

    private void Enqueue(Work work, bool copyMove = false)
    {
        Checkpoint();
        if (work.Step != Step.Leave)
            meter.Found(work.Size, copyMove);
        if (work.Step == Step.Item && !firstDispatched)
        {
            firstDispatched = true;
            var dispatched = new TaskCompletionSource<bool>();
            queue.Add(work with { Gate = dispatched }, stop.Token);
            dispatched.Task.WaitAsync(stop.Token).GetAwaiter().GetResult();
            return;
        }
        queue.Add(work, stop.Token);
    }

    private void Discover(IReadOnlyList<string>? paths, string? destination, IReadOnlyList<Entry>? retries)
    {
        var selected = new HashSet<string>(Paths.Comparer);
        var ancestors = new HashSet<string>(Paths.Comparer);
        var roots = new List<Entry>();
        string? output = settings.Transfers && paths != null ? Paths.Normalize(destination ?? "") : null;

        // Only the explicit selection is indexed. No drive access and no child
        // listing here. Parent/child overlaps must be resolved before deletion.
        int count = paths?.Count ?? retries!.Count;
        for (int i = 0; i < count; i++)
        {
            Checkpoint();
            Entry entry = paths != null ? new Entry(paths[i], null) : retries![i];
            try
            {
                if (entry.Scope == Scope.Manual) throw new IOException("手動で確認が必要です。");
                if (retries != null && settings.Operation != Operation.Copy && entry.Original == null)
                    throw new ChangedItemException();
                string source = Paths.Normalize(entry.Source);
                Paths.ProtectRoot(source, settings);
                string? target = settings.Transfers
                    ? output != null ? Path.Combine(output, Path.GetFileName(source)) : Paths.Normalize(entry.Target ?? "")
                    : null;
                if (entry.Scope != Scope.EmptyDirectory && !selected.Add(source)) continue;
                if (target != null)
                    for (string? p = Path.GetDirectoryName(source); p != null && ancestors.Add(p); p = Path.GetDirectoryName(p)) { }
                roots.Add(entry with { Source = source, Target = target });
            }
            catch (Exception ex) when (IsItemError(ex))
            {
                Enqueue(new Work(Step.Problem, entry with { Scope = Scope.Manual }, Error: Explain(ex)));
            }
        }

        var outputs = new HashSet<string>(Paths.Comparer);
        foreach (Entry original in roots)
        {
            Entry entry = original;
            Checkpoint();
            if (Paths.HasAncestor(entry.Source, selected)) continue;
            try
            {
                if (settings.Operation != Operation.Copy)
                {
                    Paths.CheckChain(entry.Source);
                    entry = NativeFiles.Observe(entry);
                }
                if (entry.Target is string target && entry.Scope != Scope.EmptyDirectory)
                {
                    if (selected.Contains(target) || paths != null && ancestors.Contains(target) ||
                        Paths.HasAncestor(target, selected))
                        throw new IOException("処理元と宛先が重なります。処理元の外にある別の場所を指定してください。");
                    if (!outputs.Add(target) && !entry.RequireNewName && settings.Collision == Collision.Replace)
                    {
                        entry = entry with { RequireNewName = true };
                        throw new IOException("同じ操作で別の項目がこの宛先を使っています。再試行では別名で両方を残します。");
                    }
                }
                ScanRoot(ref entry);
            }
            catch (Exception ex) when (IsItemError(ex))
            {
                if (ex is ChangedItemException) entry = entry with { Scope = Scope.Manual };
                string message = Explain(ex);
                if (entry.IsDirectory == true && entry.Scope == Scope.Item && settings.Transfers)
                    message += " 中身は検索せず、フォルダーごと残しました。";
                Enqueue(new Work(Step.Problem, entry, Error: message));
            }
        }
    }

    private void ScanRoot(ref Entry entry)
    {
        string source = entry.Source;
        if (settings.Operation == Operation.Copy) Paths.CheckChain(source);
        var attributes = File.GetAttributes(source);
        bool directory = attributes.HasFlag(FileAttributes.Directory);
        if (entry.IsDirectory.HasValue && entry.IsDirectory != directory)
            throw new IOException("項目の種類が変わっています。改めて選択してください。");
        entry = entry with { IsDirectory = directory };
        if (entry.Scope == Scope.EmptyDirectory && !directory)
            throw new IOException("空フォルダー以外は削除できません。");

        // Validate physical paths as well as text to handle redirected drive letters.
        var realSource = NativeFiles.Physical(source);
        Paths.ProtectRoot(realSource, settings);
        FileAttributes? targetAttributes = null;
        if (entry.Target is string target)
        {
            targetAttributes = Paths.CheckChain(target);
            // A bad root must not consume enumeration time or queue space just
            // because a different input happened to be selected first.
            if (directory && entry.Scope == Scope.Item && !entry.RequireNewName &&
                settings.Collision != Collision.KeepBoth && targetAttributes is { } existing &&
                !existing.HasFlag(FileAttributes.Directory))
                throw new IOException("宛先に同名のファイルがあります。「別名で両方残す」で再試行できます。");
            string realTarget = NativeFiles.Physical(target);
            if (Paths.Contains(realSource, realTarget) || Paths.Contains(realTarget, realSource))
                throw new IOException("実際の処理元と宛先が重なっています。別の宛先を選択してください。");
        }

        bool copyMove = settings.Operation == Operation.Move &&
            (!Paths.SameRoot(source, entry.Target!) || hooks?.ForceStaging == true);
        if (settings.Operation == Operation.Recycle || !directory || entry.Scope == Scope.EmptyDirectory)
        {
            long length = !directory && (settings.Operation == Operation.Copy || copyMove) ? new FileInfo(source).Length : 0;
            Enqueue(new Work(Step.Item, entry, length), copyMove);
            return;
        }

        // Validate and pin the first root before spending time traversing it.
        // In particular, a failed destination must not cause a large useless
        // walk. A whole-directory move may also complete without traversal.
        bool mayRename = settings.Operation == Operation.Move && !copyMove && targetAttributes == null;
        TaskCompletionSource<bool>? decision = mayRename || Progress.Discovered == 0 ? new() : null;
        Enqueue(new Work(Step.Enter, entry, Gate: decision), copyMove);
        if (decision != null && !decision.Task.WaitAsync(stop.Token).GetAwaiter().GetResult()) return;
        Walk(source, copyMove);
    }

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false,
        ReturnSpecialDirectories = false, BufferSize = 64 * 1024
    };

    private void Walk(string root, bool copyMove)
    {
        var listing = new ListingBuffer(this, copyMove);
        var stack = new Stack<(string Folder, IEnumerator<FileSystemInfo>? Items)>();
        stack.Push((root, null));
        try
        {
            while (stack.Count > 0)
            {
                Checkpoint();
                var (path, iterator) = stack.Pop();
                FileSystemInfo? item;
                try
                {
                    if (iterator == null)
                    {
                        hooks?.BeforeEnumeration?.Invoke(path);
                        Paths.RejectLink(File.GetAttributes(path));
                        iterator = new DirectoryInfo(path).EnumerateFileSystemInfos("*", Options).GetEnumerator();
                    }
                    item = iterator.MoveNext() ? iterator.Current : null;
                }
                catch (Exception ex) when (IsItemError(ex))
                {
                    iterator?.Dispose();
                    listing.Add(new Work(Step.Leave, Empty, Error: Explain(ex)));
                    continue;
                }
                if (item == null)
                {
                    iterator!.Dispose();
                    listing.Add(new Work(Step.Leave, Empty));
                    continue;
                }
                stack.Push((path, iterator));
                var child = new Entry(item.Name, null, IsDirectory: item is DirectoryInfo);
                try
                {
                    Paths.ValidateName(item.Name);
                    Paths.RejectLink(item.Attributes);
                    if (item is DirectoryInfo)
                    {
                        listing.Add(new Work(Step.Enter, child));
                        stack.Push((item.FullName, null));
                    }
                    else
                    {
                        long length = settings.Operation == Operation.Copy || copyMove ? ((FileInfo)item).Length : 0;
                        listing.Add(new Work(Step.Item, child, length));
                        hooks?.AfterFileQueued?.Invoke();
                    }
                }
                catch (Exception ex) when (IsItemError(ex))
                {
                    listing.Add(new Work(Step.Problem, child, Error: Explain(ex)));
                }
            }
            listing.Flush();
        }
        finally
        {
            foreach (var frame in stack) frame.Items?.Dispose();
        }
    }
}
