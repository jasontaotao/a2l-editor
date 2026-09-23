namespace A2lEditor.App.RecentFiles;

public sealed class RecentFilesStoreException : Exception
{
    public RecentFilesStoreException(string message, Exception? inner = null) : base(message, inner) { }
}