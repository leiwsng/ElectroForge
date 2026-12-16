using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// Exports a publication-grade schematic PNG following Chinese university textbook
    /// 《电路（第六版）》(邱关源/罗先觉) and GB/T 4728 graphical symbol conventions:
    /// pure white background, no editor grid dots, crisp black vector lines, rectangular
    /// resistor boxes, semicircular inductor coils, circled +/- voltage sources, circled
    /// sine/arrow sources, circled V/A meters, and solid junction dots.
    /// </summary>
    internal static class GbSchematicExport
    {
        private sealed class NodeItem
        {
            internal string Id;
            internal string Kind;
            internal string Name;
            internal string Label;
            internal PointF Center;
            internal int Rotation;
            internal bool IsGround;
            internal bool IsJunction;
            internal bool IsInstrument;
            internal string[] Nets;
            internal string[] NamedNets;

            internal bool IsVertical { get { var r = ((Rotation % 4) + 4) % 4; return r == 1 || r == 3; } }

            internal RectangleF BodyRect()
            {
                if (IsGround) return new RectangleF(Center.X - 14f, Center.Y - 14f, 28f, 26f);
                if (IsJunction) return new RectangleF(Center.X - 4f, Center.Y - 4f, 8f, 8f);
                if (IsInstrument) return new RectangleF(Center.X - 24f, Center.Y - 24f, 48f, 48f);
                if (Circuit.IsMultiTerminal(Kind)) return new RectangleF(Center.X - 22f, Center.Y - 20f, 44f, 40f);
                return IsVertical
                    ? new RectangleF(Center.X - 17f, Center.Y - 22f, 34f, 44f)
                    : new RectangleF(Center.X - 22f, Center.Y - 17f, 44f, 34f);
            }

            internal PointF Direction(int index)
            {
                if (IsGround || IsJunction) return new PointF(0, -1);
                var local = index == 0 ? new PointF(-1, 0) : new PointF(1, 0);
                var r = ((Rotation % 4) + 4) % 4;
                if (r == 1) return new PointF(-local.Y, local.X);
                if (r == 2) return new PointF(-local.X, -local.Y);
                if (r == 3) return new PointF(local.Y, -local.X);
                return local;
            }

            internal PointF Pin(int index)
            {
                if (IsGround) return new PointF(Center.X, Center.Y - 14f);
                if (IsJunction) return Center;
                if (IsInstrument)
                {
                    if (Kind == SchematicInstrument.Scope)
                    {
                        var ys = new[] { -18f, -6f, 6f, 18f };
                        return new PointF(Center.X - 34f, Center.Y + ys[Math.Max(0, Math.Min(3, index))]);
                    }
                    return Rotate(index == 0 ? new PointF(-28f, 0) : new PointF(28f, 0));
                }
                if (Circuit.IsMultiTerminal(Kind))
                {
                    if (Kind == Circuit.OpAmp)
                        return Rotate(index == 0 ? new PointF(-28f, -10f) : index == 1 ? new PointF(-28f, 10f) : new PointF(28f, 0f));
                    if (Kind == Circuit.BjtNpn)
                        return Rotate(index == 0 ? new PointF(14f, -24f) : index == 1 ? new PointF(-26f, 0f) : new PointF(14f, 24f));
                    return Rotate(index == 0 ? new PointF(-28f, -12f) : index == 1 ? new PointF(-28f, 12f) :
                        index == 2 ? new PointF(28f, -12f) : new PointF(28f, 12f));
                }
                return Rotate(index == 0 ? new PointF(-48f, 0) : new PointF(48f, 0));
            }

            private PointF Rotate(PointF local)
            {
                var r = ((Rotation % 4) + 4) % 4;
                if (r == 1) return new PointF(Center.X - local.Y, Center.Y + local.X);
                if (r == 2) return new PointF(Center.X - local.X, Center.Y - local.Y);
                if (r == 3) return new PointF(Center.X + local.Y, Center.Y - local.X);
                return new PointF(Center.X + local.X, Center.Y + local.Y);
            }
        }

        internal static void SavePng(Project project, string path, int width = 1800, int height = 1100)
        {
            var resolved = SchematicConnections.Resolve(project);
            var items = BuildItems(project, resolved);
            var byId = items.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);

            using (var bitmap = new Bitmap(width, height))
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                var titleHeight = 62f;
                var footerHeight = 46f;
                var margin = 72f;

                using (var framePen = new Pen(Color.FromArgb(203, 213, 225), 1.5f))
                using (var titleFont = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold))
                using (var subFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular))
                using (var ink = new SolidBrush(Color.Black))
                using (var muted = new SolidBrush(Color.FromArgb(71, 85, 105)))
                using (var wirePen = new Pen(Color.Black, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var symPen = new Pen(Color.Black, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var thinPen = new Pen(Color.Black, 1.35f))
                using (var nameFont = new Font("Times New Roman", 11f, FontStyle.Bold))
                using (var valFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
                using (var pinFont = new Font("Times New Roman", 9.5f, FontStyle.Bold))
                {
                    // Header & textbook frame
                    g.DrawRectangle(framePen, 16, 16, width - 32, height - 32);
                    g.DrawString("电路原理图：" + (project.Name ?? "未命名工程"), titleFont, ink, 34, 26);
                    g.DrawString("符号规范：GB/T 4728 · 参考《电路（第六版）》", subFont, muted, width - 390, 32);
                    g.DrawLine(framePen, 16, titleHeight, width - 16, titleHeight);
                    g.DrawLine(framePen, 16, height - footerHeight, width - 16, height - footerHeight);
                    g.DrawString("ElectroForge · 实心圆点表示电气连接节点；0 表示参考地；正弦源标注峰值/有效值/频率/初相位。",
                        subFont, muted, 34, height - footerHeight + 13);

                    // Pre-compute routes, ground symbols, and label placements so viewport bounds fit everything with zero clipping
                    var segments = new List<Tuple<PointF, PointF, string>>();
                    var extraGrounds = new List<PointF>();
                    BuildRoutes(project, items, byId, segments, extraGrounds);

                    var labelPlacements = new Dictionary<string, RectangleF>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in items.Where(i => !i.IsJunction && !i.IsGround && !i.IsInstrument))
                        labelPlacements[item.Id] = MeasureLabelBox(g, item, items, nameFont, valFont);

                    float scale = 1.6f;
                    PointF offset = new PointF(margin, titleHeight + margin);
                    if (items.Count > 0)
                    {
                        var minX = float.MaxValue;
                        var minY = float.MaxValue;
                        var maxX = float.MinValue;
                        var maxY = float.MinValue;
                        Action<float, float> expand = (x, y) =>
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        };
                        foreach (var item in items)
                        {
                            var body = item.BodyRect();
                            expand(body.Left - 14f, body.Top - 14f);
                            expand(body.Right + 14f, body.Bottom + 14f);
                            for (var p = 0; p < item.Nets.Length; p++)
                            {
                                var pt = item.Pin(p);
                                expand(pt.X, pt.Y);
                            }
                        }
                        foreach (var seg in segments)
                        {
                            expand(seg.Item1.X, seg.Item1.Y);
                            expand(seg.Item2.X, seg.Item2.Y);
                        }
                        foreach (var gp in extraGrounds)
                        {
                            expand(gp.X - 14f, gp.Y - 14f);
                            expand(gp.X + 14f, gp.Y + 14f);
                        }
                        foreach (var lb in labelPlacements.Values)
                        {
                            expand(lb.Left - 8f, lb.Top - 8f);
                            expand(lb.Right + 8f, lb.Bottom + 8f);
                        }
                        var spanW = Math.Max(220f, maxX - minX);
                        var spanH = Math.Max(160f, maxY - minY);
                        var availW = width - margin * 2;
                        var availH = height - titleHeight - footerHeight - margin * 2;
                        scale = Math.Max(0.75f, Math.Min(2.4f, Math.Min(availW / spanW, availH / spanH)));
                        offset = new PointF(
                            margin + (availW - spanW * scale) * 0.5f - minX * scale,
                            titleHeight + margin + (availH - spanH * scale) * 0.5f - minY * scale);
                    }

                    var state = g.Save();
                    g.TranslateTransform(offset.X, offset.Y);
                    g.ScaleTransform(scale, scale);

                    // 1. Draw all routed wires
                    foreach (var seg in segments)
                        g.DrawLine(wirePen, seg.Item1, seg.Item2);

                    // 2. Draw automatic ground symbols
                    foreach (var gp in extraGrounds)
                        DrawGroundSymbol(g, symPen, gp.X, gp.Y);

                    // 3. Draw solid junction dots at explicit WireJunctions and all T-junctions / >=3-way connections
                    foreach (var item in items.Where(i => i.IsJunction))
                        g.FillEllipse(ink, item.Center.X - 3.4f, item.Center.Y - 3.4f, 6.8f, 6.8f);
                    DrawGbJunctionDots(g, ink, items, segments);

                    // 4. Draw all GB/T 4728 component, ground, and instrument symbols + clean non-overlapping labels
                    foreach (var item in items)
                    {
                        if (item.IsJunction) continue;
                        if (item.IsGround)
                        {
                            DrawGroundSymbol(g, symPen, item.Center.X, item.Center.Y);
                            continue;
                        }
                        RectangleF labelBox;
                        labelPlacements.TryGetValue(item.Id, out labelBox);
                        DrawGbSymbol(g, symPen, thinPen, ink, nameFont, valFont, pinFont, item, labelBox);
                    }

                    g.Restore(state);
                }

                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private static void BuildRoutes(Project project, List<NodeItem> items, Dictionary<string, NodeItem> byId,
            List<Tuple<PointF, PointF, string>> segments, List<PointF> extraGrounds)
        {
            var hasExplicitWires = project.Wires != null && project.Wires.Count > 0;
            var wireParent = new Dictionary<SchematicTerminal, SchematicTerminal>();
            Func<SchematicTerminal, SchematicTerminal> findWireRoot = null;
            findWireRoot = term =>
            {
                SchematicTerminal parent;
                if (!wireParent.TryGetValue(term, out parent) || parent.Equals(term)) return term;
                return wireParent[term] = findWireRoot(parent);
            };
            var wireIndex = 0;
            foreach (var wire in project.Wires ?? new List<SchematicWire>())
            {
                NodeItem fromItem, toItem;
                if (!byId.TryGetValue(wire.From.Id, out fromItem) || !byId.TryGetValue(wire.To.Id, out toItem)) continue;
                var ra = findWireRoot(wire.From);
                var rb = findWireRoot(wire.To);
                if (!ra.Equals(rb)) wireParent[ra] = rb;
                var netName = fromItem.Nets[wire.From.Pin];
                if (wire.Route != null && wire.Route.Count > 0)
                {
                    var pts = new List<PointF> { fromItem.Pin(wire.From.Pin) };
                    foreach (var wp in wire.Route) pts.Add(new PointF((float)wp.X, (float)wp.Y));
                    pts.Add(toItem.Pin(wire.To.Pin));
                    AppendOrthogonalSegments(pts, netName, segments);
                }
                else
                {
                    var routed = RouteGbEdge(Tuple.Create(fromItem, wire.From.Pin), Tuple.Create(toItem, wire.To.Pin), items, wireIndex);
                    for (var i = 1; i < routed.Length; i++)
                        segments.Add(Tuple.Create(routed[i - 1], routed[i], netName));
                }
                wireIndex++;
            }

            var terminals = items.SelectMany(item => Enumerable.Range(0, item.Nets.Length)
                .Select(pin => Tuple.Create(item, pin))).ToList();
            var netGroups = terminals.GroupBy(t => t.Item1.NamedNets[t.Item2])
                .Where(grp => !string.IsNullOrEmpty(grp.Key) && !grp.Key.StartsWith("n_", StringComparison.Ordinal) && grp.Count() > 1);

            var lane = 0;
            foreach (var grp in netGroups)
            {
                if (grp.Key == "0")
                {
                    if (hasExplicitWires) continue;
                    RouteGroundNet(grp.ToArray(), items, segments, extraGrounds);
                    continue;
                }
                var pins = grp.ToArray();
                var edges = BuildMst(pins, t => findWireRoot(new SchematicTerminal(t.Item1.Id, t.Item2)));
                if (edges.Count == 0) continue;
                foreach (var edge in edges)
                {
                    var routed = RouteGbEdge(edge.Item1, edge.Item2, items, lane);
                    for (var i = 1; i < routed.Length; i++)
                        segments.Add(Tuple.Create(routed[i - 1], routed[i], grp.Key));
                }
                lane++;
            }
        }

        private static void RouteGroundNet(Tuple<NodeItem, int>[] gndPins, List<NodeItem> items,
            List<Tuple<PointF, PointF, string>> segments, List<PointF> extraGrounds)
        {
            var pts = gndPins.Select(t => new { Term = t, Pt = t.Item1.Pin(t.Item2), Dir = t.Item1.Direction(t.Item2) }).ToArray();
            // Group horizontal-facing ground pins by vertical bus column (e.g., 3-phase left-side sources / right-side loads)
            var horizPins = pts.Where(p => Math.Abs(p.Dir.X) > 0.5f).ToArray();
            var vertPins = pts.Where(p => Math.Abs(p.Dir.Y) > 0.5f).ToArray();

            foreach (var col in horizPins.GroupBy(p => (int)Math.Round(p.Pt.X / 16f)))
            {
                var ordered = col.OrderBy(p => p.Pt.Y).ToArray();
                var dirX = ordered[0].Dir.X >= 0 ? 1f : -1f;
                var busX = ordered[0].Pt.X + dirX * 16f;
                var minY = ordered.First().Pt.Y;
                var maxY = ordered.Last().Pt.Y;
                foreach (var p in ordered)
                    segments.Add(Tuple.Create(p.Pt, new PointF(busX, p.Pt.Y), "0"));
                if (maxY > minY + 0.5f)
                    segments.Add(Tuple.Create(new PointF(busX, minY), new PointF(busX, maxY), "0"));
                var gndY = maxY + 20f;
                segments.Add(Tuple.Create(new PointF(busX, maxY), new PointF(busX, gndY - 14f), "0"));
                extraGrounds.Add(new PointF(busX, gndY));
            }

            if (vertPins.Length > 0)
            {
                var ordered = vertPins.OrderBy(p => p.Pt.X).ToArray();
                var busY = ordered.Max(p => p.Pt.Y);
                // Check if all pins are already on busY or drop down cleanly
                foreach (var p in ordered)
                    if (Math.Abs(p.Pt.Y - busY) > 0.5f)
                        segments.Add(Tuple.Create(p.Pt, new PointF(p.Pt.X, busY), "0"));
                if (ordered.Length > 1)
                    segments.Add(Tuple.Create(new PointF(ordered.First().Pt.X, busY), new PointF(ordered.Last().Pt.X, busY), "0"));
                var midAnchor = ordered[ordered.Length / 2].Pt.X;
                var gndY = busY + 24f;
                segments.Add(Tuple.Create(new PointF(midAnchor, busY), new PointF(midAnchor, gndY - 14f), "0"));
                extraGrounds.Add(new PointF(midAnchor, gndY));
            }
        }

        private static List<Tuple<Tuple<NodeItem, int>, Tuple<NodeItem, int>>> BuildMst(
            Tuple<NodeItem, int>[] pins, Func<Tuple<NodeItem, int>, SchematicTerminal> componentOf = null)
        {
            var result = new List<Tuple<Tuple<NodeItem, int>, Tuple<NodeItem, int>>>();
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
                int bestFrom = -1, bestTo = -1;
                var bestDist = float.MaxValue;
                for (var i = 0; i < pins.Length; i++)
                {
                    if (!used[i]) continue;
                    var pi = pins[i].Item1.Pin(pins[i].Item2);
                    for (var j = 0; j < pins.Length; j++)
                    {
                        if (used[j]) continue;
                        var pj = pins[j].Item1.Pin(pins[j].Item2);
                        var d = Math.Abs(pi.X - pj.X) + Math.Abs(pi.Y - pj.Y);
                        if (d < bestDist) { bestDist = d; bestFrom = i; bestTo = j; }
                    }
                }
                if (bestTo < 0) break;
                markComponent(bestTo);
                result.Add(Tuple.Create(pins[bestFrom], pins[bestTo]));
            }
            return result;
        }

        private static PointF[] RouteGbEdge(Tuple<NodeItem, int> start, Tuple<NodeItem, int> end, List<NodeItem> items, int lane)
        {
            var a = start.Item1.Pin(start.Item2);
            var b = end.Item1.Pin(end.Item2);
            var wireNet = start.Item1.Nets[start.Item2];
            var bodyObstacles = items.Where(i => !i.IsJunction && !i.IsGround)
                .Select(i => RectangleF.Inflate(i.BodyRect(), (i == start.Item1 || i == end.Item1) ? 2f : 6f, (i == start.Item1 || i == end.Item1) ? 2f : 6f))
                .ToList();
            var strictList = new List<RectangleF>(bodyObstacles);
            foreach (var item in items)
            {
                for (var p = 0; p < item.Nets.Length; p++)
                {
                    if ((item == start.Item1 && p == start.Item2) || (item == end.Item1 && p == end.Item2)) continue;
                    if (string.Equals(item.Nets[p], wireNet, StringComparison.OrdinalIgnoreCase)) continue;
                    var pt = item.Pin(p);
                    strictList.Add(new RectangleF(pt.X - 4f, pt.Y - 4f, 8f, 8f));
                }
            }
            var strictObs = strictList.ToArray();
            var obstacles = bodyObstacles.ToArray();

            if (Math.Abs(a.X - b.X) < 1f || Math.Abs(a.Y - b.Y) < 1f)
            {
                var straight = new[] { a, b };
                if (!HitsAny(straight, strictObs)) return straight;
            }

            var d1 = (start.Item1.IsGround || start.Item1.IsJunction) ? PointF.Empty : start.Item1.Direction(start.Item2);
            var d2 = (end.Item1.IsGround || end.Item1.IsJunction) ? PointF.Empty : end.Item1.Direction(end.Item2);
            var candidates = new List<PointF[]>();
            var cHv = new PointF(b.X, a.Y);
            if (d1.X * (cHv.X - a.X) >= 0 && d2.Y * (cHv.Y - b.Y) >= 0)
                candidates.Add(new[] { a, cHv, b });
            var cVh = new PointF(a.X, b.Y);
            if (d1.Y * (cVh.Y - a.Y) >= 0 && d2.X * (cVh.X - b.X) >= 0)
                candidates.Add(new[] { a, cVh, b });
            var cleanL = candidates.FirstOrDefault(c => !HitsAny(c, strictObs));
            if (cleanL != null) return cleanL;

            var exit = new PointF(a.X + d1.X * 14f, a.Y + d1.Y * 14f);
            var entry = new PointF(b.X + d2.X * 14f, b.Y + d2.Y * 14f);
            var laneOffset = 14f + (lane % 5) * 12f;
            var rows = obstacles.SelectMany(o => new[] { o.Top - laneOffset, o.Bottom + laneOffset })
                .Concat(new[] { exit.Y, entry.Y, (exit.Y + entry.Y) * 0.5f });
            var cols = obstacles.SelectMany(o => new[] { o.Left - laneOffset, o.Right + laneOffset })
                .Concat(new[] { exit.X, entry.X, (exit.X + entry.X) * 0.5f });
            var zAll = rows.Select(y => new[] { a, exit, new PointF(exit.X, y), new PointF(entry.X, y), entry, b })
                .Concat(cols.Select(x => new[] { a, exit, new PointF(x, exit.Y), new PointF(x, entry.Y), entry, b }))
                .ToList();
            var zStrict = zAll.Where(c => !HitsAny(c, strictObs))
                .OrderBy(c => Enumerable.Range(1, c.Length - 1).Sum(k => Math.Abs(c[k].X - c[k - 1].X) + Math.Abs(c[k].Y - c[k - 1].Y)))
                .FirstOrDefault();
            if (zStrict != null) return zStrict;
            var zCandidates = zAll.Where(c => !HitsAny(c, obstacles))
                .OrderBy(c => Enumerable.Range(1, c.Length - 1).Sum(k => Math.Abs(c[k].X - c[k - 1].X) + Math.Abs(c[k].Y - c[k - 1].Y)))
                .FirstOrDefault();
            return zCandidates ?? new[] { a, cHv, b };
        }

        private static bool HitsAny(PointF[] path, RectangleF[] obstacles)
        {
            for (var i = 1; i < path.Length; i++)
            {
                var p1 = path[i - 1];
                var p2 = path[i];
                if (obstacles.Any(box => Math.Max(p1.X, p2.X) >= box.Left && Math.Min(p1.X, p2.X) <= box.Right &&
                    Math.Max(p1.Y, p2.Y) >= box.Top && Math.Min(p1.Y, p2.Y) <= box.Bottom))
                    return true;
            }
            return false;
        }

        private static void AppendOrthogonalSegments(List<PointF> points, string net, List<Tuple<PointF, PointF, string>> segments)
        {
            for (var i = 1; i < points.Count; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                if (Math.Abs(a.X - b.X) < 1f || Math.Abs(a.Y - b.Y) < 1f)
                    segments.Add(Tuple.Create(a, b, net));
                else
                {
                    var mid = new PointF(b.X, a.Y);
                    segments.Add(Tuple.Create(a, mid, net));
                    segments.Add(Tuple.Create(mid, b, net));
                }
            }
        }

        private static void DrawGbJunctionDots(Graphics g, Brush ink, List<NodeItem> items, List<Tuple<PointF, PointF, string>> segments)
        {
            var degree = new Dictionary<Tuple<int, int, string>, int>();
            Action<PointF, string> inc = (pt, net) =>
            {
                var k = Tuple.Create((int)Math.Round(pt.X), (int)Math.Round(pt.Y), net ?? "");
                degree[k] = (degree.ContainsKey(k) ? degree[k] : 0) + 1;
            };
            foreach (var item in items.Where(i => !i.IsJunction && !i.IsGround))
            {
                for (var p = 0; p < item.Nets.Length; p++)
                    inc(item.Pin(p), item.NamedNets[p] == "0" ? "0" : item.Nets[p]);
            }
            foreach (var s in segments)
            {
                if (Math.Abs(s.Item1.X - s.Item2.X) < 0.5f && Math.Abs(s.Item1.Y - s.Item2.Y) < 0.5f) continue;
                inc(s.Item1, s.Item3);
                inc(s.Item2, s.Item3);
            }
            foreach (var s in segments)
            {
                foreach (var other in segments)
                {
                    if (!string.Equals(s.Item3, other.Item3, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var pt in new[] { other.Item1, other.Item2 })
                    {
                        var onV = Math.Abs(s.Item1.X - s.Item2.X) < 1f && Math.Abs(pt.X - s.Item1.X) < 1f &&
                            pt.Y > Math.Min(s.Item1.Y, s.Item2.Y) + 1f && pt.Y < Math.Max(s.Item1.Y, s.Item2.Y) - 1f;
                        var onH = Math.Abs(s.Item1.Y - s.Item2.Y) < 1f && Math.Abs(pt.Y - s.Item1.Y) < 1f &&
                            pt.X > Math.Min(s.Item1.X, s.Item2.X) + 1f && pt.X < Math.Max(s.Item1.X, s.Item2.X) - 1f;
                        if (onV || onH)
                        {
                            var k = Tuple.Create((int)Math.Round(pt.X), (int)Math.Round(pt.Y), s.Item3 ?? "");
                            degree[k] = Math.Max(degree.ContainsKey(k) ? degree[k] : 0, 3);
                        }
                    }
                }
            }
            foreach (var kv in degree.Where(entry => entry.Value >= 3))
                g.FillEllipse(ink, kv.Key.Item1 - 3.2f, kv.Key.Item2 - 3.2f, 6.4f, 6.4f);
        }

        private static RectangleF MeasureLabelBox(Graphics g, NodeItem item, List<NodeItem> allItems, Font nameFont, Font valFont)
        {
            var lines = (item.Label ?? "").Split('\n');
            var nameSz = g.MeasureString(item.Name, nameFont);
            var lineH = g.MeasureString("Ag", valFont).Height;
            var maxValW = lines.Length > 0 ? lines.Max(l => g.MeasureString(l, valFont).Width) : 0f;
            var blockW = Math.Max(nameSz.Width, maxValW);
            var body = item.BodyRect();
            if (item.IsVertical)
            {
                var totalH = nameSz.Height + lines.Length * lineH;
                var rightBox = new RectangleF(body.Right + 6f, item.Center.Y - totalH * 0.5f, blockW, totalH);
                var rightHit = allItems.Any(o => o != item && !o.IsJunction && !o.IsGround &&
                    RectangleF.Inflate(o.BodyRect(), 6f, 6f).IntersectsWith(rightBox));
                return rightHit
                    ? new RectangleF(body.Left - blockW - 6f, item.Center.Y - totalH * 0.5f, blockW, totalH)
                    : rightBox;
            }
            var topY = body.Top - nameSz.Height - 4f;
            var botY = body.Bottom + 4f + lines.Length * lineH;
            return new RectangleF(item.Center.X - blockW * 0.5f, topY, blockW, botY - topY);
        }

        private static List<NodeItem> BuildItems(Project project, Dictionary<SchematicTerminal, string> resolved)
        {
            var list = new List<NodeItem>();
            for (var i = 0; i < project.Parts.Count; i++)
            {
                var p = project.Parts[i];
                var cx = p.X.HasValue ? (float)p.X.Value : 120f + (i % 3) * 180f;
                var cy = p.Y.HasValue ? (float)p.Y.Value : 100f + (i / 3) * 120f;
                var label = FormatValue(p);
                list.Add(new NodeItem
                {
                    Id = p.Id,
                    Kind = p.Kind,
                    Name = p.Designator,
                    Label = label,
                    Center = new PointF(cx, cy),
                    Rotation = p.Rotation,
                    Nets = Enumerable.Range(0, Circuit.PinCount(p.Kind)).Select(pin => resolved[new SchematicTerminal(p.Id, pin)]).ToArray(),
                    NamedNets = Enumerable.Range(0, Circuit.PinCount(p.Kind)).Select(pin => Circuit.Net(p.GetNet(pin))).ToArray()
                });
            }
            foreach (var gnd in project.Grounds ?? new List<GroundSymbol>())
            {
                list.Add(new NodeItem
                {
                    Id = gnd.Id,
                    Kind = "ground",
                    Name = "GND",
                    Center = new PointF((float)gnd.X, (float)gnd.Y),
                    IsGround = true,
                    Nets = new[] { "0" },
                    NamedNets = new[] { "0" }
                });
            }
            foreach (var j in project.Junctions ?? new List<WireJunction>())
            {
                list.Add(new NodeItem
                {
                    Id = j.Id,
                    Kind = "junction",
                    Center = new PointF((float)j.X, (float)j.Y),
                    IsJunction = true,
                    Nets = new[] { resolved[new SchematicTerminal(j.Id, 0)] },
                    NamedNets = new[] { "" }
                });
            }
            foreach (var inst in project.Oscilloscopes ?? new List<SchematicInstrument>())
            {
                var kind = inst.EffectiveKind;
                var pins = Enumerable.Range(0, inst.PinCount).Select(pin => resolved[new SchematicTerminal(inst.Id, pin)]).ToArray();
                list.Add(new NodeItem
                {
                    Id = inst.Id,
                    Kind = kind,
                    Name = SchematicInstrument.Label(kind),
                    Center = new PointF((float)inst.X, (float)inst.Y),
                    Rotation = inst.Rotation,
                    IsInstrument = true,
                    Nets = pins,
                    NamedNets = Enumerable.Repeat("", pins.Length).ToArray()
                });
            }
            return list;
        }

        private static string FormatValue(Part p)
        {
            if (p.Kind == Circuit.Sine)
            {
                var rms = Math.Abs(p.Value) / Math.Sqrt(2);
                return FormatSi(p.Value, "Vpk") + " (" + FormatSi(rms, "V") + ")\n" +
                    FormatSi(p.EffectiveFrequencyHz, "Hz") + " ∠" + p.PhaseDegrees.ToString("G4", CultureInfo.InvariantCulture) + "°";
            }
            if (p.Kind == Circuit.ManualSwitch) return p.Value == 0 ? "断开" : "闭合";
            return FormatSi(p.Value, Circuit.Unit(p.Kind));
        }

        private static string FormatSi(double value, string unit)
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

        private static void DrawGroundSymbol(Graphics g, Pen pen, float x, float y)
        {
            g.DrawLine(pen, x, y - 14f, x, y);
            g.DrawLine(pen, x - 12f, y, x + 12f, y);
            g.DrawLine(pen, x - 8f, y + 4.5f, x + 8f, y + 4.5f);
            g.DrawLine(pen, x - 4f, y + 9f, x + 4f, y + 9f);
        }

        private static void DrawGbSymbol(Graphics g, Pen pen, Pen thin, Brush ink, Font nameFont, Font valFont, Font pinFont, NodeItem item, RectangleF labelBox)
        {
            var isCircledSource = !item.IsInstrument &&
                (item.Kind == Circuit.Voltage || item.Kind == Circuit.Battery || item.Kind == Circuit.Pulse || item.Kind == Circuit.Sine);

            if (isCircledSource)
            {
                var cx = item.Center.X;
                var cy = item.Center.Y;
                const float r = 15f;
                var d0 = item.Direction(0);
                var d1 = item.Direction(1);
                g.DrawLine(pen, item.Pin(0), new PointF(cx + d0.X * r, cy + d0.Y * r));
                g.DrawLine(pen, item.Pin(1), new PointF(cx + d1.X * r, cy + d1.Y * r));
                g.FillEllipse(Brushes.White, cx - r, cy - r, r * 2, r * 2);
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                if (item.Kind == Circuit.Voltage || item.Kind == Circuit.Battery)
                {
                    // Upright + and - inside the circle along pin 0 (+) and pin 1 (-) directions
                    var px = cx + d0.X * 7.2f;
                    var py = cy + d0.Y * 7.2f;
                    var nx = cx + d1.X * 7.2f;
                    var ny = cy + d1.Y * 7.2f;
                    g.DrawLine(thin, px - 3.5f, py, px + 3.5f, py);
                    g.DrawLine(thin, px, py - 3.5f, px, py + 3.5f);
                    g.DrawLine(thin, nx - 3.5f, ny, nx + 3.5f, ny);
                }
                else
                {
                    if (item.Kind == Circuit.Sine)
                        g.DrawBezier(thin, new PointF(cx - 8.5f, cy), new PointF(cx - 4f, cy - 10f), new PointF(cx + 4f, cy + 10f), new PointF(cx + 8.5f, cy));
                    else
                        g.DrawLines(thin, new[] { new PointF(cx - 8.5f, cy + 4f), new PointF(cx - 4.5f, cy + 4f),
                            new PointF(cx - 4.5f, cy - 4f), new PointF(cx + 4.5f, cy - 4f),
                            new PointF(cx + 4.5f, cy + 4f), new PointF(cx + 8.5f, cy + 4f) });
                    // Upright + and - outside the circle along terminal sides
                    var ox = item.IsVertical ? -11f : 0f;
                    var oy = item.IsVertical ? 0f : -11f;
                    var px = cx + d0.X * 22f + ox;
                    var py = cy + d0.Y * 22f + oy;
                    var nx = cx + d1.X * 22f + ox;
                    var ny = cy + d1.Y * 22f + oy;
                    g.DrawLine(thin, px - 3.2f, py, px + 3.2f, py);
                    g.DrawLine(thin, px, py - 3.2f, px, py + 3.2f);
                    g.DrawLine(thin, nx - 3.2f, ny, nx + 3.2f, ny);
                }
                DrawGbLabel(g, nameFont, valFont, ink, item, labelBox);
                return;
            }

            var saved = g.Save();
            g.TranslateTransform(item.Center.X, item.Center.Y);
            var rot = ((item.Rotation % 4) + 4) % 4;
            g.RotateTransform(rot * 90f);

            if (item.IsInstrument)
            {
                if (item.Kind == SchematicInstrument.Scope)
                {
                    g.FillRectangle(Brushes.White, -24, -24, 48, 48);
                    g.DrawRectangle(pen, -24, -24, 48, 48);
                    foreach (var py in new[] { -18f, -6f, 6f, 18f }) g.DrawLine(pen, -34, py, -24, py);
                    g.DrawString("OSC", pinFont, ink, -16, -7);
                }
                else
                {
                    g.DrawLine(pen, -28, 0, -14, 0);
                    g.DrawLine(pen, 14, 0, 28, 0);
                    g.FillEllipse(Brushes.White, -14, -14, 28, 28);
                    g.DrawEllipse(pen, -14, -14, 28, 28);
                    var ch = item.Kind == SchematicInstrument.Ammeter ? "A" : "V";
                    g.DrawString(ch, nameFont, ink, -6, -8);
                }
                g.Restore(saved);
                return;
            }

            // Standard 2-terminal GB/T 4728 symbols (pins at -48,0 and +48,0)
            switch (item.Kind)
            {
                case Circuit.Resistor:
                case Circuit.NtcThermistor:
                case Circuit.PlatinumRtd:
                    g.DrawLine(pen, -48, 0, -18, 0);
                    g.DrawLine(pen, 18, 0, 48, 0);
                    g.FillRectangle(Brushes.White, -18, -6.5f, 36, 13);
                    g.DrawRectangle(pen, -18, -6.5f, 36, 13);
                    if (item.Kind != Circuit.Resistor)
                        g.DrawLine(thin, -11, 10, 11, -10);
                    break;

                case Circuit.Capacitor:
                case Circuit.PolarizedCapacitor:
                    g.DrawLine(pen, -48, 0, -4, 0);
                    g.DrawLine(pen, 4, 0, 48, 0);
                    g.DrawLine(pen, -4, -13, -4, 13);
                    g.DrawLine(pen, 4, -13, 4, 13);
                    if (item.Kind == Circuit.PolarizedCapacitor)
                    {
                        g.DrawLine(thin, -16, -10, -10, -10);
                        g.DrawLine(thin, -13, -13, -13, -7);
                    }
                    break;

                case Circuit.Inductor:
                    g.DrawLine(pen, -48, 0, -18, 0);
                    g.DrawLine(pen, 18, 0, 48, 0);
                    g.FillRectangle(Brushes.White, -18, -6, 36, 12);
                    for (var i = 0; i < 4; i++)
                        g.DrawArc(pen, -18f + i * 9f, -5.5f, 9f, 11f, 180, 180);
                    break;

                case Circuit.CurrentSource:
                    g.DrawLine(pen, -48, 0, -15, 0);
                    g.DrawLine(pen, 15, 0, 48, 0);
                    g.FillEllipse(Brushes.White, -15, -15, 30, 30);
                    g.DrawEllipse(pen, -15, -15, 30, 30);
                    // SPICE convention: current flows from pin 0 (+ / -X) to pin 1 (- / +X)
                    g.DrawLine(thin, -8, 0, 8, 0);
                    g.FillPolygon(ink, new[] { new PointF(10, 0), new PointF(3, -3.5f), new PointF(3, 3.5f) });
                    break;

                case Circuit.ManualSwitch:
                case Circuit.PhotoSwitch:
                case Circuit.ThermalSwitch:
                    g.DrawLine(pen, -48, 0, -10, 0);
                    g.DrawLine(pen, 10, 0, 48, 0);
                    g.DrawLine(pen, -10, 0, 10, -10);
                    g.FillEllipse(ink, -12, -2, 4, 4);
                    g.FillEllipse(ink, 8, -2, 4, 4);
                    break;

                case Circuit.Vcvs:
                case Circuit.Vccs:
                {
                    // GB/T 4728 / 《电路（第六版）》菱形受控源符号
                    g.DrawLine(pen, -28, -12, -16, -12); g.DrawLine(pen, -16, -12, -16, 0);
                    g.DrawLine(pen, -28, 12, -16, 12); g.DrawLine(pen, -16, 12, -16, 0);
                    g.DrawLine(thin, 28, -12, 16, -12); g.DrawLine(thin, 28, 12, 16, 12);
                    var diamond = new[] { new PointF(0, -16), new PointF(16, 0), new PointF(0, 16), new PointF(-16, 0) };
                    g.FillPolygon(Brushes.White, diamond);
                    g.DrawPolygon(pen, diamond);
                    if (item.Kind == Circuit.Vcvs)
                    {
                        g.DrawLine(thin, -3, -7, 3, -7); g.DrawLine(thin, 0, -10, 0, -4);
                        g.DrawLine(thin, -3, 7, 3, 7);
                    }
                    else
                    {
                        g.DrawLine(thin, 0, 8, 0, -8);
                        g.FillPolygon(ink, new[] { new PointF(0, -10), new PointF(-3.5f, -3), new PointF(3.5f, -3) });
                    }
                    break;
                }

                case Circuit.OpAmp:
                {
                    // GB/T 4728 三角形运算放大器
                    g.DrawLine(pen, -28, -10, -16, -10);
                    g.DrawLine(pen, -28, 10, -16, 10);
                    g.DrawLine(pen, 18, 0, 28, 0);
                    var tri = new[] { new PointF(-16, -20), new PointF(-16, 20), new PointF(18, 0) };
                    g.FillPolygon(Brushes.White, tri);
                    g.DrawPolygon(pen, tri);
                    g.DrawLine(thin, -12, -10, -6, -10); g.DrawLine(thin, -9, -13, -9, -7);
                    g.DrawLine(thin, -12, 10, -6, 10);
                    break;
                }

                case Circuit.BjtNpn:
                {
                    // GB/T 4728 NPN 三极管
                    g.FillEllipse(Brushes.White, -16, -16, 32, 32);
                    g.DrawEllipse(thin, -16, -16, 32, 32);
                    g.DrawLine(pen, -26, 0, -5, 0);
                    g.DrawLine(pen, -5, -10, -5, 10);
                    g.DrawLine(pen, -5, -5, 14, -15); g.DrawLine(pen, 14, -15, 14, -24);
                    g.DrawLine(pen, -5, 5, 14, 15); g.DrawLine(pen, 14, 15, 14, 24);
                    g.FillPolygon(ink, new[] { new PointF(11, 13.5f), new PointF(3.5f, 12.5f), new PointF(6.5f, 7.5f) });
                    break;
                }

                case Circuit.Transformer:
                {
                    // GB/T 4728 / 《电路（第六版）》双绕组理想变压器（含双铁芯与同名端黑点 ·）
                    g.DrawLine(pen, -28, -12, -14, -12); g.DrawLine(pen, -28, 12, -14, 12);
                    g.DrawLine(pen, 28, -12, 14, -12); g.DrawLine(pen, 28, 12, 14, 12);
                    for (var i = 0; i < 3; i++)
                    {
                        g.DrawArc(pen, -18f, -12f + i * 8f, 9f, 8f, -90, 180);
                        g.DrawArc(pen, 9f, -12f + i * 8f, 9f, 8f, 90, 180);
                    }
                    g.DrawLine(thin, -2.5f, -14, -2.5f, 14);
                    g.DrawLine(thin, 2.5f, -14, 2.5f, 14);
                    g.FillEllipse(ink, -19f, -16f, 4f, 4f);
                    g.FillEllipse(ink, 15f, -16f, 4f, 4f);
                    break;
                }

                default:
                    if (Circuit.IsDiode(item.Kind))
                    {
                        g.DrawLine(pen, -48, 0, -8, 0);
                        g.DrawLine(pen, 8, 0, 48, 0);
                        g.DrawPolygon(pen, new[] { new PointF(-8, -9), new PointF(-8, 9), new PointF(8, 0) });
                        g.DrawLine(pen, 8, -9, 8, 9);
                    }
                    else
                    {
                        g.DrawLine(pen, -48, 0, -18, 0);
                        g.DrawLine(pen, 18, 0, 48, 0);
                        g.FillRectangle(Brushes.White, -18, -10, 36, 20);
                        g.DrawRectangle(pen, -18, -10, 36, 20);
                    }
                    break;
            }

            g.Restore(saved);
            DrawGbLabel(g, nameFont, valFont, ink, item, labelBox);
        }

        private static void DrawGbLabel(Graphics g, Font nameFont, Font valFont, Brush ink, NodeItem item, RectangleF labelBox)
        {
            var lines = (item.Label ?? "").Split('\n');
            var nameSz = g.MeasureString(item.Name, nameFont);
            var lineH = g.MeasureString("Ag", valFont).Height;
            var body = item.BodyRect();
            if (item.IsVertical)
            {
                var x = labelBox.Width > 0 ? labelBox.Left : body.Right + 6f;
                var y = labelBox.Height > 0 ? labelBox.Top : item.Center.Y - (nameSz.Height + lines.Length * lineH) * 0.5f;
                g.DrawString(item.Name, nameFont, ink, x, y);
                y += nameSz.Height;
                foreach (var line in lines)
                {
                    g.DrawString(line, valFont, ink, x, y);
                    y += lineH;
                }
            }
            else
            {
                g.DrawString(item.Name, nameFont, ink, item.Center.X - nameSz.Width * 0.5f, body.Top - nameSz.Height - 4f);
                var y = body.Bottom + 4f;
                foreach (var line in lines)
                {
                    var lw = g.MeasureString(line, valFont).Width;
                    g.DrawString(line, valFont, ink, item.Center.X - lw * 0.5f, y);
                    y += lineH;
                }
            }
        }
    }
}
