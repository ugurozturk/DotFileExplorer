using UO.Mediator.Dispatching;

namespace DotFileExplorer.Core.Archives;

public sealed record ArchiveItem(string Path, bool IsDirectory, long Size)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

public sealed record ArchiveProgress(string Path, int Count);

public sealed record ListArchiveRequest(string Path, IProgress<ArchiveProgress>? Progress = null,
    CancellationToken Cancellation = default) : IRequest<IReadOnlyList<ArchiveItem>>;

public sealed record ExtractArchiveRequest(string Path, string Destination,
    IReadOnlyCollection<string>? Selected = null, IProgress<ArchiveProgress>? Progress = null,
    CancellationToken Cancellation = default) : IRequest<string>;

public sealed record CreateArchiveRequest(IReadOnlyList<string> Sources, string Destination,
    IProgress<ArchiveProgress>? Progress = null, CancellationToken Cancellation = default) : IRequest<string>;

public static class ArchiveFormats
{
    public static bool CanOpen(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".ZIP" or ".RAR" or ".7Z";

    internal static T Run<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (Exception ex) when (ex is SharpCompress.Common.CryptographicException or
            System.Security.Cryptography.CryptographicException)
        {
            throw new InvalidDataException(Strings.ArchiveEncrypted, ex);
        }
        catch (Exception ex) when (ex is SharpCompress.Common.MultipartStreamRequiredException or
            SharpCompress.Common.MultiVolumeExtractionException or SharpCompress.Common.IncompleteArchiveException)
        {
            throw new InvalidDataException(Strings.ArchiveParts, ex);
        }
        catch (Exception ex) when (ex is SharpCompress.Common.SharpCompressException or EndOfStreamException
            or NotSupportedException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            throw new InvalidDataException(Strings.ArchiveInvalid, ex);
        }
    }
}

public sealed class ListArchiveHandler : IRequestHandler<ListArchiveRequest, IReadOnlyList<ArchiveItem>>
{
    public Task<IReadOnlyList<ArchiveItem>> HandleAsync(ListArchiveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run<IReadOnlyList<ArchiveItem>>(() => ArchiveFormats.Run(() =>
        {
            using var archive = ArchiveReader.Open(request.Path);
            return ArchiveReader.List(archive, request.Cancellation, request.Progress);
        }), request.Cancellation);
    }
}

public sealed class ExtractArchiveHandler : IRequestHandler<ExtractArchiveRequest, string>
{
    public Task<string> HandleAsync(ExtractArchiveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => ArchiveFormats.Run(() => ArchiveReader.Extract(request)), request.Cancellation);
    }
}

public sealed class CreateArchiveHandler : IRequestHandler<CreateArchiveRequest, string>
{
    public Task<string> HandleAsync(CreateArchiveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => ArchiveFormats.Run(() => ArchiveCreator.Create(request)), request.Cancellation);
    }
}
