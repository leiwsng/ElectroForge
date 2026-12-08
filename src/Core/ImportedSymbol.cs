using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    internal sealed class SymbolNode
    {
        public string Tag;
        public readonly List<string> Values = new List<string>();
        public readonly List<SymbolNode> Children = new List<SymbolNode>();
        public string Value(int index) { return index < Values.Count ? Values[index] : ""; }
        public SymbolNode Child(string tag) { return Children.FirstOrDefault(node => node.Tag == tag); }
        public double Number(int index)
        {
            double value;
            if (!double.TryParse(Value(index), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                !Circuit.Finite(value) || Math.Abs(value) > 10000) throw new InvalidDataException("KiCad 图元坐标无效。");
            return value;
        }
    }

    [DataContract]
    public sealed class SymbolStroke
    {
        [DataMember(Name = "shape")] public string Shape { get; set; }
        [DataMember(Name = "xy")] public double[] XY { get; set; }
        [DataMember(Name = "width")] public double Width { get; set; }
        [DataMember(Name = "fill")] public string Fill { get; set; }
        [DataMember(Name = "pinIndex", EmitDefaultValue = false)] public int PinIndex { get; set; }
        [DataMember(Name = "text", EmitDefaultValue = false)] public string Text { get; set; }
    }

    [DataContract]
    public sealed class ImportedSymbol
    {
        [DataMember(Name = "strokes")] public List<SymbolStroke> Strokes { get; set; }
        [DataMember(Name = "pinNumbers")] public string[] PinNumbers { get; set; }

        internal void Validate()
        {
            if (Strokes == null || Strokes.Count == 0 || Strokes.Count > 200 || PinNumbers == null ||
                PinNumbers.Length != 2 || PinNumbers[0] == PinNumbers[1] ||
                PinNumbers.Any(pin => string.IsNullOrWhiteSpace(pin) || pin.Length > 16 || pin.Any(char.IsControl)) ||
                Strokes.Any(stroke => stroke == null || stroke.XY == null || !Circuit.Finite(stroke.Width) ||
                    stroke.Width < 0 || stroke.Width > 128 || stroke.XY.Any(value => !Circuit.Finite(value) || Math.Abs(value) > 512) ||
                    stroke.PinIndex < 0 || stroke.PinIndex > 2 ||
                    (stroke.PinIndex > 0 && (stroke.Shape != "polyline" || stroke.XY.Length != 4)) || !ValidGeometry(stroke)))
                throw new InvalidDataException("外部符号图元或引脚数据无效。");
        }

        private static bool ValidGeometry(SymbolStroke stroke)
        {
            switch (stroke.Shape)
            {
                case "rectangle": return stroke.XY.Length == 4;
                case "polyline": return stroke.XY.Length >= 4 && stroke.XY.Length <= 512 && stroke.XY.Length % 2 == 0;
                case "arc": return stroke.XY.Length == 6;
                case "bezier": return stroke.XY.Length == 8;
                case "circle": return stroke.XY.Length == 4 && stroke.XY[2] > 0;
                case "text": return stroke.XY.Length == 4 && stroke.XY[2] > 0 && stroke.XY[3] > 0 &&
                    !string.IsNullOrWhiteSpace(stroke.Text) && stroke.Text.Length <= 80 && !stroke.Text.Any(char.IsControl);
                default: return false;
            }
        }

        /// <summary>General symbol preview in KiCad units, normalised to a 96×96 box.
        /// Unlike Read it accepts any pin count, so symbols without a simulation mapping
        /// can still be previewed and inspected in the library browser.</summary>
        internal static ImportedSymbol Preview(List<SymbolNode> body)
        {
            if (body == null) return null;
            var items = body.Where(unit => unit.Tag == "symbol" &&
                (unit.Value(0).EndsWith("_0_1", StringComparison.Ordinal) || unit.Value(0).EndsWith("_1_1", StringComparison.Ordinal) ||
                 unit.Value(0).EndsWith("_0_0", StringComparison.Ordinal) || unit.Value(0).EndsWith("_1_0", StringComparison.Ordinal)))
                .SelectMany(unit => unit.Children).ToList();
            if (items.Count == 0) return null;
            var strokes = new List<SymbolStroke>();
            var pins = new List<string>();
            foreach (var item in items)
            {
                var pinStroke = false;
                try
                {
                    double[] coordinates;
                    var shape = item.Tag;
                    switch (shape)
                    {
                        case "polyline":
                        case "bezier":
                            coordinates = item.Child("pts") == null ? null :
                                item.Child("pts").Children.SelectMany(node => new[] { node.Number(0), node.Number(1) }).ToArray();
                            break;
                        case "rectangle":
                        case "arc":
                            var corners = shape == "arc" ? new[] { "start", "mid", "end" } : new[] { "start", "end" };
                            coordinates = corners.SelectMany(tag => new[] { item.Child(tag).Number(0), item.Child(tag).Number(1) }).ToArray();
                            break;
                        case "circle":
                            coordinates = new[] { item.Child("center").Number(0), item.Child("center").Number(1), item.Child("radius").Number(0), 0d };
                            break;
                        case "text":
                            var size = item.Child("effects") == null || item.Child("effects").Child("font") == null ? null : item.Child("effects").Child("font").Child("size");
                            coordinates = new[] { item.Child("at").Number(0), item.Child("at").Number(1),
                                size == null ? 50 : size.Number(0), size == null ? 50 : size.Number(1) };
                            break;
                        case "pin":
                            var at = item.Child("at");
                            var angle = at.Number(2) * Math.PI / 180;
                            var lead = item.Child("length") == null ? 0 : item.Child("length").Number(0);
                            coordinates = new[] { at.Number(0), at.Number(1),
                                at.Number(0) + Math.Cos(angle) * lead, at.Number(1) + Math.Sin(angle) * lead };
                            if (item.Child("number") != null) pins.Add(item.Child("number").Value(0));
                            shape = "polyline";
                            pinStroke = true;
                            break;
                        default: continue;
                    }
                    if (coordinates == null || coordinates.Length < 4) continue;
                    var style = item.Child("stroke");
                    var width = style == null || style.Child("width") == null ? 0 : style.Child("width").Number(0);
                    var fill = item.Child("fill");
                    strokes.Add(new SymbolStroke { Shape = shape, XY = coordinates, Width = width, PinIndex = pinStroke ? 1 : 0,
                        Text = shape == "text" ? item.Value(0) : null,
                        Fill = fill == null || fill.Child("type") == null ? null : fill.Child("type").Value(0) });
                }
                catch (InvalidDataException) { }
            }
            if (strokes.Count == 0) return null;
            Normalise(strokes);
            return new ImportedSymbol { Strokes = strokes, PinNumbers = pins.ToArray() };
        }

        private static void Normalise(List<SymbolStroke> strokes)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            Action<double, double> include = (x, y) =>
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            };
            foreach (var stroke in strokes)
            {
                if (stroke.Shape == "circle" || stroke.Shape == "text") { include(stroke.XY[0], stroke.XY[1]); continue; }
                for (var index = 0; index + 1 < stroke.XY.Length; index += 2) include(stroke.XY[index], stroke.XY[index + 1]);
            }
            if (minX > maxX) return;
            var width = Math.Max(0.001, maxX - minX);
            var height = Math.Max(0.001, maxY - minY);
            var scale = 88 / Math.Max(width, height);
            var offsetX = 48 - (minX + maxX) / 2 * scale;
            var offsetY = 48 + (minY + maxY) / 2 * scale;
            foreach (var stroke in strokes)
            {
                if (stroke.Shape == "circle" || stroke.Shape == "text")
                {
                    stroke.XY[0] = stroke.XY[0] * scale + offsetX;
                    stroke.XY[1] = offsetY - stroke.XY[1] * scale;
                    if (stroke.XY.Length > 2) stroke.XY[2] *= scale;
                    if (stroke.XY.Length > 3) stroke.XY[3] *= scale;
                }
                else
                    for (var index = 0; index + 1 < stroke.XY.Length; index += 2)
                    {
                        stroke.XY[index] = stroke.XY[index] * scale + offsetX;
                        stroke.XY[index + 1] = offsetY - stroke.XY[index + 1] * scale;
                    }
                stroke.Width = Math.Max(0.8, stroke.Width * scale * 0.6);
            }
        }

        internal static ImportedSymbol Read(List<SymbolNode> body, string kind)
        {
            var items = body.Where(unit => unit.Tag == "symbol" &&
                (unit.Value(0).EndsWith("_0_1", StringComparison.Ordinal) || unit.Value(0).EndsWith("_1_1", StringComparison.Ordinal) ||
                 unit.Value(0).EndsWith("_0_0", StringComparison.Ordinal) || unit.Value(0).EndsWith("_1_0", StringComparison.Ordinal)))
                .SelectMany(unit => unit.Children).ToList();
            var pins = items.Where(item => item.Tag == "pin" && item.Value(1) == "line" && item.Child("at") != null &&
                item.Child("number") != null && item.Child("length") != null).OrderBy(item => item.Child("number").Value(0)).ToList();
            if (pins.Count != 2 || items.Count(item => item.Tag == "pin") != 2) return null;
            if (Circuit.IsDiode(kind))
            {
                var named = pins.ToDictionary(pin => pin.Child("number").Value(0),
                    pin => pin.Child("name") == null ? "" : pin.Child("name").Value(0), StringComparer.Ordinal);
                if (named.Values.Count(name => name == "A") != 1 || named.Values.Count(name => name == "K") != 1) return null;
                pins = pins.OrderBy(pin => named[pin.Child("number").Value(0)] == "A" ? 0 : 1).ToList();
            }
            var first = pins[0].Child("at");
            var last = pins[1].Child("at");
            var fx = first.Number(0);
            var fy = first.Number(1);
            var dx = last.Number(0) - fx;
            var dy = last.Number(1) - fy;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.1 || (Math.Abs(dx) > 0.001 && Math.Abs(dy) > 0.001)) return null;
            var scale = 96 / length;
            Func<double, double, double[]> map = (x, y) => new[] {
                ((x - fx) * dx + (y - fy) * dy) / length * scale - 48,
                ((x - fx) * dy - (y - fy) * dx) / length * scale
            };
            Func<SymbolNode, double[]> point = node => map(node.Number(0), node.Number(1));
            var result = new ImportedSymbol { Strokes = new List<SymbolStroke>(),
                PinNumbers = pins.Select(pin => pin.Child("number").Value(0)).ToArray() };
            foreach (var item in items)
            {
                double[] coordinates;
                var shape = item.Tag;
                switch (shape)
                {
                    case "polyline":
                    case "bezier":
                        coordinates = item.Child("pts").Children.SelectMany(point).ToArray();
                        break;
                    case "rectangle":
                    case "arc":
                        var corners = shape == "arc" ? new[] { "start", "mid", "end" } : new[] { "start", "end" };
                        coordinates = corners.SelectMany(tag => point(item.Child(tag))).ToArray();
                        break;
                    case "circle":
                        coordinates = point(item.Child("center")).Concat(new[] { item.Child("radius").Number(0) * scale, 0d }).ToArray();
                        break;
                    case "text":
                        var size = item.Child("effects").Child("font").Child("size");
                        coordinates = point(item.Child("at")).Concat(new[] { size.Number(0) * scale, size.Number(1) * scale }).ToArray();
                        break;
                    case "pin":
                        var at = item.Child("at");
                        var angle = at.Number(2) * Math.PI / 180;
                        var lead = item.Child("length").Number(0);
                        coordinates = point(at).Concat(map(at.Number(0) + Math.Cos(angle) * lead,
                            at.Number(1) + Math.Sin(angle) * lead)).ToArray();
                        shape = "polyline";
                        break;
                    default: return null;
                }
                var style = item.Child("stroke");
                var width = style == null || style.Child("width") == null ? 0 : style.Child("width").Number(0) * scale;
                var fill = item.Child("fill");
                result.Strokes.Add(new SymbolStroke { Shape = shape, XY = coordinates, Width = width,
                    Text = shape == "text" ? item.Value(0) : null,
                    Fill = fill == null || fill.Child("type") == null ? null : fill.Child("type").Value(0),
                    PinIndex = item.Tag == "pin" ? pins.IndexOf(item) + 1 : 0 });
            }
            if (kind == Circuit.Voltage || kind == Circuit.Pulse || kind == Circuit.Sine || kind == Circuit.CurrentSource)
                result.Strokes = result.Strokes.OrderBy(stroke => stroke.Fill == "background" ? 0 : 1).ToList();
            if (result.Strokes.Count <= 2) return null;
            result.Validate();
            return result;
        }
    }
}
