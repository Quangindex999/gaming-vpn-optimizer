using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GamingVpnOptimizer.Core.Interfaces;
using GamingVpnOptimizer.Core.Models;
using GamingVpnOptimizer.Data;

namespace GamingVpnOptimizer.App.Services;

/// <summary>
/// Manages UAC elevation safely using ShellExecute "runas" and an authenticated,
/// single-operation elevated helper over a user-ACL-restricted Named Pipe.
/// Never bypasses UAC and never stores administrator passwords.
/// </summary>
public sealed class WindowsElevationService : IElevationService
{
    private const int ErrorCancelled = 1223;
    private readonly AppPaths _paths;

    public WindowsElevationService(AppPaths paths)
    {
        _paths = paths;
    }

    public bool IsElevatedAdministrator
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public bool TryRelaunchElevated(string[]? preserveArgs = null, Action? beforeExitCleanup = null)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return false;

        var argsList = new List<string>();
        if (preserveArgs is not null)
        {
            foreach (var arg in preserveArgs)
            {
                if (string.IsNullOrWhiteSpace(arg)) continue;
                if (arg.Equals("--elevated-relaunch", StringComparison.OrdinalIgnoreCase)) continue;
                argsList.Add(arg.Contains(' ') ? $"\"{arg}\"" : arg);
            }
        }
        argsList.Add("--elevated-relaunch");

        // Release single-instance mutex prior to launching so the elevated child won't collide
        beforeExitCleanup?.Invoke();

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = string.Join(" ", argsList),
                UseShellExecute = true,
                Verb = "runas"
            };

            var proc = Process.Start(psi);
            return proc is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            // User declined UAC — continue smoothly in standard user mode
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ElevatedOperationResponse> ExecutePrivilegedOperationAsync(
        string operation,
        Dictionary<string, string> parameters,
        CancellationToken ct = default)
    {
        if (IsElevatedAdministrator)
        {
            // Already elevated; caller can execute directly
            return new ElevatedOperationResponse
            {
                Success = true,
                Outcome = OptimizationApplyOutcome.Success,
                Message = "Process is already running with Administrator privileges."
            };
        }

        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return new ElevatedOperationResponse
            {
                Success = false,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = "Unable to locate application executable for elevated helper launch."
            };
        }

        string operationId = Guid.NewGuid().ToString("N");
        string pipeName = $"GamingVpnOpt_Elev_{operationId}";
        string authToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string tokenFile = Path.Combine(_paths.RuntimeTempDirectory, $"elev_tok_{operationId}.bin");

        try
        {
            // Persist a DPAPI CurrentUser-encrypted one-time authentication token so only the same user
            // (and their elevated split-token process) can authenticate the helper IPC request.
            byte[] protectedToken = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(authToken),
                Encoding.UTF8.GetBytes(pipeName),
                DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(tokenFile, protectedToken, ct);

            var pipeSecurity = CreateRestrictedPipeSecurity();
            using var pipeServer = NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                4096,
                4096,
                pipeSecurity);

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"--elevated-helper \"{pipeName}\" \"{tokenFile}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            Process? helperProcess;
            try
            {
                helperProcess = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new ElevatedOperationResponse
                {
                    Success = false,
                    Outcome = OptimizationApplyOutcome.RequiresAdmin,
                    Message = "Administrator elevation (UAC) was cancelled. Continuing in standard user mode."
                };
            }

            if (helperProcess is null)
            {
                return new ElevatedOperationResponse
                {
                    Success = false,
                    Outcome = OptimizationApplyOutcome.Failed,
                    Message = "Failed to start elevated helper process."
                };
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));

            await pipeServer.WaitForConnectionAsync(timeoutCts.Token);

            var request = new ElevatedOperationRequest
            {
                AuthToken = authToken,
                Operation = operation,
                Parameters = parameters
            };

            using var writer = new StreamWriter(pipeServer, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipeServer, Encoding.UTF8, leaveOpen: true);

            await writer.WriteLineAsync(JsonSerializer.Serialize(request));
            string? responseLine = await reader.ReadLineAsync(timeoutCts.Token);

            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return new ElevatedOperationResponse
                {
                    Success = false,
                    Outcome = OptimizationApplyOutcome.Failed,
                    Message = "Elevated helper exited without returning a response."
                };
            }

            return JsonSerializer.Deserialize<ElevatedOperationResponse>(responseLine)
                   ?? new ElevatedOperationResponse
                   {
                       Success = false,
                       Outcome = OptimizationApplyOutcome.Failed,
                       Message = "Could not parse elevated helper response."
                   };
        }
        catch (OperationCanceledException)
        {
            return new ElevatedOperationResponse
            {
                Success = false,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = "Elevated operation timed out or was cancelled."
            };
        }
        catch (Exception ex)
        {
            return new ElevatedOperationResponse
            {
                Success = false,
                Outcome = OptimizationApplyOutcome.Failed,
                Message = $"Elevated helper failed: {ex.Message}"
            };
        }
        finally
        {
            try
            {
                if (File.Exists(tokenFile))
                    File.Delete(tokenFile);
            }
            catch { }
        }
    }

    private static PipeSecurity CreateRestrictedPipeSecurity()
    {
        var security = new PipeSecurity();
        var currentUserSid = WindowsIdentity.GetCurrent().User;
        if (currentUserSid is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                currentUserSid,
                PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        return security;
    }
}

