using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private void ConnectSelectedBus()
        {
            var draft = Snapshot();
            var selected = view.SelectedItems;
            var modules = (draft.Devices ?? new System.Collections.Generic.List<DeviceInstance>())
                .Where(module => selected.Contains(module.Id)).ToArray();
            if (selected.Length != 2 || modules.Length != 2) throw new InvalidDataException("请框选或 Shift 点击两个模块。");
            var left = modules[0];
            var right = modules[1];
            var shared = left.Definition.Ports.Intersect(right.Definition.Ports, StringComparer.OrdinalIgnoreCase).ToArray();
            var fields = Ask("连接模块总线", "按顺序逐位配对。端口使用逗号分隔，至少两对。", new[] {
                Tuple.Create(left.Name + " 端口", string.Join(",", shared.Length >= 2 ? shared : left.Definition.Ports.ToArray())),
                Tuple.Create(right.Name + " 端口", string.Join(",", shared.Length >= 2 ? shared : right.Definition.Ports.ToArray()))
            });
            if (fields == null) return;
            var first = BusTerminals(left, fields[0]);
            var second = BusTerminals(right, fields[1]);
            ApplySchematic(SchematicConnections.ConnectBus(draft, first, second));
            ShowMessage("已连接 " + first.Length + " 对总线端口");
        }

        private static SchematicTerminal[] BusTerminals(DeviceInstance module, string value)
        {
            return value.Split(',').Select(name =>
            {
                var pin = module.Definition.Ports.FindIndex(port => string.Equals(port, name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (pin < 0) throw new InvalidDataException(module.Name + " 没有端口 " + name);
                return new SchematicTerminal(module.Id, pin);
            }).ToArray();
        }

        private void InspectModule(string id)
        {
            try
            {
                var snapshot = Snapshot();
                var module = snapshot.Devices.Single(item => item.Id == id);
                var resolved = SchematicConnections.Resolve(snapshot);
                var contents = Project.Create(module.Definition.Name);
                foreach (var part in module.Definition.Parts)
                {
                    var copy = part.Copy();
                    var value = module.Overrides == null ? null : module.Overrides.FirstOrDefault(item =>
                        string.Equals(item.PartId, part.Id, StringComparison.OrdinalIgnoreCase));
                    if (value != null) copy.Value = value.Value;
                    contents.Parts.Add(copy);
                }
                contents.Environment = snapshot.Environment;
                using (var dialog = Window("原理图 / " + module.Name + " · " + module.Definition.Name, 850, 560))
                {
                    var diagram = new SchematicEditor { Project = contents };
                    var ports = new ListBox { Dock = DockStyle.Right, Width = 225, AccessibleName = "内部端口与外部网络" };
                    for (var index = 0; index < module.Definition.Ports.Count; index++)
                        ports.Items.Add(module.Definition.Ports[index] + " → " + resolved[new SchematicTerminal(module.Id, index)]);
                    ports.SelectedIndexChanged += delegate
                    {
                        if (ports.SelectedIndex >= 0) diagram.HighlightNetwork(module.Definition.Ports[ports.SelectedIndex]);
                    };
                    dialog.Controls.Add(diagram);
                    dialog.Controls.Add(ports);
                    dialog.ShowDialog(this);
                }
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }
    }
}
