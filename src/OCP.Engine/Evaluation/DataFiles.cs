namespace OCP.Engine.Evaluation;

/// <summary>Where a worksheet's READEXCEL, READPRN and READCSV take their files from.</summary>
public interface IDataFiles
{
    /// <summary>The file's bytes; a relative path is in the worksheet's folder.</summary>
    /// <exception cref="DataFileException">The file cannot be read, with the reason in words.</exception>
    byte[] Read(string path, IReadOnlyCollection<string> extensions);
}

/// <summary>A data file could not be read; the message says why.</summary>
public sealed class DataFileException(string message) : Exception(message);

/// <summary>The worksheet's data files, as the evaluator finds them in its scope.</summary>
public sealed record DataFilesBinding(IDataFiles Files) : Binding
{
    /// <summary>The name they are bound to: no formula can write it.</summary>
    public const string ScopeName = "\u0001files";
}

/// <summary>
/// Data files on disk, read only. A worksheet may come from someone else, so a file must have
/// one of the expected extensions, be at most <see cref="MaxBytes"/>, and be on this computer:
/// network and device paths are refused (opening \\server\share would send the user's
/// credentials there). What was read is remembered, so a change on disk can be noticed.
/// </summary>
public sealed class DiskDataFiles : IDataFiles
{
    /// <summary>Largest file a worksheet may read.</summary>
    public const long MaxBytes = 20 * 1024 * 1024;

    private readonly Dictionary<string, (DateTime Written, long Length)> _read;
    private readonly object _gate;

    public DiskDataFiles()
    {
        _read = new(StringComparer.OrdinalIgnoreCase);
        _gate = new();
    }

    private DiskDataFiles(DiskDataFiles shared)
    {
        _read = shared._read;
        _gate = shared._gate;
    }

    /// <summary>The same files from another folder (an included worksheet's), remembered together, so a change to any is noticed.</summary>
    public DiskDataFiles Within(string? folder) => new(this) { Folder = folder };

    /// <summary>The worksheet's folder, for relative paths; null while it has never been saved.</summary>
    public string? Folder { get; set; }

    public byte[] Read(string path, IReadOnlyCollection<string> extensions)
    {
        var full = Resolve(path, extensions);
        FileInfo file;
        try
        {
            file = new FileInfo(full);
            if (!file.Exists)
                throw new DataFileException($"There is no file {full}.");
            if (file.Length > MaxBytes)
                throw new DataFileException($"{file.Name} is larger than {MaxBytes / (1024 * 1024)} MB.");
            var bytes = File.ReadAllBytes(full);
            lock (_gate)
                _read[full] = (file.LastWriteTimeUtc, file.Length);
            return bytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new DataFileException($"{Path.GetFileName(full)} cannot be read: {e.Message}");
        }
    }

    /// <summary>True when a file read since the last <see cref="Forget"/> has changed or gone.</summary>
    public bool Changed()
    {
        lock (_gate)
        {
            foreach (var (path, stamp) in _read)
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.LastWriteTimeUtc != stamp.Written || file.Length != stamp.Length)
                    return true;
            }
            return false;
        }
    }

    /// <summary>Forgets what was read: before a full recalculation, which reads again.</summary>
    public void Forget()
    {
        lock (_gate)
            _read.Clear();
    }

    /// <summary>The full path a worksheet's path names, after the safety checks.</summary>
    public string Resolve(string path, IReadOnlyCollection<string> extensions)
    {
        var trimmed = path.Trim().Trim('"');
        if (trimmed.Length == 0)
            throw new DataFileException("Give the file's name, e.g. \"sections.xlsx\".");
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.Contains("://", StringComparison.Ordinal))
            throw new DataFileException("Files on a network or the internet are not read; copy the file to this computer.");
        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || trimmed.Contains('*') || trimmed.Contains('?'))
            throw new DataFileException($"\"{trimmed}\" is not a file name.");
        if (!Path.IsPathRooted(trimmed) || Path.GetPathRoot(trimmed) is { Length: < 3 })   // "C:file" or "\file" depend on the current folder
        {
            if (Path.IsPathRooted(trimmed))
                throw new DataFileException($"Write \"{trimmed}\" as a full path (C:\\…) or relative to the worksheet's folder.");
            if (Folder is null)
                throw new DataFileException("Save the worksheet first: a file name without a folder is read from the worksheet's folder.");
            trimmed = Path.Combine(Folder, trimmed);
        }
        var full = Path.GetFullPath(trimmed);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new DataFileException("Files on a network are not read; copy the file to this computer.");
        if (!extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
            throw new DataFileException($"{Path.GetFileName(full)} is not a {string.Join(", ", extensions)} file.");
        return full;
    }
}
