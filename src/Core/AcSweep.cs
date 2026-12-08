using System;
using System.IO;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class AcSweep
    {
        [DataMember(Name = "source")] public string Source { get; set; }
        [DataMember(Name = "spacing")] public string Spacing { get; set; }
        [DataMember(Name = "points")] public int Points { get; set; }
        [DataMember(Name = "startHz")] public double StartHz { get; set; }
        [DataMember(Name = "stopHz")] public double StopHz { get; set; }

        public static AcSweep Default()
        {
            return new AcSweep { Spacing = "dec", Points = 30, StartHz = 1, StopHz = 100000 };
        }

        public void Validate()
        {
            if (Spacing != "lin" && Spacing != "dec" && Spacing != "oct")
                throw new InvalidDataException("交流扫描支持线性、十倍频程和倍频程。");
            if (!Circuit.Finite(StartHz) || !Circuit.Finite(StopHz) || StartHz < 1e-6 || StopHz > 1e12 || StopHz <= StartHz)
                throw new InvalidDataException("交流扫描频率须在 1 µHz 到 1 THz 内，且终止频率大于起始频率。");
            var intervals = Spacing == "lin" ? Points - 1 :
                Math.Log(StopHz / StartHz, Spacing == "dec" ? 10 : 2) * Points;
            if (Points < 2 || Points > 2000)
                throw new InvalidDataException("交流扫描密度须在 2 至 2,000 之间。");
            if (intervals > 10000 || intervals < 1)
                throw new InvalidDataException("请调整频率范围和扫描密度，使采样点数介于 2 和 10,001 之间。");
        }
    }
}
