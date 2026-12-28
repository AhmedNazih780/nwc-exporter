using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace BackgroundNwcExport
{
    public class Notifier : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class ViewItem : Notifier
    {
        private bool _selected;
        public string Name { get; set; }
        public bool Selected { get => _selected; set { _selected = value; Raise(nameof(Selected)); } }
        /// <summary>The model this view belongs to; the list groups by it.</summary>
        [XmlIgnore] public ModelItem Model { get; set; }
    }

    public class ModelItem : Notifier
    {
        private bool _selected = true;
        private string _status = "";
        private string _state = "";
        private double _progress;

        public string Path { get; set; }
        /// <summary>False until the views were read from the model for the first time.</summary>
        public bool ViewsRead { get; set; }
        public List<ViewItem> Views { get; set; } = new List<ViewItem>();
        public bool Selected { get => _selected; set { _selected = value; Raise(nameof(Selected)); } }

        [XmlIgnore] public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        [XmlIgnore] public string Folder => System.IO.Path.GetDirectoryName(Path);
        [XmlIgnore] public string Info { get; set; }
        /// <summary>Revit year the file was saved in, 0 when unknown.</summary>
        [XmlIgnore] public int Year { get; set; }
        [XmlIgnore] public string Status => _status;
        /// <summary>Empty, Busy, Done, Warning or Failed. Decides the color of the row.</summary>
        [XmlIgnore] public string State => _state;
        [XmlIgnore] public double Progress { get => _progress; set { _progress = value; Raise(nameof(Progress)); } }
        [XmlIgnore] public int SelectedViews => Views.Count(v => v.Selected);
        [XmlIgnore] public string ViewsText => ViewsRead ? SelectedViews + " of " + Views.Count + " views" : "Views not read";

        // Progress of the current run.
        [XmlIgnore] public List<string> NewViews { get; } = new List<string>();
        [XmlIgnore] public int Saved { get; set; }
        [XmlIgnore] public int Failed { get; set; }

        public void SetStatus(string status, string state = "")
        {
            _status = status;
            _state = state;
            Raise(nameof(Status));
            Raise(nameof(State));
        }

        /// <summary>True for all, false for none, null for some.</summary>
        [XmlIgnore] public bool? AllTicked =>
            SelectedViews == 0 ? false : SelectedViews == Views.Count ? true : (bool?)null;

        public void RefreshViewCount()
        {
            Raise(nameof(ViewsText));
            Raise(nameof(AllTicked));
        }
    }

    public class UserSettings
    {
        public List<ModelItem> Models { get; set; } = new List<ModelItem>();
        public string Keywords { get; set; } = "NAVIS, NWC";
        public string OutputFolder { get; set; } = "";
        public string NamePattern { get; set; } = "{model}_{view}";
        public NwcSettings Nwc { get; set; } = new NwcSettings();

        private static string Folder => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BackgroundNwcExport");
        private static string FilePath => System.IO.Path.Combine(Folder, "settings.xml");

        /// <summary>The user's own last session, or defaults.</summary>
        public static UserSettings Load()
        {
            try
            {
                if (File.Exists(FilePath)) return LoadFrom(FilePath);
            }
            catch (InvalidOperationException) { } // damaged file: start with defaults
            catch (IOException) { }
            return new UserSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            SaveTo(FilePath);
        }

        /// <summary>Also used for list files that a team shares.</summary>
        public static UserSettings LoadFrom(string path)
        {
            using (FileStream stream = File.OpenRead(path))
                return (UserSettings)new XmlSerializer(typeof(UserSettings)).Deserialize(stream);
        }

        public void SaveTo(string path)
        {
            using (FileStream stream = File.Create(path))
                new XmlSerializer(typeof(UserSettings)).Serialize(stream, this);
        }
    }

    public static class Naming
    {
        public static bool MatchesKeywords(string viewName, string keywords)
        {
            string[] words = (keywords ?? "").Split(',').Select(w => w.Trim()).Where(w => w.Length > 0).ToArray();
            return words.Any(w => viewName.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>Builds the file name and keeps it unique among the names already used in this run.</summary>
        public static string FileName(string pattern, string model, string view, ISet<string> used)
        {
            string name = (string.IsNullOrWhiteSpace(pattern) ? "{model}_{view}" : pattern)
                .Replace("{model}", model).Replace("{view}", view);
            foreach (char c in "<>:\"/\\|?*") name = name.Replace(c, '-');
            name = name.Trim().TrimEnd('.');

            string unique = name;
            for (int i = 2; !used.Add(unique.ToUpperInvariant()); i++) unique = name + "_" + i;
            return unique;
        }
    }
}
