using System.IO.Compression;
using System.Security.Cryptography;

namespace Modelryx.NX.Core;

public static class PackageExtractor
{
    public static string Reconstruct(string archivePath, string destination, string rootPath, int maxEntries = 10000, long maxExpandedBytes = 10L * 1024 * 1024 * 1024,
        CancellationToken cancellationToken = default)
        => ReconstructCore(archivePath, destination, rootPath, maxEntries, maxExpandedBytes, cancellationToken, null);

    // The callback gives tests a deterministic failure/cancellation boundary after each published file.
    internal static string ReconstructCore(string archivePath, string destination, string rootPath, int maxEntries,
        long maxExpandedBytes, CancellationToken cancellationToken, Action<string>? afterPublishedFile)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxEntries < 1) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        if (maxExpandedBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxExpandedBytes));
        var target = Path.GetFullPath(destination);
        Directory.CreateDirectory(target);
        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0 || Directory.EnumerateFileSystemEntries(target).Any())
            throw new InvalidDataException("NX package destination must be an empty, non-linked directory.");
        var staging = Path.Combine(target, ".nx-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var publishedFiles = new List<string>();
        var createdDirectories = new List<string>();
        try
        {
            var stagedRoot = ReconstructInEmptyDirectory(archivePath, staging, rootPath, maxEntries, maxExpandedBytes, cancellationToken);
            var relativeRoot = Path.GetRelativePath(staging, stagedRoot);
            foreach (var entry in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var output = Path.Combine(target, Path.GetRelativePath(staging, entry));
                var relativeDirectory = Path.GetDirectoryName(Path.GetRelativePath(staging, entry));
                var currentDirectory = target;
                if (!string.IsNullOrEmpty(relativeDirectory))
                    foreach (var component in relativeDirectory.Split(Path.DirectorySeparatorChar))
                    {
                        currentDirectory = Path.Combine(currentDirectory, component);
                        if (!Directory.Exists(currentDirectory))
                        {
                            Directory.CreateDirectory(currentDirectory);
                            createdDirectories.Add(currentDirectory);
                        }
                    }
                using var source = File.OpenRead(entry);
                using var destinationStream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                publishedFiles.Add(output);
                var buffer = new byte[81920];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    destinationStream.Write(buffer, 0, count);
                }
                destinationStream.Flush();
                afterPublishedFile?.Invoke(output);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Path.Combine(target, relativeRoot);
        }
        catch
        {
            // The destination is required to be exclusively owned and initially empty. Only remove
            // files and directories created by this invocation; never recursively delete the target.
            foreach (var file in publishedFiles)
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            foreach (var directory in createdDirectories.AsEnumerable().Reverse())
                try { Directory.Delete(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private static string ReconstructInEmptyDirectory(string archivePath, string destination, string rootPath, int maxEntries, long maxExpandedBytes, CancellationToken cancellationToken)
    {
        var normalizedRoot = NormalizeRelative(rootPath);
        var destinationFull = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > maxEntries) throw new InvalidDataException("NX package contains too many entries.");
        long total = 0;
        long actualTotal = 0;
        var buffer = new byte[81920];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var relative = NormalizeRelative(entry.FullName);
            if (!seen.Add(relative)) throw new InvalidDataException($"Duplicate NX package path: {relative}.");
            if (entry.Length > maxExpandedBytes - total) throw new InvalidDataException("NX package exceeds the expanded-size limit.");
            total += entry.Length;
            var output = Path.GetFullPath(Path.Combine(destination, relative));
            if (!output.StartsWith(destinationFull, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("NX package entry escapes its workspace.");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            using var input = entry.Open();
            using var outputStream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long actualEntry = 0;
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (count > maxExpandedBytes - actualTotal || count > entry.Length - actualEntry)
                    throw new InvalidDataException("NX package exceeds its declared or permitted expanded size.");
                actualEntry += count;
                actualTotal += count;
                outputStream.Write(buffer, 0, count);
            }
            if (actualEntry != entry.Length) throw new InvalidDataException("NX package entry size does not match its declaration.");
        }
        var root = Path.GetFullPath(Path.Combine(destination, normalizedRoot));
        if (!root.StartsWith(destinationFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(root))
            throw new InvalidDataException("Declared NX root document is missing from the package.");
        if (!Path.GetExtension(root).Equals(".prt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The NX root document must use the .prt extension.");
        if (new FileInfo(root).Length == 0) throw new InvalidDataException("The NX root document cannot be empty.");
        if (seen.Contains(NormalizeRelative(PackageBuilder.ManifestPath)))
            ValidateManifest(archivePath, destination, normalizedRoot, seen, cancellationToken);
        return root;
    }

    private static void ValidateManifest(string archivePath, string destination, string root,
        HashSet<string> extractedPaths, CancellationToken cancellationToken)
    {
        var manifest = PackageBuilder.ReadManifest(archivePath);
        if (manifest.Files is null || manifest.References is null || manifest.MissingReferences is null || manifest.Warnings is null ||
            string.IsNullOrWhiteSpace(manifest.RootLogicalPath) ||
            !NormalizeRelative(manifest.RootLogicalPath).Equals(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("NX package manifest root or file inventory is invalid.");
        if (manifest.Warnings.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("NX package manifest warnings cannot be blank.");
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootCount = 0;
        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file is null || string.IsNullOrWhiteSpace(file.LogicalPath) || file.Size <= 0)
                throw new InvalidDataException("NX package manifest contains an invalid file.");
            var relative = NormalizeRelative(file.LogicalPath);
            if (!Path.GetExtension(relative).Equals(".prt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NX package manifest files must use the .prt extension.");
            if (!files.Add(relative) || !extractedPaths.Contains(relative) ||
                relative.Equals(NormalizeRelative(PackageBuilder.ManifestPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NX package manifest file inventory does not match the archive.");
            if (file.Role == "root" && relative.Equals(root, StringComparison.OrdinalIgnoreCase)) rootCount++;
            else if (file.Role != "supporting" || relative.Equals(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NX package manifest file roles are invalid.");
            var path = Path.Combine(destination, relative);
            using var stream = File.OpenRead(path);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                digest.AppendData(buffer, 0, count);
            }
            var hash = Convert.ToHexString(digest.GetHashAndReset());
            if (file.Size != stream.Length || !hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"NX package file integrity check failed: {file.LogicalPath}.");
        }
        if (rootCount != 1 || extractedPaths.Count != files.Count + 1)
            throw new InvalidDataException("NX package manifest file inventory does not match the archive.");
        foreach (var reference in manifest.References)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference is null || string.IsNullOrWhiteSpace(reference.ParentLogicalPath) ||
                string.IsNullOrWhiteSpace(reference.ChildLogicalPath) ||
                !files.Contains(NormalizeRelative(reference.ParentLogicalPath)) ||
                !files.Contains(NormalizeRelative(reference.ChildLogicalPath)))
                throw new InvalidDataException("NX package manifest contains an invalid reference.");
        }
        foreach (var missing in manifest.MissingReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (missing is null || string.IsNullOrWhiteSpace(missing.Reference) ||
                string.IsNullOrWhiteSpace(missing.ReferencedBy) || !files.Contains(NormalizeRelative(missing.ReferencedBy)))
                throw new InvalidDataException("NX package manifest contains an invalid missing reference.");
        }
        if (string.IsNullOrWhiteSpace(manifest.DependencyDiscovery) ||
            (manifest.DependencyDiscovery.Equals("explicit", StringComparison.OrdinalIgnoreCase) && manifest.DependencyDiscoveryComplete))
            throw new InvalidDataException("NX package manifest discovery evidence is invalid.");
    }

    private static string NormalizeRelative(string value)
        => NxRelativePath.Normalize(value);
}

