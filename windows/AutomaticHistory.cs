using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;

namespace ClaudePerfis;

internal static class AutomaticHistory
{
    internal static void Prepare(Profile profile, LocalHistory history)
    {
        try { history.Recover(profile, automatic: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LocalHistory.ProfileInUseException)
        {
            Trace.TraceWarning("A recuperação local do Claude ficou pendente ({0}).", error.GetType().Name);
        }
    }

    internal static void StartWatcher(Profile profile, Process claude, bool firstLogin)
    {
        if (Environment.ProcessPath is not { } ownExecutable)
            return;

        var start = new ProcessStartInfo(ownExecutable) { UseShellExecute = false, CreateNoWindow = true };
        var started = claude.HasExited ? 0 : claude.StartTime.ToFileTimeUtc();
        foreach (var argument in new[] { "--watch-history", profile.Name, claude.Id.ToString(),
                     started.ToString(), firstLogin && started > 0 ? "first-login" : "open" })
            start.ArgumentList.Add(argument);
        try { using var watcher = Process.Start(start); }
        catch (Win32Exception error) { Trace.TraceWarning("O monitor de histórico do Claude não iniciou ({0}).", error.NativeErrorCode); }
    }

    internal static void Watch(Profile profile, int pid, long started, bool firstLogin)
    {
        var directory = profile.Directory!;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
        using var mutex = new Mutex(false, $@"Local\ClaudePerfis.History.{key}");
        var ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }
            if (!ownsMutex)
                return;

            using var process = GetLaunch(pid, started, directory);
            var history = LocalHistory.ForCurrentUser();
            DateTime? scopeSeen = null;
            while (ProfileStore.IsPlainDirectory(directory))
            {
                var inUse = LocalHistory.IsInUse(directory);
                if (!inUse && (process is null || process.HasExited))
                {
                    Prepare(profile, history);
                    return;
                }

                if (firstLogin && LocalHistory.SignedInScopes(directory).Length > 0)
                {
                    scopeSeen ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - scopeSeen > TimeSpan.FromSeconds(8) || !history.HasPendingHistory(profile)
                        || process is null || process.HasExited || LocalHistory.HasLocalWork(directory))
                        firstLogin = false;
                    else
                    {
                        process.Refresh();
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            firstLogin = false;
                            if (FinishFirstLogin(profile, history,
                                () => RestartManager.RequestExit(pid, started) && process.WaitForExit(5000),
                                () => { using var reopened = Desktop.Start(profile, null); }))
                                return;
                        }
                    }
                }
                Thread.Sleep(firstLogin ? 400 : 2500);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("O monitor de histórico do Claude foi interrompido ({0}).", error.GetType().Name);
        }
        finally { if (ownsMutex) mutex.ReleaseMutex(); }
    }

    internal static bool FinishFirstLogin(Profile profile, LocalHistory history, Func<bool> close, Action reopen)
    {
        if (!history.HasPendingHistory(profile) || LocalHistory.HasLocalWork(profile.Directory!) || !close())
            return false;
        Prepare(profile, history);
        reopen();
        return true;
    }

    private static Process? GetLaunch(int pid, long started, string directory)
    {
        if (started <= 0)
            return null;
        try
        {
            var process = Process.GetProcessById(pid);
            if (process.StartTime.ToFileTimeUtc() == started &&
                string.Equals(process.MainModule?.FileName, Desktop.FindExecutable(), StringComparison.OrdinalIgnoreCase) &&
                HasProfileArgument(pid, directory))
                return process;
            process.Dispose();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or COMException) { }
        return null;
    }

    private static bool HasProfileArgument(int pid, string directory)
    {
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (type is null)
            return false;
        dynamic locator = Activator.CreateInstance(type)!;
        dynamic service = locator.ConnectServer(".", @"root\cimv2");
        foreach (dynamic entry in service.ExecQuery($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}"))
        {
            if (entry.Properties_.Item("CommandLine", 0).Value is not string command)
                return false;
            var argv = CommandLineToArgv(command, out var count);
            if (argv == IntPtr.Zero)
                return false;
            try
            {
                var expected = $"--user-data-dir={directory}";
                for (var index = 1; index < count; index++)
                {
                    var argument = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size));
                    if (argument == "--")
                        break;
                    if (string.Equals(argument, expected, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            finally { LocalFree(argv); }
        }
        return false;
    }

    [DllImport("shell32.dll", EntryPoint = "CommandLineToArgvW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgv(string command, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr resource);

    private static class RestartManager
    {
        internal static bool RequestExit(int pid, long started)
        {
            if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0)
                return false;
            try
            {
                var process = new ProcessKey(pid, new FILETIME { dwLowDateTime = (int)started, dwHighDateTime = (int)(started >> 32) });
                return RmRegisterResources(session, 0, IntPtr.Zero, 1, [process], 0, IntPtr.Zero) == 0
                    && RmShutdown(session, 0, IntPtr.Zero) == 0;
            }
            finally { RmEndSession(session); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct ProcessKey(int Id, FILETIME Started);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint session, uint files, IntPtr filenames, uint count,
            [In] ProcessKey[] processes, uint services, IntPtr serviceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmShutdown(uint session, uint flags, IntPtr callback);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint session);
    }
}
