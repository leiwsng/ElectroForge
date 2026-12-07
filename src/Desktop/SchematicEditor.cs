using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class LayoutItem
    {
        public string Id, Name, Kind, Value;
        public ImportedSymbol ImportedSymbol;
        public PointF Center;
        public string[] Nets, Ports, NamedNets;
        public bool Device, Mirrored, Ground, Junction, Closed;
        public int Rotation;
        public bool Vertical { get { return Rotation % 2 != 0; } }
        public float Height { get { return Device ? (float)Math.Max(44, Math.Ceiling(Nets.Length / 2.0) * 18 + 12) : Vertical ? 44 : 40; } }

        public RectangleF Body
        {
            get { return Junction ? new RectangleF(Center.X - 8, Center.Y - 8, 16, 16) :
                Ground ? new RectangleF(Center.X - 14, Center.Y - 8, 28, 36) :
                new RectangleF(Center.X - (Vertical ? 20 : 43), Center.Y - Height / 2, Vertical ? 40 : 86, Height); }
        }

        public int Side(int index)
        {
            var left = index < (Nets.Length + 1) / 2;
            return left != Mirrored ? -1 : 1;
        }

        public PointF Pin(int index)
        {
            if (Ground || Junction) return Center;
            if (!Device)
            {
                var direction = Direction(index);
                return new PointF(Center.X + direction.X * 48, Center.Y + direction.Y * 48);
            }
            var count = (Nets.Length + 1) / 2;
            return new PointF(Center.X + Side(index) * 48, Device ? Body.Top + 14 + (index % count) * 18 : Center.Y);
        }

        public Point Direction(int index)
        {
            var side = Side(index);
            switch (Rotation)
            {
                case 1: return new Point(0, side);
                case 2: return new Point(-side, 0);
                case 3: return new Point(0, -side);
                default: return new Point(side, 0);
            }
        }

        public static List<LayoutItem> For(Project project)
        {
            if (project == null) return new List<LayoutItem>();
            var resolved = SchematicConnections.Resolve(project);
            var parts = project.Parts.Select((part, index) => new LayoutItem {
                Id = part.Id, Name = part.Designator, Kind = part.Kind, ImportedSymbol = part.ImportedSymbol,
                Value = Circuit.IsCapacitor(part.Kind) ? Capacitance(part.Value) :
                    part.LibrarySymbol == null ? part.Value.ToString("G5", CultureInfo.InvariantCulture) + " " + Circuit.Unit(part.Kind) :
                    part.LibrarySymbol.Substring(part.LibrarySymbol.LastIndexOf(':') + 1) + " · " +
                    part.Value.ToString("G5", CultureInfo.InvariantCulture) + " " + Circuit.Unit(part.Kind),
                Closed = part.Kind == Circuit.ManualSwitch ? part.Value == 1 :
                    part.Kind == Circuit.PhotoSwitch ? (project.Environment ?? Conditions.Default()).Lux < part.Value :
                    part.Kind == Circuit.ThermalSwitch && (project.Environment ?? Conditions.Default()).TempC >= part.Value,
                Mirrored = IsMirrored(part),
                Rotation = part.Rotation,
                Center = Position(part.X, part.Y, index), NamedNets = new[] { Circuit.Net(part.Positive), Circuit.Net(part.Negative) },
                Nets = new[] { resolved[new SchematicTerminal(part.Id, 0)], resolved[new SchematicTerminal(part.Id, 1)] }
            }).ToList();
            for (var index = 0; index < project.Parts.Count; index++)
                if (project.Parts[index].Kind == Circuit.Sine)
                    parts[index].Value += " · " + project.Parts[index].PhaseDegrees.ToString("G4", CultureInfo.InvariantCulture) + "°";
            foreach (var device in project.Devices ?? new List<DeviceInstance>())
                parts.Add(new LayoutItem { Id = device.Id, Name = device.Name, Value = device.Definition.Name,
                    Center = Position(device.X, device.Y, parts.Count), NamedNets = device.Nets.Select(Circuit.Net).ToArray(),
                    Nets = Enumerable.Range(0, device.Nets.Count).Select(pin => resolved[new SchematicTerminal(device.Id, pin)]).ToArray(),
                    Ports = device.Definition.Ports.ToArray(), Device = true });
            var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var placed in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var kind = placed.EffectiveKind;
                int number;
                numbers.TryGetValue(kind, out number);
                numbers[kind] = ++number;
                var item = InstrumentLayout(kind);
                item.Id = placed.Id;
                item.Name = SchematicInstrument.Label(kind) + " " + number;
                item.Value = kind == SchematicInstrument.Scope ? "双通道" :
                    kind == SchematicInstrument.Voltmeter ? "10 MΩ 并联" : "100 mΩ 串联";
                item.Center = new PointF((float)placed.X, (float)placed.Y);
                item.Nets = Enumerable.Range(0, placed.PinCount)
                    .Select(pin => resolved[new SchematicTerminal(placed.Id, pin)]).ToArray();
                parts.Add(item);
            }
            foreach (var ground in project.Grounds ?? new List<GroundSymbol>())
                parts.Add(new LayoutItem { Id = ground.Id, Name = "GND", Center = Position(ground.X, ground.Y, parts.Count),
                    Ground = true, Nets = new[] { "0" }, NamedNets = new[] { "0" } });
            foreach (var junction in project.Junctions ?? new List<WireJunction>())
                parts.Add(new LayoutItem { Id = junction.Id, Center = Position(junction.X, junction.Y, parts.Count),
                    Junction = true, Nets = new[] { resolved[new SchematicTerminal(junction.Id, 0)] }, NamedNets = new string[1] });
            return parts;
        }

        internal static LayoutItem InstrumentLayout(string kind)
        {
            var ports = SchematicInstrument.Ports(kind);
            return new LayoutItem { Kind = SchematicEditor.InstrumentItem(kind), Device = true,
                Name = SchematicInstrument.Label(kind), Ports = ports, Nets = new string[ports.Length], NamedNets = new string[ports.Length] };
        }

        private static string Capacitance(double farads)
        {
            var magnitude = Math.Abs(farads);
            if (magnitude >= 1 || magnitude == 0) return farads.ToString("G5", CultureInfo.InvariantCulture) + " F";
            if (magnitude >= 1e-3) return (farads * 1e3).ToString("G5", CultureInfo.InvariantCulture) + " mF";
            if (magnitude >= 1e-6) return (farads * 1e6).ToString("G5", CultureInfo.InvariantCulture) + " µF";
            if (magnitude >= 1e-9) return (farads * 1e9).ToString("G5", CultureInfo.InvariantCulture) + " nF";
            return (farads * 1e12).ToString("G5", CultureInfo.InvariantCulture) + " pF";
        }

        public static bool IsMirrored(Part part)
        {
            return part.Mirrored ?? (Circuit.Prefix(part.Kind) == "V" && Circuit.Net(part.Negative) == "0");
        }

        internal static PointF Position(double? x, double? y, int index)
        {
            return new PointF((float)(x ?? (104 + index % 3 * 176 + index / 3 % 2 * 32)), (float)(y ?? (104 + index / 3 * 128)));
        }
    }

    internal sealed class SchematicEditor : Panel
    {
        internal const string ScopeItem = "schematic_oscilloscope";
        internal const string VoltmeterItem = "schematic_voltmeter";
        internal const string AmmeterItem = "schematic_ammeter";
        internal const string GroundItem = "schematic_ground";

        internal static string InstrumentItem(string kind)
        {
            return kind == SchematicInstrument.Voltmeter ? VoltmeterItem :
                kind == SchematicInstrument.Ammeter ? AmmeterItem : kind == SchematicInstrument.Scope ? ScopeItem : null;
        }

        internal static bool IsInstrumentItem(string kind)
        {
            return kind == ScopeItem || kind == VoltmeterItem || kind == AmmeterItem;
        }

        internal static string InstrumentKind(string item)
        {
            return item == VoltmeterItem ? SchematicInstrument.Voltmeter :
                item == AmmeterItem ? SchematicInstrument.Ammeter : SchematicInstrument.Scope;
        }
        internal const string LibraryDragFormat = "ElectroForge.LibraryItem";
        private readonly Drawing drawing = new Drawing();
        private Point? panStart;
        private PointF panOffset;
        private int wheelDelta;

        public SchematicEditor()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Canvas;
            drawing.Dock = DockStyle.Fill;
            Controls.Add(drawing);
            drawing.Wire += (a, b) => { if (Wire != null) Wire(a, b); };
            drawing.RemoveWire += id => { if (RemoveWire != null) RemoveWire(id); };
            drawing.EditRoute += (id, points) => { if (EditRoute != null) EditRoute(id, points); };
            drawing.InspectDevice += id => { if (InspectDevice != null) InspectDevice(id); };
            drawing.BranchWire += (id, point, from) => { if (BranchWire != null) BranchWire(id, point, from); };
            drawing.RemoveItem += id => { if (RemoveItem != null) RemoveItem(id); };
            drawing.PlaceItem += (kind, position) => { if (PlaceItem != null) PlaceItem(kind, position); };
            drawing.Disconnect += (id, terminal) => { if (Disconnect != null) Disconnect(id, terminal); };
            drawing.Mirror += id => { if (Mirror != null) Mirror(id); };
            drawing.Rotate += id => { if (Rotate != null) Rotate(id); };
            drawing.Probe += net => { if (Probe != null) Probe(net); };
            drawing.ProbeDifference += (a, b) => { if (ProbeDifference != null) ProbeDifference(a, b); };
            drawing.ProbeCurrent += id => { if (ProbeCurrent != null) ProbeCurrent(id); };
            drawing.ProbeReference += net => { if (ProbeReference != null) ProbeReference(net); };
            drawing.SimulationSettings += () => { if (SimulationSettings != null) SimulationSettings(); };
            drawing.MoveItems += positions => { if (MoveItems != null) MoveItems(positions); };
            drawing.Edit += id => { if (Edit != null) Edit(id); };
            drawing.MouseWheel += ZoomWheel;
            drawing.MouseDown += StartPan;
            drawing.MouseMove += MovePan;
            drawing.MouseUp += EndPan;
            drawing.MouseCaptureChanged += delegate { if (!drawing.Capture) ResetPan(); };

        }

        public event Action<string, string> ProbeDifference;
        internal event Action<SchematicTerminal, SchematicTerminal> Wire;
        internal event Action<string> RemoveWire, RemoveItem;
        internal event Action<string, List<RoutePoint>> EditRoute;
        internal event Action<string> InspectDevice;
        internal event Action<string, PointF, SchematicTerminal> BranchWire;
        internal event Action<string, PointF> PlaceItem;
        public event Action<string, int> Disconnect;
        public event Action<string> Mirror, Probe, ProbeCurrent, ProbeReference;
        internal event Action<string> Rotate;
        public event Action<Dictionary<string, PointF>> MoveItems;
        public event Action<string> Edit;
        public event Action SimulationSettings;
        internal event Action<ToolStripItemCollection, PointF> CanvasMenu
        {
            add { drawing.CanvasMenu += value; }
            remove { drawing.CanvasMenu -= value; }
        }
        internal event Action<Project> ProjectDisplayed;
        internal Project DisplayedProject { get; private set; }
        public Project Project
        {
            set
            {
                DisplayedProject = value;
                drawing.ShowProject(value);
                if (ProjectDisplayed != null) ProjectDisplayed(value);
            }
        }

        public void Zoom(float amount)
        {
            ZoomAt(drawing.ZoomFactor + amount, new Point(ClientSize.Width / 2, ClientSize.Height / 2));
        }

        private void ZoomAt(float zoom, Point anchor)
        {
            var previous = drawing.ZoomFactor;
            var origin = drawing.Offset;
            drawing.ZoomFactor = Math.Max(0.00001f, Math.Min(2.5f, zoom));
            if (previous == drawing.ZoomFactor) return;
            var factor = drawing.ZoomFactor / previous;
            drawing.Offset = new PointF(anchor.X - (anchor.X - origin.X) * factor, anchor.Y - (anchor.Y - origin.Y) * factor);
            drawing.Invalidate();
        }

        internal string[] SelectedItems { get { return drawing.Selection.ToArray(); } }
        internal string SelectedWire { get { return drawing.SelectedWire; } }
        internal PointF ViewCenter { get { return drawing.PlacementPoint(new Point(drawing.Width / 2, drawing.Height / 2)); } }
        internal bool HasItems { get { return drawing.HasItems; } }
        internal void SelectItem(string id) { drawing.SelectItem(id); }
        internal void CenterOn(string id) { drawing.CenterOn(id); }
        internal void SelectItems(IEnumerable<string> ids) { drawing.SelectItems(ids); }
        internal void SelectAllItems() { drawing.SelectAllItems(); }
        internal void FitAll() { drawing.FitAll(); }
        internal void HighlightNetwork(string net) { drawing.HighlightNetwork(net); }
        internal void BeginPlacement(string kind, ImportedSymbol symbol, Action<PointF> commit)
        {
            drawing.BeginPlacement(kind, symbol, commit);
        }
        internal bool CancelPlacement() { return drawing.CancelPlacement(); }
        internal bool PlacementActive { get { return drawing.PlacementActive; } }
        internal void CommitPlacementAt(PointF position) { drawing.CommitPlacementAt(position); }

        internal void SetInstrumentMarkers(Tuple<InstrumentTerminal, string>[] markers)
        {
            drawing.InstrumentMarkers = markers;
            drawing.Invalidate();
        }

        internal bool ClearInteraction() { return drawing.CancelPlacement() || drawing.ClearInteraction(); }
        internal float ZoomFactor { get { return drawing.ZoomFactor; } }
        internal bool FitsViewport { get { return drawing.FitsViewport; } }

        private void ZoomWheel(object sender, MouseEventArgs e)
        {
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            if (panStart.HasValue || drawing.Capture) return;
            wheelDelta += e.Delta;
            var steps = wheelDelta / SystemInformation.MouseWheelScrollDelta;
            wheelDelta %= SystemInformation.MouseWheelScrollDelta;
            if (steps == 0) return;
            var anchor = PointToClient(drawing.PointToScreen(e.Location));
            ZoomAt(drawing.ZoomFactor * (float)Math.Pow(1.14, steps), anchor);
        }

        private void StartPan(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Middle || panStart.HasValue || drawing.DragInProgress) return;
            drawing.Panning = true;
            drawing.Focus();
            panStart = drawing.PointToScreen(e.Location);
            panOffset = drawing.Offset;
            drawing.Capture = true;
            drawing.Cursor = Cursors.SizeAll;
        }

        private void MovePan(object sender, MouseEventArgs e)
        {
            if (!panStart.HasValue) return;
            var screen = drawing.PointToScreen(e.Location);
            drawing.Offset = new PointF(panOffset.X + screen.X - panStart.Value.X, panOffset.Y + screen.Y - panStart.Value.Y);
            drawing.Invalidate();
            drawing.Cursor = Cursors.SizeAll;
        }

        private void EndPan(object sender, MouseEventArgs e)
        {
            if (!panStart.HasValue || e.Button != MouseButtons.Middle) return;
            drawing.Capture = false;
            ResetPan();
        }

        private void ResetPan()
        {
            if (!drawing.Panning) return;
            panStart = null;
            drawing.Panning = false;
            drawing.Cursor = Cursors.Default;
        }

        private sealed class Drawing : Control
        {
            internal bool Panning;
            internal bool DragInProgress { get { return moving != null || routeHandle >= 0 || boxStart.HasValue; } }
            private List<LayoutItem> parts = new List<LayoutItem>();
            private LayoutItem moving;
            private LayoutItem hoverPart;
            private LayoutItem placement;
            private Action<PointF> commitPlacement;
            private Point? placementPointer;
            private Tuple<LayoutItem, int> hoverPin;
            private PointF mouse, delta, moveStart;
            private Tuple<LayoutItem, int> pin;
            private Tuple<LayoutItem, int> probeStart;
            private readonly ContextMenuStrip menu = Theme.Menu();
            private List<SchematicWire> wires = new List<SchematicWire>();
            private string highlightedNet;
            internal readonly HashSet<string> Selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private Point? boxStart;
            private Rectangle selectionBox;
            private Dictionary<LayoutItem, PointF> dragGroup;
            private string routeSelection;
            private int routeHandle = -1;
            private List<RoutePoint> routePreview;
            private Dictionary<string, LayoutItem> byId = new Dictionary<string, LayoutItem>(StringComparer.OrdinalIgnoreCase);
            public float ZoomFactor = 1;
            public PointF Offset;
            private float dpiScale = 1;
            private float DocumentScale { get { return ZoomFactor * dpiScale; } }
            public event Action<string, string> ProbeDifference;
            internal event Action<SchematicTerminal, SchematicTerminal> Wire;
            internal event Action<string> RemoveWire, RemoveItem;
            internal event Action<string, List<RoutePoint>> EditRoute;
            internal event Action<string> InspectDevice;
            internal event Action<string, PointF, SchematicTerminal> BranchWire;
            internal event Action<string, PointF> PlaceItem;
            public event Action<string, int> Disconnect;
            public event Action<string> Mirror, Probe, ProbeCurrent, ProbeReference;
            internal event Action<string> Rotate;
            public event Action<Dictionary<string, PointF>> MoveItems;
            public event Action<string> Edit;
            public event Action SimulationSettings;
            internal event Action<ToolStripItemCollection, PointF> CanvasMenu;

            internal bool FitsViewport
            {
                get
                {
                    const int labelClearance = 24;
                    return parts.All(item => Offset.X + item.Body.Left * DocumentScale >= labelClearance &&
                        Offset.X + item.Body.Right * DocumentScale <= ClientSize.Width - labelClearance &&
                        Offset.Y + item.Body.Top * DocumentScale >= labelClearance &&
                        Offset.Y + item.Body.Bottom * DocumentScale <= ClientSize.Height - labelClearance);
                }
            }

            internal void FitAll()
            {
                if (parts.Count == 0)
                {
                    ZoomFactor = 1;
                    Offset = PointF.Empty;
                    Invalidate();
                    return;
                }
                if (ClientSize.Width < 110 || ClientSize.Height < 110) return;
                var left = parts.Min(item => item.Center.X) - 100;
                var right = parts.Max(item => item.Center.X) + 100;
                var top = parts.Min(item => item.Body.Top) - 48;
                var bottom = parts.Max(item => item.Body.Bottom) + 48;
                foreach (var point in wires.Where(wire => wire.Route != null).SelectMany(wire => wire.Route))
                {
                    left = Math.Min(left, (float)point.X - 24);
                    right = Math.Max(right, (float)point.X + 24);
                    top = Math.Min(top, (float)point.Y - 24);
                    bottom = Math.Max(bottom, (float)point.Y + 24);
                }
                ZoomFactor = Math.Min(1, Math.Min((ClientSize.Width - 32) / (right - left),
                    (ClientSize.Height - 54) / (bottom - top)) / dpiScale);
                Offset = new PointF((ClientSize.Width - (left + right) * DocumentScale) / 2,
                    (ClientSize.Height + 38 - (top + bottom) * DocumentScale) / 2);
                Invalidate();
            }

            public Drawing()
            {
                DoubleBuffered = true;
                BackColor = Theme.Canvas;
                AccessibleName = "可拖动的电路原理图";
                TabStop = true;
                AllowDrop = true;
            }

            protected override void OnDragEnter(DragEventArgs e)
            {
                base.OnDragEnter(e);
                if (e.Data.GetDataPresent(LibraryDragFormat)) e.Effect = DragDropEffects.Copy;
            }

            protected override void OnDragDrop(DragEventArgs e)
            {
                base.OnDragDrop(e);
                var kind = e.Data.GetData(LibraryDragFormat) as string;
                if (kind == null || PlaceItem == null) return;
                CancelPlacement();
                PlaceItem(kind, PlacementPoint(PointToClient(new Point(e.X, e.Y))));
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) menu.Dispose();
                base.Dispose(disposing);
            }

            public void ShowProject(Project project)
            {
                parts = LayoutItem.For(project);
                byId = parts.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
                Selection.RemoveWhere(id => !byId.ContainsKey(id));
                boxStart = null;
                dragGroup = null;
                wires = project.Wires ?? new List<SchematicWire>();
                if (!wires.Any(wire => wire.Id == routeSelection)) routeSelection = null;
                routeHandle = -1;
                routePreview = null;
                highlightedNet = null;
                moving = null;
                pin = null;
                probeStart = hoverPin = null;
                hoverPart = null;
                Invalidate();
            }

            internal void HighlightNetwork(string net)
            {
                highlightedNet = net;
                Invalidate();
            }

            internal Tuple<InstrumentTerminal, string>[] InstrumentMarkers = new Tuple<InstrumentTerminal, string>[0];

            internal bool ClearInteraction()
            {
                if (pin == null && probeStart == null && highlightedNet == null && Selection.Count == 0 &&
                    !boxStart.HasValue && routeSelection == null) return false;
                pin = probeStart = null;
                highlightedNet = null;
                Selection.Clear();
                boxStart = null;
                routeSelection = null;
                routeHandle = -1;
                routePreview = null;
                if (moving == null) Capture = false;
                Invalidate();
                return true;
            }

            internal void BeginPlacement(string kind, ImportedSymbol symbol, Action<PointF> commit)
            {
                ClearInteraction();
                hoverPin = null;
                hoverPart = null;
                var ground = kind == GroundItem;
                placement = IsInstrumentItem(kind) ? LayoutItem.InstrumentLayout(InstrumentKind(kind)) :
                    new LayoutItem { Kind = kind, ImportedSymbol = symbol, Ground = ground,
                        Name = ground ? "GND" : Circuit.Label(kind), Nets = new string[ground ? 1 : 2] };
                commitPlacement = commit;
                var pointer = PointToClient(Cursor.Position);
                placementPointer = ClientRectangle.Contains(pointer) ? (Point?)pointer : null;
                Cursor = Cursors.Cross;
                Focus();
                Invalidate();
            }

            internal bool PlacementActive { get { return placement != null; } }
            internal void CommitPlacementAt(PointF position)
            {
                var commit = commitPlacement;
                if (commit == null) return;
                CancelPlacement();
                commit(position);
            }

            internal bool CancelPlacement()
            {
                if (placement == null) return false;
                placement = null;
                commitPlacement = null;
                placementPointer = null;
                Cursor = Cursors.Default;
                Invalidate();
                return true;
            }

            internal string SelectedWire { get { return routeSelection; } }
            internal bool HasItems { get { return parts.Count > 0; } }
            internal void SelectItem(string id) { SelectItems(id == null ? new string[0] : new[] { id }); }

            internal void CenterOn(string id)
            {
                LayoutItem item;
                if (!byId.TryGetValue(id, out item)) return;
                Offset = new PointF(ClientSize.Width / 2f - item.Center.X * DocumentScale,
                    ClientSize.Height / 2f - item.Center.Y * DocumentScale);
                Invalidate();
            }
            internal void SelectAllItems() { SelectItems(parts.Select(item => item.Id)); }

            internal void SelectItems(IEnumerable<string> ids)
            {
                routeSelection = null;
                Selection.Clear();
                Selection.UnionWith(ids.Where(byId.ContainsKey));
                Invalidate();
            }

            private Tuple<LayoutItem, int> HitPin(Point p)
            {
                foreach (var item in parts.AsEnumerable().Reverse())
                    for (var i = 0; i < item.Nets.Length; i++)
                    {
                        var point = item.Pin(i);
                        if (Math.Abs(point.X - p.X) <= 10 && Math.Abs(point.Y - p.Y) <= 9) return Tuple.Create(item, i);
                    }
                return null;
            }

            private Point DocumentPoint(Point p) { return new Point((int)((p.X - Offset.X) / DocumentScale), (int)((p.Y - Offset.Y) / DocumentScale)); }
            private static float Snap(float value) { return Math.Max(-10000000, Math.Min(10000000, (float)Math.Round(value / 8) * 8)); }
            internal PointF PlacementPoint(Point p)
            {
                var location = DocumentPoint(p);
                return new PointF(Snap(location.X), Snap(location.Y));
            }

            private static Point PanDirection(Keys key)
            {
                switch (key)
                {
                    case Keys.Left: return new Point(-1, 0);
                    case Keys.Right: return new Point(1, 0);
                    case Keys.Up: return new Point(0, -1);
                    case Keys.Down: return new Point(0, 1);
                    default: return Point.Empty;
                }
            }

            protected override bool IsInputKey(Keys keyData)
            {
                return !PanDirection(keyData).IsEmpty || base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                var direction = PanDirection(e.KeyData);
                if (direction.IsEmpty || Panning || DragInProgress)
                {
                    base.OnKeyDown(e);
                    return;
                }
                var step = 48 * dpiScale;
                Offset = new PointF(Offset.X - direction.X * step, Offset.Y - direction.Y * step);
                e.SuppressKeyPress = true;
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (Panning) return;
                if (placement != null && e.Button == MouseButtons.Right)
                {
                    CancelPlacement();
                    return;
                }
                if (placement != null && e.Button == MouseButtons.Left)
                {
                    var commit = commitPlacement;
                    CancelPlacement();
                    commit(PlacementPoint(e.Location));
                    return;
                }
                if (e.Button == MouseButtons.Right)
                {
                    Focus();
                    pin = null;
                    var locationAtClick = DocumentPoint(e.Location);
                    var terminal = HitPin(locationAtClick);
                    var component = parts.LastOrDefault(item => item.Body.Contains(locationAtClick));
                    if (terminal != null) component = terminal.Item1;
                    var tap = PointF.Empty;
                    var route = terminal == null && component == null ? HitWire(locationAtClick, out tap) : null;
                    if (component != null && !Selection.Contains(component.Id)) SelectItem(component.Id);
                    if (route != null) Selection.Clear();
                    routeSelection = route == null ? null : route.Id;
                    Invalidate();
                    while (menu.Items.Count > 0) menu.Items[0].Dispose();
                    if (terminal != null)
                    {
                        var net = terminal.Item1.Nets[terminal.Item2];
                        if (terminal.Item1.ImportedSymbol != null)
                            menu.Items.Add("KiCad 引脚 " + terminal.Item1.ImportedSymbol.PinNumbers[terminal.Item2]).Enabled = false;
                        menu.Items.Add("高亮网络 " + net, null, delegate { HighlightNetwork(net); });
                        if (CanvasMenu != null && Wire != null)
                            menu.Items.Add("从此端子布线", null, delegate
                            {
                                probeStart = null;
                                pin = terminal;
                                mouse = terminal.Item1.Pin(terminal.Item2);
                                Focus();
                                Invalidate();
                            });
                        if (Circuit.IsDiode(terminal.Item1.Kind) || terminal.Item1.Kind == Circuit.LogicInverter)
                        {
                            var pinName = terminal.Item1.Kind == Circuit.LogicInverter
                                ? (terminal.Item2 == 0 ? "IN · 输入" : "OUT · 输出")
                                : (terminal.Item2 == 0 ? "A · 阳极" : "K · 阴极");
                            menu.Items.Add(terminal.Item1.Name + " · " + pinName).Enabled = false;
                            menu.Items.Add(new ToolStripSeparator());
                        }
                        menu.Items.Add("测量节点电压", null, delegate
                        {
                            probeStart = null;
                            Invalidate();
                            if (Probe != null) Probe(net);
                        });
                        menu.Items.Add(probeStart == null ? "压差 · 选为正端" : "压差 · 以此为参考端", null, delegate
                        {
                            MeasureDifference(terminal, net);
                            Invalidate();
                        });
                        menu.Items.Add("断开此端子", null, delegate
                        {
                            if (Disconnect != null) Disconnect(terminal.Item1.Id, terminal.Item2);
                        });
                    }
                    else if (route != null)
                    {
                        var path = WirePath(route, wires.IndexOf(route));
                        var net = byId[route.From.Id].Nets[route.From.Pin];
                        menu.Items.Add("添加路径点", null, delegate
                        {
                            var points = path.Skip(1).Take(path.Length - 2)
                                .Select(point => new RoutePoint { X = point.X, Y = point.Y }).ToList();
                            var index = Enumerable.Range(0, path.Length - 1).First(n =>
                                tap.X >= Math.Min(path[n].X, path[n + 1].X) && tap.X <= Math.Max(path[n].X, path[n + 1].X) &&
                                tap.Y >= Math.Min(path[n].Y, path[n + 1].Y) && tap.Y <= Math.Max(path[n].Y, path[n + 1].Y));
                            points.Insert(index, new RoutePoint { X = tap.X, Y = tap.Y });
                            if (EditRoute != null) EditRoute(route.Id, points);
                        });
                        if (route.Route != null)
                            menu.Items.Add("恢复自动布线", null, delegate { if (EditRoute != null) EditRoute(route.Id, null); });
                        menu.Items.Add("高亮导线网络", null, delegate { HighlightNetwork(net); });
                        if (Probe != null) menu.Items.Add("测量节点电压", null, delegate { Probe(net); });
                        menu.Items.Add("在此添加接点", null, delegate { if (BranchWire != null) BranchWire(route.Id, tap, null); });
                        if (CanvasMenu == null && RemoveWire != null)
                            menu.Items.Add("删除导线", null, delegate { RemoveWire(route.Id); });
                    }
                    else if (component != null && !component.Device && !component.Ground && !component.Junction)
                    {
                        menu.Items.Add("测量支路电流", null, delegate { if (ProbeCurrent != null) ProbeCurrent(component.Id); });
                        menu.Items.Add("左右翻转符号", null, delegate { if (Mirror != null) Mirror(component.Id); });
                        menu.Items.Add("旋转 90°", null, delegate { if (Rotate != null) Rotate(component.Id); });
                    }
                    if (CanvasMenu != null && component != null && terminal == null && Selection.Count <= 1 &&
                        !component.Ground && !component.Junction && Edit != null)
                        menu.Items.Add(IsInstrumentItem(component.Kind) ? "打开" + component.Name + " 面板…" : "元件属性…", null,
                            delegate { Edit(component.Id); });
                    if (CanvasMenu == null && RemoveItem != null && component != null && route == null)
                        menu.Items.Add("删除" + (component.Ground ? "接地符号" : component.Junction ? "接点" : "元件"), null, delegate
                        { if (RemoveItem != null) RemoveItem(component.Id); });
                    if (component != null && component.Device && !IsInstrumentItem(component.Kind) && terminal == null && route == null)
                        menu.Items.Add("查看模块内部…", null, delegate { if (InspectDevice != null) InspectDevice(component.Id); });
                    if (CanvasMenu == null && PlaceItem != null && terminal == null && component == null && route == null)
                        menu.Items.Add("放置 GND", null, delegate
                        {
                            var point = DocumentPoint(e.Location);
                            if (PlaceItem != null) PlaceItem(GroundItem, new PointF(Snap(point.X), Snap(point.Y)));
                        });
                    if (highlightedNet != null)
                        menu.Items.Add("清除网络高亮", null, delegate { HighlightNetwork(null); });
                    if (CanvasMenu != null) CanvasMenu(menu.Items, PlacementPoint(e.Location));
                    else if (SimulationSettings != null) menu.Items.Add("仿真设置…", null, delegate
                    {
                        if (SimulationSettings != null) BeginInvoke(SimulationSettings);
                    });
                    if (menu.Items.Count > 0) menu.Show(this, e.Location);
                    return;
                }
                if (e.Button != MouseButtons.Left) return;
                Focus();
                var location = DocumentPoint(e.Location);
                var selectedWire = wires.Find(wire => wire.Id == routeSelection);
                if (pin == null && selectedWire != null && selectedWire.Route != null)
                {
                    routeHandle = selectedWire.Route.FindIndex(point =>
                        Math.Abs(point.X - location.X) <= 8 / DocumentScale && Math.Abs(point.Y - location.Y) <= 8 / DocumentScale);
                    if (routeHandle >= 0)
                    {
                        routePreview = selectedWire.Route.Select(point => new RoutePoint { X = point.X, Y = point.Y }).ToList();
                        Capture = true;
                        return;
                    }
                }
                var target = HitPin(location);
                if (target != null)
                {
                    if ((ModifierKeys & Keys.Control) != 0)
                    {
                        pin = null;
                        var net = target.Item1.Nets[target.Item2];
                        if ((ModifierKeys & Keys.Shift) != 0) MeasureDifference(target, net);
                        else
                        {
                            probeStart = null;
                            if (Probe != null) Probe(net);
                        }
                        Invalidate();
                        return;
                    }
                    probeStart = null;
                    if (pin != null && !pin.Equals(target)) Connect(target);
                    else { pin = target; mouse = location; Capture = true; Invalidate(); }
                    return;
                }
                if (pin != null && ConnectToWire(location)) return;
                pin = null;
                probeStart = null;
                var body = parts.LastOrDefault(item => item.Body.Contains(location));
                if (body == null)
                {
                    PointF tap;
                    var hit = HitWire(location, out tap);
                    routeSelection = hit == null ? null : hit.Id;
                    if (hit != null) { Selection.Clear(); Invalidate(); return; }
                    if ((ModifierKeys & Keys.Shift) == 0) Selection.Clear();
                    boxStart = location;
                    selectionBox = Rectangle.Empty;
                    Capture = true;
                    Invalidate();
                    return;
                }
                if ((ModifierKeys & Keys.Control) != 0)
                {
                    if (!body.Device && !body.Ground && !body.Junction && ProbeCurrent != null) ProbeCurrent(body.Id);
                    Invalidate();
                    return;
                }
                if ((ModifierKeys & Keys.Shift) != 0)
                {
                    routeSelection = null;
                    if (!Selection.Add(body.Id)) Selection.Remove(body.Id);
                    Invalidate();
                    return;
                }
                if (!Selection.Contains(body.Id)) SelectItem(body.Id);
                if (e.Clicks == 2) { if (!body.Ground && !body.Junction && Edit != null) Edit(body.Id); return; }
                moving = body;
                dragGroup = parts.Where(item => Selection.Contains(item.Id)).ToDictionary(item => item, item => item.Center);
                moveStart = body.Center;
                delta = new PointF(body.Center.X - location.X, body.Center.Y - location.Y);
                Capture = true;
            }

            private void MeasureDifference(Tuple<LayoutItem, int> target, string net)
            {
                if (probeStart == null)
                {
                    probeStart = target;
                    if (ProbeReference != null) ProbeReference(net);
                    return;
                }
                var positive = probeStart.Item1.Nets[probeStart.Item2];
                probeStart = null;
                if (ProbeDifference != null) ProbeDifference(positive, net);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (Panning) return;
                if (placement != null)
                {
                    Cursor = Cursors.Cross;
                    var position = PlacementPoint(e.Location);
                    if (!placementPointer.HasValue || PlacementPoint(placementPointer.Value) != position)
                    {
                        InvalidatePlacementPreview();
                        InvalidateDocumentArea(PlacementBounds(position));
                    }
                    placementPointer = e.Location;
                    return;
                }
                mouse = DocumentPoint(e.Location);
                var previousPart = hoverPart;
                var previousPin = hoverPin;
                if (routeHandle >= 0 && routePreview != null)
                {
                    routePreview[routeHandle].X = Snap(mouse.X);
                    routePreview[routeHandle].Y = Snap(mouse.Y);
                    Invalidate();
                    return;
                }
                if (boxStart.HasValue)
                {
                    var first = boxStart.Value;
                    selectionBox = Rectangle.FromLTRB(Math.Min(first.X, (int)mouse.X), Math.Min(first.Y, (int)mouse.Y),
                        Math.Max(first.X, (int)mouse.X), Math.Max(first.Y, (int)mouse.Y));
                    Invalidate();
                    return;
                }
                hoverPin = moving == null ? HitPin(Point.Round(mouse)) : null;
                hoverPart = hoverPin == null ? parts.LastOrDefault(item => item.Body.Contains(mouse)) : null;
                Cursor = moving == null && hoverPin != null ? Cursors.Cross : Cursors.Default;
                if (moving != null && dragGroup != null)
                {
                    var dx = Snap(mouse.X + delta.X - moveStart.X);
                    var dy = Snap(mouse.Y + delta.Y - moveStart.Y);
                    foreach (var item in dragGroup)
                        item.Key.Center = new PointF(item.Value.X + dx, item.Value.Y + dy);
                }
                if (moving != null || pin != null) Invalidate();
                else
                {
                    if (previousPart != hoverPart)
                    {
                        InvalidateHover(previousPart, null);
                        InvalidateHover(hoverPart, null);
                    }
                    if (!Equals(previousPin, hoverPin))
                    {
                        InvalidateHover(null, previousPin);
                        InvalidateHover(null, hoverPin);
                    }
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                InvalidatePlacementPreview();
                placementPointer = null;
                InvalidateHover(hoverPart, hoverPin);
                hoverPart = null;
                hoverPin = null;
            }

            private static RectangleF PlacementBounds(PointF position)
            {
                return new RectangleF(position.X - 56, position.Y - 30, 112, 60);
            }

            private void InvalidatePlacementPreview()
            {
                if (placementPointer.HasValue)
                    InvalidateDocumentArea(PlacementBounds(PlacementPoint(placementPointer.Value)));
            }

            private void InvalidateHover(LayoutItem part, Tuple<LayoutItem, int> terminal)
            {
                if (part != null) InvalidateDocumentArea(RectangleF.Inflate(part.Body, 11, 11));
                if (terminal == null) return;
                var point = terminal.Item1.Pin(terminal.Item2);
                InvalidateDocumentArea(new RectangleF(point.X - 10, point.Y - 10, 20, 20));
            }

            private void InvalidateDocumentArea(RectangleF area)
            {
                var scale = DocumentScale;
                var pixels = Rectangle.FromLTRB(
                    (int)Math.Floor(area.Left * scale + Offset.X) - 2,
                    (int)Math.Floor(area.Top * scale + Offset.Y) - 2,
                    (int)Math.Ceiling(area.Right * scale + Offset.X) + 2,
                    (int)Math.Ceiling(area.Bottom * scale + Offset.Y) + 2);
                var clipped = Rectangle.Intersect(pixels, ClientRectangle);
                if (!clipped.IsEmpty) Invalidate(clipped);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                var wasPanning = Panning;
                base.OnMouseUp(e);
                if (wasPanning || e.Button != MouseButtons.Left) return;
                Capture = false;
                if (routeHandle >= 0 && routePreview != null)
                {
                    var points = routePreview;
                    routePreview = null;
                    routeHandle = -1;
                    if (EditRoute != null) EditRoute(routeSelection, points);
                    Invalidate();
                    return;
                }
                if (boxStart.HasValue)
                {
                    if (selectionBox.Width > 0 && selectionBox.Height > 0)
                        foreach (var item in parts.Where(item => selectionBox.Contains(Rectangle.Ceiling(item.Body))))
                            Selection.Add(item.Id);
                    boxStart = null;
                    Invalidate();
                    return;
                }
                if (moving != null)
                {
                    var part = moving;
                    moving = null;
                    var group = dragGroup;
                    dragGroup = null;
                    if (part.Center != moveStart && group != null && MoveItems != null)
                        MoveItems(group.Keys.ToDictionary(item => item.Id, item => item.Center));
                    return;
                }
                var target = HitPin(DocumentPoint(e.Location));
                if (pin != null && target != null && !pin.Equals(target)) Connect(target);
                else if (pin != null && target == null) ConnectToWire(DocumentPoint(e.Location));
            }

            private void Connect(Tuple<LayoutItem, int> target)
            {
                var first = new SchematicTerminal(pin.Item1.Id, pin.Item2);
                pin = null;
                Capture = false;
                if (Wire != null) Wire(first, new SchematicTerminal(target.Item1.Id, target.Item2));
                Invalidate();
            }

            private PointF[] WirePath(SchematicWire wire, int lane)
            {
                var start = Tuple.Create(byId[wire.From.Id], wire.From.Pin);
                var end = Tuple.Create(byId[wire.To.Id], wire.To.Pin);
                var manual = wire.Id == routeSelection && routePreview != null ? routePreview : wire.Route;
                if (manual != null && manual.Count > 0)
                {
                    var points = new List<PointF> { start.Item1.Pin(start.Item2) };
                    foreach (var waypoint in manual.Select(point => new PointF((float)point.X, (float)point.Y))
                        .Concat(new[] { end.Item1.Pin(end.Item2) }))
                    {
                        var previous = points[points.Count - 1];
                        if (previous.X != waypoint.X && previous.Y != waypoint.Y) points.Add(new PointF(waypoint.X, previous.Y));
                        if (previous != waypoint) points.Add(waypoint);
                    }
                    if (points.Count < 2) points.Add(points[0]);
                    return points.ToArray();
                }
                var path = ConnectionPath(start, end, lane % 4);
                var obstacles = parts.Where(item => item != start.Item1 && item != end.Item1 && !item.Junction && !item.Ground)
                    .Select(item => RectangleF.Inflate(item.Body, 5, 5)).ToArray();
                if (!HitsBody(path, obstacles)) return path;
                var first = path[0];
                var last = path[path.Length - 1];
                var exit = TerminalExit(start);
                var entry = TerminalExit(end);
                var nearby = obstacles.Where(body => body.Right >= Math.Min(exit.X, entry.X) &&
                    body.Left <= Math.Max(exit.X, entry.X)).ToArray();
                var alongY = obstacles.Where(body => body.Bottom >= Math.Min(exit.Y, entry.Y) &&
                    body.Top <= Math.Max(exit.Y, entry.Y)).ToArray();
                var rows = nearby.SelectMany(body => new[] { body.Top - 8, body.Bottom + 8 })
                    .Concat(new[] { exit.Y, entry.Y });
                var columns = alongY.SelectMany(body => new[] { body.Left - 8, body.Right + 8 })
                    .Concat(new[] { exit.X, entry.X });
                return rows.Select(y => new[] { first, exit, new PointF(exit.X, y), new PointF(entry.X, y), entry, last })
                    .Concat(columns.Select(x => new[] { first, exit, new PointF(x, exit.Y), new PointF(x, entry.Y), entry, last }))
                    .Where(candidate => !HitsBody(candidate, obstacles))
                    .OrderBy(candidate => candidate.Zip(candidate.Skip(1),
                        (a, b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y)).Sum())
                    .FirstOrDefault() ?? path;
            }

            private static PointF TerminalExit(Tuple<LayoutItem, int> terminal)
            {
                var item = terminal.Item1;
                var pin = item.Pin(terminal.Item2);
                if (item.Ground || item.Junction) return pin;
                var direction = item.Direction(terminal.Item2);
                return new PointF(pin.X + direction.X * 12, pin.Y + direction.Y * 12);
            }

            private static bool HitsBody(PointF[] points, RectangleF[] obstacles)
            {
                for (var index = 1; index < points.Length; index++)
                {
                    var a = points[index - 1];
                    var b = points[index];
                    if (obstacles.Any(box => Math.Max(a.X, b.X) >= box.Left && Math.Min(a.X, b.X) <= box.Right &&
                        Math.Max(a.Y, b.Y) >= box.Top && Math.Min(a.Y, b.Y) <= box.Bottom)) return true;
                }
                return false;
            }

            private bool ConnectToWire(Point location)
            {
                PointF tap;
                var wire = HitWire(location, out tap);
                if (wire == null) return false;
                var from = new SchematicTerminal(pin.Item1.Id, pin.Item2);
                pin = null;
                Capture = false;
                Invalidate();
                if (!wire.From.Equals(from) && !wire.To.Equals(from) && BranchWire != null) BranchWire(wire.Id, tap, from);
                return true;
            }

            private SchematicWire HitWire(Point location, out PointF tap)
            {
                tap = PointF.Empty;
                for (var index = wires.Count - 1; index >= 0; index--)
                {
                    var path = WirePath(wires[index], index);
                    for (var i = 1; i < path.Length; i++)
                        if (location.X >= Math.Min(path[i - 1].X, path[i].X) - 5 &&
                            location.X <= Math.Max(path[i - 1].X, path[i].X) + 5 &&
                            location.Y >= Math.Min(path[i - 1].Y, path[i].Y) - 5 &&
                            location.Y <= Math.Max(path[i - 1].Y, path[i].Y) + 5)
                        {
                            tap = path[i - 1].X == path[i].X ?
                                new PointF(path[i].X, Math.Max(Math.Min(path[i - 1].Y, path[i].Y), Math.Min(location.Y, Math.Max(path[i - 1].Y, path[i].Y)))) :
                                new PointF(Math.Max(Math.Min(path[i - 1].X, path[i].X), Math.Min(location.X, Math.Max(path[i - 1].X, path[i].X))), path[i].Y);
                            return wires[index];
                        }
                }
                return null;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                dpiScale = g.DpiX / 96;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(Offset.X, Offset.Y);
                g.ScaleTransform(DocumentScale, DocumentScale);
                using (var dot = new SolidBrush(Theme.CanvasDot))
                using (var ink = new SolidBrush(Theme.Ink))
                using (var muted = new SolidBrush(Theme.Muted))
                using (var node = new SolidBrush(Theme.Wire))
                using (var lead = new Pen(Theme.Wire, 1.7f))
                using (var highlight = new Pen(Theme.TraceB, 2.8f))
                using (var busLine = new Pen(Theme.TraceA, 2.3f))
                using (var outline = new Pen(Theme.Symbol, 1.7f))
                {
                    var font = Theme.Small;
                    var nameFont = Theme.BodyBold;
                    lead.StartCap = lead.EndCap = LineCap.Round;
                    lead.LineJoin = LineJoin.Round;
                    outline.StartCap = outline.EndCap = LineCap.Round;
                    outline.LineJoin = LineJoin.Round;
                    var near = DocumentPoint(e.ClipRectangle.Location);
                    var far = DocumentPoint(new Point(e.ClipRectangle.Right, e.ClipRectangle.Bottom));
                    var grid = Math.Max(16, 16 * (int)Math.Ceiling(0.5 / DocumentScale));
                    for (var y = (int)Math.Floor(near.Y / (double)grid) * grid; y <= far.Y; y += grid)
                        for (var x = (int)Math.Floor(near.X / (double)grid) * grid; x <= far.X; x += grid)
                            g.FillEllipse(dot, x, y, 2, 2);

                    if (parts.Count == 0 && placement == null)
                    {
                        var world = g.Save();
                        g.ResetTransform();
                        g.DrawString("拖拽或双击左侧元件开始搭建电路", font, muted, 16 * dpiScale, 14 * dpiScale);
                        g.Restore(world);
                    }
                    var terminals = parts.SelectMany(item => Enumerable.Range(0, item.Nets.Length)
                        .Select(index => Tuple.Create(item, index))).ToList();
                    var groups = terminals.GroupBy(terminal => terminal.Item1.Nets[terminal.Item2])
                        .ToDictionary(group => group.Key, group => group.ToArray());
                    var lane = 0;
                    foreach (var group in terminals.GroupBy(terminal => terminal.Item1.NamedNets[terminal.Item2])
                        .Where(group => group.Key != null && group.Key != "0" && group.Count() > 1))
                    {
                        var pins = group.OrderBy(terminal => terminal.Item1.Pin(terminal.Item2).X)
                            .ThenBy(terminal => terminal.Item1.Pin(terminal.Item2).Y).ToArray();
                        for (var i = 1; i < pins.Length; i++)
                            g.DrawLines(pins[i - 1].Item1.Nets[pins[i - 1].Item2] == highlightedNet ? highlight : lead,
                                ConnectionPath(pins[i - 1], pins[i], lane));
                        lane = (lane + 1) % 4;
                    }
                    for (var index = 0; index < wires.Count; index++)
                        g.DrawLines(wires[index].Id == routeSelection || byId[wires[index].From.Id].Nets[wires[index].From.Pin] == highlightedNet
                            ? highlight : wires[index].Bus == null ? lead : busLine,
                            WirePath(wires[index], index));
                    var selected = wires.Find(wire => wire.Id == routeSelection);
                    if (selected != null && selected.Route != null)
                        foreach (var point in routePreview ?? selected.Route)
                            g.FillRectangle(highlight.Brush, (float)point.X - 4, (float)point.Y - 4, 8, 8);
                    foreach (var item in parts)
                    {
                        var box = item.Body;
                        if (item == moving || item == hoverPart || Selection.Contains(item.Id))
                        {
                            var glow = Rectangle.Round(box);
                            glow.Inflate(7, 7);
                            Theme.FillRounded(g, glow, 9, Theme.AccentSoft);
                            Theme.StrokeRounded(g, glow, 9, Theme.AccentBorder);
                        }
                        if (item.Junction)
                        {
                            g.FillEllipse(item.Nets[0] == highlightedNet ? highlight.Brush : node,
                                item.Center.X - 4, item.Center.Y - 4, 8, 8);
                            continue;
                        }
                        if (item.Ground)
                        {
                            DrawGround(g, item.Nets[0] == highlightedNet ? highlight : outline, item.Center);
                            g.FillEllipse(node, item.Center.X - 3, item.Center.Y - 3, 6, 6);
                            g.DrawString("GND", font, muted, item.Center.X + 10, item.Center.Y + 7);
                            continue;
                        }
                        g.FillRectangle(Brushes.White, box);
                        if (item.Device)
                        {
                            var card = Rectangle.Round(box);
                            Theme.FillRounded(g, card, 6, Theme.SurfaceAlt);
                            Theme.StrokeRounded(g, card, 6, Theme.Symbol);
                            if (item.Kind == ScopeItem)
                            {
                                var x = item.Center.X;
                                var y = item.Center.Y;
                                g.DrawLines(highlight, new[] { new PointF(x - 12, y), new PointF(x - 6, y - 6),
                                    new PointF(x, y), new PointF(x + 6, y + 6), new PointF(x + 12, y) });
                            }
                            else if (item.Kind == VoltmeterItem || item.Kind == AmmeterItem)
                            {
                                var x = item.Center.X;
                                var y = item.Center.Y;
                                g.DrawEllipse(highlight, x - 11, y - 11, 22, 22);
                                var letter = item.Kind == VoltmeterItem ? "V" : "A";
                                var size = g.MeasureString(letter, nameFont);
                                g.DrawString(letter, nameFont, highlight.Brush, x - size.Width / 2, y - size.Height / 2);
                            }
                            for (var i = 0; i < item.Nets.Length; i++)
                            {
                                var terminal = item.Pin(i);
                                var side = item.Side(i);
                                var edge = item.Center.X + side * 43;
                                g.DrawLine(outline, terminal, new PointF(edge, terminal.Y));
                                var label = item.Ports[i];
                                var width = g.MeasureString(label, font).Width;
                                g.DrawString(label, font, ink, side < 0 ? edge + 3 : edge - width - 3, terminal.Y - 8);
                            }
                        }
                        else DrawPartSymbol(g, outline, item);
                        var capacitor = Circuit.IsCapacitor(item.Kind);
                        if (capacitor && !item.Vertical)
                        {
                            var halfHeight = 32f;
                            if (item.ImportedSymbol != null)
                                foreach (var stroke in item.ImportedSymbol.Strokes.Where(stroke => stroke.PinIndex == 0))
                                    for (var point = 1; point < stroke.XY.Length; point += 2)
                                        halfHeight = Math.Max(halfHeight, (float)(Math.Abs(stroke.XY[point]) + stroke.Width / 2));
                            var nameSize = g.MeasureString(item.Name, nameFont);
                            var valueSize = g.MeasureString(item.Value, font);
                            g.DrawString(item.Name, nameFont, ink, item.Center.X - nameSize.Width / 2,
                                item.Center.Y - halfHeight - nameSize.Height - 4);
                            g.DrawString(item.Value, font, muted, item.Center.X - valueSize.Width / 2,
                                item.Center.Y + halfHeight + 4);
                        }
                        else if (item.Vertical)
                        {
                            g.DrawString(item.Name, nameFont, ink, box.Right + 2, item.Center.Y - 16);
                            g.DrawString(item.Value, font, muted, box.Right + 2, item.Center.Y + 2);
                        }
                        else
                        {
                            g.DrawString(item.Name, nameFont, ink, item.Center.X - g.MeasureString(item.Name, nameFont).Width / 2, box.Top - 19);
                            g.DrawString(item.Value, font, muted, item.Center.X - g.MeasureString(item.Value, font).Width / 2, box.Bottom + 1);
                        }
                        for (var i = 0; i < item.Nets.Length; i++)
                        {
                            var terminal = item.Pin(i);
                            var net = Circuit.Net(item.Nets[i]);
                            if (net == highlightedNet) g.DrawEllipse(highlight, terminal.X - 7, terminal.Y - 7, 14, 14);
                            if (item.NamedNets[i] == "0") { DrawGround(g, net == highlightedNet ? highlight : outline, terminal); continue; }
                            var count = groups[net].Length;
                            if (count == 1)
                            {
                                g.FillEllipse(Brushes.White, terminal.X - 3.5f, terminal.Y - 3.5f, 7, 7);
                                g.DrawEllipse(lead, terminal.X - 3.5f, terminal.Y - 3.5f, 7, 7);
                            }
                            else g.FillEllipse(node, terminal.X - 3, terminal.Y - 3, 6, 6);
                            if (item.Kind == ScopeItem) continue;
                            var automaticNet = net.Length == 26 && net.StartsWith("n_", StringComparison.Ordinal) &&
                                net.Skip(2).All(Uri.IsHexDigit);
                            if (automaticNet && count > 1) continue;
                            if (capacitor && count == 1 && automaticNet) continue;
                            var label = count == 1 && automaticNet ? "未接" : net;
                            if (item.Vertical)
                                g.DrawString(label, font, muted, terminal.X + 7, terminal.Y - 8);
                            else g.DrawString(label, font, muted, terminal.X - g.MeasureString(label, font).Width / 2, terminal.Y + 7);
                        }
                    }
                    if (hoverPin != null && pin == null)
                    {
                        var target = hoverPin.Item1.Pin(hoverPin.Item2);
                        using (var ring = new Pen(Theme.Accent, 1.4f)) g.DrawEllipse(ring, target.X - 7, target.Y - 7, 14, 14);
                    }
                    var markerTransform = g.Save();
                    g.ResetTransform();
                    foreach (var group in InstrumentMarkers.GroupBy(marker => new SchematicTerminal(marker.Item1.Id, marker.Item1.Pin)))
                    {
                        var terminal = group.First().Item1;
                        LayoutItem item;
                        if (!byId.TryGetValue(terminal.Id, out item) || terminal.Pin >= item.Nets.Length) continue;
                        var pinPoint = item.Pin(terminal.Pin);
                        var target = new PointF(Offset.X + pinPoint.X * DocumentScale, Offset.Y + pinPoint.Y * DocumentScale);
                        if (!ClientRectangle.Contains(Point.Round(target))) continue;
                        var label = string.Join("\n", group.Select(marker => marker.Item2));
                        var size = g.MeasureString(label, Theme.SmallBold);
                        var center = Offset.X + item.Center.X * DocumentScale;
                        var x = target.X <= center ? target.X - size.Width - 16 : target.X + 12;
                        x = Math.Max(0, Math.Min(x, Width - size.Width - 6));
                        var y = Math.Max(0, target.Y - size.Height - 10);
                        var box = Rectangle.Round(new RectangleF(x, y, size.Width + 6, size.Height + 4));
                        using (var marker = new Pen(Theme.TraceB))
                        {
                            g.DrawEllipse(marker, target.X - 5, target.Y - 5, 10, 10);
                            g.DrawLine(marker, target.X, target.Y, Math.Max(box.Left, Math.Min(target.X, box.Right)), box.Bottom);
                        }
                        Theme.FillRounded(g, box, 4, Theme.Surface);
                        Theme.StrokeRounded(g, box, 4, Theme.Border);
                        g.DrawString(label, Theme.SmallBold, ink, box.Left + 3, box.Top + 2);
                    }
                    g.Restore(markerTransform);
                    if (probeStart != null)
                    {
                        var target = probeStart.Item1.Pin(probeStart.Item2);
                        using (var ring = new Pen(Theme.Accent, 2f)) g.DrawEllipse(ring, target.X - 9, target.Y - 9, 18, 18);
                    }
                    if (pin != null)
                    {
                        var point = pin.Item1.Pin(pin.Item2);
                        lead.DashStyle = DashStyle.Dash;
                        DrawWire(g, lead, point, mouse);
                        g.DrawEllipse(outline, point.X - 7, point.Y - 7, 14, 14);
                    }
                    if (boxStart.HasValue && !selectionBox.IsEmpty)
                    {
                        using (var fill = new SolidBrush(Color.FromArgb(36, Theme.Accent))) g.FillRectangle(fill, selectionBox);
                        using (var edge = new Pen(Theme.Accent, 1f / DocumentScale)) g.DrawRectangle(edge, selectionBox);
                    }
                    if (placement != null)
                    {
                        if (placementPointer.HasValue && ClientRectangle.Contains(placementPointer.Value))
                        {
                            placement.Center = PlacementPoint(placementPointer.Value);
                            using (var preview = new Pen(Color.FromArgb(180, Theme.Accent), 1.7f))
                            {
                                if (placement.Ground) DrawGround(g, preview, placement.Center);
                                else if (placement.Kind == ScopeItem) g.DrawRectangle(preview, Rectangle.Round(placement.Body));
                                else DrawPartSymbol(g, preview, placement);
                                for (var i = 0; i < placement.Nets.Length; i++)
                                {
                                    var terminal = placement.Pin(i);
                                    g.DrawEllipse(preview, terminal.X - 3, terminal.Y - 3, 6, 6);
                                }
                            }
                        }
                        g.ResetTransform();
                        g.FillRectangle(Brushes.White, 0, 0, ClientSize.Width, 34 * dpiScale);
                        g.DrawString(placement.Name + " · 点击放置 · Esc 或右键取消", font, ink, 16 * dpiScale, 9 * dpiScale);
                    }
                }
            }

            private static void DrawPartSymbol(Graphics g, Pen outline, LayoutItem item)
            {
                var drawing = item.Kind == Circuit.ManualSwitch && item.Closed ? null : item.ImportedSymbol;
                for (var i = 0; drawing == null && i < item.Nets.Length; i++)
                {
                    var direction = item.Direction(i);
                    g.DrawLine(outline, item.Pin(i), new PointF(item.Center.X + direction.X * 21, item.Center.Y + direction.Y * 21));
                }
                var transform = g.Save();
                g.TranslateTransform(item.Center.X, item.Center.Y);
                g.RotateTransform(item.Rotation * 90);
                if (item.Mirrored) g.ScaleTransform(-1, 1);
                if (drawing != null) LibraryDrawing.Paint(g, outline, drawing);
                else ConnectionDiagram.Symbol(g, outline, item.Kind, 0, 0, item.Closed);
                g.Restore(transform);
                if (item.ImportedSymbol == null && Circuit.Prefix(item.Kind) == "V" && item.Kind != Circuit.Battery)
                {
                    for (var index = 0; index < 2; index++)
                    {
                        var direction = item.Direction(index);
                        var x = item.Center.X + 20 * direction.X + (item.Vertical ? -10 : 0);
                        var y = item.Center.Y + 20 * direction.Y + (item.Vertical ? 0 : -10);
                        g.DrawLine(outline, x - 3, y, x + 3, y);
                        if (index == 0) g.DrawLine(outline, x, y - 3, x, y + 3);
                    }
                }
            }

            private static void DrawGround(Graphics g, Pen pen, PointF terminal)
            {
                var x = terminal.X;
                var y = terminal.Y;
                g.DrawLine(pen, x, y, x, y + 10);
                g.DrawLine(pen, x - 7, y + 10, x + 7, y + 10);
                g.DrawLine(pen, x - 5, y + 14, x + 5, y + 14);
                g.DrawLine(pen, x - 2, y + 18, x + 2, y + 18);
            }

            private PointF[] ConnectionPath(Tuple<LayoutItem, int> start, Tuple<LayoutItem, int> end, int lane)
            {
                var first = start.Item1.Pin(start.Item2);
                var last = end.Item1.Pin(end.Item2);
                if (start.Item1.Vertical && end.Item1.Ground) return new[] { first, new PointF(first.X, last.Y), last };
                if (end.Item1.Vertical && start.Item1.Ground) return new[] { first, new PointF(last.X, first.Y), last };
                if (start.Item1.Junction && end.Item1.Junction) return OrthogonalPath(first, last);
                if (start.Item1.Junction) return new[] { first, new PointF(first.X, last.Y), last };
                if (end.Item1.Junction) return new[] { first, new PointF(last.X, first.Y), last };
                if (end.Item1.Ground) return new[] { first, new PointF(first.X, last.Y), last };
                if (start.Item1.Ground) return new[] { first, new PointF(last.X, first.Y), last };
                if (start.Item1.Vertical != end.Item1.Vertical)
                {
                    var exit = TerminalExit(start);
                    var entry = TerminalExit(end);
                    if (first.Y == last.Y) return new[] { first, last };
                    var corner = start.Item1.Vertical
                        ? new PointF(entry.X, exit.Y)
                        : new PointF(exit.X, entry.Y);
                    return new[] { first, exit, corner, entry, last };
                }
                if (start.Item1.Vertical && end.Item1.Vertical)
                {
                    var y = (first.Y + last.Y) / 2;
                    return new[] { first, new PointF(first.X, y), new PointF(last.X, y), last };
                }
                var firstExit = new PointF(first.X + start.Item1.Side(start.Item2) * 13, first.Y);
                var lastExit = new PointF(last.X + end.Item1.Side(end.Item2) * 13, last.Y);
                var left = Math.Min(firstExit.X, lastExit.X);
                var right = Math.Max(firstExit.X, lastExit.X);
                var nearby = parts.Where(item => item.Body.Right >= left && item.Body.Left <= right).ToArray();
                var top = Math.Min(first.Y, last.Y);
                var bottom = Math.Max(first.Y, last.Y);
                var blocked = nearby.Any(item => item.Body.Bottom >= top && item.Body.Top <= bottom);
                if (start.Item1.Side(start.Item2) > 0 && end.Item1.Side(end.Item2) < 0 && firstExit.X <= lastExit.X && !blocked)
                {
                    return OrthogonalPath(first, last);
                }
                var routeY = nearby.Select(item => item.Body.Bottom).Concat(new[] { start.Item1.Body.Bottom, end.Item1.Body.Bottom }).Max() + 30 + lane * 7;
                firstExit.X = BypassPins(start.Item1, start.Item1.Side(start.Item2), firstExit, routeY, lane);
                lastExit.X = BypassPins(end.Item1, end.Item1.Side(end.Item2), lastExit, routeY, lane);
                return new[] { first, firstExit, new PointF(firstExit.X, routeY), new PointF(lastExit.X, routeY), lastExit, last };
            }

            private float BypassPins(LayoutItem origin, int side, PointF exit, float routeY, int lane)
            {
                var x = exit.X + side * lane * 5;
                var obstacles = parts.Where(item => item != origin && item.Body.Bottom >= exit.Y &&
                    item.Body.Top <= routeY).OrderBy(item => side * item.Center.X);
                foreach (var item in obstacles)
                    if (Math.Abs(item.Center.X - x) < 58)
                        x = item.Center.X + side * (58 + lane * 5);
                return x;
            }

            private static void DrawWire(Graphics g, Pen pen, PointF first, PointF second)
            {
                g.DrawLines(pen, OrthogonalPath(first, second));
            }

            private static PointF[] OrthogonalPath(PointF first, PointF second)
            {
                var mid = (first.X + second.X) / 2 + (Math.Abs(first.X - second.X) < 3 ? 12 : 0);
                return new[] { first, new PointF(mid, first.Y), new PointF(mid, second.Y), second };
            }
        }
    }
}
