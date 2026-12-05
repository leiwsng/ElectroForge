using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace ElectroForge.Core
{
    [DataContract]
    public sealed class EngineeringEdit
    {
        [DataMember(Name = "expectedRevision")] public int Revision { get; set; }
        [DataMember(Name = "operation")] public string Operation { get; set; }
        [DataMember(Name = "target")] public string Target { get; set; }
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "positive")] public string Positive { get; set; }
        [DataMember(Name = "negative")] public string Negative { get; set; }
        [DataMember(Name = "value")] public double Value { get; set; }
        [DataMember(Name = "x")] public double X { get; set; }
        [DataMember(Name = "y")] public double Y { get; set; }
    }

    public sealed class EngineeringSession
    {
        private Project current;
        private readonly ISolver solver;
        public int Revision { get; private set; }
        public Simulation LastResult { get; private set; }

        public EngineeringSession(Project project, ISolver solver)
        {
            Circuit.Validate(project, false);
            current = ProjectStore.Copy(project);
            if (solver == null) throw new ArgumentNullException("solver");
            this.solver = solver;
        }

        public Project Read() { return ProjectStore.Copy(current); }

        public Project Apply(EngineeringEdit edit)
        {
            if (edit == null || edit.Revision != Revision) throw new InvalidOperationException("工程版本已改变。");
            var next = Read();
            Part target;
            switch (edit.Operation)
            {
                case "add_part":
                    target = next.Add(edit.Kind, edit.Positive, edit.Negative, edit.Value);
                    if (!string.IsNullOrWhiteSpace(edit.Target)) target.Designator = edit.Target;
                    break;
                case "connect":
                    target = FindPart(next, edit.Target);
                    target.Positive = edit.Positive;
                    target.Negative = edit.Negative;
                    break;
                case "set_parameter":
                    FindPart(next, edit.Target).Value = edit.Value;
                    break;
                case "remove_part":
                    next.Parts.Remove(FindPart(next, edit.Target));
                    break;
                case "clear_circuit":
                    next.Parts.Clear();
                    if (next.Devices != null) next.Devices.Clear();
                    next.Sweep = null;
                    break;
                case "move_part":
                    target = FindPart(next, edit.Target);
                    target.X = edit.X;
                    target.Y = edit.Y;
                    break;
                case "set_environment":
                    next.Environment = new Conditions { Lux = edit.X, TempC = edit.Y };
                    break;
                case "set_dc_sweep":
                    next.Sweep = new DcSweep { Source = edit.Target, Start = edit.X, Stop = edit.Y, Step = edit.Value };
                    next.PreferredAnalysis = "dc";
                    break;
                case "inject_fault":
                    next = Measurements.Inject(next, edit.Target, edit.Kind);
                    break;
                default: throw new ArgumentException("未知工程操作。");
            }
            Circuit.Validate(next, false);
            current = next;
            Revision++;
            LastResult = null;
            return Read();
        }

        private static Part FindPart(Project project, string key)
        {
            var part = project.Parts.FirstOrDefault(p => string.Equals(p.Designator, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
            if (part == null) throw new InvalidDataException("找不到目标元件：" + key);
            return part;
        }

        public Simulation Simulate(string analysis, Conditions conditions = null)
        {
            var snapshot = Read();
            if (conditions != null) snapshot.Environment = conditions.Copy();
            LastResult = null;
            LastResult = solver.Run(snapshot, analysis);
            return LastResult;
        }

        public void Validate() { Circuit.Validate(current, true); }
        public void Export(string path) { ProjectStore.Save(path, current); }
    }
}
