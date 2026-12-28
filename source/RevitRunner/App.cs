using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace BackgroundNwcExport
{
    /// <summary>
    /// Does nothing in a normal Revit window. When the desktop program starts Revit with a job,
    /// it runs the job as soon as Revit is ready and then closes that Revit.
    /// </summary>
    public class App : IExternalApplication
    {
        private string _folder;
        private EventWriter _events;

        public Result OnStartup(UIControlledApplication application)
        {
            _folder = Environment.GetEnvironmentVariable(Job.EnvironmentVariable);
            if (!string.IsNullOrEmpty(_folder) && File.Exists(Job.JobFile(_folder)))
                application.ControlledApplication.ApplicationInitialized += OnReady;
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private void OnReady(object sender, ApplicationInitializedEventArgs e)
        {
            _events = new EventWriter(_folder);
            var uiapp = new UIApplication((Application)sender);
            try
            {
                _events.Write(EventKind.Started);
                if (!OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
                    throw new InvalidOperationException("The Navisworks NWC Export Utility for Revit "
                        + uiapp.Application.VersionNumber + " is not installed.");
                RunJob(uiapp, Job.Load(_folder));
                _events.Write(EventKind.Finished);
            }
            catch (Exception ex)
            {
                _events.Write(EventKind.Finished, -1, ex.Message);
            }
            PostMessage(uiapp.MainWindowHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
        }

        private bool StopRequested => File.Exists(Job.StopFile(_folder));

        private void RunJob(UIApplication uiapp, Job job)
        {
            using (new DialogGuard(uiapp, text => _events.Write(EventKind.Log, -1, text)))
            {
                foreach (JobModel model in job.Models)
                {
                    if (StopRequested) return;
                    _events.Write(EventKind.Status, model.Index, "Opening...");
                    try
                    {
                        using (ModelSession session = ModelSession.Open(uiapp.Application, model.Path,
                                   job.Export && job.Nwc.ExportLinks, text => _events.Write(EventKind.Log, -1, text)))
                        {
                            if (job.Export) ExportViews(session, job, model);
                            else SendViews(session, model);
                        }
                        _events.Write(EventKind.ModelDone, model.Index);
                    }
                    catch (Exception ex)
                    {
                        _events.Write(EventKind.ModelFailed, model.Index, ex.Message);
                    }
                }
            }
        }

        private void SendViews(ModelSession session, JobModel model)
        {
            List<string> names = session.Get3DViewNames();
            foreach (string name in names) _events.Write(EventKind.View, model.Index, name);
            _events.Write(EventKind.ViewsDone, model.Index);
        }

        private void ExportViews(ModelSession session, Job job, JobModel model)
        {
            for (int i = 0; i < model.Views.Count; i++)
            {
                if (StopRequested) return;
                JobView view = model.Views[i];
                _events.Write(EventKind.Status, model.Index, "Exporting " + (i + 1) + " of " + model.Views.Count);
                try
                {
                    _events.Write(EventKind.Saved, model.Index,
                        session.ExportView(view.Name, job.OutputFolder, view.FileName, job.Nwc));
                }
                catch (Exception ex)
                {
                    _events.Write(EventKind.ViewFailed, model.Index, view.Name + ": " + ex.Message);
                }
            }
        }

        private const uint WmClose = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
