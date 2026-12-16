using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private void OpenMotorPlayback(AgentRun demo)
        {
            try
            {
                var snapshot = Snapshot();
                var motors = Devices.Expand(snapshot).Where(part => MotorModel.IsMotor(part.Kind)).ToList();
                if (motors.Count == 0)
                {
                    ShowMessage("请先放置机电元件，或在 AI 工程助手中选择「组装设备」。");
                    return;
                }
                var index = motors.Count == 1 ? 0 : Choose("选择设备", motors.Select(part =>
                    part.Designator + " · " + Circuit.Label(part.Kind)).ToArray());
                if (index < 0) return;
                using (var dialog = new MotorPlayback(snapshot, motors[index], ActiveSolver(), demo))
                    dialog.ShowDialog(this);
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }
    }

    internal sealed class MotorPlayback : Form
    {
        private readonly Project project;
        private readonly Part motor;
        private readonly ISolver solver;
        private readonly UiNumeric temperature;
        private readonly UiNumeric payload;
        private readonly Label report;
        private readonly UiButton solve, play;
        private readonly TrackBar position;
        private readonly RotorView rotor;
        private readonly Timer timer = new Timer { Interval = 25 };
        private readonly Stopwatch clock = new Stopwatch();
        private Simulation simulation;
        private Signal speed, current, torque, voltage, travel, velocity;
        private double[] angle;
        private double playFrom, displayTemp;
        private bool running;

        internal MotorPlayback(Project project, Part motor, ISolver solver, AgentRun demo)
        {
            this.project = project;
            this.motor = motor;
            this.solver = solver;
            Text = "机电运行 · " + Circuit.Label(motor.Kind) + " · " + motor.Designator;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(665, 430);
            MinimumSize = new Size(630, 430);
            Font = Theme.Body;
            BackColor = Theme.Surface;
            Theme.ApplyDarkTitleBar(this);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            Controls.Add(layout);
            var toolbar = Workspace.Toolbar();
            temperature = new UiNumeric { Minimum = -100, Maximum = 250, DecimalPlaces = 1, Width = 85, Height = 30,
                Value = (decimal)(project.Environment ?? Conditions.Default()).TempC, AccessibleName = "仿真温度" };
            solve = Workspace.Button("运行瞬态", "play", async delegate { await Solve(); }, true);
            toolbar.Controls.AddRange(new Control[] { Workspace.BarLabel("温度 (°C)"), temperature, solve });
            if (MotorModel.HasLinearMotion(motor.Kind))
            {
                payload = new UiNumeric { Minimum = 0.001M, Maximum = 20, DecimalPlaces = 3, Increment = 0.25M,
                    Width = 90, Height = 30, Value = Math.Max(0.001M, (decimal)motor.Value), AccessibleName = "负载质量" };
                toolbar.Controls.Add(Workspace.BarLabel("负载 (kg)"));
                toolbar.Controls.Add(payload);
            }
            if (demo != null && demo.ColdStart != null)
            {
                toolbar.Controls.Add(Workspace.Button("20 °C 冷态", delegate { LoadPreset(demo.ColdStart, 20); }));
                toolbar.Controls.Add(Workspace.Button("40 °C 热态", delegate { LoadPreset(demo.Simulation, 40); }));
            }
            layout.Controls.Add(toolbar, 0, 0);
            rotor = new RotorView(motor.Kind) { Dock = DockStyle.Fill, AccessibleName = "机电运行示意" };
            layout.Controls.Add(rotor, 0, 1);
            var controls = Workspace.Toolbar();
            play = Workspace.Button("播放", "play", delegate { TogglePlay(); });
            position = new TrackBar { Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, Width = 435,
                Height = 32, AutoSize = false, AccessibleName = "仿真时间游标" };
            position.Scroll += delegate { Pause(); RenderFrame(); };
            controls.Controls.AddRange(new Control[] { play, position });
            layout.Controls.Add(controls, 0, 2);
            report = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Ink, TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(report, 0, 3);
            layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = payload == null
                    ? "转子以模拟转速的 1/16 播放。温度输入用于本次求解。"
                    : MotorModel.GearRatio(motor.Kind) + ":1 减速 · 滚筒 Ø" + MotorModel.DrumRadius(motor.Kind) * 2000 +
                      " mm · 图中行程按本次位移缩放，负载输入用于本次求解。",
                ForeColor = Theme.Muted, Font = Theme.Small }, 0, 4);
            timer.Tick += delegate
            {
                if (simulation == null) return;
                var duration = simulation.Time.Last();
                position.Value = (int)Math.Min(1000, (playFrom + clock.Elapsed.TotalSeconds) * 1000 / duration);
                RenderFrame();
                if (position.Value == position.Maximum) Pause();
            };
            FormClosing += delegate(object sender, FormClosingEventArgs args) { args.Cancel = running; };
            if (demo != null)
            {
                SetSimulation(demo.Simulation, (double)temperature.Value);
                Shown += delegate { TogglePlay(); };
            }
            else SetSimulation(null, (double)temperature.Value);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        private void LoadPreset(Simulation result, double temp)
        {
            if (running) return;
            temperature.Value = (decimal)temp;
            SetSimulation(result, temp);
            TogglePlay();
        }

        private async Task Solve()
        {
            if (running) return;
            Pause();
            var snapshot = ProjectStore.Copy(project);
            if (snapshot.Environment == null) snapshot.Environment = Conditions.Default();
            var temp = (double)temperature.Value;
            snapshot.Environment.TempC = temp;
            running = true;
            solve.Enabled = play.Enabled = position.Enabled = temperature.Enabled = false;
            report.Text = "正在计算电流、转速和扭矩…";
            if (payload != null) payload.Enabled = false;
            try
            {
                if (payload != null) Devices.SetExpandedValue(snapshot, motor.Id, (double)payload.Value);
                SetSimulation(await Task.Run(() => solver.Run(snapshot, "tran")), temp);
                TogglePlay();
            }
            catch (Exception error)
            {
                SetSimulation(null, temp);
                report.Text = error.Message;
            }
            finally
            {
                running = false;
                solve.Enabled = temperature.Enabled = true;
                if (payload != null) payload.Enabled = true;
            }
        }

        private void SetSimulation(Simulation next, double temp)
        {
            Pause();
            speed = next == null ? null : next.Signals.Find(signal => signal.Name == MotorModel.SignalName("speed", motor.Designator));
            current = next == null ? null : next.Signals.Find(signal => signal.Name == MotorModel.SignalName("current", motor.Designator));
            torque = next == null ? null : next.Signals.Find(signal => signal.Name == MotorModel.SignalName("torque", motor.Designator));
            travel = next == null ? null : next.Signals.Find(signal => signal.Name == MotorModel.SignalName("travel", motor.Designator));
            velocity = next == null ? null : next.Signals.Find(signal => signal.Name == MotorModel.SignalName("velocity", motor.Designator));
            voltage = next == null ? null : SimulationProbes.Difference(next, motor.Positive, motor.Negative);
            simulation = speed == null || current == null || torque == null || voltage == null ||
                (payload != null && (travel == null || velocity == null)) ||
                next.Time == null || next.Time.Count < 2 || next.Time.Last() <= 0 ? null : next;
            if (simulation != null)
            {
                angle = new double[next.Time.Count];
                for (var i = 1; i < angle.Length; i++)
                    angle[i] = angle[i - 1] + (speed.Values[i - 1] + speed.Values[i]) * (next.Time[i] - next.Time[i - 1]) * 3 / 16;
            }
            rotor.Range = travel == null ? 1 : Math.Max(0.001, travel.Values.Max(value => Math.Abs(value)));
            displayTemp = temp;
            position.Value = 0;
            position.Enabled = play.Enabled = simulation != null;
            RenderFrame();
        }

        private void TogglePlay()
        {
            if (simulation == null) return;
            if (timer.Enabled) { Pause(); return; }
            if (position.Value == position.Maximum) position.Value = 0;
            playFrom = position.Value * simulation.Time.Last() / position.Maximum;
            clock.Restart();
            play.Text = "暂停";
            timer.Start();
        }

        private void Pause()
        {
            timer.Stop();
            clock.Stop();
            play.Text = "播放";
        }

        private void RenderFrame()
        {
            if (simulation == null)
            {
                rotor.SetMotion(0, 0);
                report.Text = "运行瞬态查看当前工况下的电机状态。";
                return;
            }
            var time = simulation.Time;
            var seconds = position.Value * time.Last() / position.Maximum;
            var right = time.BinarySearch(seconds);
            if (right < 0) right = ~right;
            right = Math.Min(right, time.Count - 1);
            var left = Math.Max(0, right - 1);
            var fraction = left == right || time[right] == time[left] ? 0 :
                Math.Max(0, Math.Min(1, (seconds - time[left]) / (time[right] - time[left])));
            var displacement = travel == null ? 0 : Interpolate(travel.Values[left], travel.Values[right], fraction);
            rotor.SetMotion((float)(Interpolate(angle[left], angle[right], fraction) % 360), displacement);
            report.Text = string.Format(CultureInfo.InvariantCulture,
                "{0:G4} °C · {1:F3} s · {2:F2} V · {3:F3} A · {4:F1} rpm · {5:F4} N·m",
                displayTemp, seconds, Interpolate(voltage.Values[left], voltage.Values[right], fraction),
                Interpolate(current.Values[left], current.Values[right], fraction),
                Interpolate(speed.Values[left], speed.Values[right], fraction),
                Interpolate(torque.Values[left], torque.Values[right], fraction));
            if (travel != null && velocity != null)
                report.Text += string.Format(CultureInfo.InvariantCulture, " · {0:F3} m · {1:F3} m/s",
                    displacement, Interpolate(velocity.Values[left], velocity.Values[right], fraction));
        }

        private static double Interpolate(double first, double second, double fraction) { return first + (second - first) * fraction; }

        private sealed class RotorView : Control
        {
            private readonly string kind;
            private float angle;
            private double travel;
            internal double Range = 1;
            internal RotorView(string kind) { this.kind = kind; DoubleBuffered = true; BackColor = Theme.SurfaceAlt; }
            internal void SetMotion(float next, double distance) { angle = next; travel = distance; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (MotorModel.HasLinearMotion(kind)) { DrawLinear(g); return; }
                var radius = Math.Min(Width, Height) * 0.40f;
                if (radius < 4) return;
                g.TranslateTransform(Width / 2f, Height / 2f);
                using (var rim = new Pen(Theme.Border, 4))
                using (var blades = new SolidBrush(Theme.TraceA))
                using (var hub = new SolidBrush(Theme.InkSoft))
                {
                    g.DrawEllipse(rim, -radius, -radius, radius * 2, radius * 2);
                    g.RotateTransform(angle);
                    for (var i = 0; i < 3; i++)
                    {
                        g.FillEllipse(blades, radius * 0.05f, -radius * 0.27f, radius * 0.84f, radius * 0.46f);
                        g.RotateTransform(120);
                    }
                    g.FillEllipse(hub, -radius * 0.18f, -radius * 0.18f, radius * 0.36f, radius * 0.36f);
                }
            }

            private void DrawLinear(Graphics g)
            {
                var width = Math.Min(Width * 0.81f, 530);
                var start = (Width - width) / 2f;
                var offset = (float)Math.Max(-1, Math.Min(1, travel / Range));
                using (var steel = new Pen(Theme.InkSoft, 4))
                using (var motion = new Pen(Theme.TraceA, 3))
                using (var load = new SolidBrush(Theme.TraceA))
                {
                    if (kind == Circuit.Conveyor)
                    {
                        var y = Height * 0.63f;
                        g.DrawLine(steel, start, y, start + width, y);
                        g.DrawLine(steel, start, y + 23, start + width, y + 23);
                        g.DrawArc(steel, start - 12, y, 24, 23, 90, 180);
                        g.DrawArc(steel, start + width - 12, y, 24, 23, 270, 180);
                        for (var i = 0; i < 14; i++)
                        {
                            var x = start + width * (float)((i / 14.0 + offset + 1) % 1);
                            g.DrawLine(motion, x, y + 6, x, y + 17);
                        }
                        var xLoad = start + width * (0.26f + offset * 0.25f);
                        g.FillRectangle(load, xLoad, y - 34, 52, 32);
                    }
                    else
                    {
                        var x = Width / 2f;
                        var top = Height * 0.18f;
                        var yLoad = Height * (0.57f - offset * 0.25f);
                        g.DrawLine(steel, x - width * 0.3f, top, x + width * 0.3f, top);
                        g.DrawEllipse(steel, x - 20, top, 40, 40);
                        g.DrawLine(motion, x + 19, top + 20, x + 19, yLoad);
                        g.FillRectangle(load, x - 17, yLoad, 72, 34);
                    }
                }
            }
        }
    }
}
