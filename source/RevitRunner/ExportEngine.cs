using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace BackgroundNwcExport
{
    /// <summary>
    /// One model opened in memory only. The source file is never written to:
    /// workshared models are detached and nothing is ever saved.
    /// </summary>
    public sealed class ModelSession : IDisposable
    {
        private readonly string _tempFolder;
        private readonly Action<string> _log;
        public Document Doc { get; }

        private ModelSession(Document doc, string tempFolder, Action<string> log)
        {
            _log = log;
            Doc = doc;
            _tempFolder = tempFolder;
        }

        public static ModelSession Open(Application app, string path, bool loadLinks, Action<string> log)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("File not found: " + path);

            BasicFileInfo info = BasicFileInfo.Extract(path);
            if (info.IsSavedInLaterVersion)
                throw new InvalidOperationException("Saved in a newer Revit version (" + info.Format + ").");

            string temp = Path.Combine(Path.GetTempPath(), "BackgroundNwcExport", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                string openPath = path;
                if (loadLinks)
                {
                    // Relative link paths only resolve from the original location, so open it there.
                    if (app.Documents.Cast<Document>().Any(d => SamePath(d.PathName, path)))
                        throw new InvalidOperationException(
                            "This model is already loaded in this Revit window. Close it, or turn off \"Include Revit links\".");
                }
                else
                {
                    openPath = Path.Combine(temp, Path.GetFileName(path));
                    File.Copy(path, openPath);
                    File.SetAttributes(openPath, FileAttributes.Normal);
                    UnloadRevitLinks(path, openPath);
                }

                var options = new OpenOptions();
                if (info.IsWorkshared)
                {
                    options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                    options.SetOpenWorksetsConfiguration(
                        new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
                }

                Document doc = app.OpenDocumentFile(
                    ModelPathUtils.ConvertUserVisiblePathToModelPath(openPath), options);
                return new ModelSession(doc, temp, log);
            }
            catch
            {
                DeleteFolder(temp);
                throw;
            }
        }

        /// <summary>Marks Revit links as unloaded in the temporary copy, which makes opening much lighter.</summary>
        private static void UnloadRevitLinks(string sourcePath, string copyPath)
        {
            ModelPath source = ModelPathUtils.ConvertUserVisiblePathToModelPath(sourcePath);
            ModelPath copy = ModelPathUtils.ConvertUserVisiblePathToModelPath(copyPath);
            TransmissionData original = TransmissionData.ReadTransmissionData(source);
            TransmissionData data = TransmissionData.ReadTransmissionData(copy);
            if (original == null || data == null) return;

            foreach (ElementId id in data.GetAllExternalFileReferenceIds())
            {
                ExternalFileReference reference = original.GetLastSavedReferenceData(id);
                if (reference == null) continue;

                if (reference.ExternalFileReferenceType == ExternalFileReferenceType.RevitLink)
                {
                    data.SetDesiredReferenceData(id, reference.GetPath(), reference.PathType, false);
                }
                else if (reference.ExternalFileReferenceType == ExternalFileReferenceType.CADLink
                         && reference.PathType == PathType.Relative)
                {
                    // Keep relative CAD links working from the temporary folder.
                    data.SetDesiredReferenceData(id, reference.GetAbsolutePath(), PathType.Absolute,
                        reference.GetLinkedFileStatus() == LinkedFileStatus.Loaded);
                }
            }
            data.IsTransmitted = true;
            TransmissionData.WriteTransmissionData(copy, data);
        }

        public List<string> Get3DViewNames()
        {
            return Views().Select(v => v.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private IEnumerable<View3D> Views()
        {
            return new FilteredElementCollector(Doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective);
        }

        /// <summary>Exports one view. The previous NWC is replaced only after a successful export.</summary>
        public string ExportView(string viewName, string outputFolder, string fileName, NwcSettings s)
        {
            View3D view = Views().FirstOrDefault(v => v.Name == viewName);
            if (view == null)
                throw new InvalidOperationException("3D view not found in the model.");

            using (var options = new NavisworksExportOptions())
            {
                options.ExportScope = NavisworksExportScope.View;
                options.ViewId = view.Id;
                options.ExportLinks = s.ExportLinks;
                options.Coordinates = s.SharedCoordinates
                    ? NavisworksCoordinates.Shared : NavisworksCoordinates.Internal;
                options.ConvertElementProperties = s.ElementProperties;
                options.ExportRoomGeometry = s.RoomGeometry;
                options.DivideFileIntoLevels = s.DivideIntoLevels;
                options.FacetingFactor = s.FacetingFactor;
                options.ExportElementIds = true;
                options.Parameters = NavisworksParameters.All;

                string staging = Path.Combine(_tempFolder, "nwc");
                Directory.CreateDirectory(staging);
                Doc.Export(staging, fileName, options);

                string produced = Path.Combine(staging, fileName + ".nwc");
                // The exporter can finish without an error and still write nothing.
                if (!File.Exists(produced) || new FileInfo(produced).Length == 0)
                    throw new InvalidOperationException("No NWC was produced. The view may have no visible elements.");

                Directory.CreateDirectory(outputFolder);
                string target = Path.Combine(outputFolder, fileName + ".nwc");
                File.Copy(produced, target, true);
                File.Delete(produced);
                return target;
            }
        }

        public void Dispose()
        {
            string title = Doc.Title;
            try
            {
                if (!Doc.Close(false)) _log("Revit did not release " + title + " from memory. Restart Revit after the batch.");
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException)
            {
                _log("Closing " + title + " failed: " + ex.Message);
            }
            finally { DeleteFolder(_tempFolder); }
        }

        private static bool SamePath(string a, string b)
        {
            return !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static void DeleteFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>While alive, answers Revit's messages so an unattended batch does not stop. Everything is logged.</summary>
    public sealed class DialogGuard : IDisposable
    {
        private readonly UIApplication _app;
        private readonly Action<string> _log;

        public DialogGuard(UIApplication app, Action<string> log)
        {
            _app = app;
            _log = log;
            _app.DialogBoxShowing += OnDialog;
            _app.Application.FailuresProcessing += OnFailures;
        }

        private void OnDialog(object sender, DialogBoxShowingEventArgs e)
        {
            int answer = 1; // OK
            if (e.DialogId == "TaskDialog_Unresolved_References") answer = 1002; // ignore and continue
            else if (e.DialogId == "TaskDialog_Missing_Third_Party_Updater") answer = 1001; // continue
            bool accepted = e.OverrideResult(answer);
            _log("Revit message " + (accepted ? "answered" : "left open") + ": " + e.DialogId);
        }

        private void OnFailures(object sender, FailuresProcessingEventArgs e)
        {
            FailuresAccessor failures = e.GetFailuresAccessor();
            bool resolved = false;
            foreach (FailureMessageAccessor f in failures.GetFailureMessages())
            {
                if (f.GetSeverity() == FailureSeverity.Warning)
                {
                    failures.DeleteWarning(f);
                }
                else if (f.HasResolutions())
                {
                    _log("Revit error resolved in the temporary model: " + f.GetDescriptionText());
                    failures.ResolveFailure(f);
                    resolved = true;
                }
                else
                {
                    _log("Revit error: " + f.GetDescriptionText());
                }
            }
            e.SetProcessingResult(resolved
                ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue);
        }

        public void Dispose()
        {
            _app.DialogBoxShowing -= OnDialog;
            _app.Application.FailuresProcessing -= OnFailures;
        }
    }
}
