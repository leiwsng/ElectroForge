using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ElectroForge.Core
{
    // Export a self-contained KiCad schematic. Labels preserve the resolved electrical nets
    // even when the original drawing contains branches or module instances.
    public sealed class KiCadFormat
    {
        public void Save(string file, Project project)
        {
            Circuit.Validate(project, false);
            var parts = Devices.Expand(project);
            var root = Guid.NewGuid().ToString("D");
            var projectName = Path.GetFileNameWithoutExtension(file);
            var text = new StringBuilder();
            text.AppendLine("(kicad_sch (version 20231120) (generator \"electroforge\")");
            text.AppendLine("  (uuid " + root + ")");
            text.AppendLine("  (paper \"A0\")");
            text.AppendLine("  (lib_symbols");
            foreach (var group in parts.GroupBy(LibraryId))
            {
                var part = group.First();
                if (part.ImportedSymbol == null) SymbolDefinition(text, part.Kind);
                else ImportedDefinition(text, part);
            }
            text.AppendLine("  )");
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                // A regular grid prevents overlap between unrelated imported layouts.
                var x = 22 + (i % 5) * 74;
                var y = 24 + (i / 5) * 26;
                var value = Circuit.Label(part.Kind) + " " + Circuit.Number(part.Value) + " " + Circuit.Unit(part.Kind);
                text.AppendLine("  (symbol (lib_id " + Quote(LibraryId(part)) + ") (at " + Coordinates(x, y) + " 0) (unit 1)");
                text.AppendLine("    (in_bom yes) (on_board yes) (dnp no) (uuid " + Guid.NewGuid().ToString("D") + ")");
                Property(text, "Reference", part.Designator, x, y - 5);
                Property(text, "Value", value, x, y - 2);
                Property(text, "Footprint", "", x, y, true);
                foreach (var pin in part.ImportedSymbol == null ? new[] { "1", "2" } : part.ImportedSymbol.PinNumbers)
                    text.AppendLine("    (pin " + Quote(pin) + " (uuid " + Guid.NewGuid().ToString("D") + "))");
                text.AppendLine("    (instances (project " + Quote(projectName) + " (path \"/" + root + "\" (reference " + Quote(part.Designator) + ") (unit 1))))");
                text.AppendLine("  )");
                Terminal(text, part.Positive, x - 8, x - 11, y, 0);
                Terminal(text, part.Negative, x + 8, x + 11, y, 180);
            }
            text.AppendLine(")");
            File.WriteAllText(file, text.ToString(), new UTF8Encoding(false));
        }

        private static string LibraryId(Part part)
        {
            return part.ImportedSymbol == null || string.IsNullOrWhiteSpace(part.LibrarySymbol)
                ? "ElectroForge:" + part.Kind : part.LibrarySymbol;
        }

        private static void ImportedDefinition(StringBuilder text, Part part)
        {
            var id = LibraryId(part);
            var name = id.Substring(id.LastIndexOf(':') + 1);
            text.AppendLine("    (symbol " + Quote(id) + " (pin_numbers (hide yes)) (pin_names (offset 0) (hide yes)) (in_bom yes) (on_board yes)");
            Property(text, "Reference", Circuit.Prefix(part.Kind), 0, -5);
            Property(text, "Value", name, 0, -2);
            text.AppendLine("      (symbol " + Quote(name + "_0_1"));
            var symbol = part.ImportedSymbol;
            foreach (var stroke in symbol.Strokes.Where(stroke => stroke.PinIndex == 0))
            {
                Func<int, string> point = offset => Millimeters(stroke.XY[offset]) + " " + Millimeters(-stroke.XY[offset + 1]);
                if (stroke.Shape == "text")
                {
                    text.AppendLine("        (text " + Quote(stroke.Text) + " (at " + point(0) +
                        " 0) (effects (font (size " + Millimeters(stroke.XY[2]) + " " + Millimeters(stroke.XY[3]) + "))))");
                    continue;
                }
                string geometry;
                switch (stroke.Shape)
                {
                    case "circle":
                        geometry = "(center " + point(0) + ") (radius " + Millimeters(stroke.XY[2]) + ")";
                        break;
                    case "rectangle":
                        geometry = "(start " + point(0) + ") (end " + point(2) + ")";
                        break;
                    case "arc":
                        geometry = "(start " + point(0) + ") (mid " + point(2) + ") (end " + point(4) + ")";
                        break;
                    default:
                        geometry = "(pts " + string.Join(" ", Enumerable.Range(0, stroke.XY.Length / 2).Select(index => "(xy " + point(index * 2) + ")")) + ")";
                        break;
                }
                var fill = stroke.Fill == "outline" || stroke.Fill == "background" ? stroke.Fill : "none";
                text.AppendLine("        (" + stroke.Shape + " " + geometry + " (stroke (width " +
                    Millimeters(stroke.Width) + ") (type default)) (fill (type " + fill + ")))");
            }
            text.AppendLine("      )");
            text.AppendLine("      (symbol " + Quote(name + "_1_1"));
            for (var index = 0; index < symbol.PinNumbers.Length; index++)
            {
                var stroke = symbol.Strokes.FirstOrDefault(item => item.PinIndex == index + 1);
                var lead = stroke == null ? "5.08" : Millimeters(Math.Abs(stroke.XY[2] - stroke.XY[0]));
                text.AppendLine("        (pin passive line (at " + Coordinates(index == 0 ? -8 : 8, 0) +
                    (index == 0 ? " 0" : " 180") + ") (length " + lead +
                    ") (name " + Quote(Circuit.IsDiode(part.Kind) ? (index == 0 ? "A" : "K") : "~") +
                    " (effects (font (size 1.27 1.27)))) (number " + Quote(symbol.PinNumbers[index]) + " (effects (font (size 1.27 1.27)))))");
            }
            text.AppendLine("      )");
            text.AppendLine("    )");
        }

        private static string Millimeters(double units)
        {
            return (units * 10.16 / 48).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void SymbolDefinition(StringBuilder text, string kind)
        {
            text.AppendLine("    (symbol " + Quote("ElectroForge:" + kind) + " (pin_names (offset 0)) (exclude_from_sim no) (in_bom yes) (on_board yes)");
            Property(text, "Reference", Circuit.Prefix(kind), 0, -5);
            Property(text, "Value", Circuit.Label(kind), 0, -2);
            Property(text, "Footprint", "", 0, 0, true);
            Property(text, "Datasheet", "", 0, 0, true);
            const string stroke = " (stroke (width 0.254) (type default)) (fill (type none)))";
            text.AppendLine("      (symbol " + Quote(kind + "_0_1"));
            if (kind == Circuit.Voltage)
            {
                text.AppendLine("        (circle (center 0 0) (radius 2.92)" + stroke);
                text.AppendLine("        (polyline (pts (xy -2.92 0) (xy 2.92 0))" + stroke);
            }
            else if (Circuit.IsCapacitor(kind))
            {
                text.AppendLine("        (polyline (pts (xy -1.14 2.79) (xy -1.14 -2.79))" + stroke);
                text.AppendLine("        (polyline (pts (xy 1.14 2.79) (xy 1.14 -2.79))" + stroke);
                if (kind == Circuit.PolarizedCapacitor)
                {
                    text.AppendLine("        (polyline (pts (xy -3.81 2.286) (xy -2.286 2.286))" + stroke);
                    text.AppendLine("        (polyline (pts (xy -3.048 1.524) (xy -3.048 3.048))" + stroke);
                }
            }
            else
            {
                text.AppendLine("        (rectangle (start -2.92 1.27) (end 2.92 -1.27)" + stroke);
                if (Circuit.IsTemperatureSensor(kind))
                    text.AppendLine("        (polyline (pts (xy -2.79 -2.54) (xy -1.52 -2.54) (xy 1.78 2.54))" + stroke);
            }
            text.AppendLine("      )");
            text.AppendLine("      (symbol " + Quote(kind + "_1_1"));
            var polar = Circuit.Prefix(kind) == "V" || kind == Circuit.PolarizedCapacitor;
            var lead = Circuit.IsCapacitor(kind) ? "6.86" : "5.08";
            Pin(text, 1, -8, 0, polar ? "+" : "~", lead);
            Pin(text, 2, 8, 180, polar ? "-" : "~", lead);
            text.AppendLine("      )");
            text.AppendLine("    )");
        }

        private static void Pin(StringBuilder text, int number, int x, int angle, string name, string length)
        {
            text.AppendLine("        (pin passive line (at " + Coordinates(x, 0) + " " + angle + ") (length " + length + ") (name " + Quote(name) + " (effects (font (size 1.27 1.27)))) (number \"" + number + "\" (effects (font (size 1.27 1.27)))))");
        }

        private static void Property(StringBuilder text, string name, string value, int x, int y, bool hidden = false)
        {
            text.AppendLine("    (property " + Quote(name) + " " + Quote(value) + " (at " + Coordinates(x, y) + " 0) (effects (font (size 1.27 1.27))" + (hidden ? " (hide yes)" : "") + "))");
        }

        private static void Terminal(StringBuilder text, string net, int pinX, int labelX, int y, int angle)
        {
            var label = Coordinates(labelX, y);
            text.AppendLine("  (wire (pts (xy " + Coordinates(pinX, y) + ") (xy " + label +
                ")) (stroke (width 0) (type default)) (uuid " + Guid.NewGuid().ToString("D") + "))");
            text.AppendLine("  (label " + Quote(Circuit.Net(net)) + " (at " + label + " " + angle +
                ") (effects (font (size 1.27 1.27)) (justify " + (angle == 0 ? "right" : "left") +
                " bottom)) (uuid " + Guid.NewGuid().ToString("D") + "))");
        }

        private static string Coordinates(int x, int y)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            return (x * 1.27m).ToString("0.##", culture) + " " + (y * 1.27m).ToString("0.##", culture);
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        }
    }
}
