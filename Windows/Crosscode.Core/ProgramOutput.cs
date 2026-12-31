namespace Crosscode.Core;

/// <summary>Reads what a running program prints.</summary>
internal static class ProgramOutput
{
    private const int ReadSizeBytes = 16_384;

    /// <summary>
    /// Hands over the output piece by piece, until the program closes it or is gone.
    ///
    /// The reading gets a thread of its own. In Windows, waiting for output keeps a thread busy, even
    /// with ReadAsync. .NET shares only a few threads between all work, so some agents and language
    /// servers that say nothing for a while would make everything else wait.
    /// </summary>
    public static Task Read(Stream stream, Action<ReadOnlySpan<byte>> onData)
    {
        return Task.Factory.StartNew(
            () => ReadUntilEnd(stream, onData),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static void ReadUntilEnd(Stream stream, Action<ReadOnlySpan<byte>> onData)
    {
        byte[] buffer = new byte[ReadSizeBytes];
        while (true)
        {
            int count = ReadQuietly(stream, buffer);
            if (count == 0)
            {
                return;
            }
            onData(buffer.AsSpan(0, count));
        }
    }

    /// <summary>
    /// Zero at the end, and also when the program is gone in the middle of its output.
    /// What it printed before that still counts.
    /// </summary>
    private static int ReadQuietly(Stream stream, byte[] buffer)
    {
        try
        {
            return stream.Read(buffer);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return 0;
        }
    }
}
