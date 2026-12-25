namespace Blackjack.Desktop;

internal static class DataFolderLock
{
    // A remaining file is harmless. The open handle is the lock.
    public static bool TryAcquire(string folder, out FileStream? handle)
    {
        handle = null;
        try
        {
            Directory.CreateDirectory(folder);
            handle = new(Path.Combine(folder, ".instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020)) // Windows sharing violation
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Let the workbench report any actual storage failures.
        }
        return true;
    }
}
