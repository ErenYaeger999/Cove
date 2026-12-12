using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Cove;

// Activation is fire-and-forget. Recovery and installer shutdown, however,
// need a per-request result from this user's instance in this login session.
internal static class SessionControl
{
    internal enum Result : byte { Success, RestoreFailed, InvalidRequest, Unavailable, SaveFailed, RestoreAndSaveFailed }
    private const byte Restore = 1, Quit = 2;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    internal static readonly string Name = $"Cove.Desktop.Maintenance.{Process.GetCurrentProcess().SessionId}";

    [DllImport("kernel32")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    internal static bool SameExecutable(string? host, string caller) =>
        !string.IsNullOrEmpty(host) && string.Equals(Path.GetFullPath(host), Path.GetFullPath(caller),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalQuitClient(SafePipeHandle pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe, out int pid) || pid == Environment.ProcessId) return false;
        try
        {
            using var client = Process.GetProcessById(pid);
            return SameExecutable(client.MainModule?.FileName, Application.ExecutablePath);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal static int Report(Result result)
    {
        if (result != Result.Success)
            Console.Error.WriteLine(result switch
            {
                Result.RestoreFailed => "未能确认任务栏已恢复。请检查 Explorer 和任务栏恢复记录。",
                Result.SaveFailed => "未能保存任务栏隐藏偏好。请检查 Cove 配置文件。",
                Result.RestoreAndSaveFailed => "任务栏恢复和配置保存均未成功。",
                _ => "驻留实例未确认请求，可能仍在启动、退出或不支持此命令。"
            });
        return (int)result;
    }

    // Read from disk even when an earlier in-memory fallback disabled hiding.
    // Do not replace a corrupt or inaccessible settings file with defaults.
    internal static Result RestoreTaskbar(Func<bool> release, string settings)
    {
        bool restored = release();
        bool saved;
        try
        {
            DesktopOptions Read()
            {
                using var stream = File.OpenRead(settings);
                if (stream.Length >= DesktopOptions.SizeLimit) throw new JsonException();
                return JsonSerializer.Deserialize<DesktopOptions>(stream) ?? throw new JsonException();
            }

            var current = Read();
            saved = !current.HideTaskbar ||
                ((current with { HideTaskbar = false }).Write(settings) && !Read().HideTaskbar);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { saved = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { saved = false; }
        return restored
            ? saved ? Result.Success : Result.SaveFailed
            : saved ? Result.RestoreFailed : Result.RestoreAndSaveFailed;
    }

    // Started from the WinForms message loop. Continuations run on its UI
    // thread, so the normal session cleanup owns every desktop change.
    internal static async Task Listen(string name, Func<Result> restore, Action quit, CancellationToken shutdown)
    {
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
                await pipe.WaitForConnectionAsync(shutdown);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                request.CancelAfter(5000);
                var data = new byte[1];
                await pipe.ReadExactlyAsync(data, request.Token);
                if (shutdown.IsCancellationRequested) return;
                if (data[0] == Quit && IsLocalQuitClient(pipe.SafePipeHandle))
                {
                    quit();
                    return; // The client waits for process exit, not a queued callback.
                }
                data[0] = (byte)(data[0] == Restore ? restore() : Result.InvalidRequest);
                await pipe.WriteAsync(data, shutdown);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A client disconnect or a short-lived previous server must not
                // leave the running desktop without a maintenance endpoint.
                if (!shutdown.IsCancellationRequested) await Task.Delay(200);
            }
        }
    }

    internal static async Task<Result> Request(string name, bool quit, int timeout = 15000)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
            await pipe.ConnectAsync(Math.Min(timeout, 5000), deadline.Token).ConfigureAwait(false);
            if (quit)
            {
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) || pid == Environment.ProcessId)
                    return Result.Unavailable;
                using var host = Process.GetProcessById(pid);
                if (host.MainModule?.FileName is not { } executable) return Result.Unavailable;
                // An installer may close its own running copy, never a separate
                // portable build sharing the session. Hold the process through exit.
                if (!SameExecutable(executable, Application.ExecutablePath)) return Result.Success;
                _ = host.Handle;
                await pipe.WriteAsync(new byte[] { Quit }, deadline.Token).ConfigureAwait(false);
                await host.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                return TaskbarLease.Released() ? Result.Success : Result.RestoreFailed;
            }
            var data = new byte[] { Restore };
            await pipe.WriteAsync(data, deadline.Token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(data, deadline.Token).ConfigureAwait(false);
            return (Result)data[0];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException
            or TimeoutException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return Result.Unavailable; }
    }
}
