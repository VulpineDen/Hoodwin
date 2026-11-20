internal static class WindowsFileReplacement
{
    internal static void Commit(string path)
    {
        const int RetryCount = 4;
        const int RetryDelayStepMs = 10;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(path + ".tmp", path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < RetryCount && IsTemporarilyDenied(ex))
            {
                Thread.Sleep(RetryDelayStepMs * (attempt + 1));
            }
        }
    }

    static bool IsTemporarilyDenied(Exception error)
    {
        const int AccessDenied = 5;
        const int SharingViolation = 32;
        const int LockViolation = 33;
        return error is IOException or UnauthorizedAccessException &&
            (error.HResult & 0xffff) is AccessDenied or SharingViolation or LockViolation;
    }
}
