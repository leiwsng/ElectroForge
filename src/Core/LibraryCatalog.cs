using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>Categorisation, keyword search and model status for imported KiCad symbols.</summary>
    public static class LibraryCatalog
    {
        public const string Uncategorised = "未分类";

        public static string CategoryOf(string id, string kind)
        {
            switch (kind)
            {
                case Circuit.Resistor:
                case Circuit.NtcThermistor:
                case Circuit.PlatinumRtd:
                case Circuit.Capacitor:
                case Circuit.PolarizedCapacitor:
                case Circuit.Inductor: return "无源元件";
                case Circuit.Voltage:
                case Circuit.CurrentSource:
                case Circuit.Sine:
                case Circuit.Pulse:
                case Circuit.Battery: return "电源与激励";
                case Circuit.Led: return "光电器件";
                case Circuit.SwitchingDiode:
                case Circuit.RectifierDiode:
                case Circuit.SchottkyDiode:
                case Circuit.ZenerDiode: return "二极管";
                case Circuit.ManualSwitch:
                case Circuit.PhotoSwitch:
                case Circuit.ThermalSwitch: return "开关";
                case Circuit.Vcvs:
                case Circuit.Vccs: return "受控源";
                case Circuit.OpAmp: return "运放与模拟";
                case Circuit.BjtNpn: return "晶体管";
                case Circuit.Transformer: return "无源元件";
            }
            var library = (id ?? "").Split(':')[0];
            if (library.StartsWith("Simulation_SPICE", StringComparison.OrdinalIgnoreCase)) return "仿真激励";
            if (library.Equals("Device", StringComparison.OrdinalIgnoreCase)) return "基础元件";
            if (library.StartsWith("Diode", StringComparison.OrdinalIgnoreCase)) return "二极管";
            if (library.StartsWith("Transistor", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("Q_", StringComparison.OrdinalIgnoreCase)) return "晶体管";
            if (library.StartsWith("Amplifier", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("Comparator", StringComparison.OrdinalIgnoreCase)) return "运放与模拟";
            if (library.StartsWith("Regulator", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("Reference", StringComparison.OrdinalIgnoreCase)) return "电源管理";
            if (library.StartsWith("74", StringComparison.Ordinal) || library.StartsWith("4xxx", StringComparison.Ordinal) ||
                library.StartsWith("Logic", StringComparison.OrdinalIgnoreCase)) return "数字逻辑";
            if (library.StartsWith("MCU", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("STM32", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("ESP", StringComparison.OrdinalIgnoreCase)) return "微控制器";
            if (library.StartsWith("Connector", StringComparison.OrdinalIgnoreCase)) return "连接器";
            if (library.StartsWith("Sensor", StringComparison.OrdinalIgnoreCase)) return "传感器";
            if (library.StartsWith("Relay", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("Motor", StringComparison.OrdinalIgnoreCase)) return "机电元件";
            if (library.StartsWith("Memory", StringComparison.OrdinalIgnoreCase)) return "存储器";
            if (library.StartsWith("Filter", StringComparison.OrdinalIgnoreCase) ||
                library.StartsWith("RF", StringComparison.OrdinalIgnoreCase)) return "射频与滤波";
            if (library.StartsWith("Switch", StringComparison.OrdinalIgnoreCase)) return "开关";
            return Uncategorised;
        }

        public static string Aliases(string kind)
        {
            switch (kind)
            {
                case "schematic_ground": return "地 参考地 ground earth";
                case Circuit.Resistor: return "电阻器 resistor resistance";
                case Circuit.Capacitor: return "电容器 capacitor capacitance";
                case Circuit.PolarizedCapacitor: return "电解 电解电容 极性电容 electrolytic polarized capacitor";
                case Circuit.NtcThermistor: return "热敏 温度传感器 负温度系数 NTC thermistor 10k B3950";
                case Circuit.PlatinumRtd: return "热敏 温度传感器 正温度系数 铂电阻 RTD platinum Pt100 Pt1000";
                case Circuit.Inductor: return "电感器 线圈 inductor coil";
                case Circuit.Voltage: return "电源 直流源 DC voltage source";
                case Circuit.Sine: return "电源 交流电源 正弦波 AC sine voltage source";
                case Circuit.Pulse: return "电源 脉冲源 脉冲电压源 pulse voltage source";
                case Circuit.CurrentSource: return "电源 恒流源 DC current source";
                case Circuit.Battery: return "电源 battery cell";
                case Circuit.Led: return "LED 发光管 light emitting diode";
                case Circuit.ZenerDiode: return "稳压管 zener BZX55C5V1";
                case Circuit.DcMotor: return "马达 电动机 motor";
                case Circuit.LogicInverter: return "非门 反相器 NOT gate inverter";
                case Circuit.ManualSwitch: return "开关 SPST switch";
                case Circuit.PhotoSwitch: return "光敏 光照 光电开关 photo switch";
                case Circuit.ThermalSwitch: return "温敏 温度开关 thermal switch";
                case Circuit.Vcvs: return "受控源 压控电压源 VCVS controlled voltage source";
                case Circuit.Vccs: return "受控源 压控电流源 VCCS controlled current source";
                case Circuit.OpAmp: return "运放 运算放大器 opamp operational amplifier";
                case Circuit.BjtNpn: return "三极管 晶体管 NPN BJT transistor";
                case Circuit.Transformer: return "变压器 理想变压器 互感 transformer";
                default: return "";
            }
        }

        public static string SearchText(KiCadLibrarySymbol symbol)
        {
            var name = symbol.Id.Substring(symbol.Id.IndexOf(':') + 1);
            var spaced = name.Replace('_', ' ').Replace('-', ' ');
            var model = symbol.Kind == null ? "" : Circuit.Label(symbol.Kind) + " " + Aliases(symbol.Kind);
            return (spaced + " " + name + " " + (symbol.Description ?? "") + " " + CategoryOf(symbol.Id, symbol.Kind) + " " + model)
                .ToLowerInvariant();
        }

        /// <summary>0 exact, 1 prefix, 2 all terms, -1 no match.</summary>
        public static int Rank(KiCadLibrarySymbol symbol, string query)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0) return 0;
            var name = symbol.Id.Substring(symbol.Id.IndexOf(':') + 1);
            if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(symbol.Id, query, StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 1;
            var text = SearchText(symbol);
            var terms = query.ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return terms.All(term => text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) ? 2 : -1;
        }

        public static List<KiCadLibrarySymbol> Search(IEnumerable<KiCadLibrarySymbol> symbols, string query)
        {
            return symbols.Select(symbol => new { Symbol = symbol, Rank = Rank(symbol, query) })
                .Where(hit => hit.Rank >= 0)
                .OrderBy(hit => hit.Rank)
                .ThenBy(hit => hit.Symbol.Kind == null)
                .ThenBy(hit => hit.Symbol.Id, StringComparer.OrdinalIgnoreCase)
                .Select(hit => hit.Symbol).ToList();
        }

        public static string ModelStatus(KiCadLibrarySymbol symbol)
        {
            if (symbol.Drawing == null) return symbol.Kind == null ? "无仿真模型" : "符号无法映射";
            return "可仿真 · " + Circuit.Label(symbol.Kind);
        }

        public static string Source(KiCadLibrarySymbol symbol)
        {
            return symbol.SourceFile == null ? "内置" : Path.GetFileName(symbol.SourceFile);
        }
    }

    [DataContract]
    public sealed class LibraryImportRecord
    {
        [DataMember(Name = "file")] public string File { get; set; }
        [DataMember(Name = "path")] public string Path { get; set; }
        [DataMember(Name = "at")] public string ImportedAt { get; set; }
        [DataMember(Name = "symbols")] public int Symbols { get; set; }
        [DataMember(Name = "added")] public int Added { get; set; }
        [DataMember(Name = "duplicates")] public int Duplicates { get; set; }
        [DataMember(Name = "withoutModel")] public int WithoutModel { get; set; }

        public string Summary
        {
            get
            {
                return File + " · " + Symbols + " 个符号，新增 " + Added + "，重复 " + Duplicates +
                    "，无模型 " + WithoutModel + " · " + ImportedAt;
            }
        }
    }

    /// <summary>User state of the component library: favourites, recently used parts and
    /// import history. Stored beside the user profile, never inside a project.</summary>
    [DataContract]
    public sealed class LibraryState
    {
        public const int RecentLimit = 24;
        public const int ImportLimit = 20;

        [DataMember(Name = "favorites", EmitDefaultValue = false)] public List<string> Favorites { get; set; }
        [DataMember(Name = "recent", EmitDefaultValue = false)] public List<string> Recent { get; set; }
        [DataMember(Name = "imports", EmitDefaultValue = false)] public List<LibraryImportRecord> Imports { get; set; }
        [IgnoreDataMember] public string LoadError { get; private set; }

        public static string DefaultPath
        {
            get
            {
                return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ElectroForge", "library.json");
            }
        }

        public static LibraryState Load(string path = null)
        {
            var state = new LibraryState { Favorites = new List<string>(), Recent = new List<string>(), Imports = new List<LibraryImportRecord>() };
            path = path ?? DefaultPath;
            try
            {
                if (!File.Exists(path)) return state;
                var info = new FileInfo(path);
                if (info.Length > 512 * 1024) throw new InvalidDataException("库状态文件过大。");
                LibraryState loaded;
                using (var input = File.OpenRead(path)) loaded = (LibraryState)Json.Read(typeof(LibraryState), input);
                state.Favorites = Clean(loaded.Favorites);
                state.Recent = Clean(loaded.Recent).Take(RecentLimit).ToList();
                state.Imports = (loaded.Imports ?? new List<LibraryImportRecord>())
                    .Where(item => item != null && !string.IsNullOrWhiteSpace(item.File)).Take(ImportLimit).ToList();
            }
            catch (IOException error) { state.LoadError = "库状态读取失败，已使用空记录：" + error.Message; }
            catch (InvalidDataException error) { state.LoadError = "库状态读取失败，已使用空记录：" + error.Message; }
            catch (SerializationException error) { state.LoadError = "库状态读取失败，已使用空记录：" + error.Message; }
            catch (UnauthorizedAccessException error) { state.LoadError = "库状态读取失败，已使用空记录：" + error.Message; }
            return state;
        }

        private static List<string> Clean(IEnumerable<string> values)
        {
            return (values ?? Enumerable.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 240)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void Save(string path = null)
        {
            path = path ?? DefaultPath;
            var folder = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            Json.Save(path, this);
        }

        public bool IsFavorite(string id)
        {
            return Favorites != null && Favorites.Contains(id, StringComparer.OrdinalIgnoreCase);
        }

        public bool ToggleFavorite(string id)
        {
            if (Favorites == null) Favorites = new List<string>();
            if (Favorites.RemoveAll(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase)) > 0) return false;
            Favorites.Insert(0, id);
            return true;
        }

        public void Touch(string id)
        {
            if (Recent == null) Recent = new List<string>();
            Recent.RemoveAll(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));
            Recent.Insert(0, id);
            if (Recent.Count > RecentLimit) Recent.RemoveRange(RecentLimit, Recent.Count - RecentLimit);
        }

        public void AddImport(LibraryImportRecord record)
        {
            if (Imports == null) Imports = new List<LibraryImportRecord>();
            Imports.Insert(0, record);
            if (Imports.Count > ImportLimit) Imports.RemoveRange(ImportLimit, Imports.Count - ImportLimit);
        }

        public void KeepKnown(IEnumerable<string> ids)
        {
            var known = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            if (Favorites != null) Favorites.RemoveAll(id => !known.Contains(id));
            if (Recent != null) Recent.RemoveAll(id => !known.Contains(id));
        }

        public static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
