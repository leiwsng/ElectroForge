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
                return Rotate(index == 0 ? new PointF(-32f, 0) : new PointF(32f, 0));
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

                float scale = 2.0f;
                PointF offset = new PointF(margin, titleHeight + margin);
                if (items.Count > 0)
                {
                    var minX = items.Min(i => i.Center.X) - 76f;
                    var minY = items.Min(i => i.Center.Y) - 64f;
                    var maxX = items.Max(i => i.Center.X) + 76f;
                    var maxY = items.Max(i => i.Center.Y) + 64f;
                    var spanW = Math.Max(220f, maxX - minX);
                    var spanH = Math.Max(160f, maxY - minY);
                    var availW = width - margin * 2;
                    var availH = height - titleHeight - footerHeight - margin * 2;
                    scale = Math.Max(0.8f, Math.Min(3.2f, Math.Min(availW / spanW, availH / spanH)));
                    offset = new PointF(
                        margin + (availW - spanW * scale) * 0.5f - minX * scale,
                        titleHeight + margin + (availH - spanH * scale) * 0.5f - minY * scale);
                }

                // Header & textbook frame
                using (var framePen = new Pen(Color.FromArgb(203, 213, 225), 1.5f))
                using (var titleFont = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold))
                using (var subFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular))
                using (var ink = new SolidBrush(Color.Black))
                using (var muted = new SolidBrush(Color.FromArgb(71, 85, 105)))
                {
                    g.DrawRectangle(framePen, 16, 16, width - 32, height - 32);
                    g.DrawString("电路原理图：" + (project.Name ?? "未命名工程"), titleFont, ink, 34, 26);
                    g.DrawString("符号规范：GB/T 4728 · 参考《电路（第六版）》", subFont, muted, width - 390, 32);
                    g.DrawLine(framePen, 16, titleHeight, width - 16, titleHeight);
                    g.DrawLine(framePen, 16, height - footerHeight, width - 16, height - footerHeight);
                    g.DrawString("ElectroForge · 实心圆点表示电气连接节点；0 表示参考地；正弦源标注峰值/有效值/频率/初相位。",
                        subFont, muted, 34, height - footerHeight + 13);
                }

                var state = g.Save();
                g.TranslateTransform(offset.X, offset.Y);
                g.ScaleTransform(scale, scale);

                using (var wirePen = new Pen(Color.Black, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var symPen = new Pen(Color.Black, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var thinPen = new Pen(Color.Black, 1.3f))
                using (var ink = new SolidBrush(Color.Black))
                using (var nameFont = new Font("Times New Roman", 10.5f, FontStyle.Bold))
                using (var valFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
                using (var pinFont = new Font("Times New Roman", 9f, FontStyle.Bold))
                {
                    // 1. Draw explicit schematic wires
                    foreach (var wire in project.Wires ?? new List<SchematicWire>())
                    {
                        NodeItem fromItem, toItem;
                        if (!byId.TryGetValue(wire.From.Id, out fromItem) || !byId.TryGetValue(wire.To.Id, out toItem)) continue;
                        var pts = new List<PointF> { fromItem.Pin(wire.From.Pin) };
                        if (wire.Route != null)
                            foreach (var wp in wire.Route) pts.Add(new PointF((float)wp.X, (float)wp.Y));
                        pts.Add(toItem.Pin(wire.To.Pin));
                        DrawOrthogonalPolyline(g, wirePen, pts);
                    }

                    // 2. Draw named-net implicit connections (for net-based schematics without explicit wires)
                    var terminals = items.SelectMany(item => Enumerable.Range(0, item.Nets.Length)
                        .Select(pin => Tuple.Create(item, pin))).ToList();
                    var netGroups = terminals.GroupBy(t => t.Item1.NamedNets[t.Item2])
                        .Where(grp => !string.IsNullOrEmpty(grp.Key) && !grp.Key.StartsWith("n_", StringComparison.Ordinal) && grp.Count() > 1);
                    var hasExplicitWires = project.Wires != null && project.Wires.Count > 0;
                    foreach (var grp in netGroups)
                    {
                        if (grp.Key == "0" && hasExplicitWires) continue;
                        var ordered = grp.OrderBy(t => t.Item1.Pin(t.Item2).X).ThenBy(t => t.Item1.Pin(t.Item2).Y).ToArray();
                        for (var i = 1; i < ordered.Length; i++)
                        {
                            var p1 = ordered[i - 1].Item1.Pin(ordered[i - 1].Item2);
                            var p2 = ordered[i].Item1.Pin(ordered[i].Item2);
                            DrawOrthogonalPolyline(g, wirePen, new List<PointF> { p1, p2 });
                        }
                        if (grp.Key == "0")
                        {
                            var lowest = ordered.OrderByDescending(t => t.Item1.Pin(t.Item2).Y).First();
                            var gp = lowest.Item1.Pin(lowest.Item2);
                            DrawGroundSymbol(g, symPen, gp.X, gp.Y + 14f);
                            g.DrawLine(wirePen, gp.X, gp.Y, gp.X, gp.Y + 14f);
                        }
                    }

                    // 3. Draw junction dots where >= 3 connections meet or explicit WireJunction exists
                    foreach (var item in items.Where(i => i.IsJunction))
                        g.FillEllipse(ink, item.Center.X - 3.2f, item.Center.Y - 3.2f, 6.4f, 6.4f);

                    var pinDegree = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var wire in project.Wires ?? new List<SchematicWire>())
                    {
                        var k1 = wire.From.Id + ":" + wire.From.Pin;
                        var k2 = wire.To.Id + ":" + wire.To.Pin;
                        pinDegree[k1] = (pinDegree.ContainsKey(k1) ? pinDegree[k1] : 0) + 1;
                        pinDegree[k2] = (pinDegree.ContainsKey(k2) ? pinDegree[k2] : 0) + 1;
                    }
                    foreach (var entry in pinDegree.Where(kv => kv.Value >= 2))
                    {
                        var split = entry.Key.Split(':');
                        NodeItem owner;
                        if (byId.TryGetValue(split[0], out owner))
                        {
                            var pt = owner.Pin(int.Parse(split[1], CultureInfo.InvariantCulture));
                            g.FillEllipse(ink, pt.X - 3.0f, pt.Y - 3.0f, 6.0f, 6.0f);
                        }
                    }

                    // 4. Draw all GB/T 4728 component, ground, and instrument symbols
                    foreach (var item in items)
                    {
                        if (item.IsJunction) continue;
                        if (item.IsGround)
                        {
                            DrawGroundSymbol(g, symPen, item.Center.X, item.Center.Y);
                            continue;
                        }
                        DrawGbSymbol(g, symPen, thinPen, ink, nameFont, valFont, pinFont, item);
                    }
                }

                g.Restore(state);
                bitmap.Save(path, ImageFormat.Png);
            }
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
                return FormatSi(p.Value, "Vpk") + " (" + FormatSi(rms, "V") + ") " +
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

        private static void DrawOrthogonalPolyline(Graphics g, Pen pen, List<PointF> points)
        {
            for (var i = 1; i < points.Count; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                if (Math.Abs(a.X - b.X) < 1f || Math.Abs(a.Y - b.Y) < 1f)
                    g.DrawLine(pen, a, b);
                else
                {
                    var mid = new PointF(b.X, a.Y);
                    g.DrawLines(pen, new[] { a, mid, b });
                }
            }
        }

        private static void DrawGroundSymbol(Graphics g, Pen pen, float x, float y)
        {
            g.DrawLine(pen, x, y - 14f, x, y);
            g.DrawLine(pen, x - 12f, y, x + 12f, y);
            g.DrawLine(pen, x - 8f, y + 4.5f, x + 8f, y + 4.5f);
            g.DrawLine(pen, x - 4f, y + 9f, x + 4f, y + 9f);
        }

        private static void DrawGbSymbol(Graphics g, Pen pen, Pen thin, Brush ink, Font nameFont, Font valFont, Font pinFont, NodeItem item)
        {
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

            // Standard 2-terminal GB/T 4728 symbols (pins at -32,0 and +32,0)
            switch (item.Kind)
            {
                case Circuit.Resistor:
                case Circuit.NtcThermistor:
                case Circuit.PlatinumRtd:
                    g.DrawLine(pen, -32, 0, -16, 0);
                    g.DrawLine(pen, 16, 0, 32, 0);
                    g.FillRectangle(Brushes.White, -16, -6.5f, 32, 13);
                    g.DrawRectangle(pen, -16, -6.5f, 32, 13);
                    if (item.Kind != Circuit.Resistor)
                        g.DrawLine(thin, -10, 10, 10, -10);
                    break;

                case Circuit.Capacitor:
                case Circuit.PolarizedCapacitor:
                    g.DrawLine(pen, -32, 0, -4, 0);
                    g.DrawLine(pen, 4, 0, 32, 0);
                    g.DrawLine(pen, -4, -12, -4, 12);
                    g.DrawLine(pen, 4, -12, 4, 12);
                    if (item.Kind == Circuit.PolarizedCapacitor)
                        g.DrawString("+", pinFont, ink, -14, -16);
                    break;

                case Circuit.Inductor:
                    g.DrawLine(pen, -32, 0, -16, 0);
                    g.DrawLine(pen, 16, 0, 32, 0);
                    for (var i = 0; i < 4; i++)
                        g.DrawArc(pen, -16f + i * 8f, -5.5f, 8f, 11f, 180, 180);
                    break;

                case Circuit.Voltage:
                case Circuit.Battery:
                case Circuit.Pulse:
                    g.DrawLine(pen, -32, 0, -15, 0);
                    g.DrawLine(pen, 15, 0, 32, 0);
                    g.FillEllipse(Brushes.White, -15, -15, 30, 30);
                    g.DrawEllipse(pen, -15, -15, 30, 30);
                    // + on positive (-32) side, - on negative (+32) side
                    g.DrawLine(thin, -10, 0, -4, 0);
                    g.DrawLine(thin, -7, -3, -7, 3);
                    g.DrawLine(thin, 4, 0, 10, 0);
                    break;

                case Circuit.Sine:
                    g.DrawLine(pen, -32, 0, -15, 0);
                    g.DrawLine(pen, 15, 0, 32, 0);
                    g.FillEllipse(Brushes.White, -15, -15, 30, 30);
                    g.DrawEllipse(pen, -15, -15, 30, 30);
                    // Sine wave inside circle + polarity marks outside
                    g.DrawBezier(thin, new PointF(-8, 0), new PointF(-4, -9), new PointF(4, 9), new PointF(8, 0));
                    g.DrawString("+", pinFont, ink, -26, -15);
                    g.DrawString("−", pinFont, ink, 17, -15);
                    break;

                case Circuit.CurrentSource:
                    g.DrawLine(pen, -32, 0, -15, 0);
                    g.DrawLine(pen, 15, 0, 32, 0);
                    g.FillEllipse(Brushes.White, -15, -15, 30, 30);
                    g.DrawEllipse(pen, -15, -15, 30, 30);
                    g.DrawLine(thin, 8, 0, -8, 0);
                    g.FillPolygon(ink, new[] { new PointF(-10, 0), new PointF(-3, -3.5f), new PointF(-3, 3.5f) });
                    break;

                case Circuit.ManualSwitch:
                case Circuit.PhotoSwitch:
                case Circuit.ThermalSwitch:
                    g.DrawLine(pen, -32, 0, -10, 0);
                    g.DrawLine(pen, 10, 0, 32, 0);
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
                    // 同名端标记
                    g.FillEllipse(ink, -19f, -16f, 4f, 4f);
                    g.FillEllipse(ink, 15f, -16f, 4f, 4f);
                    break;
                }

                default:
                    if (Circuit.IsDiode(item.Kind))
                    {
                        g.DrawLine(pen, -32, 0, -8, 0);
                        g.DrawLine(pen, 8, 0, 32, 0);
                        g.DrawPolygon(pen, new[] { new PointF(-8, -9), new PointF(-8, 9), new PointF(8, 0) });
                        g.DrawLine(pen, 8, -9, 8, 9);
                    }
                    else
                    {
                        g.DrawLine(pen, -32, 0, -16, 0);
                        g.DrawLine(pen, 16, 0, 32, 0);
                        g.FillRectangle(Brushes.White, -16, -10, 32, 20);
                        g.DrawRectangle(pen, -16, -10, 32, 20);
                    }
                    break;
            }

            g.Restore(saved);

            // Upright textbook label next to symbol
            var vertical = rot == 1 || rot == 3;
            var lx = vertical ? item.Center.X + 20f : item.Center.X - 24f;
            var ly = vertical ? item.Center.Y - 14f : item.Center.Y - 30f;
            g.DrawString(item.Name, nameFont, ink, lx, ly);
            g.DrawString(item.Label, valFont, ink, lx, ly + 13f);
        }
    }
}
