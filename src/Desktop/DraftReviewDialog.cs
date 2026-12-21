using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>
    /// D3 Structured Draft Review Dialog: displays before/after diff of parts, wires, constraints,
    /// visual appearance vs physical mass/collision/inertia, real simulation metrics, warnings,
    /// and unverified items before applying any AI or multi-candidate draft.
    /// </summary>
    internal sealed class DraftReviewDialog : Form
    {
        private readonly BlockAssembly currentAssembly;
        private readonly IList<CandidateDesignEvaluation> candidates;
        private readonly ComboBox candidatePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Label statusBanner = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ListView diffList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle
        };
        private readonly TextBox notesBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle
        };

        internal BlockAssembly SelectedDraft { get; private set; }
        internal AssemblyPhysicalDiff SelectedDiff { get; private set; }

        internal DraftReviewDialog(BlockAssembly current, BlockAssembly singleDraft, string title = "应用草稿前结构化差异审阅")
            : this(current, BuildSingleCandidateList(current, singleDraft), 0, title)
        {
        }

        internal DraftReviewDialog(BlockAssembly current, MultiCandidateDesignReport report, string title = "多候选方案实算对比与差异审阅")
            : this(current, report != null ? report.Candidates : new List<CandidateDesignEvaluation>(),
                  report != null && report.BestCandidateIndex >= 0 ? report.BestCandidateIndex : 0, title)
        {
        }

        private DraftReviewDialog(BlockAssembly current, IList<CandidateDesignEvaluation> items, int initialIndex, string title)
        {
            currentAssembly = current;
            candidates = items ?? new List<CandidateDesignEvaluation>();

            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimumSize = new Size(760, 560);
            Size = new Size(860, 620);
            ShowInTaskbar = false;
            Font = Theme.Body;
            BackColor = Theme.AppBg;
            ForeColor = Theme.Ink;
            Theme.ApplyDarkTitleBar(this);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(14, 12, 14, 12),
                BackColor = Theme.AppBg
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(root);

            // Row 0: Candidate picker
            var pickerRow = new Panel { Dock = DockStyle.Fill, BackColor = Theme.AppBg };
            var pickerLbl = new Label { Text = "审阅候选：", Dock = DockStyle.Left, Width = 84, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.SmallBold };
            candidatePicker.BackColor = Theme.Surface;
            candidatePicker.ForeColor = Theme.Ink;
            candidatePicker.Font = Theme.Body;
            for (var i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                candidatePicker.Items.Add(string.Format("#{0} {1} [{2}]", c.Index, c.Name, FormatStatus(c.VerificationStatus)));
            }
            candidatePicker.SelectedIndexChanged += delegate { BindCandidate(candidatePicker.SelectedIndex); };
            pickerRow.Controls.Add(candidatePicker);
            pickerRow.Controls.Add(pickerLbl);
            root.Controls.Add(pickerRow, 0, 0);

            // Row 1: Status banner
            statusBanner.Font = Theme.BodyBold;
            statusBanner.BackColor = Theme.Surface;
            statusBanner.Padding = new Padding(8, 0, 8, 0);
            root.Controls.Add(statusBanner, 0, 1);

            // Row 2: Diff table
            diffList.BackColor = Theme.Surface;
            diffList.ForeColor = Theme.Ink;
            diffList.Font = Theme.Small;
            diffList.Columns.Add("对比项", 190);
            diffList.Columns.Add("当前工程（改前）", 210);
            diffList.Columns.Add("草稿方案（改后）", 210);
            diffList.Columns.Add("变化 / 说明", 200);
            root.Controls.Add(diffList, 0, 2);

            // Row 3: Warnings, failures, unverified items & notes
            notesBox.BackColor = Theme.SurfaceAlt;
            notesBox.ForeColor = Theme.Ink;
            notesBox.Font = Theme.Small;
            root.Controls.Add(notesBox, 0, 3);

            // Row 4: Action buttons
            var btnBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                BackColor = Theme.AppBg,
                Padding = new Padding(0, 6, 0, 0)
            };
            var applyBtn = Workspace.Button("应用此草稿 (支持 Ctrl+Z 撤销)", "check", delegate
            {
                var idx = candidatePicker.SelectedIndex;
                if (idx < 0 || idx >= candidates.Count || candidates[idx].Draft == null) return;
                SelectedDraft = candidates[idx].Draft.Copy();
                SelectedDiff = candidates[idx].PhysicalDiff ?? AssemblyDiffAnalyzer.Compare(currentAssembly, SelectedDraft);
                DialogResult = DialogResult.OK;
                Close();
            }, true);
            var cancelBtn = Workspace.Button("取消", null, delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            });
            btnBar.Controls.Add(applyBtn);
            btnBar.Controls.Add(cancelBtn);
            root.Controls.Add(btnBar, 0, 4);

            if (candidates.Count > 0)
            {
                var safeIdx = Math.Max(0, Math.Min(candidates.Count - 1, initialIndex));
                candidatePicker.SelectedIndex = safeIdx;
            }
            else
            {
                applyBtn.Enabled = false;
                statusBanner.Text = "无可用候选草稿。";
            }

            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
        }

        private void BindCandidate(int index)
        {
            if (index < 0 || index >= candidates.Count) return;
            var c = candidates[index];
            var diff = c.PhysicalDiff ?? AssemblyDiffAnalyzer.Compare(currentAssembly, c.Draft);
            var inv = CultureInfo.InvariantCulture;

            statusBanner.Text = (diff.VisualOnlyChange
                ? "⚠ 仅替换视觉外观（VisualMesh）· 物理质量/碰撞/惯量未变"
                : "验证状态：" + FormatStatus(c.VerificationStatus) + " · 策略：" + (c.Strategy ?? "草稿"));
            statusBanner.ForeColor = c.VerificationStatus == "verified_pass" ? Theme.Teal :
                (diff.VisualOnlyChange || c.VerificationStatus == "unverified" ? Theme.Accent : Color.FromArgb(248, 113, 113));

            diffList.BeginUpdate();
            diffList.Items.Clear();
            AddRow("零件 / 导线 / 约束",
                string.Format(inv, "{0} / {1} / {2}", diff.BlockCountBefore, diff.WireCountBefore, diff.ConstraintCountBefore),
                string.Format(inv, "{0} / {1} / {2}", diff.BlockCountAfter, diff.WireCountAfter, diff.ConstraintCountAfter),
                string.Format(inv, "Δ零件 {0:+0;-0;0} · Δ导线 {1:+0;-0;0}", diff.BlockCountAfter - diff.BlockCountBefore, diff.WireCountAfter - diff.WireCountBefore));
            AddRow("视觉外观 (VisualMesh)",
                string.Format(inv, "{0} 件 ({1} 三角面)", diff.VisualMeshCountBefore, diff.VisualTrianglesBefore),
                string.Format(inv, "{0} 件 ({1} 三角面)", diff.VisualMeshCountAfter, diff.VisualTrianglesAfter),
                diff.VisualChangedBlocks > 0 ? "外观变更 " + diff.VisualChangedBlocks + " 件" : "无外观变更");
            AddRow("总质量 (kg)",
                diff.TotalMassKgBefore.ToString("0.000", inv),
                diff.TotalMassKgAfter.ToString("0.000", inv),
                string.Format(inv, "Δ {0:+0.000;-0.000;0.000} kg", diff.TotalMassKgAfter - diff.TotalMassKgBefore));
            AddRow("碰撞包络尺寸 (mm)",
                string.Format(inv, "{0:0.#} × {1:0.#} × {2:0.#}", diff.CollisionSizeMmBefore[0], diff.CollisionSizeMmBefore[1], diff.CollisionSizeMmBefore[2]),
                string.Format(inv, "{0:0.#} × {1:0.#} × {2:0.#}", diff.CollisionSizeMmAfter[0], diff.CollisionSizeMmAfter[1], diff.CollisionSizeMmAfter[2]),
                diff.PhysicalChanged ? "已重新计算" : "完全一致");
            AddRow("等效转动惯量 Ixx/Iyy/Izz (g·m²)",
                string.Format(inv, "{0:0.00}, {1:0.00}, {2:0.00}", diff.InertiaDiagBefore[0] * 1000.0, diff.InertiaDiagBefore[1] * 1000.0, diff.InertiaDiagBefore[2] * 1000.0),
                string.Format(inv, "{0:0.00}, {1:0.00}, {2:0.00}", diff.InertiaDiagAfter[0] * 1000.0, diff.InertiaDiagAfter[1] * 1000.0, diff.InertiaDiagAfter[2] * 1000.0),
                diff.VisualOnlyChange ? "未变（外观不改惯量）" : "物理计算值");

            if (c.SimulationExecuted)
            {
                AddRow("实测位移 / 举升 (m)", "—",
                    string.Format(inv, "X={0:0.000} m / ΔZ={1:0.000} m", c.DistanceMeters, c.ElevationGainMeters),
                    "MuJoCo 真实试算");
                AddRow("最低母线 / 峰值电流", "—",
                    string.Format(inv, "{0:0.00} V / {1:0.00} A", c.MinBusVolts, c.PeakCurrentAmps),
                    c.NgspiceSolved ? "ngspice 已校核" : "耦合电学实算");
                AddRow("抗倾稳定裕度 (mm)", "—",
                    StabilitySummary.FormatMillimeters(c.StabilityMarginMm, includePositiveSign: true),
                    c.StabilityMarginMm >= 0 ? "质心在支撑面内" : "⚠ 存在倾翻风险");
            }
            else
            {
                AddRow("物理动力学试算", "—", "尚未运行", "未验证（unverified）");
            }
            diffList.EndUpdate();

            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(diff.Notice))
                sb.AppendLine(diff.Notice);
            if (c.FailureReasons != null && c.FailureReasons.Count > 0)
            {
                sb.AppendLine("\r\n[未达标 / 规则警告]");
                foreach (var f in c.FailureReasons) sb.AppendLine("• " + f);
            }
            if (c.UnverifiedItems != null && c.UnverifiedItems.Count > 0)
            {
                sb.AppendLine("\r\n[未验证项]");
                foreach (var u in c.UnverifiedItems) sb.AppendLine("• " + u);
            }
            notesBox.Text = sb.ToString().Trim();
        }

        private void AddRow(string metric, string before, string after, string note)
        {
            var item = new ListViewItem(metric);
            item.SubItems.Add(before);
            item.SubItems.Add(after);
            item.SubItems.Add(note);
            diffList.Items.Add(item);
        }

        private static string FormatStatus(string status)
        {
            if (status == "verified_pass") return "实算通过";
            if (status == "verified_fail") return "实算未全部达标";
            if (status == "unverified") return "未完整验证";
            return status ?? "草稿";
        }

        private static IList<CandidateDesignEvaluation> BuildSingleCandidateList(BlockAssembly current, BlockAssembly draft)
        {
            var diff = AssemblyDiffAnalyzer.Compare(current, draft);
            var list = new List<CandidateDesignEvaluation>();
            if (draft == null) return list;
            list.Add(new CandidateDesignEvaluation
            {
                Index = 1,
                Name = "待应用草稿",
                Strategy = diff.VisualOnlyChange ? "视觉外观更新" : "AI / 外部草稿修改",
                VerificationStatus = "unverified",
                SimulationExecuted = false,
                PhysicalDiff = diff,
                Draft = draft,
                UnverifiedItems = new List<string> { "单草稿预览尚未在此窗口重跑全量动力学，请结合上方 AI 报告或应用后按 F5 复测。" }
            });
            return list;
        }
    }
}
