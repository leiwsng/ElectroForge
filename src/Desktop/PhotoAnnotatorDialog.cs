using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// E1/E3 Offline-first Photo Annotation & Wiring Reconciliation dialog:
    /// supports local photo import (preserves original), zoom, numbered pin annotations,
    /// occlusion region marking, visible A-B wire mapping, explicit external upload consent,
    /// and schematic/assembly wiring reconciliation.
    /// </summary>
    internal sealed class PhotoAnnotatorDialog : Form
    {
        private readonly BlockAssembly assembly;
        private readonly PhotoAnnotationDocument document;
        private Bitmap photoBitmap;
        private float zoom = 1.0f;
        private bool occlusionMode;
        private bool draggingOcclusion;
        private Point dragStart;
        private Point dragCurrent;

        private readonly Panel canvasScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.AppBg };
        private readonly Panel canvas = new Panel { BackColor = Theme.AppBg };
        private readonly Label zoomLabel = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Padding = new Padding(6, 7, 6, 0) };
        private readonly UiCheck consentUploadCheck = new UiCheck
        {
            Text = "允许上传此照片至外部多模态模型（默认关闭，完全本地离线）",
            AutoSize = true,
            Checked = false,
            Margin = new Padding(8, 5, 4, 0)
        };
        private readonly ComboBox endABox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly ComboBox endBBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly UiCheck occludedWireCheck = new UiCheck { Text = "该路径被遮挡（证据不足）", AutoSize = true };
        private readonly ListBox wireObsList = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
        private readonly TextBox reconcileBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
        private readonly List<Tuple<string, string, string>> terminalOptions = new List<Tuple<string, string, string>>();

        internal PhotoAnnotationDocument Document { get { return document; } }

        internal PhotoAnnotatorDialog(BlockAssembly asm, PhotoAnnotationDocument existing = null)
        {
            assembly = asm ?? BlockAssembly.Create();
            document = existing ?? PhotoAnnotationDocument.Create();
            if (document.Pins == null) document.Pins = new List<PhotoPinAnnotation>();
            if (document.Occlusions == null) document.Occlusions = new List<PhotoOcclusionRegion>();
            if (document.VisibleConnections == null) document.VisibleConnections = new List<PhotoVisibleConnection>();

            Text = "实物照片交互标注与接线核对（默认本地离线）";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(1060, 700);
            MinimumSize = new Size(880, 580);
            ShowInTaskbar = false;
            Font = Theme.Body;
            BackColor = Theme.AppBg;
            ForeColor = Theme.Ink;
            Theme.ApplyDarkTitleBar(this);

            // Top toolbar
            var topBar = Workspace.Toolbar();
            topBar.Dock = DockStyle.Top;
            var loadBtn = Workspace.Button("导入本地照片…", "open", delegate { LoadPhoto(); }, true);
            var pinModeBtn = Workspace.Button("编号标注模式", null, delegate { occlusionMode = false; canvas.Cursor = Cursors.Cross; });
            var occModeBtn = Workspace.Button("框选遮挡区", null, delegate { occlusionMode = true; canvas.Cursor = Cursors.Cross; });
            var zoomOutBtn = Workspace.Button("缩小 −", null, delegate { SetZoom(zoom * 0.8f); });
            var zoomInBtn = Workspace.Button("放大 +", null, delegate { SetZoom(zoom * 1.25f); });
            var zoomResetBtn = Workspace.Button("100%", null, delegate { SetZoom(1.0f); });
            var clearMarkBtn = Workspace.Button("清除标注", "undo", delegate
            {
                document.Pins.Clear();
                document.Occlusions.Clear();
                canvas.Invalidate();
            });
            consentUploadCheck.Checked = document.AllowExternalUpload;
            consentUploadCheck.CheckedChanged += delegate { document.AllowExternalUpload = consentUploadCheck.Checked; };
            topBar.Controls.AddRange(new Control[] { loadBtn, pinModeBtn, occModeBtn, zoomOutBtn, zoomInBtn, zoomResetBtn, zoomLabel, clearMarkBtn, consentUploadCheck });

            // Left: Zoomable photo canvas
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, canvas, new object[] { true });
            canvas.Cursor = Cursors.Cross;
            canvas.Paint += OnCanvasPaint;
            canvas.MouseDown += OnCanvasMouseDown;
            canvas.MouseMove += OnCanvasMouseMove;
            canvas.MouseUp += OnCanvasMouseUp;
            canvasScroll.Controls.Add(canvas);

            // Right: Terminal A/B mapping & Reconciliation panel
            var right = new TableLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 360,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(10, 8, 10, 8),
                BackColor = Theme.Surface
            };
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 148));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            PopulateTerminals();
            var mapPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            var mapTitle = new Label { Text = "可见端点 A ↔ B 直连映射", Font = Theme.SmallBold, ForeColor = Theme.Muted, Dock = DockStyle.Top, Height = 20 };
            endABox.BackColor = Theme.SurfaceAlt; endABox.ForeColor = Theme.Ink; endABox.Font = Theme.Small;
            endBBox.BackColor = Theme.SurfaceAlt; endBBox.ForeColor = Theme.Ink; endBBox.Font = Theme.Small;
            var mapActions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Surface };
            var addWireBtn = Workspace.Button("添加可见连线", "plus", delegate { AddVisibleConnection(); }, false, ButtonKind.Tinted);
            var reconcileBtn = Workspace.Button("核对原理图接线", "check", delegate { RunReconcile(); }, true);
            mapActions.Controls.Add(addWireBtn);
            mapActions.Controls.Add(reconcileBtn);
            occludedWireCheck.Dock = DockStyle.Top;
            mapPanel.Controls.Add(mapActions);
            mapPanel.Controls.Add(occludedWireCheck);
            mapPanel.Controls.Add(endBBox);
            mapPanel.Controls.Add(endABox);
            mapPanel.Controls.Add(mapTitle);
            right.Controls.Add(mapPanel, 0, 0);

            wireObsList.BackColor = Theme.SurfaceAlt;
            wireObsList.ForeColor = Theme.Ink;
            wireObsList.Font = Theme.Small;
            right.Controls.Add(wireObsList, 0, 1);

            reconcileBox.BackColor = Theme.SurfaceAlt;
            reconcileBox.ForeColor = Theme.Ink;
            reconcileBox.Font = Theme.Small;
            reconcileBox.Text = "提示：点击「核对原理图接线」将人工标注的可见直连与当前装配网表对照。\r\n未在照片中拍到或被遮挡的导线将标为「被遮挡/证据不足」，绝不直接误判为断路。";
            right.Controls.Add(reconcileBox, 0, 2);

            var doneBtn = Workspace.Button("保存标注并关闭", "check", delegate { DialogResult = DialogResult.OK; Close(); }, true);
            doneBtn.Dock = DockStyle.Fill;
            right.Controls.Add(doneBtn, 0, 3);

            Controls.Add(canvasScroll);
            Controls.Add(right);
            Controls.Add(topBar);

            if (!string.IsNullOrWhiteSpace(document.OriginalPhotoPath) && File.Exists(document.OriginalPhotoPath))
                LoadPhotoFromPath(document.OriginalPhotoPath);
            else
                UpdateCanvasSize();
            RefreshWireList();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && photoBitmap != null) { photoBitmap.Dispose(); photoBitmap = null; }
            base.Dispose(disposing);
        }

        private void PopulateTerminals()
        {
            terminalOptions.Clear();
            endABox.Items.Clear();
            endBBox.Items.Clear();
            foreach (var b in assembly.Instances ?? new List<BlockInstance>())
            {
                BlockDefinition def;
                if (!BlockCatalog.TryGet(b.Type, out def) || def.Terminals == null) continue;
                var label = !string.IsNullOrWhiteSpace(b.Label) ? b.Label : (b.Designator ?? def.Name ?? b.Type);
                foreach (var t in def.Terminals)
                {
                    var text = label + "." + t;
                    terminalOptions.Add(Tuple.Create(b.Id, t, text));
                    endABox.Items.Add(text);
                    endBBox.Items.Add(text);
                }
            }
            if (endABox.Items.Count > 0) endABox.SelectedIndex = 0;
            if (endBBox.Items.Count > 1) endBBox.SelectedIndex = 1;
            else if (endBBox.Items.Count > 0) endBBox.SelectedIndex = 0;
        }

        private void LoadPhoto()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "导入本地实物照片（保留原图，不自动上传）",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*"
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                LoadPhotoFromPath(dlg.FileName);
            }
        }

        private void LoadPhotoFromPath(string path)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                using (var raw = new Bitmap(ms))
                {
                    if (photoBitmap != null) photoBitmap.Dispose();
                    photoBitmap = new Bitmap(raw);
                }
                document.OriginalPhotoPath = Path.GetFullPath(path);
                using (var sha = SHA256.Create())
                {
                    var hash = sha.ComputeHash(bytes);
                    var sb = new StringBuilder(hash.Length * 2);
                    for (var i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                    document.PhotoSha256 = sb.ToString();
                }
                SetZoom(1.0f);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法读取照片：" + ex.Message, "导入照片", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SetZoom(float next)
        {
            zoom = Math.Max(0.4f, Math.Min(4.0f, next));
            zoomLabel.Text = Math.Round(zoom * 100) + "%";
            UpdateCanvasSize();
        }

        private void UpdateCanvasSize()
        {
            if (photoBitmap != null)
                canvas.Size = new Size(Math.Max(320, (int)(photoBitmap.Width * zoom)), Math.Max(240, (int)(photoBitmap.Height * zoom)));
            else
                canvas.Size = new Size(640, 480);
            canvas.Invalidate();
        }

        private void OnCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (occlusionMode)
            {
                draggingOcclusion = true;
                dragStart = dragCurrent = e.Location;
            }
            else
            {
                var nx = Math.Max(0.0, Math.Min(1.0, (double)e.X / Math.Max(1, canvas.Width)));
                var ny = Math.Max(0.0, Math.Min(1.0, (double)e.Y / Math.Max(1, canvas.Height)));
                var num = document.Pins.Count + 1;
                document.Pins.Add(new PhotoPinAnnotation { Number = num, NormX = nx, NormY = ny, Label = "标注 #" + num });
                canvas.Invalidate();
            }
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            if (!draggingOcclusion) return;
            dragCurrent = e.Location;
            canvas.Invalidate();
        }

        private void OnCanvasMouseUp(object sender, MouseEventArgs e)
        {
            if (!draggingOcclusion) return;
            draggingOcclusion = false;
            var x0 = Math.Min(dragStart.X, dragCurrent.X);
            var y0 = Math.Min(dragStart.Y, dragCurrent.Y);
            var w = Math.Abs(dragCurrent.X - dragStart.X);
            var h = Math.Abs(dragCurrent.Y - dragStart.Y);
            if (w >= 8 && h >= 8)
            {
                document.Occlusions.Add(new PhotoOcclusionRegion
                {
                    Id = Guid.NewGuid().ToString("D"),
                    NormX = (double)x0 / Math.Max(1, canvas.Width),
                    NormY = (double)y0 / Math.Max(1, canvas.Height),
                    NormW = (double)w / Math.Max(1, canvas.Width),
                    NormH = (double)h / Math.Max(1, canvas.Height),
                    Reason = "外壳/线束遮挡"
                });
            }
            canvas.Invalidate();
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (photoBitmap != null)
            {
                g.DrawImage(photoBitmap, new Rectangle(0, 0, canvas.Width, canvas.Height));
            }
            else
            {
                using (var br = new SolidBrush(Theme.Muted))
                    g.DrawString("请点击左上角「导入本地照片…」载入实物图\n左键单击添加编号标注点 · 切换「框选遮挡区」拖选遮挡区域",
                        Theme.Body, br, new PointF(28, 36));
            }

            // Draw occlusion regions
            using (var fill = new SolidBrush(Color.FromArgb(72, 245, 158, 11)))
            using (var pen = new Pen(Color.FromArgb(245, 158, 11), 2f) { DashStyle = DashStyle.Dash })
            using (var txtBr = new SolidBrush(Color.FromArgb(254, 243, 199)))
            {
                foreach (var occ in document.Occlusions)
                {
                    var r = new RectangleF((float)(occ.NormX * canvas.Width), (float)(occ.NormY * canvas.Height),
                        (float)(occ.NormW * canvas.Width), (float)(occ.NormH * canvas.Height));
                    g.FillRectangle(fill, r);
                    g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                    g.DrawString("遮挡区", Theme.SmallBold, txtBr, r.X + 4, r.Y + 3);
                }
                if (draggingOcclusion)
                {
                    var rx = Math.Min(dragStart.X, dragCurrent.X);
                    var ry = Math.Min(dragStart.Y, dragCurrent.Y);
                    var rw = Math.Abs(dragCurrent.X - dragStart.X);
                    var rh = Math.Abs(dragCurrent.Y - dragStart.Y);
                    g.FillRectangle(fill, rx, ry, rw, rh);
                    g.DrawRectangle(pen, rx, ry, rw, rh);
                }
            }

            // Draw numbered pins
            using (var pinBg = new SolidBrush(Color.FromArgb(230, 14, 165, 233)))
            using (var pinBorder = new Pen(Color.White, 1.5f))
            using (var pinTxt = new SolidBrush(Color.White))
            {
                foreach (var pin in document.Pins)
                {
                    var px = (float)(pin.NormX * canvas.Width);
                    var py = (float)(pin.NormY * canvas.Height);
                    g.FillEllipse(pinBg, px - 11, py - 11, 22, 22);
                    g.DrawEllipse(pinBorder, px - 11, py - 11, 22, 22);
                    g.DrawString(pin.Number.ToString(CultureInfo.InvariantCulture), Theme.SmallBold, pinTxt, px - 6, py - 8);
                }
            }
        }

        private void AddVisibleConnection()
        {
            if (endABox.SelectedIndex < 0 || endBBox.SelectedIndex < 0 ||
                endABox.SelectedIndex >= terminalOptions.Count || endBBox.SelectedIndex >= terminalOptions.Count)
                return;
            var a = terminalOptions[endABox.SelectedIndex];
            var b = terminalOptions[endBBox.SelectedIndex];
            if (string.Equals(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase))
                return;
            document.VisibleConnections.Add(new PhotoVisibleConnection
            {
                Id = Guid.NewGuid().ToString("D"),
                FromBlockId = a.Item1,
                FromTerminal = a.Item2,
                ToBlockId = b.Item1,
                ToTerminal = b.Item2,
                IsOccluded = occludedWireCheck.Checked
            });
            RefreshWireList();
        }

        private void RefreshWireList()
        {
            wireObsList.Items.Clear();
            foreach (var c in document.VisibleConnections)
            {
                var tag = c.IsOccluded ? "[遮挡] " : "[可见] ";
                var aName = terminalOptions.FirstOrDefault(t => t.Item1 == c.FromBlockId && t.Item2 == c.FromTerminal);
                var bName = terminalOptions.FirstOrDefault(t => t.Item1 == c.ToBlockId && t.Item2 == c.ToTerminal);
                wireObsList.Items.Add(tag + (aName != null ? aName.Item3 : c.FromTerminal) + " ↔ " + (bName != null ? bName.Item3 : c.ToTerminal));
            }
        }

        private void RunReconcile()
        {
            var rep = WiringReconciliationEngine.Reconcile(assembly, document);
            var sb = new StringBuilder();
            sb.AppendLine(rep.Summary);
            sb.AppendLine();
            foreach (var item in rep.Items)
            {
                var badge = item.Status == "consistent" ? "[图纸一致]" :
                    (item.Status == "discrepancy" ? "[存在差异]" : "[被遮挡/证据不足]");
                sb.AppendLine(badge + " " + item.EndpointA + " ↔ " + item.EndpointB);
                sb.AppendLine("  " + item.Summary);
            }
            reconcileBox.Text = sb.ToString();
        }
    }
}
