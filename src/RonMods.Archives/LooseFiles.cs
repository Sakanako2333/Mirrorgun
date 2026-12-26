namespace RonMods.Archives;

/// <summary>Dropped files and folders. Folders are walked without ever going through a link.</summary>
internal sealed class LooseFiles(LooseSource source)
{
    private static string LinkReason => Tr("是符号链接或联接，为了安全没有读取它指向的内容");
    private readonly List<string> _files = [];

    public Plan BuildPlan(Watch watch)
    {
        var plan = new Plan();
        _files.Clear();
        // A single folder is a container like an archive. Several things dropped together keep their folder names.
        var single = source.Paths.Count == 1;
        foreach (var path in source.Paths)
        {
            var name = SourceResolver.NameOf(path);
            try
            {
                if (Directory.Exists(path))
                {
                    var folder = new DirectoryInfo(path);
                    if (IsLink(folder)) plan.Reject(name, LinkReason);
                    else Walk(folder, single ? string.Empty : name + "/", plan, watch);
                }
                else if (File.Exists(path))
                {
                    AddFile(new FileInfo(path), name, plan);
                }
                else
                {
                    plan.Reject(name, Tr("找不到这个文件，它可能已被移动或删除"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                throw Failure.FromRead(ex, path);
            }
        }
        return plan;
    }

    private void Walk(DirectoryInfo folder, string prefix, Plan plan, Watch watch)
    {
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false, RecurseSubdirectories = false };
        // Sorted so that the same folder always produces the same listing, whatever order the file system returns.
        foreach (var child in folder.EnumerateFileSystemInfos("*", options).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            watch.Check();
            var raw = prefix + child.Name;
            if (IsLink(child)) plan.Reject(raw, LinkReason);
            else if (child is DirectoryInfo sub) Walk(sub, raw + "/", plan, watch);
            else AddFile((FileInfo)child, raw, plan);
        }
    }

    private void AddFile(FileInfo file, string raw, Plan plan)
    {
        if (IsLink(file)) { plan.Reject(raw, LinkReason); return; }
        if (_files.Count >= Plan.MaxEntries) throw Failure.TooManyEntries(source.Name, Plan.MaxEntries);
        _files.Add(file.FullName);
        plan.Add(raw, file.Length, _files.Count - 1);
    }

    /// <summary>
    /// LinkTarget is set for symbolic links and junctions only. The reparse-point attribute alone is not
    /// enough: OneDrive placeholder files carry it too and must stay importable.
    /// </summary>
    private static bool IsLink(FileSystemInfo info) => info.LinkTarget is not null;

    public void Extract(IReadOnlyList<PlanItem> wanted, Extraction extraction)
    {
        foreach (var item in wanted.OrderBy(w => w.Index))
        {
            var path = _files[item.Index];
            try
            {
                if (IsLink(new FileInfo(path))) throw Failure.SourceChanged(source.Name, item.Path);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
                if (stream.Length != item.Size) throw Failure.SourceChanged(source.Name, item.Path);
                extraction.Write(stream, item, expectedCrc: null, mayHoldMore: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                throw Failure.FromRead(ex, path);
            }
        }
    }
}
