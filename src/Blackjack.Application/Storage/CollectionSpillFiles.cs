namespace Blackjack.Application;

public sealed partial class RunRepository
{
    private const string CollectionPrefix = ".blackjack-collection-";

    internal FileStream OpenCollectionSpill(Action onOpened)
    {
        FileStream file;
        using (AcquireWriter(CancellationToken.None))
        {
            var path = Path.Combine(directory, $"{CollectionPrefix}{Guid.NewGuid():N}.tmp");
            file = OpenCollectionFile(path, FileMode.CreateNew);
        }

        try
        {
            onOpened();
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // Called with the repository writer lock held, so a file cannot be created between
    // enumeration and its owner's exclusive open. An active spool refuses reopening.
    private void RemoveAbandonedCollectionFiles()
    {
        foreach (var path in Directory.EnumerateFiles(directory, CollectionPrefix + "*.tmp"))
        {
            try { using var abandoned = OpenCollectionFile(path, FileMode.Open); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static FileStream OpenCollectionFile(string path, FileMode mode) =>
        new(path, mode, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
}
