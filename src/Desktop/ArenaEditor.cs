using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed class ArenaEditor
    {
        private readonly BlockAssembly draft;
        private readonly BlockEnvironment field;
        private readonly ArenaMap map;
        private readonly Form dialog;
        private readonly UiPicker objects = Workspace.Picker();
        private readonly Label result = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Ink };
        private readonly NumericUpDown[] geometry = new NumericUpDown[6];
        private readonly TableLayoutPanel inspector = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        private readonly UiButton remove, copy, rotate;
        private readonly int throttle, steer;
        private readonly bool power;
        private bool syncing, busy;
        private string previousSummary, currentSummary;

        internal static DialogResult Edit(Control owner, BlockAssembly draft, int throttle, int steer, bool power)
        {
            using (var dialog = Workspace.Window("自由造场 · Forge3D", 1080, 730))
            {
                new ArenaEditor(dialog, draft, throttle, steer, power);
                return dialog.ShowDialog(owner);
            }
        }

        private ArenaEditor(Form form, BlockAssembly model, int drive, int turn, bool powered)
        {
            draft = model;
            dialog = form;
            throttle = drive; steer = turn; power = powered;
            field = draft.Environment = draft.Environment ?? BlockEnvironment.Default();
            if (field.Obstacles == null) field.Obstacles = new List<TerrainObstacle>();
            map = new ArenaMap(draft);
            dialog.MinimumSize = new Size(820, 560);
            dialog.Padding = new Padding(12);
            dialog.KeyPreview = true;
            var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rows.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(rows);
            var tools = Workspace.Toolbar();
            tools.AutoSize = tools.WrapContents = true;
            tools.Controls.Add(Workspace.Button("斜坡", "plus", delegate { Add("ramp"); }));
            tools.Controls.Add(Workspace.Button("台阶", "plus", delegate { Add("step"); }));
            tools.Controls.Add(Workspace.Button("方块", "plus", delegate { Add("box"); }));
            tools.Controls.Add(Workspace.Button("挡墙", "plus", delegate { Add("wall"); }));
            copy = Workspace.Button("复制", "plus", delegate { Add(null); });
            rotate = Workspace.Button("转 15°", "rotate", delegate { Rotate(); });
            remove = Workspace.Button("移除", "trash", delegate { Remove(); });
            tools.Controls.AddRange(new Control[] { copy, rotate, remove,
                Workspace.Button("全景", "compass", delegate { map.Fit(); }) });
            var snap = new UiCheck { Text = "吸附 10 mm", AutoSize = true, Checked = true, Margin = new Padding(10, 7, 0, 0) };
            snap.CheckedChanged += delegate { map.Snap = snap.Checked; };
            tools.Controls.Add(snap);
            rows.Controls.Add(tools, 0, 0);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 265));
            rows.Controls.Add(body, 0, 1);
            body.Controls.Add(map, 0, 0);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10, 0, 0, 0) };
            body.Controls.Add(scroll, 1, 0);
            scroll.Controls.Add(inspector);
            inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            Heading("环境物理");
            Number("坡度 (°)", -45, 45, 1, field.SlopeDegrees, v => field.SlopeDegrees = v);
            Number("地面摩擦 μ", .1, 2, .05, field.GroundFriction, v => field.GroundFriction = v);
            Number("重力 (m/s²)", .01, 50, .1, field.GravityMps2, v => field.GravityMps2 = v);
            Heading("障碍物  ·  尺寸与位置");
            objects.Dock = DockStyle.Fill;
            objects.AccessibleName = "当前障碍物";
            inspector.Controls.Add(objects);
            inspector.SetColumnSpan(objects, 2);
            objects.SelectedIndexChanged += delegate
            {
                if (syncing || objects.SelectedIndex < 0 || field.Obstacles.Count == 0) return;
                map.Selected = field.Obstacles[objects.SelectedIndex];
                map.Locate(map.Selected);
                SyncSelection();
            };
            geometry[0] = Number("中心 X (mm)", -50000, 50000, 10, 0, v => map.Selected.X = v / 1000);
            geometry[1] = Number("中心 Y (mm)", -50000, 50000, 10, 0, v => map.Selected.Y = v / 1000);
            geometry[2] = Number("长度 (mm)", 1, 10000, 5, 1, v => map.Selected.LengthX = v / 1000);
            geometry[3] = Number("宽度 (mm)", 1, 10000, 5, 1, v => map.Selected.WidthY = v / 1000);
            geometry[4] = Number("高度 (mm)", 1, 5000, 1, 1, v => map.Selected.HeightZ = v / 1000);
            geometry[5] = Number("朝向 (°)", -360, 360, 15, 0, v => map.Selected.YawDegrees = v);
            map.SelectionChanged = SyncSelection;
            map.Moved = delegate { SyncSelection(); Changed(); };
            Refill(field.Obstacles.FirstOrDefault());
            rows.Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.InkSoft,
                Text = "拖动障碍物   ·   右键平移   ·   滚轮缩放   ·   R 旋转   ·   Ctrl+D 复制   ·   Delete 移除" }, 0, 2);
            result.BackColor = Theme.SurfaceAlt;
            result.Padding = new Padding(8, 0, 0, 0);
            rows.Controls.Add(result, 0, 3);
            var actions = Workspace.Toolbar();
            actions.AutoSize = actions.WrapContents = true;
            var run = Workspace.Button("应用并驾驶", "play", delegate { Finish(DialogResult.Yes); }, true);
            var preview = Workspace.Button("预测轨迹 · 2 秒", "compass", async delegate { await Preview(); });
            var cancel = Workspace.Button("取消", delegate { dialog.DialogResult = DialogResult.Cancel; });
            actions.Controls.AddRange(new Control[] { run, preview, Workspace.Button("应用场地", "check", delegate { Finish(DialogResult.OK); }), cancel });
            rows.Controls.Add(actions, 0, 4);
            dialog.CancelButton = cancel;
            run.Enabled = preview.Enabled = draft.Instances.Count > 0;
            result.Text = run.Enabled ? "按当前驾驶设置预测主刚体轨迹，调整场地后可再试一次。  " + DriveInfo()
                : "可以先造场。应用后添加积木或载入预制机构，再回来试跑。";
            dialog.Shown += delegate { map.Fit(); map.Focus(); };
            dialog.FormClosing += (s, e) => { if (busy) e.Cancel = true; };
            dialog.KeyDown += (s, e) =>
            {
                if (busy || map.Selected == null) return;
                if (e.KeyData == (Keys.Control | Keys.D)) Add(null);
                else if (e.KeyData == Keys.R) Rotate();
                else if (e.KeyData == Keys.Delete && map.Focused) Remove();
                else return;
                e.SuppressKeyPress = true;
            };
        }

        private void Heading(string text)
        {
            var title = new Label { AutoSize = true, Font = Theme.BodyBold, Text = text, ForeColor = Theme.Ink,
                Margin = new Padding(3, 9, 0, 7) };
            inspector.Controls.Add(title);
            inspector.SetColumnSpan(title, 2);
        }

        private NumericUpDown Number(string label, double min, double max, double step, double initial, Action<double> write)
        {
            var input = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step,
                DecimalPlaces = step < 1 ? 2 : 1, Dock = DockStyle.Fill, TextAlign = HorizontalAlignment.Right,
                AccessibleName = label, ForeColor = Theme.Ink, BackColor = Theme.SurfaceAlt };
            Set(input, initial);
            input.ValueChanged += delegate
            {
                if (syncing || !input.Enabled) return;
                write((double)input.Value);
                Changed();
            };
            inspector.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true });
            inspector.Controls.Add(input);
            return input;
        }

        private static void Set(NumericUpDown box, double value)
        {
            box.Value = Math.Min(box.Maximum, Math.Max(box.Minimum, (decimal)value));
        }

        private void Refill(TerrainObstacle selected)
        {
            syncing = true;
            objects.Items.Clear();
            foreach (var o in field.Obstacles)
                objects.Items.Add((objects.Items.Count + 1) + "   " + (o.Kind == "step" ? "双级台阶" : o.Kind == "ramp" ? "斜坡" : "方块 / 挡墙"));
            objects.Enabled = field.Obstacles.Count > 0;
            if (!objects.Enabled) objects.Items.Add("尚未添加障碍物");
            map.Selected = selected;
            SyncSelection();
        }

        private void SyncSelection()
        {
            syncing = true;
            var o = map.Selected;
            objects.SelectedIndex = field.Obstacles.Count == 0 ? 0 : field.Obstacles.IndexOf(o);
            remove.Enabled = rotate.Enabled = copy.Enabled = o != null;
            foreach (var n in geometry) n.Enabled = o != null;
            if (o != null)
            {
                var values = new[] { o.X * 1000, o.Y * 1000, o.LengthX * 1000, o.WidthY * 1000, o.HeightZ * 1000, o.YawDegrees };
                for (int i = 0; i < values.Length; i++) Set(geometry[i], values[i]);
            }
            syncing = false;
            map.Invalidate();
        }

        private void Add(string kind)
        {
            if (field.Obstacles.Count >= 256) { result.Text = "场地最多支持 256 个障碍物。"; return; }
            TerrainObstacle o;
            if (kind == null)
            {
                if (map.Selected == null) return;
                o = Json.FromString<TerrainObstacle>(Json.ToString(map.Selected));
                o.X += o.X > 49.9 ? -.1 : .1;
            }
            else
            {
                var wall = kind == "wall";
                o = new TerrainObstacle { Kind = wall ? "box" : kind, X = .23 + .12 * field.Obstacles.Count, Y = .04,
                    LengthX = wall ? .025 : kind == "box" ? .03 : .09, WidthY = .23,
                    HeightZ = wall ? .15 : kind == "box" ? .005 : .012 };
            }
            o.Id = "obs_" + Guid.NewGuid().ToString("N");
            field.Obstacles.Add(o);
            Refill(o);
            map.Locate(o);
            map.Focus();
            Changed();
        }

        private void Rotate()
        {
            if (map.Selected == null) return;
            map.Selected.YawDegrees += 15;
            if (map.Selected.YawDegrees >= 360) map.Selected.YawDegrees -= 360;
            SyncSelection();
            Changed();
        }

        private void Remove()
        {
            if (map.Selected == null) return;
            field.Obstacles.Remove(map.Selected);
            Refill(field.Obstacles.LastOrDefault());
            Changed();
        }

        private void Changed()
        {
            field.Preset = "custom";
            if (map.Current != null)
            {
                map.Previous = map.Current; map.Current = null;
                previousSummary = currentSummary;
                result.Text = "场地已更改，请重新预测。虚线为上次轨迹。\r\n上次   " + previousSummary;
            }
            map.Invalidate();
        }

        private void Finish(DialogResult choice)
        {
            try { field.Validate(); dialog.DialogResult = choice; }
            catch (Exception ex) { result.Text = ex.Message; }
        }

        private string DriveInfo()
        {
            return "油门 " + throttle + "%   转向 " + steer + "%   电源" + (power ? "开" : "关");
        }

        private async Task Preview()
        {
            if (busy) return;
            busy = true;
            dialog.Controls[0].Enabled = false;
            result.Text = "MuJoCo 正在模拟 2 秒…";
            try
            {
                var snapshot = draft.Copy();
                var previewPlan = snapshot.CompilePlan("arena_preview");
                var topo = previewPlan.GetOrUpdateTopology(snapshot, power);
                var frames = await Task.Run(() =>
                {
                    using (var session = MuJoCoRuntime.CreateSession(previewPlan))
                    {
                        for (int i = 0; i < 125; i++)
                        {
                            var f = session.StepCoupled(snapshot, throttle / 100.0, steer / 100.0, power, 8, true);
                            if (f.Poses.Length == 0 || !Circuit.Finite(f.Poses[0].X) || !Circuit.Finite(f.Poses[0].Y) ||
                                !Circuit.Finite(f.SpeedMps) || Math.Abs(f.SpeedMps) > 50 || !Circuit.Finite(f.TotalCurrentAmps))
                                throw new InvalidOperationException("轨迹无效，请检查装配、初始碰撞与驱动参数。");
                        }
                        return session.RecordedFrames.ToArray();
                    }
                });
                map.Current = frames.Select(f => new PointF((float)f.Poses[0].X, (float)f.Poses[0].Y)).ToArray();
                var last = map.Current.Last();
                currentSummary = string.Format("终点 ({0:F3}, {1:F3}) m    峰值速度 {2:F2} m/s    峰值电流 {3:F2} A",
                    last.X, last.Y, frames.Max(f => Math.Abs(f.SpeedMps)), frames.Max(f => Math.Abs(f.TotalCurrentAmps)));
                var primaryIssue = topo != null && topo.Issues != null
                    ? (topo.Issues.FirstOrDefault(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase)) ?? topo.Issues.FirstOrDefault())
                    : null;
                var secondLine = primaryIssue != null
                    ? ((topo.HasBlockingConflict ? "供电冲突 · " : "供电提示 · ") + primaryIssue.Message)
                    : (map.Previous == null ? DriveInfo() : "虚线   " + previousSummary);
                result.Text = "实线   " + currentSummary + "\r\n" + secondLine;
                map.Fit();
            }
            catch (Exception ex) { result.Text = "无法预测轨迹 · " + ex.Message; }
            finally { busy = false; dialog.Controls[0].Enabled = true; map.Focus(); }
        }
    }
}
