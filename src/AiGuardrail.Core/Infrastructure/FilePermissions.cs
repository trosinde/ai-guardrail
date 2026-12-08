namespace AiGuardrail.Core.Infrastructure;

public static class FilePermissions
{
    /// <summary>
    /// On Linux/macOS (tests, WSL tools) sets mode 600. On Windows files under %LOCALAPPDATA% already
    /// inherit an ACL limited to the user, SYSTEM and administrators.
    /// </summary>
    public static void RestrictToOwner(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
