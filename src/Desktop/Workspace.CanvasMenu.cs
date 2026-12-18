using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private const string FragmentHeader = "ElectroForge schematic fragment v1\n";

        private void BuildCanvasMenu(ToolStripItemCollection items, PointF location)
        {
            var selected = view.SelectedItems;
            var hasSelection = selected.Length > 0;
            var hasWire = view.SelectedWire != null;
            var canEdit = !running && !instrumentRunning;
            if (items.Count > 0) items.Add(new ToolStripSeparator());
            if (!hasWire && !hasSelection)
            {
                AddPlacementMenu(items, location, canEdit);
                items.Add(new ToolStripSeparator());
            }
            AddMenu(items, "剪切", () => CopySelection(true), Keys.Control | Keys.X, hasSelection && canEdit);
            AddMenu(items, "复制", () => CopySelection(false), Keys.Control | Keys.C, hasSelection);
            AddMenu(items, "粘贴到此处", () => PasteClipboard(location), Keys.Control | Keys.V, canEdit && ReadFragmentText() != null);
            AddMenu(items, hasWire ? "删除导线" : "删除选中", DeleteCanvasSelection, Keys.Delete, canEdit && (hasSelection || hasWire));
            AddMenu(items, "全选元件和接点", view.SelectAllItems, Keys.Control | Keys.A, view.HasItems);
            if (hasSelection)
            {
                AddMenu(items, "将选中内容另存为片段…", SaveSelection);
                var modules = view.DisplayedProject.Devices;
                if (selected.Length == 2 && modules != null && modules.Count(module => selected.Contains(module.Id)) == 2)
                    AddMenu(items, "连接所选模块总线…", ConnectSelectedBus, enabled: canEdit);
            }

            items.Add(new ToolStripSeparator());
            var analysisMenu = new ToolStripMenuItem("仿真与检查");
            AddMenu(analysisMenu.DropDownItems, "仿真设置…", () => OpenSimulationSettings());
            AddMenu(analysisMenu.DropDownItems, "直流工作点", () => OpenSimulationSettings(0));
            AddMenu(analysisMenu.DropDownItems, "瞬态波形", () => OpenSimulationSettings(1));
            AddMenu(analysisMenu.DropDownItems, "直流扫描", () => OpenSimulationSettings(2));
            AddMenu(analysisMenu.DropDownItems, "交流频率响应", () => OpenSimulationSettings(3));
            AddMenu(analysisMenu.DropDownItems, "逻辑分析仪…", OpenLogicCapture);
            AddMenu(analysisMenu.DropDownItems, "电气规则检查…", CheckCircuit);
            items.Add(analysisMenu);
            AddMenu(items, "整理布局与布线", TidySchematicLayout, enabled: canEdit && view.HasItems);
            AddMenu(items, "自动避障布线", AutoRouteSchematic, enabled: canEdit && view.HasItems);
            AddMenu(items, "适应画布", view.FitAll, enabled: view.HasItems);
        }

        private void TidySchematicLayout()
        {
            if (running || instrumentRunning) return;
            ChangeSchematic(() => SchematicLayout.TidyLayout(Snapshot(), true));
            view.FitAll();
            var report = SchematicLayout.Audit(Snapshot(false));
            ShowMessage("已整理布局与避障布线 · 评分 " + report.Score + "/100（重叠=" + report.ItemOverlaps +
                "，穿件=" + report.WireBodyCollisions + "，交叉=" + report.WireCrossings + "）");
        }

        private void AutoRouteSchematic()
        {
            if (running || instrumentRunning) return;
            ChangeSchematic(() => SchematicLayout.AutoRoute(Snapshot()));
            var report = SchematicLayout.Audit(Snapshot(false));
            ShowMessage("已完成自动避障布线 · 评分 " + report.Score + "/100（穿件=" + report.WireBodyCollisions +
                "，交叉=" + report.WireCrossings + "，拐点=" + report.TotalBends + "）");
        }

        private void AddPlacementMenu(ToolStripItemCollection items, PointF location, bool enabled)
        {
            var place = new ToolStripMenuItem("放置") { Enabled = enabled };
            AddMenu(place.DropDownItems, "选择元件…", () => ChooseCanvasPart(location), Keys.Control | Keys.W);
            AddMenu(place.DropDownItems, "接地符号 GND", () => PlaceSchematicItem(SchematicEditor.GroundItem, location));
            AddMenu(place.DropDownItems, "设备文件…", () => OpenDevice(location));
            AddMenu(place.DropDownItems, "导入 KiCad 符号库…", () => BrowseKiCadLibrary(location));
            AddMenu(place.DropDownItems, "导入片段工程…", () => OpenFragment(location));
            items.Add(place);
        }

        private void ChooseCanvasPart(PointF? location = null)
        {
            ShowLibraryBrowser(librarySymbols.Values, location, includeBuiltIns: true);
        }

        private bool HandleCanvasShortcut(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.A:
                    view.SelectAllItems();
                    return true;
                case Keys.Control | Keys.C:
                    CanvasCommand(() => CopySelection(false));
                    return true;
                case Keys.Control | Keys.W:
                    if (!running && !instrumentRunning) CanvasCommand(() => ChooseCanvasPart());
                    return true;
                case Keys.Control | Keys.V:
                    if (!running && !instrumentRunning) CanvasCommand(() => PasteClipboard(view.ViewCenter));
                    return true;
                case Keys.Control | Keys.X:
                    if (!running && !instrumentRunning) CanvasCommand(() => CopySelection(true));
                    return true;
                case Keys.Delete:
                    if (!running && !instrumentRunning) CanvasCommand(DeleteCanvasSelection);
                    return true;
                default:
                    return false;
            }
        }

        private void CanvasCommand(Action action)
        {
            try { action(); }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        private void DeleteCanvasSelection()
        {
            var ids = view.SelectedItems;
            var wire = view.SelectedWire;
            if (ids.Length == 0 && wire == null) return;
            var draft = Snapshot();
            if (wire != null) draft = SchematicConnections.RemoveWire(draft, wire);
            foreach (var id in ids) draft = SchematicConnections.RemoveItem(draft, id);
            ApplySchematic(draft);
        }

        private Project CaptureSelection()
        {
            var source = Snapshot();
            var selected = new HashSet<string>(view.SelectedItems, StringComparer.OrdinalIgnoreCase);
            if (selected.Count == 0) return null;

            var positions = LayoutItem.For(source).ToDictionary(item => item.Id, item => item.Center, StringComparer.OrdinalIgnoreCase);
            var fragment = Project.Create("原理图片段");
            fragment.Parts = source.Parts.Where(part => selected.Contains(part.Id)).ToList();
            fragment.Devices = (source.Devices ?? new List<DeviceInstance>()).Where(device => selected.Contains(device.Id)).ToList();
            fragment.Grounds = (source.Grounds ?? new List<GroundSymbol>()).Where(ground => selected.Contains(ground.Id)).ToList();
            fragment.Junctions = (source.Junctions ?? new List<WireJunction>()).Where(junction => selected.Contains(junction.Id)).ToList();
            fragment.Oscilloscopes = (source.Oscilloscopes ?? new List<SchematicInstrument>())
                .Where(instrument => selected.Contains(instrument.Id))
                .Select(instrument =>
                {
                    var copy = new SchematicInstrument { Id = instrument.Id, Kind = instrument.Kind, X = instrument.X, Y = instrument.Y };
                    copy.CopySettingsFrom(instrument);
                    return copy;
                }).ToList();
            fragment.Wires = (source.Wires ?? new List<SchematicWire>()).Where(wire =>
                selected.Contains(wire.From.Id) && selected.Contains(wire.To.Id)).ToList();
            foreach (var part in fragment.Parts)
            {
                part.X = positions[part.Id].X;
                part.Y = positions[part.Id].Y;
            }
            foreach (var device in fragment.Devices)
            {
                device.X = positions[device.Id].X;
                device.Y = positions[device.Id].Y;
                ResolveAssets(device.Definition.References, path);
            }
            return fragment;
        }

        private void CopySelection(bool cut)
        {
            var fragment = CaptureSelection();
            if (fragment == null) return;
            var text = FragmentHeader + Json.ToString(fragment);
            if (text.Length > 1024 * 1024) throw new InvalidDataException("选区片段超过剪贴板可粘贴的大小，请另存为片段。");
            Clipboard.SetText(text, TextDataFormat.UnicodeText);
            if (cut) DeleteCanvasSelection();
            ShowMessage(cut ? "已剪切原理图选区" : "已复制原理图选区");
        }

        private static string ReadFragmentText()
        {
            try
            {
                var text = Clipboard.GetText(TextDataFormat.UnicodeText);
                return text.StartsWith(FragmentHeader, StringComparison.Ordinal) ? text : null;
            }
            catch (ExternalException) { return null; }
        }

        private void PasteClipboard(PointF location)
        {
            var text = ReadFragmentText();
            if (text == null) { ShowMessage("剪贴板中没有 ElectroForge 原理图片段"); return; }
            if (text.Length > 1024 * 1024) throw new InvalidDataException("剪贴板中的片段超过 1 MiB。");
            PasteFragment(Json.FromString<Project>(text.Substring(FragmentHeader.Length)), location);
        }

        private void SaveSelection()
        {
            var fragment = CaptureSelection();
            if (fragment == null) return;
            using (var dialog = new SaveFileDialog { Filter = "ElectroForge 片段工程 (*.efproj)|*.efproj", DefaultExt = "efproj" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    ProjectStore.Save(dialog.FileName, fragment);
                    ShowMessage("已保存原理图片段");
                }
        }

        private void OpenFragment(PointF location)
        {
            using (var dialog = new OpenFileDialog { Filter = "ElectroForge 片段工程 (*.efproj)|*.efproj" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var fragment = ProjectStore.Load(dialog.FileName);
                    foreach (var device in fragment.Devices ?? new List<DeviceInstance>())
                        ResolveAssets(device.Definition.References, dialog.FileName);
                    PasteFragment(fragment, location);
                }
        }

        private void PasteFragment(Project fragment, PointF location)
        {
            Circuit.Validate(fragment, false);
            var layout = LayoutItem.For(fragment);
            if (layout.Count == 0) return;
            var draft = Snapshot();
            var positions = layout.ToDictionary(item => item.Id, item => item.Center, StringComparer.OrdinalIgnoreCase);
            var dx = location.X - layout.Min(item => item.Center.X);
            var dy = location.Y - layout.Min(item => item.Center.Y);
            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var nets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string> net = name =>
            {
                name = Circuit.Net(name);
                if (name == "0") return name;
                string mapped;
                if (!nets.TryGetValue(name, out mapped)) nets.Add(name, mapped = "n_" + Guid.NewGuid().ToString("N").Substring(0, 24));
                return mapped;
            };

            foreach (var part in fragment.Parts)
            {
                var copy = draft.Add(part.Kind, net(part.Positive), net(part.Negative), part.Value,
                    Circuit.PinCount(part.Kind) >= 3 ? net(part.ControlPositive) : null,
                    Circuit.PinCount(part.Kind) >= 4 ? net(part.ControlNegative) : null);
                copy.X = positions[part.Id].X + dx;
                copy.Y = positions[part.Id].Y + dy;
                copy.Mirrored = LayoutItem.IsMirrored(part);
                copy.Rotation = part.Rotation;
                copy.PhaseDegrees = part.PhaseDegrees;
                copy.FrequencyHz = part.FrequencyHz;
                copy.LibrarySymbol = part.LibrarySymbol;
                copy.ImportedSymbol = part.ImportedSymbol;
                ids.Add(part.Id, copy.Id);
            }
            foreach (var device in fragment.Devices ?? new List<DeviceInstance>())
            {
                var copy = Devices.Instantiate(draft, device.Definition, device.Nets.Select(net));
                copy.X = positions[device.Id].X + dx;
                copy.Y = positions[device.Id].Y + dy;
                copy.Overrides = device.Overrides;
                ids.Add(device.Id, copy.Id);
            }
            foreach (var ground in fragment.Grounds ?? new List<GroundSymbol>())
                ids.Add(ground.Id, SchematicConnections.PlaceGround(draft, ground.X + dx, ground.Y + dy).Id);
            foreach (var instrument in fragment.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var placed = SchematicConnections.PlaceInstrument(draft, instrument.EffectiveKind,
                    instrument.X + dx, instrument.Y + dy);
                placed.CopySettingsFrom(instrument);
                ids.Add(instrument.Id, placed.Id);
            }
            if (draft.Junctions == null) draft.Junctions = new List<WireJunction>();
            foreach (var junction in fragment.Junctions ?? new List<WireJunction>())
            {
                var copy = new WireJunction { Id = Guid.NewGuid().ToString("D"), X = junction.X + dx, Y = junction.Y + dy };
                draft.Junctions.Add(copy);
                ids.Add(junction.Id, copy.Id);
            }
            if (draft.Wires == null) draft.Wires = new List<SchematicWire>();
            var buses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wire in fragment.Wires ?? new List<SchematicWire>())
            {
                string bus = null;
                if (wire.Bus != null && !buses.TryGetValue(wire.Bus, out bus))
                    buses.Add(wire.Bus, bus = Guid.NewGuid().ToString("D"));
                draft.Wires.Add(new SchematicWire {
                    Id = Guid.NewGuid().ToString("D"), Bus = bus,
                    From = new SchematicTerminal(ids[wire.From.Id], wire.From.Pin),
                    To = new SchematicTerminal(ids[wire.To.Id], wire.To.Pin),
                    Route = wire.Route == null ? null : wire.Route.Select(point =>
                        new RoutePoint { X = point.X + dx, Y = point.Y + dy }).ToList()
                });
            }

            ApplySchematic(draft);
            view.SelectItems(ids.Values);
            ShowMessage("已粘贴原理图片段 · 接地沿用工程参考地");
        }

    }
}
