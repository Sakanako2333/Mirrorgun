using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using RonMods.Control;

namespace RonMods.Cli;

/// <summary>
/// Prevents headless <c>ModManager.StartAsync()</c> fallback against the default user DataRoot while an
/// unpatched Mirrorgun GUI process (without the control pipe) is running in the same session.
/// Headless startup acquires store locks and may perform recovery/housekeeping writes that conflict
/// with the running GUI's FileStamp tracking.
/// </summary>
internal static class ProcessGuard
{
    private const string GuiProcessName = "Mirrorgun";

    /// <summary>
    /// Searches for a running Mirrorgun GUI process in the current OS session.
    /// Tolerates access-denied and already-exited processes cleanly.
    /// </summary>
    public static bool TryFindRunningGuiProcess(out int pid, out string? exePath)
    {
        pid = 0;
        exePath = null;

        var currentPid = Environment.ProcessId;
        int? currentSessionId = null;
        try
        {
            using var current = Process.GetCurrentProcess();
            currentSessionId = current.SessionId;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(GuiProcessName);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }

        var found = false;
        foreach (var process in processes)
        {
            try
            {
                if (found) continue;

                int candidatePid;
                try
                {
                    candidatePid = process.Id;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    continue;
                }

                if (candidatePid == currentPid)
                    continue;

                if (currentSessionId is int mySession)
                {
                    int? candidateSession = null;
                    try
                    {
                        candidateSession = process.SessionId;
                    }
                    catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
                    {
                        // Elevated processes may deny session inspection; treat conservatively as a possible conflict.
                    }

                    if (candidateSession is int otherSession && otherSession != mySession)
                        continue;
                }

                string? candidatePath = null;
                try
                {
                    candidatePath = process.MainModule?.FileName;
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
                {
                }

                pid = candidatePid;
                exePath = candidatePath;
                found = true;
            }
            finally
            {
                process.Dispose();
            }
        }

        return found;
    }

    public static ControlResponse BuildBlockedResponse(string requestId, string command, int pid, string? exePath)
    {
        var location = string.IsNullOrWhiteSpace(exePath) ? string.Empty : $" ({exePath})";
        var message =
            $"Mirrorgun GUI is running (PID {pid}){location} without a live control pipe. " +
            $"Refusing headless execution of '{command}' because headless startup acquires store locks and may modify state, " +
            "which conflicts with the running GUI's FileStamp tracking. " +
            "Switch to the fork Mirrorgun.exe with hot-reload pipe support, close the running GUI and retry, " +
            "or pass --force-headless explicitly at your own risk.";

        var data = JsonSerializer.SerializeToElement(
            new
            {
                runningUnpatchedGuiPid = pid,
                runningUnpatchedGuiPath = exePath,
                command,
            },
            ControlProtocol.Json);

        return new ControlResponse(
            Id: requestId,
            Ok: false,
            Mode: "headless",
            Data: data,
            Error: message,
            ErrorKind: "GuiRunningWithoutPipe");
    }
}
