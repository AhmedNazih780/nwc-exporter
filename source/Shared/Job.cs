using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;

namespace BackgroundNwcExport
{
    public class NwcSettings
    {
        public bool ExportLinks { get; set; }
        public bool SharedCoordinates { get; set; } = true;
        public bool ElementProperties { get; set; }
        public bool RoomGeometry { get; set; }
        public bool DivideIntoLevels { get; set; } = true;
        public double FacetingFactor { get; set; } = 1.0;
    }

    public class JobView
    {
        public string Name { get; set; }
        public string FileName { get; set; }
    }

    public class JobModel
    {
        /// <summary>Position in the desktop list, echoed back in every event.</summary>
        public int Index { get; set; }
        public string Path { get; set; }
        public List<JobView> Views { get; set; } = new List<JobView>();
    }

    /// <summary>Work order written by the desktop program and run by the add-in inside a hidden Revit.</summary>
    public class Job
    {
        /// <summary>Set only on the Revit process that the desktop program starts, so other Revit windows ignore it.</summary>
        public const string EnvironmentVariable = "BACKGROUND_NWC_EXPORT_JOB";

        public bool Export { get; set; }
        public string OutputFolder { get; set; }
        public NwcSettings Nwc { get; set; } = new NwcSettings();
        public List<JobModel> Models { get; set; } = new List<JobModel>();

        public static string JobFile(string folder) => System.IO.Path.Combine(folder, "job.xml");
        public static string EventFile(string folder) => System.IO.Path.Combine(folder, "events.txt");
        public static string StopFile(string folder) => System.IO.Path.Combine(folder, "stop");

        public void Save(string folder)
        {
            using (FileStream stream = File.Create(JobFile(folder)))
                new XmlSerializer(typeof(Job)).Serialize(stream, this);
        }

        public static Job Load(string folder)
        {
            using (FileStream stream = File.OpenRead(JobFile(folder)))
                return (Job)new XmlSerializer(typeof(Job)).Deserialize(stream);
        }
    }

    public enum EventKind { Started, Log, Status, View, ViewsDone, Saved, ViewFailed, ModelFailed, ModelDone, Finished }

    public class JobEvent
    {
        public EventKind Kind { get; set; }
        public int Index { get; set; }
        public string Text { get; set; }

        public override string ToString()
        {
            string text = (Text ?? "").Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n");
            return Kind + "\t" + Index + "\t" + text;
        }

        public static JobEvent Parse(string line)
        {
            string[] parts = line.Split(new[] { '\t' }, 3);
            var text = new StringBuilder();
            for (int i = 0; i < parts[2].Length; i++)
            {
                char c = parts[2][i];
                if (c == '\\' && i + 1 < parts[2].Length) c = parts[2][++i] == 'n' ? '\n' : '\\';
                text.Append(c);
            }
            return new JobEvent
            {
                Kind = (EventKind)Enum.Parse(typeof(EventKind), parts[0]),
                Index = int.Parse(parts[1]),
                Text = text.ToString()
            };
        }
    }

    public class EventWriter
    {
        private readonly string _file;
        public EventWriter(string folder) { _file = Job.EventFile(folder); }

        public void Write(EventKind kind, int index = -1, string text = "")
        {
            byte[] line = Encoding.UTF8.GetBytes(new JobEvent { Kind = kind, Index = index, Text = text } + "\n");
            using (var stream = new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                stream.Write(line, 0, line.Length);
        }
    }

    public class EventReader
    {
        private readonly string _file;
        private long _position;
        public EventReader(string folder) { _file = Job.EventFile(folder); }

        /// <summary>Returns complete new lines only; a half-written line is left for the next call.</summary>
        public List<JobEvent> ReadNew()
        {
            var events = new List<JobEvent>();
            if (!File.Exists(_file)) return events;
            using (var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                stream.Position = _position;
                var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
                _position += end;
                foreach (string line in Encoding.UTF8.GetString(bytes, 0, end)
                             .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    events.Add(JobEvent.Parse(line));
            }
            return events;
        }
    }
}
