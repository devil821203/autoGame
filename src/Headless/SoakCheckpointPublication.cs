using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cultivation.Headless;

internal static class SoakCheckpointPublication
{
    private const int AccessDenied = 5;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;
    private const uint DeleteAccess = 0x00010000;
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(5);

    internal static void Replace(string staged, string checkpoint, Action onWaiting)
    {
        long started = Stopwatch.GetTimestamp();
        bool reported = false;
        bool retriedAfterRelease = false;
        while (true)
        {
            try
            {
                File.Move(staged, checkpoint, overwrite: true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() &&
                error is (IOException or UnauthorizedAccessException) &&
                (error.HResult & 0xFFFF) is (AccessDenied or SharingViolation or LockViolation) &&
                Stopwatch.GetElapsedTime(started) < RetryWindow)
            {
                if ((error.HResult & 0xFFFF) == AccessDenied)
                {
                    // Windows can report access denied for a rename held by a SQLite reader.
                    int deleteError = ProbeDeleteAccess(checkpoint);
                    if (deleteError == 0 && !retriedAfterRelease)
                    {
                        retriedAfterRelease = true;
                        continue;
                    }
                    if (deleteError is not (SharingViolation or LockViolation)) throw;
                }

                if (!reported)
                {
                    reported = true;
                    onWaiting();
                }
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }
    }

    private static int ProbeDeleteAccess(string path)
    {
        using var handle = CreateFileW(path, DeleteAccess, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr attributes,
        FileMode disposition, uint flags, IntPtr template);
}
