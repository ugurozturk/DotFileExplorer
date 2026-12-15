using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Browsing;

public sealed record CreateDirectoryRequest(string Parent, string Name) : IRequest<string>;
public sealed record CreateTextFileRequest(string Parent, string Name) : IRequest<string>;

public static class EntryNames
{
    public static string Suggest(string parent, bool folder)
    {
        var stem = folder ? "Yeni klasör" : "Yeni metin dosyası";
        var extension = folder ? "" : ".txt";
        var name = stem + extension;
        for (var index = 2; Path.Exists(Path.Combine(parent, name)); index++)
        {
            name = $"{stem} ({index}){extension}";
        }
        return name;
    }

    public static string Destination(string parent, string name, bool folder)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') ||
            (OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' '))))
        {
            throw new ArgumentException("Geçersiz öğe adı.", nameof(name));
        }
        if (!folder && !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            name += ".txt";
        }
        var path = Path.Combine(parent, name);
        if (Path.Exists(path))
        {
            throw new IOException("Bu ad zaten kullanılıyor.");
        }
        return path;
    }
}

public sealed class CreateDirectoryHandler : IRequestHandler<CreateDirectoryRequest, string>
{
    public Task<string> HandleAsync(CreateDirectoryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() =>
        {
            var path = EntryNames.Destination(request.Parent, request.Name, true);
            if (!Directory.Exists(request.Parent))
            {
                throw new DirectoryNotFoundException();
            }
            Directory.CreateDirectory(path);
            return path;
        });
    }
}

public sealed class CreateTextFileHandler : IRequestHandler<CreateTextFileRequest, string>
{
    public Task<string> HandleAsync(CreateTextFileRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() =>
        {
            var path = EntryNames.Destination(request.Parent, request.Name, false);
            using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            return path;
        });
    }
}
