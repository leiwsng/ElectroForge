using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class SchematicLayoutReport
    {
        [DataMember(Name = "score")] public int Score { get; set; }
        [DataMember(Name = "itemOverlaps")] public int ItemOverlaps { get; set; }
        [DataMember(Name = "wireBodyCollisions")] public int WireBodyCollisions { get; set; }
        [DataMember(Name = "wireCrossings")] public int WireCrossings { get; set; }
        [DataMember(Name = "instrumentDockingIssues")] public int InstrumentDockingIssues { get; set; }
        [DataMember(Name = "totalWireLength")] public double TotalWireLength { get; set; }
        [DataMember(Name = "totalBends")] public int TotalBends { get; set; }
        [DataMember(Name = "findings")] public List<string> Findings { get; set; }
    }

    public static class SchematicLayout
    {
        public const double Grid = 16.0;

        private struct Rect2D
        {
            public double Left, Top, Right, Bottom;
            public double Width { get { return Right - Left; } }
            public double Height { get { return Bottom - Top; } }

            public Rect2D(double x, double y, double w, double h)
            {
                Left = x;
                Top = y;
                Right = x + w;
                Bottom = y + h;
            }

            public Rect2D Inflate(double pad)
            {
                return new Rect2D(Left - pad, Top - pad, Width + 2 * pad, Height + 2 * pad);
            }

            public bool Intersects(Rect2D other)
            {
                return Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
            }

            public bool Contains(double x, double y)
            {
                return x > Left && x < Right && y > Top && y < Bottom;
            }
        }

        private struct Point2D
        {
            public double X, Y;
            public Point2D(double x, double y) { X = x; Y = y; }
        }

        private sealed class ItemBox
        {
            public string Id;
            public string Label;
            public bool IsInstrument;
            public bool IsGround;
            public bool IsJunction;
            public bool IsDevice;
            public bool Mirrored;
            public int Rotation;
            public string Kind;
            public int PinCount;
            public Point2D Center;
            public Rect2D Body;
            public Point2D[] Pins;
            public Point2D[] PinDirections;
        }

        public static double Snap(double value)
        {
            return Math.Round(value / Grid) * Grid;
        }

        /// <summary>Computes quantitative aesthetic metrics for a schematic layout.</summary>
        public static SchematicLayoutReport Audit(Project project)
        {
            if (project == null) throw new ArgumentNullException("project");
            var items = BuildItemBoxes(project);
            var byId = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            var resolved = SchematicConnections.Resolve(project);
            var findings = new List<string>();

            var itemOverlaps = 0;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].IsJunction) continue;
                var a = items[i].Body.Inflate(6.0);
                for (var j = i + 1; j < items.Count; j++)
                {
                    if (items[j].IsJunction) continue;
                    var b = items[j].Body.Inflate(6.0);
                    if (a.Intersects(b))
                    {
                        itemOverlaps++;
                        if (findings.Count < 12)
                            findings.Add("图元重叠：" + items[i].Label + " 与 " + items[j].Label);
                    }
                }
            }

            // Check whether instruments overlap the main circuit bounding box
            var circuitItems = items.Where(i => !i.IsInstrument && !i.IsJunction && !i.IsGround).ToList();
            var instrumentDockingIssues = 0;
            if (circuitItems.Count > 0)
            {
                var cLeft = circuitItems.Min(i => i.Body.Left);
                var cTop = circuitItems.Min(i => i.Body.Top);
                var cRight = circuitItems.Max(i => i.Body.Right);
                var cBottom = circuitItems.Max(i => i.Body.Bottom);
                var circuitBounds = new Rect2D(cLeft, cTop, cRight - cLeft, cBottom - cTop);
                foreach (var inst in items.Where(i => i.IsInstrument))
                {
                    if (inst.Body.Intersects(circuitBounds))
                    {
                        instrumentDockingIssues++;
                        if (findings.Count < 12)
                            findings.Add("仪器侵入主电路区：" + inst.Label);
                    }
                }
            }

            var wires = project.Wires ?? new List<SchematicWire>();
            var wirePolylines = new List<Tuple<SchematicWire, string, List<Point2D>>>();
            double totalLength = 0;
            var totalBends = 0;
            var wireBodyCollisions = 0;

            foreach (var wire in wires)
            {
                ItemBox fromBox, toBox;
                if (wire == null || wire.From == null || wire.To == null) continue;
                if (!byId.TryGetValue(wire.From.Id, out fromBox) || !byId.TryGetValue(wire.To.Id, out toBox)) continue;
                if (wire.From.Pin < 0 || wire.From.Pin >= fromBox.Pins.Length || wire.To.Pin < 0 || wire.To.Pin >= toBox.Pins.Length) continue;

                var pts = ResolveWirePolyline(wire, fromBox, toBox);
                string net;
                resolved.TryGetValue(wire.From, out net);
                wirePolylines.Add(Tuple.Create(wire, net ?? "", pts));

                for (var k = 0; k < pts.Count - 1; k++)
                {
                    totalLength += Math.Abs(pts[k + 1].X - pts[k].X) + Math.Abs(pts[k + 1].Y - pts[k].Y);
                    if (k > 0)
                    {
                        var dx1 = pts[k].X - pts[k - 1].X;
                        var dy1 = pts[k].Y - pts[k - 1].Y;
                        var dx2 = pts[k + 1].X - pts[k].X;
                        var dy2 = pts[k + 1].Y - pts[k].Y;
                        if (Math.Abs(dx1 * dy2 - dy1 * dx2) > 1e-3) totalBends++;
                    }
                }

                var hitBody = false;
                for (var k = 0; k < pts.Count - 1 && !hitBody; k++)
                {
                    foreach (var box in items)
                    {
                        if (box.IsJunction) continue;
                        if (string.Equals(box.Id, wire.From.Id, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(box.Id, wire.To.Id, StringComparison.OrdinalIgnoreCase)) continue;
                        if (SegmentIntersectsRectInterior(pts[k], pts[k + 1], box.Body.Inflate(2.0)))
                        {
                            hitBody = true;
                            wireBodyCollisions++;
                            if (findings.Count < 12)
                                findings.Add("导线穿件：" + fromBox.Label + " → " + toBox.Label + " 穿过 " + box.Label);
                            break;
                        }
                    }
                }
            }

            var wireCrossings = 0;
            for (var i = 0; i < wirePolylines.Count; i++)
            {
                var netA = wirePolylines[i].Item2;
                var ptsA = wirePolylines[i].Item3;
                for (var j = i + 1; j < wirePolylines.Count; j++)
                {
                    if (!string.IsNullOrEmpty(netA) && string.Equals(netA, wirePolylines[j].Item2, StringComparison.Ordinal))
                        continue;
                    var ptsB = wirePolylines[j].Item3;
                    for (var a = 0; a < ptsA.Count - 1; a++)
                        for (var b = 0; b < ptsB.Count - 1; b++)
                            if (SegmentsProperlyCross(ptsA[a], ptsA[a + 1], ptsB[b], ptsB[b + 1]))
                                wireCrossings++;
                }
            }

            var score = 100 - itemOverlaps * 20 - wireBodyCollisions * 15 - wireCrossings * 5 - instrumentDockingIssues * 4;
            score = Math.Max(0, Math.Min(100, score));
            if (findings.Count == 0 && wireCrossings == 0)
                findings.Add("布局工整：无图元重叠、无导线穿件、无异网交叉。");

            return new SchematicLayoutReport
            {
                Score = score,
                ItemOverlaps = itemOverlaps,
                WireBodyCollisions = wireBodyCollisions,
                WireCrossings = wireCrossings,
                InstrumentDockingIssues = instrumentDockingIssues,
                TotalWireLength = Math.Round(totalLength, 1),
                TotalBends = totalBends,
                Findings = findings
            };
        }

        /// <summary>
        /// Routes every wire orthogonally around component/instrument bodies using an A* grid router
        /// with bend, crossing, and channel-spacing penalties. Never alters electrical connectivity.
        /// </summary>
        public static Project AutoRoute(Project source)
        {
            if (source == null) throw new ArgumentNullException("source");
            var next = ProjectStore.Copy(source);
            var wires = next.Wires;
            if (wires == null || wires.Count == 0) return next;

            var items = BuildItemBoxes(next);
            var byId = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
            var resolved = SchematicConnections.Resolve(next);

            var minX = items.Min(i => i.Body.Left) - 160.0;
            var minY = items.Min(i => i.Body.Top) - 160.0;
            var maxX = items.Max(i => i.Body.Right) + 160.0;
            var maxY = items.Max(i => i.Body.Bottom) + 160.0;

            var originX = Math.Floor(minX / Grid) * Grid;
            var originY = Math.Floor(minY / Grid) * Grid;
            var cols = Math.Max(20, Math.Min(220, (int)Math.Ceiling((maxX - originX) / Grid) + 1));
            var rows = Math.Max(20, Math.Min(180, (int)Math.Ceiling((maxY - originY) / Grid) + 1));

            // Mark obstacle cells (hard block for item bodies)
            var blocked = new bool[cols, rows];
            foreach (var box in items)
            {
                if (box.IsJunction) continue;
                var padded = box.Body.Inflate(6.0);
                var c0 = Math.Max(0, (int)Math.Floor((padded.Left - originX) / Grid));
                var c1 = Math.Min(cols - 1, (int)Math.Ceiling((padded.Right - originX) / Grid));
                var r0 = Math.Max(0, (int)Math.Floor((padded.Top - originY) / Grid));
                var r1 = Math.Min(rows - 1, (int)Math.Ceiling((padded.Bottom - originY) / Grid));
                for (var c = c0; c <= c1; c++)
                    for (var r = r0; r <= r1; r++)
                    {
                        var wx = originX + c * Grid;
                        var wy = originY + r * Grid;
                        if (padded.Contains(wx, wy)) blocked[c, r] = true;
                    }
            }

            // Track occupied grid cells by net name to penalize cross-net crossings & overlaps
            var netOccupancy = new Dictionary<long, string>();
            var edgeOccupancy = new Dictionary<long, string>();

            // Route shorter wires first so long instrument leads route cleanly around core circuit trunks
            var indexedWires = wires.Select((w, idx) =>
            {
                ItemBox fb, tb;
                double dist = 1e9;
                if (w != null && w.From != null && w.To != null &&
                    byId.TryGetValue(w.From.Id, out fb) && byId.TryGetValue(w.To.Id, out tb) &&
                    w.From.Pin >= 0 && w.From.Pin < fb.Pins.Length && w.To.Pin >= 0 && w.To.Pin < tb.Pins.Length)
                {
                    var p1 = fb.Pins[w.From.Pin];
                    var p2 = tb.Pins[w.To.Pin];
                    dist = Math.Abs(p2.X - p1.X) + Math.Abs(p2.Y - p1.Y);
                }
                return Tuple.Create(w, idx, dist);
            }).OrderBy(t => t.Item3).ToList();

            foreach (var entry in indexedWires)
            {
                var wire = entry.Item1;
                ItemBox fromBox, toBox;
                if (wire == null || wire.From == null || wire.To == null) continue;
                if (!byId.TryGetValue(wire.From.Id, out fromBox) || !byId.TryGetValue(wire.To.Id, out toBox)) continue;
                if (wire.From.Pin < 0 || wire.From.Pin >= fromBox.Pins.Length || wire.To.Pin < 0 || wire.To.Pin >= toBox.Pins.Length) continue;

                var pFrom = fromBox.Pins[wire.From.Pin];
                var pTo = toBox.Pins[wire.To.Pin];
                var dFrom = fromBox.PinDirections[wire.From.Pin];
                var dTo = toBox.PinDirections[wire.To.Pin];
                string net;
                resolved.TryGetValue(wire.From, out net);
                net = net ?? "";

                var startStub = new Point2D(pFrom.X + dFrom.X * Grid, pFrom.Y + dFrom.Y * Grid);
                var endStub = new Point2D(pTo.X + dTo.X * Grid, pTo.Y + dTo.Y * Grid);

                var sc = Clamp((int)Math.Round((startStub.X - originX) / Grid), 0, cols - 1);
                var sr = Clamp((int)Math.Round((startStub.Y - originY) / Grid), 0, rows - 1);
                var ec = Clamp((int)Math.Round((endStub.X - originX) / Grid), 0, cols - 1);
                var er = Clamp((int)Math.Round((endStub.Y - originY) / Grid), 0, rows - 1);

                var gridPath = FindOrthogonalPath(blocked, cols, rows, sc, sr, ec, er, net, netOccupancy, edgeOccupancy);
                var waypoints = new List<Point2D>();
                if (gridPath != null && gridPath.Count > 0)
                {
                    foreach (var cell in gridPath)
                    {
                        var key = PackCell(cell.Item1, cell.Item2);
                        if (!netOccupancy.ContainsKey(key)) netOccupancy[key] = net;
                        waypoints.Add(new Point2D(originX + cell.Item1 * Grid, originY + cell.Item2 * Grid));
                    }
                    for (var k = 0; k < gridPath.Count - 1; k++)
                    {
                        var ek = PackEdge(gridPath[k].Item1, gridPath[k].Item2, gridPath[k + 1].Item1, gridPath[k + 1].Item2);
                        if (!edgeOccupancy.ContainsKey(ek)) edgeOccupancy[ek] = net;
                    }
                }
                else
                {
                    // Safe perimeter fallback
                    var safeY = Math.Min(pFrom.Y, pTo.Y) - 48.0;
                    waypoints.Add(startStub);
                    waypoints.Add(new Point2D(startStub.X, safeY));
                    waypoints.Add(new Point2D(endStub.X, safeY));
                    waypoints.Add(endStub);
                }

                // Simplify full polyline (pFrom -> waypoints -> pTo) into minimal interior orthogonal corners
                var full = new List<Point2D> { pFrom };
                full.AddRange(waypoints);
                full.Add(pTo);
                var simplified = OrthogonalizeAndSimplify(full);

                // Wire.Route stores interior bends (excluding exact pFrom and pTo endpoints)
                if (simplified.Count > 2)
                {
                    wire.Route = simplified.Skip(1).Take(simplified.Count - 2)
                        .Select(p => new RoutePoint { X = Math.Round(p.X, 1), Y = Math.Round(p.Y, 1) })
                        .ToList();
                }
                else
                {
                    wire.Route = null;
                }
            }

            return next;
        }

        /// <summary>
        /// Arranges parts, grounds, modules, and virtual instruments into a clean left-to-right
        /// engineering schematic layout (sources left, main circuit center, grounds bottom,
        /// instruments docked in perimeter bays) and optionally runs obstacle-avoiding auto-routing.
        /// Preserves 100% of electrical connectivity.
        /// </summary>
        public static Project TidyLayout(Project source, bool autoRoute = true)
        {
            if (source == null) throw new ArgumentNullException("source");
            var next = ProjectStore.Copy(source);
            var resolved = SchematicConnections.Resolve(next);

            // Classify parts into sources, horizontal series, vertical shunts (to ground), and multi-terminal
            var sources = new List<Part>();
            var series = new List<Part>();
            var shunts = new List<Part>();
            var multi = new List<Part>();

            foreach (var part in next.Parts ?? new List<Part>())
            {
                if (Circuit.IsMultiTerminal(part.Kind))
                {
                    multi.Add(part);
                    continue;
                }
                var isSource = Circuit.Prefix(part.Kind) == "V" || part.Kind == Circuit.CurrentSource || part.Kind == Circuit.Battery;
                if (isSource)
                {
                    sources.Add(part);
                    continue;
                }
                string n0, n1;
                resolved.TryGetValue(new SchematicTerminal(part.Id, 0), out n0);
                resolved.TryGetValue(new SchematicTerminal(part.Id, 1), out n1);
                var toGround = n0 == "0" || n1 == "0";
                if (toGround) shunts.Add(part);
                else series.Add(part);
            }

            // Zone 1: Left-side sources (vertical, + up, - down)
            var hasFuncGen = (next.Oscilloscopes ?? new List<SchematicInstrument>())
                .Any(i => i.EffectiveKind == SchematicInstrument.FunctionGenerator);
            var sourceX = hasFuncGen ? 304.0 : 160.0;
            var mainRailY = 224.0;
            for (var i = 0; i < sources.Count; i++)
            {
                var p = sources[i];
                p.X = Snap(sourceX);
                p.Y = Snap(mainRailY + 80.0 + i * 144.0);
                p.Rotation = 1; // vertical
                p.Mirrored = false;
            }

            // Zone 2: Center series chain (horizontal along mainRailY)
            var cursorX = sources.Count > 0 ? sourceX + 160.0 : (hasFuncGen ? 304.0 : 192.0);
            var nodeColumnX = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var p in series)
            {
                p.X = Snap(cursorX);
                p.Y = Snap(mainRailY);
                p.Rotation = 0;
                p.Mirrored = false;
                string n1;
                if (resolved.TryGetValue(new SchematicTerminal(p.Id, 1), out n1) && !string.IsNullOrEmpty(n1) && n1 != "0")
                    nodeColumnX[n1] = p.X.Value + 80.0;
                cursorX += 160.0;
            }

            // Zone 2b: Vertical shunts dropped cleanly beneath their non-ground node column
            var usedShuntColumns = new HashSet<int>();
            var shuntFallbackX = Math.Max(cursorX - 80.0, sourceX + 160.0);
            foreach (var p in shunts)
            {
                string n0, n1;
                resolved.TryGetValue(new SchematicTerminal(p.Id, 0), out n0);
                resolved.TryGetValue(new SchematicTerminal(p.Id, 1), out n1);
                var topNet = n0 == "0" ? n1 : n0;
                double colX;
                if (!string.IsNullOrEmpty(topNet) && nodeColumnX.TryGetValue(topNet, out colX))
                {
                    while (usedShuntColumns.Contains((int)Math.Round(colX / Grid))) colX += 128.0;
                }
                else
                {
                    colX = shuntFallbackX;
                    while (usedShuntColumns.Contains((int)Math.Round(colX / Grid))) colX += 128.0;
                    shuntFallbackX = colX + 128.0;
                }
                usedShuntColumns.Add((int)Math.Round(colX / Grid));
                p.X = Snap(colX);
                p.Y = Snap(mainRailY + 96.0);
                p.Rotation = 1; // vertical
                p.Mirrored = (n0 == "0"); // keep ground pin at bottom
            }

            // Zone 2c: Multi-terminal parts & modules
            var rightMostX = Math.Max(cursorX, shuntFallbackX);
            foreach (var p in multi)
            {
                p.X = Snap(rightMostX + 48.0);
                p.Y = Snap(mainRailY + 48.0);
                p.Rotation = 0;
                p.Mirrored = false;
                rightMostX += 192.0;
            }
            foreach (var dev in next.Devices ?? new List<DeviceInstance>())
            {
                dev.X = Snap(rightMostX + 48.0);
                dev.Y = Snap(mainRailY + 48.0);
                rightMostX += 208.0;
            }

            // Zone 3: Ground symbols aligned along bottom rail Y = 432
            var groundY = Snap(mainRailY + 208.0);
            var grounds = next.Grounds ?? new List<GroundSymbol>();
            for (var i = 0; i < grounds.Count; i++)
            {
                var g = grounds[i];
                // Try to align beneath a wire-connected part
                double gx = sourceX + i * 160.0;
                var attached = (next.Wires ?? new List<SchematicWire>()).FirstOrDefault(w =>
                    string.Equals(w.From.Id, g.Id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(w.To.Id, g.Id, StringComparison.OrdinalIgnoreCase));
                if (attached != null)
                {
                    var otherId = string.Equals(attached.From.Id, g.Id, StringComparison.OrdinalIgnoreCase)
                        ? attached.To.Id : attached.From.Id;
                    var otherPart = (next.Parts ?? new List<Part>()).FirstOrDefault(p => string.Equals(p.Id, otherId, StringComparison.OrdinalIgnoreCase));
                    if (otherPart != null && otherPart.X.HasValue) gx = otherPart.X.Value;
                }
                g.X = Snap(gx);
                g.Y = groundY;
            }
            // De-overlap grounds
            for (var i = 1; i < grounds.Count; i++)
                for (var j = 0; j < i; j++)
                    if (Math.Abs(grounds[i].X - grounds[j].X) < 64.0 && Math.Abs(grounds[i].Y - grounds[j].Y) < 48.0)
                        grounds[i].X = Snap(grounds[j].X + 96.0);

            // Zone 4: Dock virtual instruments cleanly in perimeter bays (no overlap with main circuit)
            var instruments = next.Oscilloscopes ?? new List<SchematicInstrument>();
            var topBayX = Snap(sourceX);
            var topBayY = 64.0;
            var rightBayX = Snap(Math.Max(rightMostX + 128.0, sourceX + 480.0));
            var rightBayY = Snap(mainRailY - 32.0);
            var leftBayY = Snap(mainRailY + 48.0);

            foreach (var inst in instruments)
            {
                var kind = inst.EffectiveKind;
                if (kind == SchematicInstrument.FunctionGenerator)
                {
                    inst.X = 112.0;
                    inst.Y = leftBayY;
                    leftBayY += 128.0;
                }
                else if (kind == SchematicInstrument.Scope || kind == SchematicInstrument.BodePlotter || kind == SchematicInstrument.LogicAnalyzer)
                {
                    inst.X = topBayX;
                    inst.Y = topBayY;
                    topBayX += 208.0;
                }
                else
                {
                    inst.X = rightBayX;
                    inst.Y = rightBayY;
                    rightBayY += 112.0;
                }
            }

            // Reposition junctions to average of their connected terminals
            if (next.Junctions != null && next.Junctions.Count > 0)
            {
                var tempBoxes = BuildItemBoxes(next).ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var junc in next.Junctions)
                {
                    var neighborPts = new List<Point2D>();
                    foreach (var w in next.Wires ?? new List<SchematicWire>())
                    {
                        SchematicTerminal other = null;
                        if (string.Equals(w.From.Id, junc.Id, StringComparison.OrdinalIgnoreCase)) other = w.To;
                        else if (string.Equals(w.To.Id, junc.Id, StringComparison.OrdinalIgnoreCase)) other = w.From;
                        ItemBox ob;
                        if (other != null && tempBoxes.TryGetValue(other.Id, out ob) && other.Pin >= 0 && other.Pin < ob.Pins.Length)
                            neighborPts.Add(ob.Pins[other.Pin]);
                    }
                    if (neighborPts.Count > 0)
                    {
                        junc.X = Snap(neighborPts.Average(p => p.X));
                        junc.Y = Snap(neighborPts.Average(p => p.Y));
                    }
                }
            }

            return autoRoute ? AutoRoute(next) : next;
        }

        // ---------- Internal geometry & A* grid router ----------

        private static List<ItemBox> BuildItemBoxes(Project project)
        {
            var list = new List<ItemBox>();
            var parts = project.Parts ?? new List<Part>();
            for (var index = 0; index < parts.Count; index++)
            {
                var part = parts[index];
                var center = DefaultPosition(part.X, part.Y, index);
                var isDevice = Circuit.IsMultiTerminal(part.Kind);
                var mirrored = part.Mirrored ?? (part.Rotation == 0 && Circuit.Prefix(part.Kind) == "V" && Circuit.Net(part.Negative) == "0");
                var rotation = ((part.Rotation % 4) + 4) % 4;
                var vertical = rotation % 2 != 0;
                var pinCount = Circuit.PinCount(part.Kind);
                var halfW = !isDevice ? (vertical ? 20.0 : 43.0) : 48.0;
                var height = !isDevice ? (vertical ? 44.0 : 40.0) : Math.Max(46.0, ((pinCount + 1) / 2) * 20.0 + 14.0);
                var body = new Rect2D(center.X - halfW, center.Y - height / 2.0, halfW * 2.0, height);
                var pins = new Point2D[pinCount];
                var dirs = new Point2D[pinCount];
                for (var p = 0; p < pinCount; p++)
                {
                    if (!isDevice)
                    {
                        var d = PinDirection(p, pinCount, mirrored, rotation);
                        dirs[p] = d;
                        pins[p] = new Point2D(center.X + d.X * 48.0, center.Y + d.Y * 48.0);
                    }
                    else if (part.Kind == Circuit.OpAmp)
                    {
                        if (p == 0) { pins[p] = new Point2D(center.X - (halfW + 8.0), center.Y - 12.0); dirs[p] = new Point2D(-1, 0); }
                        else if (p == 1) { pins[p] = new Point2D(center.X - (halfW + 8.0), center.Y + 12.0); dirs[p] = new Point2D(-1, 0); }
                        else { pins[p] = new Point2D(center.X + (halfW + 8.0), center.Y); dirs[p] = new Point2D(1, 0); }
                    }
                    else if (part.Kind == Circuit.BjtNpn)
                    {
                        if (p == 1) { pins[p] = new Point2D(center.X - (halfW + 8.0), center.Y); dirs[p] = new Point2D(-1, 0); }
                        else if (p == 0) { pins[p] = new Point2D(center.X + (halfW + 8.0), center.Y - 16.0); dirs[p] = new Point2D(1, 0); }
                        else { pins[p] = new Point2D(center.X + (halfW + 8.0), center.Y + 16.0); dirs[p] = new Point2D(1, 0); }
                    }
                    else
                    {
                        var count = (pinCount + 1) / 2;
                        var side = (p < count) != mirrored ? -1 : 1;
                        dirs[p] = new Point2D(side, 0);
                        pins[p] = new Point2D(center.X + side * (halfW + 8.0), body.Top + 15.0 + (p % count) * 20.0);
                    }
                }
                list.Add(new ItemBox
                {
                    Id = part.Id,
                    Label = part.Designator ?? part.Kind,
                    Kind = part.Kind,
                    IsDevice = isDevice,
                    Mirrored = mirrored,
                    Rotation = rotation,
                    PinCount = pinCount,
                    Center = center,
                    Body = body,
                    Pins = pins,
                    PinDirections = dirs
                });
            }

            foreach (var dev in project.Devices ?? new List<DeviceInstance>())
            {
                var center = DefaultPosition(dev.X, dev.Y, list.Count);
                var pinCount = dev.Nets != null ? dev.Nets.Count : 0;
                var maxPort = dev.Definition != null && dev.Definition.Ports != null && dev.Definition.Ports.Count > 0
                    ? dev.Definition.Ports.Max(p => (p ?? "").Length) : 2;
                var halfW = Math.Max(52.0, Math.Min(76.0, 26.0 + maxPort * 7.0));
                var rows = (int)Math.Ceiling(pinCount / 2.0);
                var height = Math.Max(46.0, rows * 20.0 + 14.0);
                var body = new Rect2D(center.X - halfW, center.Y - height / 2.0, halfW * 2.0, height);
                var count = (pinCount + 1) / 2;
                var pins = new Point2D[pinCount];
                var dirs = new Point2D[pinCount];
                for (var p = 0; p < pinCount; p++)
                {
                    var side = p < count ? -1 : 1;
                    dirs[p] = new Point2D(side, 0);
                    pins[p] = new Point2D(center.X + side * (halfW + 8.0), body.Top + 15.0 + (p % count) * 20.0);
                }
                list.Add(new ItemBox
                {
                    Id = dev.Id,
                    Label = dev.Name ?? "模块",
                    IsDevice = true,
                    PinCount = pinCount,
                    Center = center,
                    Body = body,
                    Pins = pins,
                    PinDirections = dirs
                });
            }

            foreach (var inst in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var kind = inst.EffectiveKind;
                var center = new Point2D(inst.X, inst.Y);
                var pinCount = inst.PinCount;
                var halfW = 60.0;
                var rows = (int)Math.Ceiling(pinCount / 2.0);
                var height = Math.Max(52.0, 24.0 + rows * 20.0 + 8.0);
                var body = new Rect2D(center.X - halfW, center.Y - height / 2.0, halfW * 2.0, height);
                var count = (pinCount + 1) / 2;
                var pins = new Point2D[pinCount];
                var dirs = new Point2D[pinCount];
                for (var p = 0; p < pinCount; p++)
                {
                    var side = p < count ? -1 : 1;
                    dirs[p] = new Point2D(side, 0);
                    pins[p] = new Point2D(center.X + side * (halfW + 8.0), body.Top + 34.0 + (p % count) * 20.0);
                }
                list.Add(new ItemBox
                {
                    Id = inst.Id,
                    Label = SchematicInstrument.Label(kind),
                    Kind = kind,
                    IsInstrument = true,
                    IsDevice = true,
                    PinCount = pinCount,
                    Center = center,
                    Body = body,
                    Pins = pins,
                    PinDirections = dirs
                });
            }

            foreach (var g in project.Grounds ?? new List<GroundSymbol>())
            {
                var center = DefaultPosition(g.X, g.Y, list.Count);
                list.Add(new ItemBox
                {
                    Id = g.Id,
                    Label = "GND",
                    IsGround = true,
                    PinCount = 1,
                    Center = center,
                    Body = new Rect2D(center.X - 14.0, center.Y - 8.0, 28.0, 36.0),
                    Pins = new[] { center },
                    PinDirections = new[] { new Point2D(0, -1) }
                });
            }

            foreach (var j in project.Junctions ?? new List<WireJunction>())
            {
                var center = DefaultPosition(j.X, j.Y, list.Count);
                list.Add(new ItemBox
                {
                    Id = j.Id,
                    Label = "节点",
                    IsJunction = true,
                    PinCount = 1,
                    Center = center,
                    Body = new Rect2D(center.X - 8.0, center.Y - 8.0, 16.0, 16.0),
                    Pins = new[] { center },
                    PinDirections = new[] { new Point2D(0, 0) }
                });
            }
            return list;
        }

        private static Point2D DefaultPosition(double? x, double? y, int index)
        {
            return new Point2D(x ?? (104.0 + index % 3 * 176.0 + index / 3 % 2 * 32.0), y ?? (104.0 + index / 3 * 128.0));
        }

        private static Point2D PinDirection(int index, int pinCount, bool mirrored, int rotation)
        {
            var side = (index < (pinCount + 1) / 2) != mirrored ? -1 : 1;
            switch (rotation)
            {
                case 1: return new Point2D(0, side);
                case 2: return new Point2D(-side, 0);
                case 3: return new Point2D(0, -side);
                default: return new Point2D(side, 0);
            }
        }

        private static List<Point2D> ResolveWirePolyline(SchematicWire wire, ItemBox fromBox, ItemBox toBox)
        {
            var p1 = fromBox.Pins[wire.From.Pin];
            var p2 = toBox.Pins[wire.To.Pin];
            var pts = new List<Point2D> { p1 };
            if (wire.Route != null && wire.Route.Count > 0)
            {
                foreach (var rp in wire.Route) pts.Add(new Point2D(rp.X, rp.Y));
            }
            else if (Math.Abs(p1.X - p2.X) > 1e-3 && Math.Abs(p1.Y - p2.Y) > 1e-3)
            {
                pts.Add(new Point2D((p1.X + p2.X) / 2.0, p1.Y));
                pts.Add(new Point2D((p1.X + p2.X) / 2.0, p2.Y));
            }
            pts.Add(p2);
            return pts;
        }

        private static bool SegmentIntersectsRectInterior(Point2D a, Point2D b, Rect2D r)
        {
            var minX = Math.Min(a.X, b.X);
            var maxX = Math.Max(a.X, b.X);
            var minY = Math.Min(a.Y, b.Y);
            var maxY = Math.Max(a.Y, b.Y);
            if (maxX <= r.Left || minX >= r.Right || maxY <= r.Top || minY >= r.Bottom) return false;
            if (Math.Abs(a.X - b.X) < 1e-3)
                return a.X > r.Left && a.X < r.Right && maxY > r.Top && minY < r.Bottom;
            if (Math.Abs(a.Y - b.Y) < 1e-3)
                return a.Y > r.Top && a.Y < r.Bottom && maxX > r.Left && minX < r.Right;
            // Sample interior points for any diagonal fallback segment
            for (var s = 1; s <= 15; s++)
            {
                var t = s / 16.0;
                if (r.Contains(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t)) return true;
            }
            return false;
        }

        private static bool SegmentsProperlyCross(Point2D a1, Point2D a2, Point2D b1, Point2D b2)
        {
            var aHoriz = Math.Abs(a1.Y - a2.Y) < 1e-3;
            var bHoriz = Math.Abs(b1.Y - b2.Y) < 1e-3;
            var aVert = Math.Abs(a1.X - a2.X) < 1e-3;
            var bVert = Math.Abs(b1.X - b2.X) < 1e-3;
            if (aHoriz && bVert)
            {
                var xMin = Math.Min(a1.X, a2.X);
                var xMax = Math.Max(a1.X, a2.X);
                var yMin = Math.Min(b1.Y, b2.Y);
                var yMax = Math.Max(b1.Y, b2.Y);
                return b1.X > xMin + 1.0 && b1.X < xMax - 1.0 && a1.Y > yMin + 1.0 && a1.Y < yMax - 1.0;
            }
            if (aVert && bHoriz)
            {
                var xMin = Math.Min(b1.X, b2.X);
                var xMax = Math.Max(b1.X, b2.X);
                var yMin = Math.Min(a1.Y, a2.Y);
                var yMax = Math.Max(a1.Y, a2.Y);
                return a1.X > xMin + 1.0 && a1.X < xMax - 1.0 && b1.Y > yMin + 1.0 && b1.Y < yMax - 1.0;
            }
            return false;
        }

        private static List<Tuple<int, int>> FindOrthogonalPath(
            bool[,] blocked, int cols, int rows, int sc, int sr, int ec, int er,
            string net, Dictionary<long, string> netOccupancy, Dictionary<long, string> edgeOccupancy)
        {
            var total = cols * rows;
            var gScore = new double[total * 4];
            var parent = new int[total * 4];
            var closed = new bool[total * 4];
            for (var i = 0; i < gScore.Length; i++) { gScore[i] = double.PositiveInfinity; parent[i] = -1; }

            var heap = new MinHeap();
            var startCell = sr * cols + sc;
            for (var d = 0; d < 4; d++)
            {
                var state = startCell * 4 + d;
                gScore[state] = 0;
                heap.Push(state, Math.Abs(ec - sc) + Math.Abs(er - sr));
            }

            var dCol = new[] { 1, -1, 0, 0 };
            var dRow = new[] { 0, 0, 1, -1 };
            var goalState = -1;
            var expansions = 0;
            var maxExpansions = Math.Min(60000, total * 3);

            while (heap.Count > 0 && expansions < maxExpansions)
            {
                var state = heap.Pop();
                if (closed[state]) continue;
                closed[state] = true;
                expansions++;

                var dir = state & 3;
                var cell = state >> 2;
                var c = cell % cols;
                var r = cell / cols;
                if (c == ec && r == er) { goalState = state; break; }

                for (var nd = 0; nd < 4; nd++)
                {
                    var nc = c + dCol[nd];
                    var nr = r + dRow[nd];
                    if (nc < 0 || nc >= cols || nr < 0 || nr >= rows) continue;
                    if (blocked[nc, nr] && !(nc == ec && nr == er)) continue;

                    var nextState = (nr * cols + nc) * 4 + nd;
                    if (closed[nextState]) continue;

                    var stepCost = 1.0;
                    if (nd != dir) stepCost += 3.5; // prefer minimal bends

                    string occNet;
                    if (netOccupancy.TryGetValue(PackCell(nc, nr), out occNet))
                    {
                        if (!string.IsNullOrEmpty(net) && string.Equals(occNet, net, StringComparison.Ordinal))
                            stepCost *= 0.6; // encourage clean shared bus trunk for same net
                        else
                            stepCost += 12.0; // penalize cross-net crossing
                    }
                    string edgeNet;
                    if (edgeOccupancy.TryGetValue(PackEdge(c, r, nc, nr), out edgeNet) &&
                        (string.IsNullOrEmpty(net) || !string.Equals(edgeNet, net, StringComparison.Ordinal)))
                    {
                        stepCost += 28.0; // strongly avoid overlapping different-net segments
                    }

                    var tentative = gScore[state] + stepCost;
                    if (tentative < gScore[nextState])
                    {
                        gScore[nextState] = tentative;
                        parent[nextState] = state;
                        var h = Math.Abs(ec - nc) + Math.Abs(er - nr);
                        heap.Push(nextState, tentative + h);
                    }
                }
            }

            if (goalState < 0) return null;
            var path = new List<Tuple<int, int>>();
            var cur = goalState;
            while (cur >= 0)
            {
                var cell = cur >> 2;
                path.Add(Tuple.Create(cell % cols, cell / cols));
                cur = parent[cur];
            }
            path.Reverse();
            return path;
        }

        private static List<Point2D> OrthogonalizeAndSimplify(List<Point2D> raw)
        {
            var ortho = new List<Point2D>();
            foreach (var pt in raw)
            {
                if (ortho.Count == 0) { ortho.Add(pt); continue; }
                var prev = ortho[ortho.Count - 1];
                if (Math.Abs(pt.X - prev.X) < 0.5 && Math.Abs(pt.Y - prev.Y) < 0.5) continue;
                if (Math.Abs(pt.X - prev.X) >= 0.5 && Math.Abs(pt.Y - prev.Y) >= 0.5)
                    ortho.Add(new Point2D(pt.X, prev.Y));
                ortho.Add(pt);
            }
            if (ortho.Count <= 2) return ortho;
            var simplified = new List<Point2D> { ortho[0] };
            for (var i = 1; i < ortho.Count - 1; i++)
            {
                var a = simplified[simplified.Count - 1];
                var b = ortho[i];
                var c = ortho[i + 1];
                var sameX = Math.Abs(a.X - b.X) < 0.5 && Math.Abs(b.X - c.X) < 0.5;
                var sameY = Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(b.Y - c.Y) < 0.5;
                if (!sameX && !sameY) simplified.Add(b);
            }
            simplified.Add(ortho[ortho.Count - 1]);
            return simplified;
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static long PackCell(int c, int r) { return ((long)c << 20) | (uint)r; }

        private static long PackEdge(int c1, int r1, int c2, int r2)
        {
            if (c1 > c2 || (c1 == c2 && r1 > r2)) { var tc = c1; c1 = c2; c2 = tc; var tr = r1; r1 = r2; r2 = tr; }
            return ((long)c1 << 42) | ((long)r1 << 28) | ((long)c2 << 14) | (uint)r2;
        }

        private sealed class MinHeap
        {
            private readonly List<int> states = new List<int>();
            private readonly List<double> keys = new List<double>();
            public int Count { get { return states.Count; } }

            public void Push(int state, double key)
            {
                var i = states.Count;
                states.Add(state);
                keys.Add(key);
                while (i > 0)
                {
                    var p = (i - 1) >> 1;
                    if (keys[p] <= key) break;
                    states[i] = states[p];
                    keys[i] = keys[p];
                    i = p;
                }
                states[i] = state;
                keys[i] = key;
            }

            public int Pop()
            {
                var result = states[0];
                var lastState = states[states.Count - 1];
                var lastKey = keys[keys.Count - 1];
                states.RemoveAt(states.Count - 1);
                keys.RemoveAt(keys.Count - 1);
                if (states.Count > 0)
                {
                    var i = 0;
                    var n = states.Count;
                    while (true)
                    {
                        var l = (i << 1) + 1;
                        if (l >= n) break;
                        var r = l + 1;
                        var best = (r < n && keys[r] < keys[l]) ? r : l;
                        if (keys[best] >= lastKey) break;
                        states[i] = states[best];
                        keys[i] = keys[best];
                        i = best;
                    }
                    states[i] = lastState;
                    keys[i] = lastKey;
                }
                return result;
            }
        }
    }
}
