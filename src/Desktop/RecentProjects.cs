using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    [DataContract]
    internal sealed class RecentProjectEntry
    {
        [DataMember(Name = "path")] public string Path { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "mode")] public string Mode { get; set; }
        [DataMember(Name = "openedAtUtc")] public string OpenedAtUtc { get; set; }
    }

    [DataContract]
    internal sealed class RecentProjectList
    {
        [DataMember(Name = "items")] public List<RecentProjectEntry> Items { get; set; }
    }

    /// <summary>Lightweight recent-projects store under %LOCALAPPDATA%\ElectroForge\recent.json.</summary>
    internal static class RecentProjects
    {
        private const int MaxEntries = 8;

        private static string StorePath
        {
            get
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(root, "ElectroForge", "recent.json");
            }
        }

        internal static List<RecentProjectEntry> Load(bool onlyExisting = true)
        {
            try
            {
                var file = StorePath;
                if (!File.Exists(file)) return new List<RecentProjectEntry>();
                RecentProjectList list;
                using (var stream = File.OpenRead(file))
                    list = Json.Read(typeof(RecentProjectList), stream) as RecentProjectList;
                var items = list != null && list.Items != null ? list.Items : new List<RecentProjectEntry>();
                if (onlyExisting) items = items.Where(item => !string.IsNullOrWhiteSpace(item.Path) && File.Exists(item.Path)).ToList();
                return items.Take(MaxEntries).ToList();
            }
            catch (Exception)
            {
                return new List<RecentProjectEntry>();
            }
        }

        internal static void Record(string filePath, Project project)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            try
            {
                var full = Path.GetFullPath(filePath);
                var items = Load(false)
                    .Where(item => !string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var has3D = project != null && project.Blocks != null && project.Blocks.Instances != null && project.Blocks.Instances.Count > 0;
                var title = project != null && !string.IsNullOrWhiteSpace(project.Name)
                    ? project.Name.Trim()
                    : Path.GetFileNameWithoutExtension(full);
                items.Insert(0, new RecentProjectEntry
                {
                    Path = full,
                    Name = title,
                    Mode = has3D ? "2D+3D 机电" : "2D 电路",
                    OpenedAtUtc = DateTime.UtcNow.ToString("o")
                });
                if (items.Count > MaxEntries) items = items.Take(MaxEntries).ToList();
                var dir = Path.GetDirectoryName(StorePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Json.Save(StorePath, new RecentProjectList { Items = items });
            }
            catch (Exception)
            {
                // Non-fatal: never block save/open on user profile storage issues.
            }
        }
    }
}
