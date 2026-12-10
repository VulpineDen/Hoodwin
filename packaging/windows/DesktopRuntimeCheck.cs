// The published x64 apphost starts this entry point with Hoodwin's runtimeconfig.
// Reaching Main confirms that both shared frameworks resolved before setup continues.
internal static class DesktopRuntimeCheck
{
    static void Main() { }
}
