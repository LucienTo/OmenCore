using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;

namespace OmenCore.Lite.Services
{
    /// <summary>
    /// Lite's two scheduled tasks, both "run with highest privileges" (an admin task runs without a UAC prompt; the
    /// approval is the elevated registration):
    /// - <see cref="StartupTaskName"/>: at log on, with --minimized. The flyout's "Run at Windows startup" button.
    /// - <see cref="LaunchTaskName"/>: no trigger, on demand only. A normal (non-admin) launch of OmenCoreLite.exe runs it
    ///   instead of asking for admin. Registered only while the exe lives under Program Files, where changing it needs
    ///   admin rights - from a user-writable folder, any program running as the user could swap the exe and get admin.
    /// Uses the Task Scheduler COM API (no temp XML file another program could swap before registration).
    /// </summary>
    internal static class ScheduledTasks
    {
        public const string StartupTaskName = "OmenCoreLite";
        public const string LaunchTaskName = "OmenCoreLite Launch";

        private const int TaskCreateOrUpdate = 6;
        private const int TaskLogonInteractiveToken = 3;

        /// <summary>
        /// Every way a Task Scheduler call fails here. A missing task is HRESULT 0x80070002, which the dynamic COM
        /// binder raises as FileNotFoundException, not COMException (that crashed Lite on 2026-12-01).
        /// </summary>
        private static bool IsSchedulerFailure(Exception ex) =>
            ex is COMException or UnauthorizedAccessException or IOException or InvalidCastException or ArgumentException
               or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

        private static dynamic? Connect()
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) return null;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            return service;
        }

        private static dynamic? GetTask(string name)
        {
            try
            {
                var service = Connect();
                return service?.GetFolder("\\").GetTask(name);
            }
            catch (Exception ex) when (IsSchedulerFailure(ex))
            {
                return null; // not found or not readable
            }
        }

        public static bool Exists(string name) => GetTask(name) != null;

        /// <summary>The program the task starts, or null when the task doesn't exist.</summary>
        public static string? GetCommand(string name)
        {
            var task = GetTask(name);
            if (task == null) return null;
            try
            {
                foreach (dynamic action in task.Definition.Actions)
                {
                    return (string)action.Path;
                }
            }
            catch (Exception ex) when (IsSchedulerFailure(ex)) { }
            return null;
        }

        /// <summary>Runs the task if it exists and starts <paramref name="expectedExe"/>. Works without admin rights.</summary>
        public static bool TryRun(string name, string expectedExe)
        {
            var task = GetTask(name);
            if (task == null) return false;
            try
            {
                string? command = null;
                foreach (dynamic action in task.Definition.Actions) { command = (string)action.Path; break; }
                if (!string.Equals(command, expectedExe, StringComparison.OrdinalIgnoreCase)) return false;

                task.Run(null);
                return true;
            }
            catch (Exception ex) when (IsSchedulerFailure(ex)) { return false; }
        }

        /// <summary>Creates or replaces a task. Needs admin rights (Lite is elevated when it calls this).</summary>
        public static string? Register(string name, string exePath, bool atLogon)
        {
            try
            {
                var service = Connect();
                if (service == null) return "Task Scheduler is not available";
                service.GetFolder("\\").RegisterTask(name, BuildXml(exePath, atLogon), TaskCreateOrUpdate,
                    null, null, TaskLogonInteractiveToken, null);
                return null;
            }
            catch (Exception ex) when (IsSchedulerFailure(ex)) { return ex.Message; }
        }

        public static string? Delete(string name)
        {
            try
            {
                var service = Connect();
                if (service == null) return "Task Scheduler is not available";
                service.GetFolder("\\").DeleteTask(name, 0);
                return null;
            }
            catch (Exception ex) when (IsSchedulerFailure(ex)) { return ex.Message; }
        }

        /// <summary>True when the exe is under Program Files, so only admins can replace it.</summary>
        public static bool IsInProtectedFolder(string exePath)
        {
            foreach (var root in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
                if (Path.GetFullPath(exePath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string BuildXml(string exePath, bool atLogon)
        {
            var exe = SecurityElement.Escape(exePath);
            var dir = SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? string.Empty);
            var triggers = atLogon
                ? @"<Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>"
                : "<Triggers />";
            var description = atLogon
                ? "Start OmenCore Lite with Windows (elevated)"
                : "Open OmenCore Lite without a UAC prompt (on demand only)";
            // The launch task runs while Lite may already be running (then the new copy shows the running copy's
            // flyout and exits), so it must allow parallel instances.
            var multiple = atLogon ? "IgnoreNew" : "Parallel";
            var arguments = atLogon ? "<Arguments>--minimized</Arguments>" : string.Empty;
            return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.4"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>{description}</Description>
  </RegistrationInfo>
  {triggers}
  <Principals>
    <Principal id=""Author"">
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>{multiple}</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{exe}</Command>
      {arguments}
      <WorkingDirectory>{dir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
        }
    }
}
