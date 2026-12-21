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
        public string Id, Name, Kind, Value, LibrarySymbol;
        public ImportedSymbol ImportedSymbol;
        public PointF Center;
        public string[] Nets, Ports, NamedNets;
        public bool Device, Mirrored, Ground, Junction, Closed;
        public int Rotation;
        public bool Vertical { get { return Rotation % 2 != 0; } }
        public bool IsInstrument { get { return SchematicEditor.IsInstrumentItem(Kind); } }
        public float HalfWidth
        {
            get
            {
                if (Junction) return 8f;
                if (Ground) return 14f;
                if (!Device) return Vertical ? 20f : 43f;
                if (IsInstrument) return 60f;
                if (Kind == Circuit.Vcvs || Kind == Circuit.Vccs || Kind == Circuit.Transformer || Kind == Circuit.OpAmp || Kind == Circuit.BjtNpn)
                    return 48f;
                var maxPort = Ports == null || Ports.Length == 0 ? 2 : Ports.Max(p => (p ?? "").Length);
                return Math.Max(52f, Math.Min(76f, 26f + maxPort * 7f));
            }
        }
        public float Height
        {
            get
            {
                if (!Device) return Vertical ? 44f : 40f;
                var rows = (int)Math.Ceiling(Nets.Length / 2.0);
                if (IsInstrument) return Math.Max(52f, 24f + rows * 20f + 8f);
                return Math.Max(46f, rows * 20f + 14f);
            }
        }

        public RectangleF Body
        {
            get { return Junction ? new RectangleF(Center.X - 8, Center.Y - 8, 16, 16) :
                Ground ? new RectangleF(Center.X - 14, Center.Y - 8, 28, 36) :
                new RectangleF(Center.X - HalfWidth, Center.Y - Height / 2, HalfWidth * 2, Height); }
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
            if (Kind == Circuit.OpAmp)
            {
                if (index == 0) return new PointF(Center.X - (HalfWidth + 8f), Center.Y - 12f);
                if (index == 1) return new PointF(Center.X - (HalfWidth + 8f), Center.Y + 12f);
                return new PointF(Center.X + (HalfWidth + 8f), Center.Y);
            }
            if (Kind == Circuit.BjtNpn)
            {
                if (index == 1) return new PointF(Center.X - (HalfWidth + 8f), Center.Y);
                if (index == 0) return new PointF(Center.X + (HalfWidth + 8f), Center.Y - 16f);
                return new PointF(Center.X + (HalfWidth + 8f), Center.Y + 16f);
            }
            var count = (Nets.Length + 1) / 2;
            var pinX = Center.X + Side(index) * (HalfWidth + 8f);
            var startY = IsInstrument ? Body.Top + 34f : Body.Top + 15f;
            return new PointF(pinX, startY + (index % count) * 20f);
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
                Id = part.Id, Name = part.Designator, Kind = part.Kind, LibrarySymbol = part.LibrarySymbol, ImportedSymbol = part.ImportedSymbol,
                Value = FormatPartValue(part),
                Closed = part.Kind == Circuit.ManualSwitch ? part.Value == 1 :
                    part.Kind == Circuit.PhotoSwitch ? (project.Environment ?? Conditions.Default()).Lux < part.Value :
                    part.Kind == Circuit.ThermalSwitch && (project.Environment ?? Conditions.Default()).TempC >= part.Value,
                Mirrored = IsMirrored(part),
                Rotation = part.Rotation,
                Device = Circuit.IsMultiTerminal(part.Kind),
                Ports = Circuit.IsMultiTerminal(part.Kind) ? Circuit.PinNames(part.Kind) : null,
                Center = Position(part.X, part.Y, index),
                NamedNets = Enumerable.Range(0, Circuit.PinCount(part.Kind)).Select(pin => Circuit.Net(part.GetNet(pin))).ToArray(),
                Nets = Enumerable.Range(0, Circuit.PinCount(part.Kind)).Select(pin => resolved[new SchematicTerminal(part.Id, pin)]).ToArray()
            }).ToList();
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
                    kind == SchematicInstrument.Voltmeter ? "10 MΩ 并联" :
                    kind == SchematicInstrument.Ammeter ? "100 mΩ 串联" :
                    kind == SchematicInstrument.FunctionGenerator ? (placed.EffectiveWaveform == SchematicInstrument.WaveSquare ? "方波 " : placed.EffectiveWaveform == SchematicInstrument.WaveTriangle ? "三角波 " : "正弦 ") +
                        InstrumentFormat.Compact(placed.EffectiveFrequencyHz, "Hz") + " · " + InstrumentFormat.Compact(placed.EffectiveAmplitude, "V") :
                    kind == SchematicInstrument.Multimeter ? placed.EffectiveMeterMode.ToUpperInvariant() + " 万用表" :
                    kind == SchematicInstrument.BodePlotter ? "幅频/相频" :
                    kind == SchematicInstrument.Wattmeter ? (placed.AcMode ? "交流功率" : "直流功率") :
                    "4CH · " + placed.EffectiveThresholdVolts.ToString("G3", CultureInfo.InvariantCulture) + " V";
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

        private static readonly HashSet<string> GenericSymbolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "R", "C", "L", "VDC", "VAC", "VSIN", "VPULSE", "IDC",
            "C_Polarized", "Battery", "Battery_Cell", "SW_SPST", "D", "LED", "Thermistor_NTC"
        };

        internal static bool IsGenericStandardSymbol(string librarySymbol)
        {
            if (string.IsNullOrWhiteSpace(librarySymbol)) return false;
            var shortName = librarySymbol.Substring(librarySymbol.LastIndexOf(':') + 1);
            return GenericSymbolNames.Contains(shortName);
        }

        internal static string FormatPartValue(Part part)
        {
            if (part.Kind == Circuit.Sine)
            {
                var phase = Math.Abs(part.PhaseDegrees) > 1e-6
                    ? " ∠" + part.PhaseDegrees.ToString("G4", CultureInfo.InvariantCulture) + "°"
                    : "";
                return FormatSi(part.Value, "Vpk") + "\n" + FormatSi(part.EffectiveFrequencyHz, "Hz") + phase;
            }
            if (part.Kind == Circuit.ManualSwitch) return part.Value == 0 ? "断开" : "闭合";
            var val = FormatSi(part.Value, Circuit.Unit(part.Kind));
            if (part.LibrarySymbol == null || IsGenericStandardSymbol(part.LibrarySymbol)) return val;
            return part.LibrarySymbol.Substring(part.LibrarySymbol.LastIndexOf(':') + 1) + " · " + val;
        }

        internal static string FormatSi(double value, string unit)
        {
            var abs = Math.Abs(value);
            if (unit == "Ω" || unit == "F" || unit == "H" || unit == "A" || unit == "V" || unit == "Hz")
            {
                if (abs >= 1e6) return (value / 1e6).ToString("G4", CultureInfo.InvariantCulture) + " M" + unit;
                if (abs >= 1e3) return (value / 1e3).ToString("G4", CultureInfo.InvariantCulture) + " k" + unit;
                if (abs > 0 && abs < 1e-9) return (value * 1e12).ToString("G4", CultureInfo.InvariantCulture) + " p" + unit;
                if (abs > 0 && abs < 1e-6) return (value * 1e9).ToString("G4", CultureInfo.InvariantCulture) + " n" + unit;
                if (abs > 0 && abs < 1e-3) return (value * 1e6).ToString("G4", CultureInfo.InvariantCulture) + " µ" + unit;
                if (abs > 0 && abs < 1) return (value * 1e3).ToString("G4", CultureInfo.InvariantCulture) + " m" + unit;
            }
            return value.ToString("G4", CultureInfo.InvariantCulture) + " " + unit;
        }

        public static bool IsMirrored(Part part)
        {
            return part.Mirrored ?? (part.Rotation == 0 && Circuit.Prefix(part.Kind) == "V" && Circuit.Net(part.Negative) == "0");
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
        internal const string FunctionGeneratorItem = "schematic_funcgen";
        internal const string MultimeterItem = "schematic_multimeter";
        internal const string BodePlotterItem = "schematic_bode";
        internal const string WattmeterItem = "schematic_wattmeter";
        internal const string LogicAnalyzerItem = "schematic_logic";
        internal const string GroundItem = "schematic_ground";

        internal static string InstrumentItem(string kind)
        {
            switch (kind)
            {
                case SchematicInstrument.Voltmeter: return VoltmeterItem;
                case SchematicInstrument.Ammeter: return AmmeterItem;
                case SchematicInstrument.FunctionGenerator: return FunctionGeneratorItem;
                case SchematicInstrument.Multimeter: return MultimeterItem;
                case SchematicInstrument.BodePlotter: return BodePlotterItem;
                case SchematicInstrument.Wattmeter: return WattmeterItem;
                case SchematicInstrument.LogicAnalyzer: return LogicAnalyzerItem;
                case SchematicInstrument.Scope: return ScopeItem;
                default: return null;
            }
        }

        internal static bool IsInstrumentItem(string kind)
        {
            return kind == ScopeItem || kind == VoltmeterItem || kind == AmmeterItem ||
                kind == FunctionGeneratorItem || kind == MultimeterItem || kind == BodePlotterItem ||
                kind == WattmeterItem || kind == LogicAnalyzerItem;
        }

        internal static string InstrumentKind(string item)
        {
            switch (item)
            {
                case VoltmeterItem: return SchematicInstrument.Voltmeter;
                case AmmeterItem: return SchematicInstrument.Ammeter;
                case FunctionGeneratorItem: return SchematicInstrument.FunctionGenerator;
                case MultimeterItem: return SchematicInstrument.Multimeter;
                case BodePlotterItem: return SchematicInstrument.BodePlotter;
                case WattmeterItem: return SchematicInstrument.Wattmeter;
                case LogicAnalyzerItem: return SchematicInstrument.LogicAnalyzer;
                default: return SchematicInstrument.Scope;
            }
        }
        internal const string LibraryDragFormat = "ElectroForge.LibraryItem";
        private readonly Drawing drawing = new Drawing();
        private readonly Panel zoomPill = new Panel();
        private readonly ToolTip zoomTips = Theme.Tip();
        private readonly Timer zoomTimer = new Timer { Interval = 15 };
        private readonly System.Diagnostics.Stopwatch zoomClock = new System.Diagnostics.Stopwatch();
        private float zoomStart, zoomTarget;
        private PointF offsetStart, offsetTarget;

        public SchematicEditor()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Canvas;
            drawing.Dock = DockStyle.Fill;
            Controls.Add(drawing);
            BuildZoomPill();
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
            zoomTimer.Tick += delegate { AdvanceZoom(); };
            drawing.MouseDown += delegate { zoomTimer.Stop(); };
            drawing.VisibleChanged += delegate { if (!drawing.Visible) zoomTimer.Stop(); };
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
                zoomTimer.Stop();
                DisplayedProject = value;
                drawing.ShowProject(value);
                if (ProjectDisplayed != null) ProjectDisplayed(value);
            }
        }

        public void Zoom(float amount)
        {
            ZoomAt(PendingZoom + amount, new Point(drawing.Width / 2, drawing.Height / 2));
        }

        private float PendingZoom { get { return zoomTimer.Enabled ? zoomTarget : drawing.ZoomFactor; } }

        private void ZoomAt(float zoom, Point anchor)
        {
            // Compose inputs against the pending transform, not a partially painted frame.
            var previous = PendingZoom;
            var origin = zoomTimer.Enabled ? offsetTarget : drawing.Offset;
            zoomTarget = Math.Max(0.00001f, Math.Min(2.5f, zoom));
            if (previous == zoomTarget) return;
            var factor = zoomTarget / previous;
            offsetTarget = new PointF(anchor.X - (anchor.X - origin.X) * factor,
                anchor.Y - (anchor.Y - origin.Y) * factor);
            zoomStart = drawing.ZoomFactor;
            offsetStart = drawing.Offset;
            zoomClock.Restart();
            zoomTimer.Start();
            AdvanceZoom();
        }

        private void AdvanceZoom()
        {
            if (drawing.Capture || drawing.IsPanning) { zoomTimer.Stop(); return; }
            // A short ease-out with an immediate first frame. Late ticks skip intermediate frames.
            const float durationMs = 64f, firstFrameMs = 12f;
            var remaining = Math.Max(0f, (durationMs - zoomClock.ElapsedMilliseconds) / (durationMs + firstFrameMs));
            var weight = remaining * remaining;
            drawing.ZoomFactor = zoomTarget + (zoomStart - zoomTarget) * weight;
            drawing.Offset = new PointF(offsetTarget.X + (offsetStart.X - offsetTarget.X) * weight,
                offsetTarget.Y + (offsetStart.Y - offsetTarget.Y) * weight);
            if (remaining == 0) zoomTimer.Stop();
            drawing.Invalidate();
        }

        internal string[] SelectedItems { get { return drawing.Selection.ToArray(); } }
        internal string SelectedWire { get { return drawing.SelectedWire; } }
        internal PointF ViewCenter { get { return drawing.PlacementPoint(new Point(drawing.Width / 2, drawing.Height / 2)); } }
        internal bool HasItems { get { return drawing.HasItems; } }
        internal void SelectItem(string id) { drawing.SelectItem(id); }
        internal void SelectItems(IEnumerable<string> ids) { drawing.SelectItems(ids); }
        internal void SelectAllItems() { drawing.SelectAllItems(); }
        internal void FitAll() { zoomTimer.Stop(); drawing.FitAll(); }
        internal void HighlightNetwork(string net) { drawing.HighlightNetwork(net); }
        internal void BeginPlacement(string kind, ImportedSymbol symbol, Action<PointF> commit)
        {
            drawing.BeginPlacement(kind, symbol, commit);
        }
        internal bool CancelPlacement() { return drawing.CancelPlacement(); }

        public bool ShowLiveReadouts
        {
            get { return drawing.ShowLiveReadouts; }
            set { drawing.ShowLiveReadouts = value; drawing.Invalidate(); }
        }

        internal void SetLiveSimulation(Simulation result, Project snapshot)
        {
            if (result == null || snapshot == null || (result.Analysis != "op" && result.Analysis != "tran"))
            {
                drawing.SetLiveReadouts(null, null);
                return;
            }
            var nodeVoltages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var partCurrents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var resolved = SchematicConnections.Resolve(snapshot);
                foreach (var net in resolved.Values.Distinct())
                {
                    if (string.IsNullOrEmpty(net)) continue;
                    if (net == "0")
                    {
                        nodeVoltages["0"] = "0 V";
                        continue;
                    }
                    var sig = SimulationProbes.Voltage(result, net);
                    if (sig != null && sig.Values != null && sig.Values.Count > 0)
                    {
                        var val = sig.Values[sig.Values.Count - 1];
                        if (Circuit.Finite(val)) nodeVoltages[net] = LayoutItem.FormatSi(val, "V");
                    }
                }
                foreach (var part in snapshot.Parts ?? new List<Part>())
                {
                    if (Circuit.IsMultiTerminal(part.Kind)) continue;
                    string p0, p1;
                    if (!resolved.TryGetValue(new SchematicTerminal(part.Id, 0), out p0)) p0 = part.Positive;
                    if (!resolved.TryGetValue(new SchematicTerminal(part.Id, 1), out p1)) p1 = part.Negative;
                    var probePart = new Part
                    {
                        Id = part.Id, Designator = part.Designator, Kind = part.Kind,
                        Value = part.Value, Positive = p0, Negative = p1
                    };
                    var isig = SimulationProbes.Current(result, probePart);
                    if (isig != null && isig.Values != null && isig.Values.Count > 0)
                    {
                        var amps = isig.Values[isig.Values.Count - 1];
                        if (Circuit.Finite(amps) && Math.Abs(amps) >= 1e-12)
                            partCurrents[part.Id] = LayoutItem.FormatSi(amps, "A");
                    }
                }
            }
            catch { }
            drawing.SetLiveReadouts(nodeVoltages, partCurrents);
        }

        internal void SetInstrumentReadings(Dictionary<string, string[]> readings)
        {
            drawing.InstrumentReadings = readings;
            drawing.Invalidate();
        }

        internal bool ClearInteraction() { return drawing.CancelPlacement() || drawing.ClearInteraction(); }
        internal float ZoomFactor { get { return drawing.ZoomFactor; } }
        internal bool FitsViewport { get { return drawing.FitsViewport; } }

        private void BuildZoomPill()
        {
            zoomPill.BackColor = Theme.Surface;
            zoomPill.Padding = new Padding(6, 5, 6, 5);
            zoomPill.Size = new Size(112, 40);
            zoomPill.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            zoomPill.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var box = new Rectangle(0, 0, zoomPill.Width - 1, zoomPill.Height - 1);
                Theme.FillRounded(e.Graphics, box, 10, Theme.Surface);
                Theme.StrokeRounded(e.Graphics, box, 10, Theme.BorderStrong);
            };
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = Padding.Empty };
            row.Controls.Add(ZoomIconButton("zoom-in", "放大画布", delegate { Zoom(0.2f); }));
            row.Controls.Add(ZoomIconButton("zoom-out", "缩小画布", delegate { Zoom(-0.2f); }));
            row.Controls.Add(ZoomIconButton("fit", "适应画布", delegate { FitAll(); }));
            zoomPill.Controls.Add(row);
            Controls.Add(zoomPill);
            zoomPill.BringToFront();
            Resize += delegate
            {
                zoomPill.Location = new Point(Math.Max(12, ClientSize.Width - zoomPill.Width - 16),
                    Math.Max(12, ClientSize.Height - zoomPill.Height - 16));
            };
        }

        private UiButton ZoomIconButton(string icon, string tip, EventHandler click)
        {
            var button = new UiButton { Icon = icon, AutoSize = false, MinimumSize = new Size(30, 30), Width = 30, Height = 30,
                Margin = new Padding(0, 0, 4, 0), Padding = Padding.Empty, Kind = ButtonKind.Subtle, AccessibleName = tip };
            button.Click += click;
            zoomTips.SetToolTip(button, tip);
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { zoomTimer.Dispose(); zoomTips.Dispose(); }
            base.Dispose(disposing);
        }

        private void ZoomWheel(object sender, MouseEventArgs e)
        {
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            ZoomByWheel(e.Delta, e.Location);
        }

        internal void ZoomByWheel(int delta, Point anchor)
        {
            if (drawing.IsPanning || drawing.Capture) return;
            var steps = (double)delta / SystemInformation.MouseWheelScrollDelta;
            ZoomAt(PendingZoom * (float)Math.Pow(1.14, steps), anchor);
        }

        private sealed class Drawing : Control
        {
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
            private RectangleF dragSceneBounds, previousDragBounds;
            private SizeF labelExtent;
            private string routeSelection;
            private int routeHandle = -1;
            private List<RoutePoint> routePreview;
            private Dictionary<string, LayoutItem> byId = new Dictionary<string, LayoutItem>(StringComparer.OrdinalIgnoreCase);
            private Bitmap gridTile;
            private TextureBrush gridBrush;
            private int gridTileStep;
            private Color gridTileCanvas;
            private Color gridTileDot;
            private Bitmap ambientOverlay;
            private Size ambientOverlaySize;
            private Color ambientOverlayCanvas;
            private Color ambientOverlayTeal;
            private bool routeCacheDirty = true;
            private List<Tuple<SchematicWire, PointF[], string>> cachedExplicitWires;
            private List<Tuple<PointF[], string>> cachedMstWires;
            private Dictionary<string, List<PointF[]>> cachedNetPaths;
            private HashSet<SchematicTerminal> cachedWiredTerminals;
            private Dictionary<string, Tuple<LayoutItem, int>[]> cachedNetGroups;
            private List<Tuple<PointF, string>> cachedJunctionDots;
            private float lastDragDx = float.NaN;
            private float lastDragDy = float.NaN;
            private PointF lastWireMouse;
            internal bool ShowLiveReadouts = true;
            private Dictionary<string, string> liveNodeVoltages;
            private Dictionary<string, string> livePartCurrents;

            internal void SetLiveReadouts(Dictionary<string, string> voltages, Dictionary<string, string> currents)
            {
                liveNodeVoltages = voltages;
                livePartCurrents = currents;
                Invalidate();
            }
            private Point? panStart;
            private PointF panOffset;
            private MouseButtons panButton;
            private bool panMoved;
            private bool spacePan;
            internal bool IsPanning { get { return panStart.HasValue && panMoved; } }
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
                var left = parts.Min(item => item.Body.Left - (item.Vertical ? 64f : 44f));
                var right = parts.Max(item => item.Body.Right + (item.Vertical ? 148f : 44f));
                var top = parts.Min(item => item.Body.Top - 52f);
                var bottom = parts.Max(item => item.Body.Bottom + (item.Ground ? 44f : 64f));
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
                // DrawGrid fills the complete paint clip, including the empty document.
                SetStyle(ControlStyles.Opaque, true);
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
                if (disposing)
                {
                    menu.Dispose();
                    if (gridBrush != null) gridBrush.Dispose();
                    if (gridTile != null) gridTile.Dispose();
                    if (ambientOverlay != null) ambientOverlay.Dispose();
                }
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
                routeCacheDirty = true;
                Invalidate();
            }

            internal void HighlightNetwork(string net)
            {
                highlightedNet = net;
                Invalidate();
            }

            internal Dictionary<string, string[]> InstrumentReadings;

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
                routeCacheDirty = true;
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
                var multi = !ground && !IsInstrumentItem(kind) && Circuit.IsMultiTerminal(kind);
                placement = IsInstrumentItem(kind) ? LayoutItem.InstrumentLayout(InstrumentKind(kind)) :
                    new LayoutItem { Kind = kind, ImportedSymbol = symbol, Ground = ground, Device = multi,
                        Ports = multi ? Circuit.PinNames(kind) : null,
                        Name = ground ? "GND" : Circuit.Label(kind),
                        Nets = new string[ground ? 1 : Circuit.PinCount(kind)] };
                commitPlacement = commit;
                var pointer = PointToClient(Cursor.Position);
                placementPointer = ClientRectangle.Contains(pointer) ? (Point?)pointer : null;
                Cursor = Cursors.Cross;
                Focus();
                Invalidate();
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

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (e.KeyCode == Keys.Space && !spacePan)
                {
                    spacePan = true;
                    if (!panStart.HasValue) Cursor = Cursors.SizeAll;
                }
            }

            protected override void OnKeyUp(KeyEventArgs e)
            {
                base.OnKeyUp(e);
                if (e.KeyCode == Keys.Space)
                {
                    spacePan = false;
                    if (!panStart.HasValue) Cursor = placement != null ? Cursors.Cross : Cursors.Default;
                }
            }

            protected override void OnLostFocus(EventArgs e)
            {
                base.OnLostFocus(e);
                spacePan = false;
                if (!Capture) { panStart = null; panMoved = false; }
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture && panStart.HasValue)
                {
                    panStart = null;
                    panMoved = false;
                    Cursor = placement != null ? Cursors.Cross : spacePan ? Cursors.SizeAll : Cursors.Default;
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && spacePan))
                {
                    Focus();
                    panStart = PointToScreen(e.Location);
                    panOffset = Offset;
                    panButton = e.Button;
                    panMoved = true;
                    Capture = true;
                    Cursor = Cursors.SizeAll;
                    return;
                }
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
                    panStart = PointToScreen(e.Location);
                    panOffset = Offset;
                    panButton = MouseButtons.Right;
                    panMoved = false;
                    Capture = true;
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
                    else { pin = target; mouse = location; lastWireMouse = location; Capture = true; Invalidate(); }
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
                dragSceneBounds = body.Body;
                foreach (var item in parts)
                    dragSceneBounds = RectangleF.Union(dragSceneBounds, item.Body);
                foreach (var wire in wires)
                    if (wire.Route != null)
                        foreach (var point in wire.Route)
                            dragSceneBounds = RectangleF.Union(dragSceneBounds,
                                new RectangleF((float)point.X, (float)point.Y, 0, 0));
                previousDragBounds = dragSceneBounds;
                moveStart = body.Center;
                lastDragDx = 0f;
                lastDragDy = 0f;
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

            private void ShowContextMenu(Point clickLocation)
            {
                pin = null;
                var locationAtClick = DocumentPoint(clickLocation);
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
                        var point = DocumentPoint(clickLocation);
                        if (PlaceItem != null) PlaceItem(GroundItem, new PointF(Snap(point.X), Snap(point.Y)));
                    });
                if (highlightedNet != null)
                    menu.Items.Add("清除网络高亮", null, delegate { HighlightNetwork(null); });
                if (CanvasMenu != null) CanvasMenu(menu.Items, PlacementPoint(clickLocation));
                else if (SimulationSettings != null) menu.Items.Add("仿真设置…", null, delegate
                {
                    if (SimulationSettings != null) BeginInvoke(SimulationSettings);
                });
                if (menu.Items.Count > 0) menu.Show(this, clickLocation);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (panStart.HasValue)
                {
                    var screen = PointToScreen(e.Location);
                    var dx = screen.X - panStart.Value.X;
                    var dy = screen.Y - panStart.Value.Y;
                    if (!panMoved && Math.Abs(dx) <= 4 && Math.Abs(dy) <= 4) return;
                    panMoved = true;
                    Offset = new PointF(panOffset.X + dx, panOffset.Y + dy);
                    Cursor = Cursors.SizeAll;
                    Invalidate();
                    return;
                }
                if (placement != null)
                {
                    Cursor = Cursors.Cross;
                    var position = PlacementPoint(e.Location);
                    var oldPos = placementPointer.HasValue ? (PointF?)PlacementPoint(placementPointer.Value) : null;
                    var changed = !oldPos.HasValue || oldPos.Value != position;
                    placementPointer = e.Location;
                    if (changed)
                    {
                        if (oldPos.HasValue) InvalidateDocumentArea(PlacementBounds(oldPos.Value));
                        InvalidateDocumentArea(PlacementBounds(position));
                    }
                    return;
                }
                mouse = DocumentPoint(e.Location);
                var previousPart = hoverPart;
                var previousPin = hoverPin;
                if (routeHandle >= 0 && routePreview != null)
                {
                    var nx = Snap(mouse.X);
                    var ny = Snap(mouse.Y);
                    if (routePreview[routeHandle].X != nx || routePreview[routeHandle].Y != ny)
                    {
                        routePreview[routeHandle].X = nx;
                        routePreview[routeHandle].Y = ny;
                        routeCacheDirty = true;
                        Invalidate();
                    }
                    return;
                }
                if (boxStart.HasValue)
                {
                    var first = boxStart.Value;
                    var prevBox = selectionBox;
                    selectionBox = Rectangle.FromLTRB(Math.Min(first.X, (int)mouse.X), Math.Min(first.Y, (int)mouse.Y),
                        Math.Max(first.X, (int)mouse.X), Math.Max(first.Y, (int)mouse.Y));
                    if (selectionBox != prevBox)
                    {
                        if (!prevBox.IsEmpty) InvalidateDocumentArea(RectangleF.Inflate(prevBox, 6, 6));
                        if (!selectionBox.IsEmpty) InvalidateDocumentArea(RectangleF.Inflate(selectionBox, 6, 6));
                    }
                    return;
                }
                hoverPin = moving == null ? HitPin(Point.Round(mouse)) : null;
                hoverPart = hoverPin == null ? parts.LastOrDefault(item => item.Body.Contains(mouse)) : null;
                Cursor = spacePan ? Cursors.SizeAll : moving == null && hoverPin != null ? Cursors.Cross : Cursors.Default;
                if (moving != null && dragGroup != null)
                {
                    var dx = Snap(mouse.X + delta.X - moveStart.X);
                    var dy = Snap(mouse.Y + delta.Y - moveStart.Y);
                    if (dx != lastDragDx || dy != lastDragDy)
                    {
                        lastDragDx = dx;
                        lastDragDy = dy;
                        var bounds = dragSceneBounds;
                        foreach (var item in dragGroup)
                        {
                            item.Key.Center = new PointF(item.Value.X + dx, item.Value.Y + dy);
                            bounds = RectangleF.Union(bounds, item.Key.Body);
                        }
                        routeCacheDirty = true;
                        // Moving an obstacle can reroute unrelated wires and shift their labels.
                        // Allow for ground clearance, the outer 60-unit lane and label gaps.
                        var area = RectangleF.Union(previousDragBounds, bounds);
                        previousDragBounds = bounds;
                        area.Inflate(128f + labelExtent.Width, 128f + labelExtent.Height);
                        InvalidateDocumentArea(area);
                    }
                    return;
                }
                if (pin != null)
                {
                    var origin = pin.Item1.Pin(pin.Item2);
                    var minX = Math.Min(origin.X, Math.Min(lastWireMouse.X, mouse.X)) - 22f;
                    var minY = Math.Min(origin.Y, Math.Min(lastWireMouse.Y, mouse.Y)) - 22f;
                    var maxX = Math.Max(origin.X, Math.Max(lastWireMouse.X, mouse.X)) + 22f;
                    var maxY = Math.Max(origin.Y, Math.Max(lastWireMouse.Y, mouse.Y)) + 22f;
                    lastWireMouse = mouse;
                    InvalidateDocumentArea(RectangleF.FromLTRB(minX, minY, maxX, maxY));
                    if (!Equals(previousPin, hoverPin))
                    {
                        InvalidateHover(null, previousPin);
                        InvalidateHover(null, hoverPin);
                    }
                    return;
                }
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
                if (placementPointer.HasValue)
                {
                    placementPointer = null;
                    Invalidate();
                }
                InvalidateHover(hoverPart, hoverPin);
                hoverPart = null;
                hoverPin = null;
            }

            private RectangleF PlacementBounds(PointF position)
            {
                var halfWidth = placement == null ? 60f : Math.Max(60f, placement.HalfWidth + 20f);
                var halfHeight = placement == null ? 36f : Math.Max(36f, placement.Height / 2f + 20f);
                return new RectangleF(position.X - halfWidth, position.Y - halfHeight, halfWidth * 2f, halfHeight * 2f);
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
                if (ShowLiveReadouts && liveNodeVoltages != null)
                {
                    Invalidate();
                    return;
                }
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
                base.OnMouseUp(e);
                if (panStart.HasValue && e.Button == panButton)
                {
                    var wasRightClick = panButton == MouseButtons.Right && !panMoved;
                    panStart = null;
                    panMoved = false;
                    Capture = false;
                    Cursor = placement != null ? Cursors.Cross : spacePan ? Cursors.SizeAll : Cursors.Default;
                    if (wasRightClick) ShowContextMenu(e.Location);
                    return;
                }
                if (e.Button != MouseButtons.Left) return;
                Capture = false;
                if (routeHandle >= 0 && routePreview != null)
                {
                    var points = routePreview;
                    routePreview = null;
                    routeHandle = -1;
                    routeCacheDirty = true;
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
                return RouteConnection(start, end, lane);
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
                EnsureRouteCache();
                for (var index = cachedExplicitWires.Count - 1; index >= 0; index--)
                {
                    var entry = cachedExplicitWires[index];
                    var path = entry.Item2;
                    for (var i = 1; i < path.Length; i++)
                        if (location.X >= Math.Min(path[i - 1].X, path[i].X) - 5 &&
                            location.X <= Math.Max(path[i - 1].X, path[i].X) + 5 &&
                            location.Y >= Math.Min(path[i - 1].Y, path[i].Y) - 5 &&
                            location.Y <= Math.Max(path[i - 1].Y, path[i].Y) + 5)
                        {
                            tap = path[i - 1].X == path[i].X ?
                                new PointF(path[i].X, Math.Max(Math.Min(path[i - 1].Y, path[i].Y), Math.Min(location.Y, Math.Max(path[i - 1].Y, path[i].Y)))) :
                                new PointF(Math.Max(Math.Min(path[i - 1].X, path[i].X), Math.Min(location.X, Math.Max(path[i - 1].X, path[i].X))), path[i].Y);
                            return entry.Item1;
                        }
                }
                return null;
            }

            private void EnsureRouteCache()
            {
                if (!routeCacheDirty && cachedExplicitWires != null) return;
                routeCacheDirty = false;
                var terminals = parts.SelectMany(item => Enumerable.Range(0, item.Nets.Length)
                    .Select(index => Tuple.Create(item, index))).ToList();
                cachedNetGroups = terminals.GroupBy(terminal => terminal.Item1.Nets[terminal.Item2])
                    .ToDictionary(group => group.Key, group => group.ToArray());
                var drawnSegments = new List<Tuple<PointF, PointF, string>>();
                cachedNetPaths = new Dictionary<string, List<PointF[]>>(StringComparer.OrdinalIgnoreCase);
                cachedWiredTerminals = new HashSet<SchematicTerminal>();
                cachedExplicitWires = new List<Tuple<SchematicWire, PointF[], string>>(wires.Count);
                cachedMstWires = new List<Tuple<PointF[], string>>();
                var wireParent = new Dictionary<SchematicTerminal, SchematicTerminal>();
                Func<SchematicTerminal, SchematicTerminal> findWireRoot = null;
                findWireRoot = term =>
                {
                    SchematicTerminal parent;
                    if (!wireParent.TryGetValue(term, out parent) || parent.Equals(term)) return term;
                    return wireParent[term] = findWireRoot(parent);
                };
                for (var index = 0; index < wires.Count; index++)
                {
                    var wire = wires[index];
                    cachedWiredTerminals.Add(wire.From);
                    cachedWiredTerminals.Add(wire.To);
                    var ra = findWireRoot(wire.From);
                    var rb = findWireRoot(wire.To);
                    if (!ra.Equals(rb)) wireParent[ra] = rb;
                    var segPath = WirePath(wire, index);
                    var netKey = byId[wire.From.Id].Nets[wire.From.Pin];
                    cachedExplicitWires.Add(Tuple.Create(wire, segPath, netKey));
                    for (var k = 1; k < segPath.Length; k++)
                        drawnSegments.Add(Tuple.Create(segPath[k - 1], segPath[k], netKey));
                    if (!string.IsNullOrEmpty(netKey) && netKey != "0" && !IsAutomaticNet(netKey))
                    {
                        List<PointF[]> list;
                        if (!cachedNetPaths.TryGetValue(netKey, out list))
                        {
                            list = new List<PointF[]>();
                            cachedNetPaths[netKey] = list;
                        }
                        list.Add(segPath);
                    }
                }
                var lane = 0;
                foreach (var group in terminals.GroupBy(terminal => terminal.Item1.NamedNets[terminal.Item2])
                    .Where(group => group.Key != null && group.Key != "0" && group.Count() > 1))
                {
                    var pins = group.ToArray();
                    var edges = BuildMinimumSpanningTree(pins, term => findWireRoot(new SchematicTerminal(term.Item1.Id, term.Item2)));
                    if (edges.Count == 0) continue;
                    List<PointF[]> pathsForNet;
                    if (!cachedNetPaths.TryGetValue(group.Key, out pathsForNet))
                    {
                        pathsForNet = new List<PointF[]>();
                        cachedNetPaths[group.Key] = pathsForNet;
                    }
                    foreach (var edge in edges)
                    {
                        var segPath = RouteConnection(edge.Item1, edge.Item2, lane);
                        var netKey = edge.Item1.Item1.Nets[edge.Item1.Item2];
                        cachedMstWires.Add(Tuple.Create(segPath, netKey));
                        pathsForNet.Add(segPath);
                        for (var k = 1; k < segPath.Length; k++)
                            drawnSegments.Add(Tuple.Create(segPath[k - 1], segPath[k], netKey));
                    }
                    lane++;
                }
                cachedJunctionDots = ComputeJunctionDots(parts, drawnSegments);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                dpiScale = g.DpiX / 96;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(Offset.X, Offset.Y);
                g.ScaleTransform(DocumentScale, DocumentScale);
                using (var canvasBg = new SolidBrush(Theme.Canvas))
                using (var surfaceBg = new SolidBrush(Theme.Surface))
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
                    var grid = Math.Max(16, 16 * (int)Math.Ceiling(0.5 / DocumentScale));
                    DrawGrid(g, e.ClipRectangle, grid);

                    if (parts.Count == 0 && placement == null)
                    {
                        var world = g.Save();
                        g.ResetTransform();
                        g.DrawString("拖拽或双击左侧元件开始搭建电路", font, muted, 16 * dpiScale, 14 * dpiScale);
                        g.Restore(world);
                    }
                    EnsureRouteCache();
                    var groups = cachedNetGroups;
                    var netPaths = cachedNetPaths;
                    var wiredTerminals = cachedWiredTerminals;
                    foreach (var entry in cachedExplicitWires)
                    {
                        var wire = entry.Item1;
                        var segPath = entry.Item2;
                        var netKey = entry.Item3;
                        g.DrawLines(wire.Id == routeSelection || netKey == highlightedNet
                            ? highlight : wire.Bus == null ? lead : busLine, segPath);
                    }
                    foreach (var entry in cachedMstWires)
                    {
                        var segPath = entry.Item1;
                        var netKey = entry.Item2;
                        var wirePen = netKey == highlightedNet ? highlight : lead;
                        if (!Theme.IsLight && segPath.Length >= 2)
                        {
                            using (var glow = new Pen(Color.FromArgb(netKey == highlightedNet ? 68 : 34, wirePen.Color), wirePen.Width + 3.4f)
                            {
                                StartCap = LineCap.Round,
                                EndCap = LineCap.Round,
                                LineJoin = LineJoin.Round
                            })
                                g.DrawLines(glow, segPath);
                        }
                        g.DrawLines(wirePen, segPath);
                    }
                    foreach (var dot in cachedJunctionDots)
                    {
                        var brush = string.Equals(dot.Item2, highlightedNet, StringComparison.OrdinalIgnoreCase) ? highlight.Brush : node;
                        g.FillEllipse(brush, dot.Item1.X - 3.2f, dot.Item1.Y - 3.2f, 6.4f, 6.4f);
                    }
                    var selected = wires.Find(wire => wire.Id == routeSelection);
                    if (selected != null && selected.Route != null)
                        foreach (var point in routePreview ?? selected.Route)
                            g.FillRectangle(highlight.Brush, (float)point.X - 4, (float)point.Y - 4, 8, 8);
                    var placedLabels = new List<RectangleF>();
                    labelExtent = SizeF.Empty;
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
                        g.FillRectangle(canvasBg, box);
                        if (item.Device)
                        {
                            if (IsMultiTerminalStandardSymbol(item.Kind))
                            {
                                DrawMultiTerminalSymbol(g, outline, font, ink, item);
                            }
                            else
                            {
                                var card = Rectangle.Round(box);
                                Theme.FillRounded(g, card, 6, Theme.SurfaceAlt);
                                if (item.IsInstrument)
                                {
                                    var header = new Rectangle(card.Left + 1, card.Top + 1, card.Width - 2, 20);
                                    using (var hdrBrush = new SolidBrush(Color.FromArgb(28, Theme.TraceB)))
                                        g.FillRectangle(hdrBrush, header);
                                    using (var sep = new Pen(Color.FromArgb(64, Theme.BorderStrong), 1f))
                                        g.DrawLine(sep, card.Left + 1, card.Top + 21, card.Right - 1, card.Top + 21);
                                    string[] readings;
                                    if (ShowLiveReadouts && InstrumentReadings != null &&
                                        InstrumentReadings.TryGetValue(item.Id, out readings) && readings.Any(v => v != "—"))
                                    {
                                        if (item.Kind == ScopeItem)
                                        {
                                            DrawDigits(g, new RectangleF(card.Left + 22, card.Top + 24, card.Width - 44, 19), "A " + readings[0], Theme.TraceA);
                                            DrawDigits(g, new RectangleF(card.Left + 22, card.Top + 44, card.Width - 44, 19), "B " + readings[2], Theme.TraceB);
                                            DrawInstrumentGlyph(g, highlight, Theme.SmallBold, item.Kind, new PointF(item.Center.X, card.Top + 11f));
                                        }
                                        else DrawDigits(g, header, readings[0], Theme.Teal);
                                    }
                                    else DrawInstrumentGlyph(g, highlight, Theme.SmallBold, item.Kind, new PointF(item.Center.X, card.Top + 11f));
                                }
                                Theme.StrokeRounded(g, card, 6, Theme.Symbol);
                                for (var i = 0; i < item.Nets.Length; i++)
                                {
                                    var terminal = item.Pin(i);
                                    var side = item.Side(i);
                                    var edge = item.Center.X + side * item.HalfWidth;
                                    g.DrawLine(outline, terminal, new PointF(edge, terminal.Y));
                                    var label = item.Ports[i];
                                    var size = g.MeasureString(label, font);
                                    g.DrawString(label, font, ink, side < 0 ? edge + 5 : edge - size.Width - 5, terminal.Y - size.Height * 0.5f);
                                }
                            }
                        }
                        else DrawPartSymbol(g, outline, item);
                        DrawItemLabels(g, item, box, nameFont, font, ink, muted, placedLabels);
                        for (var i = 0; i < item.Nets.Length; i++)
                        {
                            var terminal = item.Pin(i);
                            var net = Circuit.Net(item.Nets[i]);
                            if (net == highlightedNet) g.DrawEllipse(highlight, terminal.X - 7, terminal.Y - 7, 14, 14);
                            if (item.NamedNets[i] == "0" && !wiredTerminals.Contains(new SchematicTerminal(item.Id, i))) { DrawGround(g, net == highlightedNet ? highlight : outline, terminal); continue; }
                            var count = groups[net].Length;
                            if (count == 1)
                            {
                                g.FillEllipse(canvasBg, terminal.X - 3.5f, terminal.Y - 3.5f, 7, 7);
                                g.DrawEllipse(lead, terminal.X - 3.5f, terminal.Y - 3.5f, 7, 7);
                            }
                            else g.FillEllipse(node, terminal.X - 2.6f, terminal.Y - 2.6f, 5.2f, 5.2f);
                            // Never leak raw internal GUID nets (n_<hex> or n_<hex>_<pin>) or clutter floating pins with overlapping text;
                            // hollow terminal circles clearly indicate unconnected pins, while explicit user net names still display cleanly.
                            if (count == 1 && !item.Device && !string.IsNullOrEmpty(net) && !IsAutomaticNet(net))
                            {
                                var netSize = g.MeasureString(net, font);
                                IncludeLabelSize(netSize);
                                if (item.Vertical)
                                    g.DrawString(net, font, muted, terminal.X + 7, terminal.Y - 8);
                                else g.DrawString(net, font, muted, terminal.X - netSize.Width / 2, terminal.Y + 7);
                            }
                        }
                    }
                    // Draw each named net label once cleanly on its primary wire span (with live solved voltage pill when available)
                    var componentBodies = parts.Where(p => !p.Junction && !p.Ground)
                        .Select(p => RectangleF.Inflate(p.Body, 3f, 3f)).ToArray();
                    foreach (var entry in netPaths)
                    {
                        var netName = entry.Key;
                        string liveVolt = null;
                        var hasVolt = ShowLiveReadouts && liveNodeVoltages != null && liveNodeVoltages.TryGetValue(netName, out liveVolt);
                        var displayLabel = hasVolt ? (netName + " · " + liveVolt) : netName;
                        var netFont = hasVolt ? Theme.MonoSmall : font;
                        var sz = g.MeasureString(displayLabel, netFont);
                        var bestSeg = entry.Value
                            .SelectMany(p => Enumerable.Range(1, p.Length - 1).Select(k => Tuple.Create(p[k - 1], p[k])))
                            .OrderByDescending(s =>
                            {
                                var horiz = Math.Abs(s.Item1.Y - s.Item2.Y) < 1f;
                                var len = Math.Abs(s.Item1.X - s.Item2.X) + Math.Abs(s.Item1.Y - s.Item2.Y);
                                var fitsBonus = (horiz && len >= sz.Width + 10f) ? 200f : 0f;
                                return fitsBonus + (horiz ? 1.4f : 1.0f) * len;
                            })
                            .FirstOrDefault();
                        if (bestSeg == null) continue;
                        var mx = (bestSeg.Item1.X + bestSeg.Item2.X) * 0.5f;
                        var my = (bestSeg.Item1.Y + bestSeg.Item2.Y) * 0.5f;
                        var isHoriz = Math.Abs(bestSeg.Item1.Y - bestSeg.Item2.Y) < 1f;
                        var padX = hasVolt ? 4f : 2f;
                        var padY = hasVolt ? 2f : 1f;
                        var vGap = hasVolt ? 7f : 4f;
                        var candidates = isHoriz
                            ? new[]
                            {
                                new PointF(mx - sz.Width * 0.5f, my - sz.Height - vGap),
                                new PointF(mx - sz.Width * 0.5f, my + vGap),
                                new PointF(mx - sz.Width * 0.5f, my - sz.Height - vGap - 14f)
                            }
                            : new[]
                            {
                                new PointF(mx + 7f, my - sz.Height * 0.5f),
                                new PointF(mx - sz.Width - 7f, my - sz.Height * 0.5f)
                            };
                        var chosen = candidates[0];
                        var bestScore = float.MaxValue;
                        foreach (var cand in candidates)
                        {
                            var rect = new RectangleF(cand.X - padX, cand.Y - padY, sz.Width + padX * 2f, sz.Height + padY * 2f);
                            var score = OverlapArea(rect, componentBodies) * 2f + OverlapArea(rect, placedLabels);
                            if (score < bestScore)
                            {
                                bestScore = score;
                                chosen = cand;
                                if (score <= 0.01f) break;
                            }
                        }
                        var lx = chosen.X;
                        var ly = chosen.Y;
                        var finalRect = new RectangleF(lx - padX, ly - padY, sz.Width + padX * 2f, sz.Height + padY * 2f);
                        placedLabels.Add(finalRect);
                        if (hasVolt)
                        {
                            var pill = Rectangle.Round(new RectangleF(lx - 4f, ly - 2f, sz.Width + 8f, sz.Height + 3f));
                            Theme.FillRounded(g, pill, 5, Theme.AccentSoft);
                            Theme.StrokeRounded(g, pill, 5, netName == highlightedNet ? Theme.TraceB : Theme.AccentBorder);
                            using (var accentBrush = new SolidBrush(Theme.Accent))
                                g.DrawString(displayLabel, netFont, accentBrush, lx, ly);
                        }
                        else
                        {
                            var badge = new RectangleF(lx - 2f, ly - 1f, sz.Width + 4f, sz.Height + 1f);
                            g.FillRectangle(canvasBg, badge);
                            g.DrawString(netName, font, netName == highlightedNet ? highlight.Brush : muted, lx, ly);
                        }
                    }
                    foreach (var label in placedLabels) IncludeLabelSize(label.Size);
                    if (hoverPin != null && pin == null)
                    {
                        var target = hoverPin.Item1.Pin(hoverPin.Item2);
                        using (var ring = new Pen(Theme.Accent, 1.4f)) g.DrawEllipse(ring, target.X - 7, target.Y - 7, 14, 14);
                        string pinVolt;
                        var pinNet = hoverPin.Item1.Nets[hoverPin.Item2];
                        if (ShowLiveReadouts && liveNodeVoltages != null && liveNodeVoltages.TryGetValue(pinNet, out pinVolt))
                        {
                            var tipState = g.Save();
                            g.ResetTransform();
                            var screenPt = new PointF(Offset.X + target.X * DocumentScale, Offset.Y + target.Y * DocumentScale);
                            var tipLabel = (IsAutomaticNet(pinNet) ? "节点" : pinNet) + " = " + pinVolt;
                            var tipSz = g.MeasureString(tipLabel, Theme.MonoSmall);
                            var tipBox = Rectangle.Round(new RectangleF(
                                Math.Max(4, Math.Min(Width - tipSz.Width - 16, screenPt.X - tipSz.Width * 0.5f - 5)),
                                Math.Max(4, screenPt.Y - tipSz.Height - 16),
                                tipSz.Width + 10, tipSz.Height + 5));
                            Theme.FillRounded(g, tipBox, 5, Theme.Surface);
                            Theme.StrokeRounded(g, tipBox, 5, Theme.Accent);
                            using (var tipInk = new SolidBrush(Theme.Accent))
                                g.DrawString(tipLabel, Theme.MonoSmall, tipInk, tipBox.Left + 5, tipBox.Top + 2);
                            g.Restore(tipState);
                        }
                    }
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
                                else if (placement.Device)
                                {
                                    g.DrawRectangle(preview, Rectangle.Round(placement.Body));
                                    if (IsInstrumentItem(placement.Kind))
                                        DrawInstrumentGlyph(g, preview, nameFont, placement.Kind, placement.Center);
                                    for (var i = 0; i < placement.Nets.Length; i++)
                                    {
                                        var terminal = placement.Pin(i);
                                        var edge = placement.Center.X + placement.Side(i) * placement.HalfWidth;
                                        g.DrawLine(preview, terminal, new PointF(edge, terminal.Y));
                                    }
                                }
                                else DrawPartSymbol(g, preview, placement);
                                for (var i = 0; i < placement.Nets.Length; i++)
                                {
                                    var terminal = placement.Pin(i);
                                    g.DrawEllipse(preview, terminal.X - 3, terminal.Y - 3, 6, 6);
                                }
                            }
                        }
                        g.ResetTransform();
                        g.FillRectangle(surfaceBg, 0, 0, ClientSize.Width, 34 * dpiScale);
                        using (var rule = new Pen(Theme.Border)) g.DrawLine(rule, 0, 34 * dpiScale - 1, ClientSize.Width, 34 * dpiScale - 1);
                        g.DrawString(placement.Name + " · 点击放置 · Esc 或右键取消", font, ink, 16 * dpiScale, 9 * dpiScale);
                    }
                    else
                    {
                        DrawCanvasHud(g);
                    }
                }
            }

            private void IncludeLabelSize(SizeF size)
            {
                labelExtent.Width = Math.Max(labelExtent.Width, size.Width);
                labelExtent.Height = Math.Max(labelExtent.Height, size.Height);
            }

            private void DrawCanvasHud(Graphics g)
            {
                if (ClientSize.Width < 340 || ClientSize.Height < 180) return;
                var saved = g.Save();
                g.ResetTransform();
                var zoomPct = (int)Math.Round(DocumentScale * 100.0);
                var partCount = parts.Count(p => !p.Ground && !p.Junction);
                var hudText = zoomPct.ToString(CultureInfo.InvariantCulture) + "% · " + partCount.ToString(CultureInfo.InvariantCulture) + " 元件 · 网格 16px";
                var textSize = Theme.Measure(hudText, Theme.MonoSmall);
                var pillW = textSize.Width + 24;
                var pillH = 24;
                var pill = new Rectangle(ClientSize.Width - pillW - 14, ClientSize.Height - pillH - 12, pillW, pillH);
                Theme.FillRounded(g, pill, 12, Color.FromArgb(Theme.IsLight ? 220 : 205, Theme.SurfaceAlt));
                Theme.StrokeRounded(g, pill, 12, Theme.Border);
                using (var dot = new SolidBrush(Theme.Accent))
                    g.FillEllipse(dot, pill.X + 9, pill.Y + 9, 6, 6);
                Theme.Label(g, hudText, Theme.MonoSmall, new Rectangle(pill.X + 18, pill.Y, pill.Width - 22, pill.Height),
                    Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                g.Restore(saved);
            }

            private void DrawGrid(Graphics g, Rectangle clip, int grid)
            {
                var step = Math.Max(8, (int)Math.Round(grid * DocumentScale));
                var major = step * 5;
                if (gridBrush == null || gridTileStep != step || gridTileCanvas != Theme.Canvas || gridTileDot != Theme.CanvasDot)
                {
                    if (gridBrush != null) gridBrush.Dispose();
                    if (gridTile != null) gridTile.Dispose();
                    gridTile = new Bitmap(major, major, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var tile = Graphics.FromImage(gridTile))
                    using (var minorBrush = new SolidBrush(Color.FromArgb(Theme.IsLight ? 140 : 155, Theme.CanvasDot)))
                    using (var majorPen = new Pen(Theme.Blend(Theme.CanvasDot, Theme.Ink, Theme.IsLight ? 0.16f : 0.22f), 1f))
                    {
                        tile.Clear(Theme.Canvas);
                        var dotSize = Math.Max(1.3f, Math.Min(2.4f, 1.6f * DocumentScale));
                        for (var gx = 0; gx < 5; gx++)
                            for (var gy = 0; gy < 5; gy++)
                            {
                                if (gx == 0 && gy == 0) continue;
                                tile.FillRectangle(minorBrush, gx * step, gy * step, dotSize, dotSize);
                            }
                        var arm = Math.Max(2, (int)Math.Round(3 * DocumentScale));
                        tile.DrawLine(majorPen, 0, 0, arm, 0);
                        tile.DrawLine(majorPen, 0, 0, 0, arm);
                        tile.DrawLine(majorPen, major - arm, 0, major - 1, 0);
                        tile.DrawLine(majorPen, 0, major - arm, 0, major - 1);
                    }
                    gridBrush = new TextureBrush(gridTile);
                    gridTileStep = step;
                    gridTileCanvas = Theme.Canvas;
                    gridTileDot = Theme.CanvasDot;
                }
                var saved = g.Save();
                g.ResetTransform();
                var ox = Offset.X % major;
                if (ox < 0) ox += major;
                var oy = Offset.Y % major;
                if (oy < 0) oy += major;
                gridBrush.ResetTransform();
                // A fractional TextureBrush translation makes GDI+ resample every canvas pixel.
                // Snap only the background tile; keep the document transform subpixel-accurate.
                gridBrush.TranslateTransform((float)Math.Round(ox), (float)Math.Round(oy));
                g.FillRectangle(gridBrush, clip);
                if (!Theme.IsLight && ClientSize.Width > 80 && ClientSize.Height > 80)
                {
                    if (ambientOverlay == null || ambientOverlaySize != ClientSize ||
                        ambientOverlayCanvas != Theme.Canvas || ambientOverlayTeal != Theme.Teal)
                    {
                        if (ambientOverlay != null) ambientOverlay.Dispose();
                        ambientOverlay = new Bitmap(ClientSize.Width, 24, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                        using (var ag = Graphics.FromImage(ambientOverlay))
                        {
                            ag.Clear(Color.Transparent);
                            var topFade = new Rectangle(0, 0, ClientSize.Width, 24);
                            using (var fade = new LinearGradientBrush(topFade, Color.FromArgb(64, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), LinearGradientMode.Vertical))
                                ag.FillRectangle(fade, topFade);
                        }
                        ambientOverlaySize = ClientSize;
                        ambientOverlayCanvas = Theme.Canvas;
                        ambientOverlayTeal = Theme.Teal;
                    }
                    var fadeClip = Rectangle.Intersect(clip, new Rectangle(0, 0, ClientSize.Width, 24));
                    if (!fadeClip.IsEmpty)
                        g.DrawImage(ambientOverlay, fadeClip, fadeClip, GraphicsUnit.Pixel);
                }
                g.Restore(saved);
            }

            private static void DrawDigits(Graphics g, RectangleF area, string value, Color color)
            {
                var state = g.Save();
                var size = g.MeasureString(value, Theme.MonoBold);
                var scale = Math.Min(1f, Math.Min(area.Width / size.Width, area.Height / size.Height));
                g.TranslateTransform(area.Left + (area.Width - size.Width * scale) / 2,
                    area.Top + (area.Height - size.Height * scale) / 2);
                g.ScaleTransform(scale, scale);
                using (var brush = new SolidBrush(color))
                    g.DrawString(value, Theme.MonoBold, brush, 0, 0);
                g.Restore(state);
            }

            private static void DrawInstrumentGlyph(Graphics g, Pen pen, Font labelFont, string kind, PointF center)
            {
                var x = center.X;
                var y = center.Y;
                using (var glyphPen = new Pen(pen.Color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (kind == ScopeItem)
                    {
                        g.DrawLines(glyphPen, new[] { new PointF(x - 10, y), new PointF(x - 5, y - 4.5f),
                            new PointF(x, y), new PointF(x + 5, y + 4.5f), new PointF(x + 10, y) });
                    }
                    else if (kind == LogicAnalyzerItem)
                    {
                        g.DrawLines(glyphPen, new[] { new PointF(x - 11, y + 4), new PointF(x - 6, y + 4), new PointF(x - 6, y - 4),
                            new PointF(x, y - 4), new PointF(x, y + 4), new PointF(x + 6, y + 4), new PointF(x + 6, y - 4), new PointF(x + 11, y - 4) });
                    }
                    else
                    {
                        var text = kind == VoltmeterItem ? "V" : kind == AmmeterItem ? "A" :
                            kind == FunctionGeneratorItem ? "FG" : kind == MultimeterItem ? "DMM" :
                            kind == BodePlotterItem ? "BODE" : "W";
                        if (text.Length == 1) g.DrawEllipse(glyphPen, x - 7.5f, y - 7.5f, 15, 15);
                        var size = g.MeasureString(text, labelFont);
                        g.DrawString(text, labelFont, pen.Brush, x - size.Width / 2, y - size.Height / 2);
                    }
                }
            }

            private static bool IsAutomaticNet(string net)
            {
                if (string.IsNullOrEmpty(net) || !net.StartsWith("n_", StringComparison.Ordinal)) return false;
                var rest = net.Substring(2);
                var suffix = rest.IndexOf('_');
                var hex = suffix >= 0 ? rest.Substring(0, suffix) : rest;
                if (hex.Length < 16 || !hex.All(Uri.IsHexDigit)) return false;
                if (suffix >= 0)
                {
                    var tail = rest.Substring(suffix + 1);
                    if (tail.Length == 0 || !tail.All(char.IsDigit)) return false;
                }
                return true;
            }

            private static bool IsMultiTerminalStandardSymbol(string kind)
            {
                return kind == Circuit.OpAmp || kind == Circuit.BjtNpn ||
                    kind == Circuit.Vcvs || kind == Circuit.Vccs || kind == Circuit.Transformer;
            }

            private static void DrawMultiTerminalSymbol(Graphics g, Pen outline, Font portFont, Brush ink, LayoutItem item)
            {
                var cx = item.Center.X;
                var cy = item.Center.Y;
                if (item.Kind == Circuit.OpAmp)
                {
                    var p0 = item.Pin(0); var p1 = item.Pin(1); var p2 = item.Pin(2);
                    g.DrawLine(outline, p0, new PointF(cx - 22f, p0.Y));
                    g.DrawLine(outline, p1, new PointF(cx - 22f, p1.Y));
                    g.DrawLine(outline, new PointF(cx + 24f, cy), new PointF(cx + 24f, p2.Y));
                    g.DrawLine(outline, new PointF(cx + 24f, p2.Y), p2);
                    var tri = new[] { new PointF(cx - 22f, cy - 22f), new PointF(cx - 22f, cy + 22f), new PointF(cx + 24f, cy) };
                    g.DrawPolygon(outline, tri);
                    g.DrawLine(outline, cx - 17f, p0.Y, cx - 11f, p0.Y);
                    g.DrawLine(outline, cx - 14f, p0.Y - 3f, cx - 14f, p0.Y + 3f);
                    g.DrawLine(outline, cx - 17f, p1.Y, cx - 11f, p1.Y);
                }
                else if (item.Kind == Circuit.Vcvs || item.Kind == Circuit.Vccs)
                {
                    var p0 = item.Pin(0); var p1 = item.Pin(1); var p2 = item.Pin(2); var p3 = item.Pin(3);
                    g.DrawLine(outline, p0, new PointF(cx - 20f, p0.Y)); g.DrawLine(outline, new PointF(cx - 20f, p0.Y), new PointF(cx - 20f, cy));
                    g.DrawLine(outline, p1, new PointF(cx - 20f, p1.Y)); g.DrawLine(outline, new PointF(cx - 20f, p1.Y), new PointF(cx - 20f, cy));
                    g.DrawLine(outline, p2, new PointF(cx + 20f, p2.Y)); g.DrawLine(outline, p3, new PointF(cx + 20f, p3.Y));
                    var diamond = new[] { new PointF(cx, cy - 18f), new PointF(cx + 20f, cy), new PointF(cx, cy + 18f), new PointF(cx - 20f, cy) };
                    g.DrawPolygon(outline, diamond);
                    if (item.Kind == Circuit.Vcvs)
                    {
                        g.DrawLine(outline, cx - 3f, cy - 7f, cx + 3f, cy - 7f);
                        g.DrawLine(outline, cx, cy - 10f, cx, cy - 4f);
                        g.DrawLine(outline, cx - 3f, cy + 7f, cx + 3f, cy + 7f);
                    }
                    else
                    {
                        g.DrawLine(outline, cx, cy + 8f, cx, cy - 8f);
                        g.DrawLines(outline, new[] { new PointF(cx - 4f, cy - 3f), new PointF(cx, cy - 8f), new PointF(cx + 4f, cy - 3f) });
                    }
                    g.DrawString("ctrl", portFont, ink, cx + 22f, cy - 7f);
                }
                else if (item.Kind == Circuit.Transformer)
                {
                    var p0 = item.Pin(0); var p1 = item.Pin(1); var p2 = item.Pin(2); var p3 = item.Pin(3);
                    g.DrawLine(outline, p0, new PointF(cx - 14f, p0.Y)); g.DrawLine(outline, p1, new PointF(cx - 14f, p1.Y));
                    g.DrawLine(outline, p2, new PointF(cx + 14f, p2.Y)); g.DrawLine(outline, p3, new PointF(cx + 14f, p3.Y));
                    var h = Math.Max(18f, p1.Y - p0.Y);
                    var coilH = h / 3f;
                    for (var i = 0; i < 3; i++)
                    {
                        g.DrawArc(outline, cx - 19f, p0.Y + i * coilH, 10f, coilH, -90, 180);
                        g.DrawArc(outline, cx + 9f, p0.Y + i * coilH, 10f, coilH, 90, 180);
                    }
                    g.DrawLine(outline, cx - 3f, p0.Y - 2f, cx - 3f, p1.Y + 2f);
                    g.DrawLine(outline, cx + 3f, p0.Y - 2f, cx + 3f, p1.Y + 2f);
                    g.FillEllipse(ink, cx - 22f, p0.Y - 5f, 4f, 4f);
                    g.FillEllipse(ink, cx + 18f, p2.Y - 5f, 4f, 4f);
                }
                else if (item.Kind == Circuit.BjtNpn)
                {
                    var pC = item.Pin(0); var pB = item.Pin(1); var pE = item.Pin(2);
                    g.DrawEllipse(outline, cx - 18f, cy - 18f, 36f, 36f);
                    g.DrawLine(outline, pB, new PointF(cx - 6f, cy));
                    g.DrawLine(outline, cx - 6f, cy - 11f, cx - 6f, cy + 11f);
                    g.DrawLine(outline, cx - 6f, cy - 5f, cx + 10f, pC.Y); g.DrawLine(outline, cx + 10f, pC.Y, pC.X, pC.Y);
                    g.DrawLine(outline, cx - 6f, cy + 5f, cx + 10f, pE.Y); g.DrawLine(outline, cx + 10f, pE.Y, pE.X, pE.Y);
                    g.FillPolygon(ink, new[] { new PointF(cx + 8f, cy + 12f), new PointF(cx + 1f, cy + 12f), new PointF(cx + 4.5f, cy + 6f) });
                    g.DrawString("B", portFont, ink, pB.X + 6f, pB.Y - 14f);
                    g.DrawString("C", portFont, ink, pC.X - 16f, pC.Y - 14f);
                    g.DrawString("E", portFont, ink, pE.X - 16f, pE.Y + 2f);
                }
            }

            private static void DrawPartSymbol(Graphics g, Pen outline, LayoutItem item)
            {
                var useBuiltIn = item.ImportedSymbol == null ||
                    (item.Kind == Circuit.ManualSwitch && item.Closed) ||
                    LayoutItem.IsGenericStandardSymbol(item.LibrarySymbol);
                var drawing = useBuiltIn ? null : item.ImportedSymbol;
                var isCircledSource = drawing == null && (item.Kind == Circuit.Voltage || item.Kind == Circuit.Sine || item.Kind == Circuit.Pulse);
                if (isCircledSource)
                {
                    var cx = item.Center.X;
                    var cy = item.Center.Y;
                    const float r = 14f;
                    for (var i = 0; i < 2; i++)
                    {
                        var dir = item.Direction(i);
                        g.DrawLine(outline, item.Pin(i), new PointF(cx + dir.X * r, cy + dir.Y * r));
                    }
                    g.DrawEllipse(outline, cx - r, cy - r, r * 2, r * 2);
                    if (item.Kind == Circuit.Voltage)
                    {
                        // Upright + and - inside the circle along pin 0 (+) and pin 1 (-) directions
                        var dPos = item.Direction(0);
                        var dNeg = item.Direction(1);
                        var px = cx + dPos.X * 6.5f;
                        var py = cy + dPos.Y * 6.5f;
                        var nx = cx + dNeg.X * 6.5f;
                        var ny = cy + dNeg.Y * 6.5f;
                        g.DrawLine(outline, px - 3.2f, py, px + 3.2f, py);
                        g.DrawLine(outline, px, py - 3.2f, px, py + 3.2f);
                        g.DrawLine(outline, nx - 3.2f, ny, nx + 3.2f, ny);
                    }
                    else
                    {
                        if (item.Kind == Circuit.Sine)
                            g.DrawBezier(outline, cx - 8f, cy, cx - 3.5f, cy - 10f, cx + 3.5f, cy + 10f, cx + 8f, cy);
                        else
                            g.DrawLines(outline, new[] { new PointF(cx - 8f, cy + 4f), new PointF(cx - 4f, cy + 4f),
                                new PointF(cx - 4f, cy - 4f), new PointF(cx + 4f, cy - 4f),
                                new PointF(cx + 4f, cy + 4f), new PointF(cx + 8f, cy + 4f) });
                        // Upright + and - outside the circle near positive and negative terminals
                        for (var index = 0; index < 2; index++)
                        {
                            var dir = item.Direction(index);
                            var mx = cx + 21f * dir.X + (item.Vertical ? -11f : 0f);
                            var my = cy + 21f * dir.Y + (item.Vertical ? 0f : -11f);
                            g.DrawLine(outline, mx - 3f, my, mx + 3f, my);
                            if (index == 0) g.DrawLine(outline, mx, my - 3f, mx, my + 3f);
                        }
                    }
                    return;
                }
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
            }

            private void DrawItemLabels(Graphics g, LayoutItem item, RectangleF box, Font nameFont, Font valFont, Brush ink, Brush muted, List<RectangleF> placedLabels)
            {
                var valueLines = (item.Value ?? "").Split('\n');
                var nameSize = g.MeasureString(item.Name, nameFont);
                var valWidths = valueLines.Select(line => g.MeasureString(line, valFont).Width).ToArray();
                var maxValWidth = valWidths.Length > 0 ? valWidths.Max() : 0f;
                var lineH = g.MeasureString("Ag", valFont).Height;
                string currentText = null;
                var hasCurrent = ShowLiveReadouts && DocumentScale >= 0.65f && !item.Device &&
                    livePartCurrents != null && livePartCurrents.TryGetValue(item.Id, out currentText);
                var currentWidth = hasCurrent ? g.MeasureString(currentText, Theme.MonoSmall).Width : 0f;
                if (item.Vertical)
                {
                    var totalH = nameSize.Height + valueLines.Length * lineH + (hasCurrent ? lineH : 0f);
                    var blockW = Math.Max(Math.Max(nameSize.Width, maxValWidth), currentWidth);
                    var otherBodies = parts.Where(other => other != item && !other.Junction && !other.Ground)
                        .Select(other => RectangleF.Inflate(other.Body, 4f, 4f)).ToArray();
                    var candidates = new[]
                    {
                        new PointF(box.Right + 6f, item.Center.Y - totalH * 0.5f),
                        new PointF(box.Left - blockW - 6f, item.Center.Y - totalH * 0.5f),
                        new PointF(box.Right + 6f, box.Bottom + 4f),
                        new PointF(box.Right + 6f, box.Top - totalH - 4f)
                    };
                    var chosen = candidates[0];
                    var bestScore = float.MaxValue;
                    foreach (var cand in candidates)
                    {
                        var rect = new RectangleF(cand.X - 2f, cand.Y - 1f, blockW + 4f, totalH + 2f);
                        var score = OverlapArea(rect, otherBodies) * 2f + OverlapArea(rect, placedLabels);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            chosen = cand;
                            if (score <= 0.01f) break;
                        }
                    }
                    var lx = chosen.X;
                    var y = chosen.Y;
                    placedLabels.Add(new RectangleF(lx - 2f, y - 1f, blockW + 4f, totalH + 2f));
                    g.DrawString(item.Name, nameFont, ink, lx, y);
                    y += nameSize.Height;
                    for (var i = 0; i < valueLines.Length; i++)
                    {
                        g.DrawString(valueLines[i], valFont, muted, lx, y);
                        y += lineH;
                    }
                    if (hasCurrent)
                    {
                        using (var tealBrush = new SolidBrush(Theme.Teal))
                            g.DrawString(currentText, Theme.MonoSmall, tealBrush, lx, y);
                    }
                }
                else
                {
                    var nameX = item.Center.X - nameSize.Width * 0.5f;
                    var nameY = box.Top - nameSize.Height - 2f;
                    g.DrawString(item.Name, nameFont, ink, nameX, nameY);
                    placedLabels.Add(new RectangleF(nameX - 2f, nameY - 1f, nameSize.Width + 4f, nameSize.Height + 2f));
                    var y = box.Bottom + 2f;
                    var valStartY = y;
                    for (var i = 0; i < valueLines.Length; i++)
                    {
                        g.DrawString(valueLines[i], valFont, muted, item.Center.X - valWidths[i] * 0.5f, y);
                        y += lineH;
                    }
                    if (hasCurrent)
                    {
                        using (var tealBrush = new SolidBrush(Theme.Teal))
                            g.DrawString(currentText, Theme.MonoSmall, tealBrush, item.Center.X - currentWidth * 0.5f, y);
                        y += lineH;
                    }
                    var bottomW = Math.Max(maxValWidth, currentWidth);
                    if (bottomW > 0f)
                        placedLabels.Add(new RectangleF(item.Center.X - bottomW * 0.5f - 2f, valStartY - 1f, bottomW + 4f, Math.Max(lineH, y - valStartY) + 2f));
                }
            }

            private static float OverlapArea(RectangleF target, IEnumerable<RectangleF> boxes)
            {
                var area = 0f;
                foreach (var b in boxes)
                {
                    var inter = RectangleF.Intersect(target, b);
                    if (!inter.IsEmpty && inter.Width > 0f && inter.Height > 0f)
                        area += inter.Width * inter.Height;
                }
                return area;
            }

            private static List<Tuple<Tuple<LayoutItem, int>, Tuple<LayoutItem, int>>> BuildMinimumSpanningTree(
                Tuple<LayoutItem, int>[] pins, Func<Tuple<LayoutItem, int>, SchematicTerminal> componentOf = null)
            {
                var result = new List<Tuple<Tuple<LayoutItem, int>, Tuple<LayoutItem, int>>>();
                if (pins.Length < 2) return result;
                var components = componentOf == null ? null : pins.Select(componentOf).ToArray();
                var used = new bool[pins.Length];
                Action<int> markComponent = idx =>
                {
                    if (components == null) { used[idx] = true; return; }
                    var root = components[idx];
                    for (var k = 0; k < pins.Length; k++)
                        if (components[k].Equals(root)) used[k] = true;
                };
                markComponent(0);
                for (var step = 1; step < pins.Length; step++)
                {
                    var bestFrom = -1;
                    var bestTo = -1;
                    var bestDist = float.MaxValue;
                    for (var i = 0; i < pins.Length; i++)
                    {
                        if (!used[i]) continue;
                        var pi = pins[i].Item1.Pin(pins[i].Item2);
                        for (var j = 0; j < pins.Length; j++)
                        {
                            if (used[j]) continue;
                            var pj = pins[j].Item1.Pin(pins[j].Item2);
                            var dist = Math.Abs(pi.X - pj.X) + Math.Abs(pi.Y - pj.Y);
                            if (dist < bestDist)
                            {
                                bestDist = dist;
                                bestFrom = i;
                                bestTo = j;
                            }
                        }
                    }
                    if (bestTo < 0) break;
                    markComponent(bestTo);
                    result.Add(Tuple.Create(pins[bestFrom], pins[bestTo]));
                }
                return result;
            }

            private PointF[] RouteConnection(Tuple<LayoutItem, int> start, Tuple<LayoutItem, int> end, int lane)
            {
                var first = start.Item1.Pin(start.Item2);
                var last = end.Item1.Pin(end.Item2);
                var wireNet = start.Item1.Nets[start.Item2];
                var bodyObstacles = new List<RectangleF>();
                foreach (var item in parts)
                {
                    if (item.Junction) continue;
                    if (item.Ground)
                    {
                        // Keep wires from cutting through the ground stem/bars or "GND" label
                        var isGndEnd = item == start.Item1 || item == end.Item1;
                        var leftPad = isGndEnd ? 10f : 12f;
                        var rightPad = isGndEnd ? 34f : 38f;
                        var topOffset = isGndEnd ? 3f : -4f;
                        bodyObstacles.Add(new RectangleF(item.Center.X - leftPad, item.Center.Y + topOffset, leftPad + rightPad, 23f - topOffset));
                        continue;
                    }
                    var isEndpoint = item == start.Item1 || item == end.Item1;
                    bodyObstacles.Add(RectangleF.Inflate(item.Body, isEndpoint ? 2f : 6f, isEndpoint ? 2f : 6f));
                }
                var allObstacles = new List<RectangleF>(bodyObstacles);
                foreach (var item in parts)
                {
                    for (var p = 0; p < item.Nets.Length; p++)
                    {
                        if ((item == start.Item1 && p == start.Item2) || (item == end.Item1 && p == end.Item2)) continue;
                        if (string.Equals(item.Nets[p], wireNet, StringComparison.OrdinalIgnoreCase)) continue;
                        var pt = item.Pin(p);
                        allObstacles.Add(new RectangleF(pt.X - 4f, pt.Y - 4f, 8f, 8f));
                    }
                }
                var strictObs = allObstacles.ToArray();
                var looseObs = bodyObstacles.ToArray();

                // 1. Direct collinear straight line if obstacle-free
                if (Math.Abs(first.X - last.X) < 1f || Math.Abs(first.Y - last.Y) < 1f)
                {
                    var straight = new[] { first, last };
                    if (!HitsBody(straight, strictObs)) return straight;
                }

                // 2. Clean 1-bend L-route if aligned with pin exit directions and obstacle-free
                var lCandidates = new List<PointF[]>();
                var d1 = (start.Item1.Ground || start.Item1.Junction) ? Point.Empty : start.Item1.Direction(start.Item2);
                var d2 = (end.Item1.Ground || end.Item1.Junction) ? Point.Empty : end.Item1.Direction(end.Item2);
                var cHv = new PointF(last.X, first.Y);
                if (d1.X * (cHv.X - first.X) >= 0 && d2.Y * (cHv.Y - last.Y) >= 0)
                    lCandidates.Add(new[] { first, cHv, last });
                var cVh = new PointF(first.X, last.Y);
                if (d1.Y * (cVh.Y - first.Y) >= 0 && d2.X * (cVh.X - last.X) >= 0)
                    lCandidates.Add(new[] { first, cVh, last });
                var bestL = lCandidates.FirstOrDefault(cand => !HitsBody(cand, strictObs));
                if (bestL != null) return SimplifyOrthogonal(bestL);

                // 3. Fallback to obstacle-aware corridor search with lane separation
                var basePath = ConnectionPath(start, end, lane % 4);
                if (!HitsBody(basePath, strictObs)) return SimplifyOrthogonal(basePath);
                var exit = TerminalExit(start);
                var entry = TerminalExit(end);
                var laneOffset = 12f + (lane % 5) * 12f;
                var nearby = looseObs.Where(body => body.Right >= Math.Min(exit.X, entry.X) - 16 &&
                    body.Left <= Math.Max(exit.X, entry.X) + 16).ToArray();
                var alongY = looseObs.Where(body => body.Bottom >= Math.Min(exit.Y, entry.Y) - 16 &&
                    body.Top <= Math.Max(exit.Y, entry.Y) + 16).ToArray();
                var extraRows = new List<float> { exit.Y, entry.Y, (exit.Y + entry.Y) * 0.5f };
                var extraCols = new List<float> { exit.X, entry.X, (exit.X + entry.X) * 0.5f };
                if (start.Item1.Ground) { extraRows.Add(first.Y - 14f); extraCols.Add(first.X - 20f); extraCols.Add(first.X + 42f); }
                if (end.Item1.Ground) { extraRows.Add(last.Y - 14f); extraCols.Add(last.X - 20f); extraCols.Add(last.X + 42f); }
                var rows = nearby.SelectMany(body => new[] { body.Top - laneOffset, body.Bottom + laneOffset })
                    .Concat(extraRows);
                var columns = alongY.SelectMany(body => new[] { body.Left - laneOffset, body.Right + laneOffset })
                    .Concat(extraCols);
                var candidates = rows.Select(y => new[] { first, exit, new PointF(exit.X, y), new PointF(entry.X, y), entry, last })
                    .Concat(columns.Select(x => new[] { first, exit, new PointF(x, exit.Y), new PointF(x, entry.Y), entry, last }))
                    .ToList();
                // Also allow clean 2-bend / 3-bend routes directly from ground pins (above or beside the ground bars)
                if (start.Item1.Ground || end.Item1.Ground)
                {
                    foreach (var x in columns)
                        candidates.Add(new[] { first, new PointF(x, first.Y), new PointF(x, last.Y), last });
                    foreach (var y in rows)
                        candidates.Add(new[] { first, new PointF(first.X, y), new PointF(last.X, y), last });
                }
                var bestStrict = candidates.Where(candidate => !HitsBody(candidate, strictObs))
                    .OrderBy(candidate => candidate.Zip(candidate.Skip(1),
                        (a, b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y)).Sum())
                    .FirstOrDefault();
                if (bestStrict != null) return SimplifyOrthogonal(bestStrict);
                var bestLoose = candidates.Where(candidate => !HitsBody(candidate, looseObs))
                    .OrderBy(candidate => candidate.Zip(candidate.Skip(1),
                        (a, b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y)).Sum())
                    .FirstOrDefault();
                return SimplifyOrthogonal(bestLoose ?? basePath);
            }

            private static PointF[] SimplifyOrthogonal(PointF[] points)
            {
                if (points == null || points.Length <= 2) return points;
                var clean = new List<PointF>(points.Length) { points[0] };
                for (var i = 1; i < points.Length; i++)
                {
                    var prev = clean[clean.Count - 1];
                    var curr = points[i];
                    if (Math.Abs(curr.X - prev.X) < 0.5f && Math.Abs(curr.Y - prev.Y) < 0.5f) continue;
                    if (clean.Count >= 2)
                    {
                        var pprev = clean[clean.Count - 2];
                        var sameX = Math.Abs(pprev.X - prev.X) < 0.5f && Math.Abs(prev.X - curr.X) < 0.5f;
                        var sameY = Math.Abs(pprev.Y - prev.Y) < 0.5f && Math.Abs(prev.Y - curr.Y) < 0.5f;
                        if (sameX || sameY)
                        {
                            clean[clean.Count - 1] = curr;
                            continue;
                        }
                    }
                    clean.Add(curr);
                }
                if (clean.Count < 2) clean.Add(points[points.Length - 1]);
                return clean.ToArray();
            }

            private static List<Tuple<PointF, string>> ComputeJunctionDots(
                List<LayoutItem> items, List<Tuple<PointF, PointF, string>> segments)
            {
                var degree = new Dictionary<Tuple<int, int, string>, int>();
                Action<PointF, string> addPt = (pt, net) =>
                {
                    var key = Tuple.Create((int)Math.Round(pt.X), (int)Math.Round(pt.Y), net ?? "");
                    degree[key] = (degree.ContainsKey(key) ? degree[key] : 0) + 1;
                };
                foreach (var item in items.Where(i => !i.Junction && !i.Ground))
                    for (var p = 0; p < item.Nets.Length; p++)
                        addPt(item.Pin(p), item.Nets[p]);
                foreach (var seg in segments)
                {
                    if (Math.Abs(seg.Item1.X - seg.Item2.X) < 0.5f && Math.Abs(seg.Item1.Y - seg.Item2.Y) < 0.5f) continue;
                    addPt(seg.Item1, seg.Item3);
                    addPt(seg.Item2, seg.Item3);
                }
                // Detect T-junctions where one segment's endpoint lands strictly inside another same-net segment
                foreach (var seg in segments)
                {
                    var a = seg.Item1;
                    var b = seg.Item2;
                    foreach (var other in segments)
                    {
                        if (!string.Equals(seg.Item3, other.Item3, StringComparison.OrdinalIgnoreCase)) continue;
                        if (PointStrictlyOnSegment(other.Item1, a, b))
                        {
                            var key = Tuple.Create((int)Math.Round(other.Item1.X), (int)Math.Round(other.Item1.Y), seg.Item3 ?? "");
                            degree[key] = Math.Max(degree.ContainsKey(key) ? degree[key] : 0, 3);
                        }
                        if (PointStrictlyOnSegment(other.Item2, a, b))
                        {
                            var key = Tuple.Create((int)Math.Round(other.Item2.X), (int)Math.Round(other.Item2.Y), seg.Item3 ?? "");
                            degree[key] = Math.Max(degree.ContainsKey(key) ? degree[key] : 0, 3);
                        }
                    }
                }
                var dots = new List<Tuple<PointF, string>>();
                foreach (var kv in degree)
                    if (kv.Value >= 3)
                        dots.Add(Tuple.Create(new PointF(kv.Key.Item1, kv.Key.Item2), kv.Key.Item3));
                return dots;
            }

            private static bool PointStrictlyOnSegment(PointF pt, PointF a, PointF b)
            {
                if (Math.Abs(a.X - b.X) < 1f && Math.Abs(pt.X - a.X) < 1f)
                    return pt.Y > Math.Min(a.Y, b.Y) + 1f && pt.Y < Math.Max(a.Y, b.Y) - 1f;
                if (Math.Abs(a.Y - b.Y) < 1f && Math.Abs(pt.Y - a.Y) < 1f)
                    return pt.X > Math.Min(a.X, b.X) + 1f && pt.X < Math.Max(a.X, b.X) - 1f;
                return false;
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
                if (start.Item1.Vertical && end.Item1.Ground)
                    return first.Y <= last.Y
                        ? new[] { first, new PointF(first.X, last.Y), last }
                        : new[] { first, new PointF(last.X + (first.X >= last.X ? 20f : -20f), first.Y), new PointF(last.X + (first.X >= last.X ? 20f : -20f), last.Y), last };
                if (end.Item1.Vertical && start.Item1.Ground)
                    return last.Y <= first.Y
                        ? new[] { first, new PointF(last.X, first.Y), last }
                        : new[] { first, new PointF(first.X + (last.X >= first.X ? 20f : -20f), first.Y), new PointF(first.X + (last.X >= first.X ? 20f : -20f), last.Y), last };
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
                    var d1 = start.Item1.Direction(start.Item2);
                    var d2 = end.Item1.Direction(end.Item2);
                    if (d1.Y * (last.Y - first.Y) >= 0 && d2.Y * (first.Y - last.Y) >= 0)
                    {
                        var y = (first.Y + last.Y) / 2;
                        return new[] { first, new PointF(first.X, y), new PointF(last.X, y), last };
                    }
                    var exit = TerminalExit(start);
                    var entry = TerminalExit(end);
                    var vertRouteY = d1.Y < 0 && d2.Y < 0
                        ? Math.Min(exit.Y, entry.Y) - lane * 8
                        : d1.Y > 0 && d2.Y > 0
                            ? Math.Max(exit.Y, entry.Y) + lane * 8
                            : (exit.Y + entry.Y) * 0.5f;
                    return new[] { first, exit, new PointF(exit.X, vertRouteY), new PointF(entry.X, vertRouteY), entry, last };
                }
                var firstSide = start.Item1.Side(start.Item2);
                var lastSide = end.Item1.Side(end.Item2);
                var firstExit = new PointF(first.X + firstSide * 13, first.Y);
                var lastExit = new PointF(last.X + lastSide * 13, last.Y);
                var left = Math.Min(first.X, last.X);
                var right = Math.Max(first.X, last.X);
                var nearby = parts.Where(item => item != start.Item1 && item != end.Item1 &&
                    item.Body.Right >= left && item.Body.Left <= right).ToArray();
                var top = Math.Min(first.Y, last.Y);
                var bottom = Math.Max(first.Y, last.Y);
                var blocked = nearby.Any(item => item.Body.Bottom >= top && item.Body.Top <= bottom);
                if (firstSide > 0 && lastSide < 0 && first.X <= last.X && !blocked)
                {
                    return OrthogonalPath(first, last);
                }
                if (firstSide == lastSide)
                {
                    var column = firstSide < 0 ? Math.Min(firstExit.X, lastExit.X) : Math.Max(firstExit.X, lastExit.X);
                    var candidate = new[] { first, new PointF(column, first.Y), new PointF(column, last.Y), last };
                    var obstacles = parts.Where(item => item != start.Item1 && item != end.Item1 && !item.Junction && !item.Ground)
                        .Select(item => RectangleF.Inflate(item.Body, 4, 4)).ToArray();
                    if (!HitsBody(candidate, obstacles)) return candidate;
                }
                var routeY = nearby.Select(item => item.Body.Bottom).Concat(new[] { start.Item1.Body.Bottom, end.Item1.Body.Bottom }).Max() + 30 + lane * 7;
                firstExit.X = BypassPins(start.Item1, firstSide, firstExit, routeY, lane);
                lastExit.X = BypassPins(end.Item1, lastSide, lastExit, routeY, lane);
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
                if (Math.Abs(first.X - second.X) < 1f || Math.Abs(first.Y - second.Y) < 1f)
                    return new[] { first, second };
                var mid = (first.X + second.X) / 2 + (Math.Abs(first.X - second.X) < 3 ? 12 : 0);
                return new[] { first, new PointF(mid, first.Y), new PointF(mid, second.Y), second };
            }
        }
    }
}
