using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ElectroForge.Core
{
    public sealed class SpiceFormat : IProjectFormat
    {
        private static readonly Regex ValuePattern = new Regex(@"^([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?)(meg|[tgkmunpf])?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public Project Open(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < 1 || file.Length > 1024 * 1024)
                throw new IOException("SPICE 网表为空或大小无效。");
            var lines = File.ReadAllLines(path);
            var title = lines[0].Trim();
            var project = Project.Create(title.Length > 0 ? title.Substring(0, Math.Min(100, title.Length)) : "导入网表");
            for (var index = 1; index < lines.Length; index++)
            {
                var line = lines[index].Split(';')[0].Trim();
                if (line.Length == 0 || line[0] == '*') continue;
                if (line.Equals(".end", StringComparison.OrdinalIgnoreCase)) break;
                try { ReadCard(project, line); }
                catch (InvalidDataException error)
                {
                    throw new InvalidDataException("SPICE 第 " + (index + 1) + " 行：" + error.Message);
                }
            }
            if (project.Parts.Count == 0) throw new InvalidDataException("网表没有可导入的元件。");
            if (project.PreferredAnalysis == "ac" && project.AcSweep.Source == null)
                throw new InvalidDataException("交流网表需要一个带 AC 1 的独立电压源。");
            Circuit.Validate(project, false);
            return project;
        }

        private static void ReadCard(Project project, string line)
        {
            var fields = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var refName = fields[0];
            switch (refName.ToLowerInvariant())
            {
                case ".op":
                    if (fields.Length == 1) { project.PreferredAnalysis = "op"; return; }
                    break;
                case ".dc":
                    if (fields.Length == 5)
                    {
                        project.Sweep = new DcSweep { Source = fields[1], Start = ParseValue(fields[2]),
                            Stop = ParseValue(fields[3]), Step = ParseValue(fields[4]) };
                        project.PreferredAnalysis = "dc";
                        return;
                    }
                    break;
                case ".ac":
                    int points;
                    if (fields.Length == 5 && int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out points))
                    {
                        var ac = project.AcSweep ?? AcSweep.Default();
                        ac.Spacing = fields[1].ToLowerInvariant();
                        ac.Points = points;
                        ac.StartHz = ParseValue(fields[3]);
                        ac.StopHz = ParseValue(fields[4]);
                        project.AcSweep = ac;
                        project.PreferredAnalysis = "ac";
                        return;
                    }
                    break;
                case ".temp":
                    if (fields.Length == 2) { project.Environment.TempC = ParseValue(fields[1]); return; }
                    break;
                case ".tran":
                    if (fields.Length == 3 || (fields.Length == 5 && fields[3] == "0" && fields[1] == fields[4]))
                    {
                        project.Step = ParseValue(fields[1]);
                        project.Stop = ParseValue(fields[2]);
                        project.PreferredAnalysis = "tran";
                        return;
                    }
                    break;
            }
            if (fields.Length < 4 || project.Parts.Count >= 100) throw new InvalidDataException("元件或指令不在导入子集中。");
            string kind;
            switch (char.ToUpperInvariant(refName[0]))
            {
                case 'R': kind = Circuit.Resistor; break;
                case 'C': kind = Circuit.Capacitor; break;
                case 'L': kind = Circuit.Inductor; break;
                case 'V': kind = Circuit.Voltage; break;
                case 'I': kind = Circuit.CurrentSource; break;
                default: throw new InvalidDataException("当前支持 R、C、L、直流电压源 V 和直流电流源 I。");
            }
            var source = kind == Circuit.Voltage || kind == Circuit.CurrentSource;
            var valueIndex = source && fields[3].Equals("DC", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
            var acIndex = fields.Length - 2;
            var hasAc = kind == Circuit.Voltage && acIndex >= 3 && fields[acIndex].Equals("AC", StringComparison.OrdinalIgnoreCase);
            double value;
            if (hasAc && acIndex == 3)
                value = 0;
            else
            {
                if ((hasAc ? acIndex : fields.Length) != valueIndex + 1)
                    throw new InvalidDataException("元件含有当前不支持的参数。");
                value = ParseValue(fields[valueIndex]);
            }
            if (hasAc)
            {
                var ac = project.AcSweep ?? AcSweep.Default();
                if (ParseValue(fields[acIndex + 1]) != 1 || ac.Source != null)
                    throw new InvalidDataException("当前只支持一个幅值为 1 V、相位为 0° 的交流激励。");
                ac.Source = refName;
                project.AcSweep = ac;
            }
            var part = project.Add(kind, Circuit.Net(fields[1]), Circuit.Net(fields[2]), value);
            part.Designator = refName;
        }

        private static double ParseValue(string text)
        {
            var match = ValuePattern.Match(text);
            double value;
            if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new InvalidDataException("无效的 SPICE 数值：" + text);
            switch (match.Groups[2].Value.ToLowerInvariant())
            {
                case "t": return value * 1e12;
                case "g": return value * 1e9;
                case "meg": return value * 1e6;
                case "k": return value * 1e3;
                case "m": return value * 1e-3;
                case "u": return value * 1e-6;
                case "n": return value * 1e-9;
                case "p": return value * 1e-12;
                case "f": return value * 1e-15;
                default: return value;
            }
        }

        public void Save(string path, Project project)
        {
            var mode = project.PreferredAnalysis ?? (Devices.Expand(project).Exists(part => Circuit.IsTimeSource(part.Kind)) ? "tran" : "op");
            var deck = SpiceSolver.CreateNetlist(project, mode);
            File.WriteAllText(path, deck.Substring(0, deck.IndexOf(".control", StringComparison.Ordinal)) + ".end\n", Encoding.ASCII);
        }

        public void SaveForMultisim(string path, Project project)
        {
            Circuit.Validate(project, false);
            var parts = Devices.Expand(project);
            if (parts.Count == 0) throw new InvalidDataException("工程没有可导出到 Multisim 的元件。");

            var deck = new StringBuilder("ElectroForge Multisim export\n");
            foreach (var part in parts)
            {
                switch (part.Kind)
                {
                    case Circuit.Voltage:
                    case Circuit.Battery:
                    case Circuit.CurrentSource:
                    case Circuit.Resistor:
                    case Circuit.Capacitor:
                    case Circuit.PolarizedCapacitor:
                    case Circuit.Inductor:
                        break;
                    default:
                        throw new InvalidDataException(part.Designator + "（" + Circuit.Label(part.Kind) +
                            "）超出 Multisim 基础网表的导出范围。请改用通用 SPICE 导出并检查模型兼容性。");
                }
                deck.AppendLine(string.Join(" ", part.Designator, Circuit.Net(part.Positive), Circuit.Net(part.Negative),
                    Circuit.Number(part.Value)));
            }
            deck.AppendLine(".END");
            File.WriteAllText(path, deck.ToString(), Encoding.ASCII);
        }
    }
}
