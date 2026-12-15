using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KassenBlick.Core.Storage;

public interface IStorageProvider
{
    string ProviderName { get; }
    Task<bool> FileExistsAsync(string relativePath);
    Task<byte[]> ReadFileBytesAsync(string relativePath);
    Task WriteFileBytesAsync(string relativePath, byte[] data);
    Task<string?> GetFileETagOrHashAsync(string relativePath);
    Task<List<string>> ListFilesAsync(string relativeFolder);
    Task DeleteFileAsync(string relativePath);
    Task<List<string>> ListFoldersAsync(string relativeFolder);
    Task CreateFolderAsync(string relativeFolder);
}

public class LocalFolderStorage : IStorageProvider
{
    private readonly string _rootFolder;
    public string ProviderName => "Lokaler Ordner / Netzlaufwerk";

    public LocalFolderStorage(string rootFolder)
    {
        _rootFolder = rootFolder;
        Directory.CreateDirectory(_rootFolder);
    }

    private string ResolveFullPath(string relativePath)
    {
        string clean = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        return Path.Combine(_rootFolder, clean);
    }

    public Task<bool> FileExistsAsync(string relativePath)
        => Task.FromResult(File.Exists(ResolveFullPath(relativePath)));

    public Task<byte[]> ReadFileBytesAsync(string relativePath)
        => File.ReadAllBytesAsync(ResolveFullPath(relativePath));

    public async Task WriteFileBytesAsync(string relativePath, byte[] data)
    {
        string fullPath = ResolveFullPath(relativePath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await File.WriteAllBytesAsync(fullPath, data);
    }

    public Task<string?> GetFileETagOrHashAsync(string relativePath)
    {
        string fullPath = ResolveFullPath(relativePath);
        if (!File.Exists(fullPath)) return Task.FromResult<string?>(null);
        return Task.FromResult<string?>(Security.VaultService.ComputeFileSha256(fullPath));
    }

    public Task<List<string>> ListFilesAsync(string relativeFolder)
    {
        string fullDir = ResolveFullPath(relativeFolder);
        if (!Directory.Exists(fullDir)) return Task.FromResult(new List<string>());

        var files = Directory.GetFiles(fullDir)
            .Select(f => Path.GetRelativePath(_rootFolder, f).Replace('\\', '/'))
            .ToList();
        return Task.FromResult(files);
    }

    public Task DeleteFileAsync(string relativePath)
    {
        string fullPath = ResolveFullPath(relativePath);
        if (File.Exists(fullPath)) File.Delete(fullPath);
        return Task.CompletedTask;
    }
    public Task<List<string>> ListFoldersAsync(string relativeFolder)
    {
        string fullDir = ResolveFullPath(relativeFolder);
        if (!Directory.Exists(fullDir)) return Task.FromResult(new List<string>());
        var folders = Directory.GetDirectories(fullDir)
            .Select(d => Path.GetFileName(d)!)
            .OrderBy(n => n)
            .ToList();
        return Task.FromResult(folders);
    }

    public Task CreateFolderAsync(string relativeFolder)
    {
        Directory.CreateDirectory(ResolveFullPath(relativeFolder));
        return Task.CompletedTask;
    }
}
