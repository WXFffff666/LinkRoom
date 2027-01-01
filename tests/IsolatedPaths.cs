using System.Runtime.CompilerServices;
using LinkRoom.Core;

internal static class IsolatedPaths
{
    [ModuleInitializer]
    internal static void Init()
    {
        // Never let the test runner's executable directory or the user's installed
        // LinkRoomData become the target of extraction, writes or fixture cleanup.
        var path = Path.Combine(Path.GetTempPath(), "linkroom-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        AppPaths.UseIsolatedDirectoryForTests(path);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(path, true); } catch (IOException) { } };
    }
}
