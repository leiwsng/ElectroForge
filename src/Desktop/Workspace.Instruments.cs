using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly TabPage scopeTab = new TabPage("示波器") { BackColor = Theme.Surface };
        private readonly TabPage meterTab = new TabPage("万用表") { BackColor = Theme.Surface };
        private readonly VoltageLeads scopeA = new VoltageLeads();
        private readonly VoltageLeads scopeB = new VoltageLeads();
        private readonly VoltageLeads meterVoltage = new VoltageLeads();
        private string meterBranch;
        private ScopeView scope;
        private MeterView meter;
        private Simulation scopeResult, meterResult;
        private bool instrumentRunning;

        private void AddInstruments()
        {
            scope = new ScopeView(async () => await RunInstrument(scopeTab), () => OpenSimulationSettings(1, scopeTab),
                () => { scopeA.Clear(); RefreshInstruments(view.DisplayedProject); },
                () => { scopeB.Clear(); RefreshInstruments(view.DisplayedProject); });
            meter = new MeterView(async () => await RunInstrument(meterTab), delegate
            {
                if (meter.CurrentMode) meterBranch = null;
                else meterVoltage.Clear();
                RefreshInstruments(view.DisplayedProject);
            });
            meter.ModeChanged += () => RefreshInstruments(view.DisplayedProject);
            scopeTab.Controls.Add(scope);
            meterTab.Controls.Add(meter);
            details.TabPages.Add(scopeTab);
            details.TabPages.Add(meterTab);
            view.BindInstrument += BindInstrument;
            view.BindMeterCurrent += id =>
            {
                meterBranch = id;
                meter.SetMode(true);
                SelectInstrument(meterTab);
                RefreshInstruments(view.DisplayedProject);
            };
            view.ProjectDisplayed += RefreshInstruments;
        }

        private void SelectInstrument(TabPage page)
        {
            tabs.SelectedIndex = 0;
            details.SelectedTab = page;
        }

        private void BindInstrument(InstrumentInput input, bool reference, InstrumentTerminal terminal)
        {
            var leads = input == InstrumentInput.ScopeA ? scopeA : input == InstrumentInput.ScopeB ? scopeB : meterVoltage;
            if (reference) leads.Reference = terminal;
            else leads.Positive = terminal;
            if (input == InstrumentInput.Meter) meter.SetMode(false);
            SelectInstrument(input == InstrumentInput.Meter ? meterTab : scopeTab);
            RefreshInstruments(view.DisplayedProject);
        }

        private void InvalidateInstruments(bool resetLeads = false)
        {
            scopeResult = meterResult = null;
            if (resetLeads)
            {
                scopeA.Clear();
                scopeB.Clear();
                meterVoltage.Clear();
                meterBranch = null;
                meter.SetMode(false);
            }
            if (view.DisplayedProject != null) RefreshInstruments(view.DisplayedProject);
        }

        private void ShowSimulation(Simulation result, Project snapshot)
        {
            results.ShowResult(result);
            RememberInstrumentResult(result, snapshot);
        }

        private void RememberInstrumentResult(Simulation result, Project snapshot)
        {
            if (result.Analysis == "tran") scopeResult = result;
            if (result.Analysis == "op") meterResult = result;
            RefreshInstruments(snapshot);
        }

        private void RefreshInstruments(Project snapshot)
        {
            if (snapshot == null) return;
            string targetA, targetB, target;
            var a = scopeA.Read(snapshot, scopeResult, out targetA);
            var b = scopeB.Read(snapshot, scopeResult, out targetB);
            scope.ShowResult(scopeResult, a, b, targetA, targetB,
                scopeResult == null ? "右键原理图端子接 A / B，默认参考端为地。运行瞬态更新波形。" :
                InstrumentSource(scopeResult) + " · 点击波形移动共用时间游标");
            Signal measured;
            if (meter.CurrentMode)
            {
                var part = snapshot.Parts.FirstOrDefault(item => item.Id == meterBranch);
                if (part != null)
                {
                    var resolved = SchematicConnections.Resolve(snapshot);
                    part = part.Copy();
                    part.Positive = resolved[new SchematicTerminal(part.Id, 0)];
                    part.Negative = resolved[new SchematicTerminal(part.Id, 1)];
                }
                target = meterBranch == null ? "请绑定支路电流" : part == null ? "元件已移除，请重新绑定" :
                    "I(" + part.Designator + ") · " + part.Positive + " → " + part.Negative;
                measured = part == null || meterResult == null ? null : SimulationProbes.Current(meterResult, part);
            }
            else measured = meterVoltage.Read(snapshot, meterResult, out target);
            var status = meterResult == null ? "运行直流工作点读取当前工程的电压或电流。" :
                InstrumentSource(meterResult) + (measured == null ? " · 当前目标无可用信号" : "");
            meter.ShowResult(meterResult, measured, target, status);
        }

        private static string InstrumentSource(Simulation result)
        {
            return result.Solver + " · " + (result.Analysis == "tran" ? "瞬态" : "直流工作点");
        }

        private async Task RunInstrument(TabPage page)
        {
            if (running || instrumentRunning) { ShowMessage("正在求解，请稍候。"); return; }
            var mode = page == scopeTab ? "tran" : "op";
            var runRevision = revision;
            instrumentRunning = true;
            scope.SetBusy(true);
            meter.SetBusy(true);
            try
            {
                var snapshot = Snapshot();
                runRevision = revision;
                Circuit.Validate(snapshot, true);
                var solver = ActiveSolver();
                if (page == scopeTab) scopeResult = null;
                else meterResult = null;
                RefreshInstruments(snapshot);
                ShowMessage(page.Text + " · 正在求解…");
                var result = await Task.Run(() => solver.Run(snapshot, mode));
                if (revision != runRevision) return;
                if (result.Analysis != mode) throw new InvalidOperationException("求解器返回的分析与仪器请求不一致。");
                RememberInstrumentResult(result, snapshot);
                ShowMessage(page.Text + " · " + InstrumentSource(result) + " · " +
                    result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            }
            catch (Exception error) { if (revision == runRevision) ShowMessage(error.Message, true); }
            finally
            {
                instrumentRunning = false;
                scope.SetBusy(false);
                meter.SetBusy(false);
                if (revision != runRevision) ScheduleSimulation();
            }
        }
    }
}
