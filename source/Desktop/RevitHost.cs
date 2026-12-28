using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace BackgroundNwcExport
{
    /// <summary>Starts its own hidden Revit for one job, follows it, and makes sure that same process ends.</summary>
    public class RevitHost
    {
        private static readonly TimeSpan SlowStart = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(60);

        private Process _process;
        private string _folder;
        private bool _hide = true;

        public static IEnumerable<int> InstalledYears() =>
            Enumerable.Range(2022, 6).Where(year => File.Exists(RevitExe(year)));

        public static bool RunnerInstalled(int year) => File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Autodesk", "Revit", "Addins", year.ToString(), "BackgroundNwcExport.addin"));

        private static string RevitExe(int year) => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Revit " + year, "Revit.exe");

        /// <summary>Runs the job and reports every event. Returns an error text, or null when Revit finished the job.</summary>
        public async Task<string> RunAsync(int year, Job job, Action<JobEvent> onEvent, Action<string> log)
        {
            _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BackgroundNwcExport", "jobs", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
            try
            {
                job.Save(_folder);
                var start = new ProcessStartInfo(RevitExe(year), "/nosplash /min") { UseShellExecute = false };
                start.EnvironmentVariables[Job.EnvironmentVariable] = _folder;
                _process = Process.Start(start);

                var events = new EventReader(_folder);
                var clock = Stopwatch.StartNew();
                bool started = false, warned = false;
                while (true)
                {
                    bool exited = _process.HasExited; // checked first, so the last events are still read below
                    if (_hide) SetRevitVisible(false);
                    foreach (JobEvent e in events.ReadNew())
                    {
                        if (e.Kind == EventKind.Started) started = true;
                        if (e.Kind == EventKind.Finished)
                        {
                            await CloseAsync();
                            return string.IsNullOrEmpty(e.Text) ? null : e.Text;
                        }
                        onEvent(e);
                    }
                    if (exited) return "Revit " + year + " closed before the work was finished.";
                    if (!started && !warned && clock.Elapsed > SlowStart)
                    {
                        warned = true;
                        log("Revit is still starting. It may be waiting for an answer: click \"Show Revit\".");
                    }
                    await Task.Delay(300);
                }
            }
            catch (Win32Exception ex)
            {
                return "Revit " + year + " could not be started: " + ex.Message;
            }
            finally
            {
                _process?.Dispose();
                _process = null;
                try { Directory.Delete(_folder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Asks the add-in to stop after the view or model it is working on.</summary>
        public void RequestStop()
        {
            if (_process != null) File.WriteAllText(Job.StopFile(_folder), "");
        }

        public void ShowRevit()
        {
            _hide = false;
            if (_process != null) SetRevitVisible(true);
        }

        private async Task CloseAsync()
        {
            var clock = Stopwatch.StartNew();
            while (!_process.HasExited && clock.Elapsed < ExitWait)
            {
                if (_hide) SetRevitVisible(false);
                await Task.Delay(300);
            }
            // Only the process started above, after its work is done and with nothing to save.
            if (!_process.HasExited) _process.Kill();
        }

        /// <summary>Hides or shows the main window only. Messages from Revit stay visible so they can be answered.</summary>
        private void SetRevitVisible(bool visible)
        {
            uint processId = (uint)_process.Id;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out uint owner);
                if (owner != processId || GetWindow(window, GwOwner) != IntPtr.Zero) return true;
                var title = new StringBuilder(256);
                GetWindowText(window, title, title.Capacity);
                if (!title.ToString().StartsWith("Autodesk Revit", StringComparison.Ordinal)) return true;
                if (visible) ShowWindow(window, SwRestore);
                else if (IsWindowVisible(window)) ShowWindow(window, SwHide);
                return true;
            }, IntPtr.Zero);
        }

        private const uint GwOwner = 4;
        private const int SwHide = 0;
        private const int SwRestore = 9;

        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    }
}
