using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    /// <summary>
    /// A virtual instrument placed on the schematic. The type formerly only held the
    /// dual-channel oscilloscope; it now carries scopes, voltmeters and ammeters so all
    /// instruments live in one list, one wire model and one panel workflow.
    /// </summary>
    [DataContract]
    public sealed class SchematicInstrument
    {
        public const string Scope = "scope";
        public const string Voltmeter = "voltmeter";
        public const string Ammeter = "ammeter";

        public static readonly string[] Kinds = { Scope, Voltmeter, Ammeter };

        [DataMember(Name = "id")] public string Id { get; set; }
        /// <summary>Null means a legacy oscilloscope record written before instruments had kinds.</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)] public string Kind { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
        [DataMember(Name = "rotation", EmitDefaultValue = false)] public int Rotation { get; set; }
        [DataMember(Name = "timebaseMsPerDiv", EmitDefaultValue = false)] public double TimebaseMsPerDiv { get; set; }
        [DataMember(Name = "rangeAVoltsPerDiv", EmitDefaultValue = false)] public double RangeA { get; set; }
        [DataMember(Name = "rangeBVoltsPerDiv", EmitDefaultValue = false)] public double RangeB { get; set; }
        [DataMember(Name = "cursorSeconds", EmitDefaultValue = false)] public double? CursorSeconds { get; set; }
        [DataMember(Name = "cursor2Seconds", EmitDefaultValue = false)] public double? Cursor2Seconds { get; set; }
        [DataMember(Name = "acMode", EmitDefaultValue = false)] public bool AcMode { get; set; }

        public string EffectiveKind { get { return Kind ?? Scope; } }
        public bool IsScope { get { return EffectiveKind == Scope; } }
        public int PinCount { get { return IsScope ? 4 : 2; } }

        public static string Label(string kind)
        {
            switch (kind)
            {
                case Voltmeter: return "电压表";
                case Ammeter: return "电流表";
                default: return "示波器";
            }
        }

        public static string Model(string kind)
        {
            switch (kind)
            {
                case Voltmeter: return "并联 · 输入阻抗 " + InstrumentModels.VoltmeterLabel;
                case Ammeter: return "串联 · 采样电阻 " + InstrumentModels.AmmeterLabel;
                default: return "双通道 · A+/A− B+/B−";
            }
        }

        public static string[] Ports(string kind)
        {
            return kind == Scope ? new[] { "A+", "A−", "B+", "B−" } : kind == Ammeter ? new[] { "I+", "I−" } : new[] { "V+", "V−" };
        }
    }
}
