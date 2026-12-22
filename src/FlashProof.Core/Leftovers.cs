namespace FlashProof.Core;

/// <summary>
/// The files a test left on a drive because it stopped or found a problem. Deleting them is the user's choice, and takes
/// only what the test's own journal lists, never anything found by name on the drive (design §5.3).
/// </summary>
public static class Leftovers
{
    /// <summary>The folder a session's test files are in, at the volume's root.</summary>
    public static string Folder(string sessionId) => "FlashProof-" + sessionId;

    /// <summary>Whether this journal's test ran on this drive or card, with every file it lists in the session's own folder.</summary>
    public static bool BelongTo(VolumeIdentity drive, Journal journal) =>
        journal.Identity.SameDriveAs(drive) && journal.Files.All(f => Path.GetDirectoryName(f.Name) == Folder(journal.SessionId));

    /// <summary>Deletes the files the journal lists that are still there, then their folder if nothing else is in it.</summary>
    /// <param name="deleted">Called after each file.</param>
    /// <exception cref="StorageIoException">A file or the folder couldn't be deleted. Nothing after it is tried.</exception>
    public static void Delete(ITestVolume volume, Journal journal, Action deleted, CancellationToken ct)
    {
        foreach (var file in journal.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (volume.Describe(file.Name) is not null)
                volume.DeleteFile(file.Name);
            deleted();
        }
        volume.DeleteFolder(Folder(journal.SessionId));
    }
}
