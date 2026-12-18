using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// A virtual instrument placed on the schematic. Supports oscilloscopes, voltmeters,
    /// ammeters, function generators, digital multimeters, Bode plotters, wattmeters and
    /// logic analyzers in one list, one wire model and one panel workflow.
    /// </summary>
    [DataContract]
    public sealed class SchematicInstrument
    {
        public const string Scope = "scope";
        public const string Voltmeter = "voltmeter";
        public const string Ammeter = "ammeter";
        public const string FunctionGenerator = "funcgen";
        public const string Multimeter = "multimeter";
        public const string BodePlotter = "bode";
        public const string Wattmeter = "wattmeter";
        public const string LogicAnalyzer = "logic";

        public static readonly string[] Kinds = {
            Scope, Voltmeter, Ammeter,
            FunctionGenerator, Multimeter, BodePlotter, Wattmeter, LogicAnalyzer
        };

        public const string WaveSine = "sine";
        public const string WaveSquare = "square";
        public const string WaveTriangle = "triangle";

        public const string ModeDcV = "dcv";
        public const string ModeAcV = "acv";
        public const string ModeDcI = "dci";
        public const string ModeAcI = "aci";
        public const string ModeOhm = "ohm";

        [DataMember(Name = "id")] public string Id { get; set; }
        /// <summary>Null means a legacy oscilloscope record written before instruments had kinds.</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
        [DataMember(Name = "rotation", EmitDefaultValue = false)] public int Rotation { get; set; }
        [DataMember(Name = "timebaseMsPerDiv", EmitDefaultValue = false)] public double TimebaseMsPerDiv { get; set; }
        [DataMember(Name = "timeOffsetSeconds", EmitDefaultValue = false)] public double TimeOffsetSeconds { get; set; }
        [DataMember(Name = "rangeAVoltsPerDiv", EmitDefaultValue = false)] public double RangeA { get; set; }
        [DataMember(Name = "rangeBVoltsPerDiv", EmitDefaultValue = false)] public double RangeB { get; set; }
        [DataMember(Name = "cursorSeconds", EmitDefaultValue = false)] public double? CursorSeconds { get; set; }
        [DataMember(Name = "cursor2Seconds", EmitDefaultValue = false)] public double? Cursor2Seconds { get; set; }
        [DataMember(Name = "acMode", EmitDefaultValue = false)] public bool AcMode { get; set; }
        [DataMember(Name = "waveform", EmitDefaultValue = false)] public string Waveform { get; set; }
        [DataMember(Name = "amplitudeVolts", EmitDefaultValue = false)] public double Amplitude { get; set; }
        [DataMember(Name = "frequencyHz", EmitDefaultValue = false)] public double FrequencyHz { get; set; }
        [DataMember(Name = "offsetVolts", EmitDefaultValue = false)] public double OffsetVolts { get; set; }
        [DataMember(Name = "dutyPercent", EmitDefaultValue = false)] public double DutyPercent { get; set; }
        [DataMember(Name = "meterMode", EmitDefaultValue = false)] public string MeterMode { get; set; }
        [DataMember(Name = "thresholdVolts", EmitDefaultValue = false)] public double ThresholdVolts { get; set; }

        public string EffectiveKind { get { return Kind ?? Scope; } }
        public bool IsScope { get { return EffectiveKind == Scope; } }
        public string EffectiveWaveform
        {
            get { return Waveform == WaveSquare || Waveform == WaveTriangle ? Waveform : WaveSine; }
        }
        public double EffectiveAmplitude { get { return Amplitude > 0 ? Amplitude : 5.0; } }
        public double EffectiveFrequencyHz { get { return FrequencyHz > 0 ? FrequencyHz : 1000.0; } }
        public double EffectiveDutyPercent { get { return DutyPercent >= 5 && DutyPercent <= 95 ? DutyPercent : 50.0; } }
        public string EffectiveMeterMode
        {
            get
            {
                switch (MeterMode)
                {
                    case ModeAcV:
                    case ModeDcI:
                    case ModeAcI:
                    case ModeOhm: return MeterMode;
                    default: return ModeDcV;
                }
            }
        }
        public double EffectiveThresholdVolts { get { return ThresholdVolts > 0 ? ThresholdVolts : 2.5; } }

        public int PinCount
        {
            get
            {
                switch (EffectiveKind)
                {
                    case Scope:
                    case BodePlotter:
                    case Wattmeter:
                    case LogicAnalyzer: return 4;
                    default: return 2;
                }
            }
        }

        public void CopySettingsFrom(SchematicInstrument source)
        {
            if (source == null) return;
            Rotation = source.Rotation;
            TimebaseMsPerDiv = source.TimebaseMsPerDiv;
            TimeOffsetSeconds = source.TimeOffsetSeconds;
            RangeA = source.RangeA;
            RangeB = source.RangeB;
            CursorSeconds = source.CursorSeconds;
            Cursor2Seconds = source.Cursor2Seconds;
            AcMode = source.AcMode;
            Waveform = source.Waveform;
            Amplitude = source.Amplitude;
            FrequencyHz = source.FrequencyHz;
            OffsetVolts = source.OffsetVolts;
            DutyPercent = source.DutyPercent;
            MeterMode = source.MeterMode;
            ThresholdVolts = source.ThresholdVolts;
        }

        public static string Label(string kind)
        {
            switch (kind)
            {
                case Voltmeter: return "电压表";
                case Ammeter: return "电流表";
                case FunctionGenerator: return "函数信号发生器";
                case Multimeter: return "数字万用表";
                case BodePlotter: return "波特图仪";
                case Wattmeter: return "功率表";
                case LogicAnalyzer: return "逻辑分析仪";
                default: return "示波器";
            }
        }

        public static string Model(string kind)
        {
            switch (kind)
            {
                case Voltmeter: return "并联 · 输入阻抗 " + InstrumentModels.VoltmeterLabel;
                case Ammeter: return "串联 · 采样电阻 " + InstrumentModels.AmmeterLabel;
                case FunctionGenerator: return "正弦/方波/三角波 · 可调频率与幅值";
                case Multimeter: return "DC/AC 电压 · 电流 · 电阻合一表";
                case BodePlotter: return "四端交流扫频 · 幅频(dB)/相频(°)";
                case Wattmeter: return "四端功率测量 · P / Q / S / PF";
                case LogicAnalyzer: return "4 通道数字时序 · 可调阈值";
                default: return "双通道 · A+/A− B+/B−";
            }
        }

        public static string[] Ports(string kind)
        {
            switch (kind)
            {
                case Scope: return new[] { "A+", "A−", "B+", "B−" };
                case Ammeter: return new[] { "I+", "I−" };
                case Voltmeter: return new[] { "V+", "V−" };
                case FunctionGenerator: return new[] { "OUT+", "OUT−" };
                case Multimeter: return new[] { "+", "−" };
                case BodePlotter: return new[] { "IN+", "IN−", "OUT+", "OUT−" };
                case Wattmeter: return new[] { "V+", "V−", "I+", "I−" };
                case LogicAnalyzer: return new[] { "D0", "D1", "D2", "D3" };
                default: return new[] { "A+", "A−", "B+", "B−" };
            }
        }
    }
}
