using System.IO.Compression;
using OCP.Plugin.Abstractions;

namespace OCP.Plugin.Runtime;

/// <summary>A problem with a plugin package, for the user.</summary>
public sealed class PluginPackageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A plugin package, <c>.ocpplugin</c>: a ZIP archive with <c>plugin.json</c> at its root and the
/// plugin's files beside it. Packages may come from anyone, so they are read defensively: sizes,
/// entry counts and paths are checked before anything is written, and nothing is ever written
/// outside the target folder.
/// </summary>
public static class PluginPackage
{
    /// <summary>The extension of a plugin package.</summary>
    public const string Extension = ".ocpplugin";

    /// <summary>The largest package installed.</summary>
    public const long MaxPackageBytes = 200L * 1024 * 1024;

    /// <summary>The most bytes a package may unpack to.</summary>
    public const long MaxUnpackedBytes = 500L * 1024 * 1024;

    /// <summary>The most files a package may hold.</summary>
    public const int MaxEntries = 5_000;

    /// <summary>Reads and validates the manifest of a package, without unpacking it.</summary>
    /// <exception cref="PluginPackageException">The package is not a valid plugin package.</exception>
    public static PluginManifest ReadManifest(string packagePath)
    {
        using var archive = Open(packagePath);
        return ReadManifest(archive);
    }

    /// <summary>
    /// Unpacks a package into <paramref name="targetFolder"/>, which must not exist yet.
    /// </summary>
    /// <returns>The package's manifest.</returns>
    /// <exception cref="PluginPackageException">The package is not a valid plugin package, or cannot be unpacked.</exception>
    public static PluginManifest Extract(string packagePath, string targetFolder)
    {
        using var archive = Open(packagePath);
        var manifest = ReadManifest(archive);
        if (archive.Entries.Count > MaxEntries)
            throw new PluginPackageException($"The package has more than {MaxEntries} files.");
        if (archive.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
            throw new PluginPackageException($"The package unpacks to more than {MaxUnpackedBytes / 1024 / 1024} MB.");
        if (archive.GetEntry(manifest.Entry.Assembly) is null)
            throw new PluginPackageException($"The package does not contain its entry assembly {manifest.Entry.Assembly}.");

        var root = Path.GetFullPath(targetFolder);
        if (Directory.Exists(root))
            throw new PluginPackageException($"The folder {root} already exists.");
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        try
        {
            foreach (var entry in archive.Entries)
            {
                var path = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(entry.FullName) || entry.FullName.Contains(':'))
                    throw new PluginPackageException($"The package's entry \"{entry.FullName}\" points outside the plugin's folder.");
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var source = entry.Open();
                using var target = File.Create(path);
                CopyLimited(source, target, entry.Length);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or PluginPackageException)
        {
            TryDelete(root);
            throw e as PluginPackageException ?? new PluginPackageException($"The package cannot be unpacked: {e.Message}", e);
        }
        return manifest;
    }

    /// <summary>
    /// Makes a package from a built plugin's folder, leaving out OCP's own shared assemblies
    /// (<see cref="PluginLoadContext.SharedAssemblies"/>), which OCP provides.
    /// </summary>
    /// <returns>The package's manifest.</returns>
    /// <exception cref="PluginPackageException">The folder has no valid manifest.</exception>
    public static PluginManifest Create(string pluginFolder, string packagePath)
    {
        var manifestResult = ManifestReader.ReadFile(Path.Combine(pluginFolder, ManifestReader.FileName));
        if (manifestResult.Manifest is not { } manifest)
            throw new PluginPackageException("The plugin's manifest is invalid: " + string.Join(" ", manifestResult.Errors));
        if (!File.Exists(Path.Combine(pluginFolder, manifest.Entry.Assembly)))
            throw new PluginPackageException($"The folder does not contain the entry assembly {manifest.Entry.Assembly}.");

        if (File.Exists(packagePath))
            File.Delete(packagePath);
        using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Create);
        var root = Path.GetFullPath(pluginFolder);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var extension = Path.GetExtension(file);
            if (PluginLoadContext.SharedAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase) && extension is ".dll" or ".pdb" or ".xml")
                continue;
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            archive.CreateEntryFromFile(file, relative, CompressionLevel.Optimal);
        }
        return manifest;
    }

    private static ZipArchive Open(string packagePath)
    {
        var info = new FileInfo(packagePath);
        if (!info.Exists)
            throw new PluginPackageException($"{packagePath} does not exist.");
        if (info.Length > MaxPackageBytes)
            throw new PluginPackageException($"The package is larger than {MaxPackageBytes / 1024 / 1024} MB.");
        try
        {
            return ZipFile.OpenRead(packagePath);
        }
        catch (InvalidDataException e)
        {
            throw new PluginPackageException("The file is not a plugin package (it is not a valid ZIP archive).", e);
        }
    }

    private static PluginManifest ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(ManifestReader.FileName)
            ?? throw new PluginPackageException($"The package has no {ManifestReader.FileName} at its root.");
        if (entry.Length > ManifestReader.MaxBytes)
            throw new PluginPackageException($"{ManifestReader.FileName} is too large.");
        using var reader = new StreamReader(entry.Open());
        var result = ManifestReader.Read(reader.ReadToEnd());
        return result.Manifest ?? throw new PluginPackageException("The plugin's manifest is invalid: " + string.Join(" ", result.Errors));
    }

    // ZIP headers can lie about sizes: stop at the declared length.
    private static void CopyLimited(Stream source, Stream target, long declared)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > declared)
                throw new PluginPackageException("A file in the package is larger than its header says.");
            target.Write(buffer, 0, read);
        }
    }

    internal static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the next start.
        }
    }
}
