using System;
using System.Collections.Generic;
using System.Linq;
using ElectroForge.Core;

public sealed class Workshop : IElectroForgePlugin
{
    public int ApiVersion { get { return 1; } }
    public string Id { get { return "workshop"; } }

    public void Register(IPluginHost host)
    {
        host.Environment("thermometer", input => new Conditions { TempC = input.TempC + 1.5, Lux = input.Lux });
        host.Solver("ngspice", () => new SpiceSolver(SpiceSolver.Find()));
        host.Device("divider", () =>
        {
            var p = Project.Create("插件分压模块");
            p.Add(Circuit.Resistor, "vin", "out", 1000);
            p.Add(Circuit.Resistor, "out", "0", 1000);
            return Devices.Pack(p, new[] { "vin", "out", "0" });
        });
        host.AgentTool("count-parts", (project, options) => Devices.Expand(project).Count.ToString());
        host.Format("spice", new SpiceFormat());
        host.View("bom", p =>
        {
            var parts = Devices.Expand(p);
            var resistors = parts.Where(part => part.Kind == Circuit.Resistor).ToList();
            return new PluginView {
                Rows = parts.Select(part => part.Designator + " · " + Circuit.Label(part.Kind) + " · " +
                    Circuit.Number(part.Value) + " " + Circuit.Unit(part.Kind)).ToArray(),
                XLabel = "电阻序号", YUnit = "Ω",
                X = resistors.Select((part, index) => (double)(index + 1)).ToList(),
                Y = resistors.Select(part => part.Value).ToList()
            };
        });
    }
}
