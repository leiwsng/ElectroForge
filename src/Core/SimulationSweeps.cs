using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class SweepPoint
    {
        [DataMember(Name = "value")] public double Value { get; set; }
        [DataMember(Name = "simulation")] public Simulation Simulation { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; set; }
    }

    [DataContract]
    public sealed class SweepResult
    {
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "target", EmitDefaultValue = false)] public string Target { get; set; }
        [DataMember(Name = "analysis")] public string Analysis { get; set; }
        [DataMember(Name = "points")] public List<SweepPoint> Points { get; set; }
    }

    public static class SimulationSweeps
    {
        public static SweepResult Parameter(ISolver solver, Project project, string analysis, string part,
            double start, double stop, double step)
        {
            ValidateInputs(solver, project, analysis);
            var matches = project.Parts.Where(item =>
                string.Equals(item.Designator, part, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Id, part, StringComparison.OrdinalIgnoreCase)).ToList();
            if (string.IsNullOrWhiteSpace(part) || matches.Count != 1)
                throw new InvalidDataException("元件扫描需要指定唯一的工程元件编号或 ID。");
            var target = matches[0];
            var values = Values(start, stop, step);
            var result = NewResult("parameter", target.Designator, analysis);
            foreach (var value in values)
            {
                var copy = ProjectStore.Copy(project);
                copy.Parts.First(item => item.Id == target.Id).Value = value;
                result.Points.Add(RunPoint(solver, copy, analysis, value));
            }
            return result;
        }

        public static SweepResult Temperature(ISolver solver, Project project, string analysis,
            double start, double stop, double step)
        {
            ValidateInputs(solver, project, analysis);
            var values = Values(start, stop, step);
            var result = NewResult("temperature", null, analysis);
            foreach (var value in values)
            {
                var copy = ProjectStore.Copy(project);
                if (copy.Environment == null) copy.Environment = Conditions.Default();
                copy.Environment.TempC = value;
                result.Points.Add(RunPoint(solver, copy, analysis, value));
            }
            return result;
        }

        private static void ValidateInputs(ISolver solver, Project project, string analysis)
        {
            if (solver == null) throw new ArgumentNullException("solver");
            if (project == null) throw new ArgumentNullException("project");
            if (analysis != "op" && analysis != "tran" && analysis != "dc" && analysis != "ac")
                throw new ArgumentException("支持 op、tran、dc 和 ac 分析。", "analysis");
            Circuit.Validate(project, false);
        }

        private static SweepPoint RunPoint(ISolver solver, Project project, string analysis, double value)
        {
            try
            {
                Circuit.Validate(project, false);
                return new SweepPoint { Value = value, Simulation = solver.Run(project, analysis) };
            }
            catch (Exception error)
            {
                if (!(error is InvalidDataException) && !(error is InvalidOperationException) && !(error is TimeoutException)) throw;
                return new SweepPoint { Value = value, Error = error.Message };
            }
        }

        private static List<double> Values(double start, double stop, double step)
        {
            if (!Circuit.Finite(start) || !Circuit.Finite(stop) || !Circuit.Finite(step) || step == 0 ||
                (stop > start && step < 0) || (stop < start && step > 0))
                throw new InvalidDataException("扫描范围和步长必须为有限值，步长方向须朝向终点。");
            var intervals = (stop - start) / step;
            if (!Circuit.Finite(intervals) || intervals > 200)
                throw new InvalidDataException("扫描最多 201 个采样点。");
            var count = (int)Math.Floor(intervals + 1e-12) + 1;
            var values = new List<double>(count);
            for (var index = 0; index < count; index++) values.Add(start + index * step);
            return values;
        }

        private static SweepResult NewResult(string kind, string target, string analysis)
        {
            return new SweepResult { Kind = kind, Target = target, Analysis = analysis, Points = new List<SweepPoint>() };
        }
    }
}
