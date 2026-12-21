using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;
using Point = System.Windows.Point;

namespace ElectroForge.Desktop
{
    internal sealed partial class Forge3DView
    {
        private readonly HashSet<string> selectedBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly UiCheck freeGrid = new UiCheck { Text = "自由网格", AutoSize = true, Checked = true,
            AccessibleName = "允许在空地独立搭建", Margin = new Padding(4, 6, 8, 0) };
        private BlockTransform transformDraft;
        private ModelVisual3D transformPreview;
        private TranslateTransform3D transformPreviewTranslate;
        private LinesVisual3D selectionOutline;
        private UiButton moveSelection, copySelection, confirmTransform, cancelTransform;
        private bool selectingFromViewport;
        private bool grabSelection;
        private double grabX, grabY;
        private Point? previewOrigin;
        private int drawnX, drawnY, drawnZ;
        private bool drawnValid;
        private int savedSideScrollY, savedPaletteScrollY;
        private static readonly SolidColorBrush GhostValidBrush = CreateFrozenBrush(Color.FromArgb(143, 34, 197, 94));
        private static readonly SolidColorBrush GhostInvalidBrush = CreateFrozenBrush(Color.FromArgb(143, 239, 68, 68));
        private static readonly SolidColorBrush HudValidBorder = CreateFrozenBrush(Color.FromRgb(34, 197, 94));
        private static readonly SolidColorBrush HudInvalidBorder = CreateFrozenBrush(Color.FromRgb(239, 68, 68));
        private static readonly SolidColorBrush HudValidText = CreateFrozenBrush(Color.FromRgb(134, 239, 172));
        private static readonly SolidColorBrush HudInvalidText = CreateFrozenBrush(Color.FromRgb(252, 165, 165));
        private Control[] transformTools;

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            if (b.CanFreeze) b.Freeze();
            return b;
        }
        private bool CanPlaceHere(int x, int y, int z, out string reason)
        {
            return freeGrid.Checked
                ? assembly.CanPlaceOnGrid(selectedType, x, y, z, currentOrient, out reason)
                : assembly.CanPlace(selectedType, x, y, z, currentOrient, out reason);
        }

        private void PlaceHere(int x, int y, int z)
        {
            if (freeGrid.Checked) assembly.PlaceOnGrid(selectedType, x, y, z, currentOrient);
            else assembly.Place(selectedType, x, y, z, currentOrient);
        }

        private void BuildEditTools()
        {
            moveSelection = Workspace.Button("移动 G", "move", delegate { StartTransform(false); });
            copySelection = Workspace.Button("复制 Ctrl+D", "plus", delegate { StartTransform(true); });
            confirmTransform = Workspace.Button("确认 Enter", "check", delegate { FinishTransform(true); }, true);
            cancelTransform = Workspace.Button("取消 Esc", delegate { FinishTransform(false); });
            confirmTransform.Visible = cancelTransform.Visible = false;
            transformTools = new Control[] {
                confirmTransform, cancelTransform,
                Workspace.Button("水平转 R", "rotate", delegate { SelectionShortcut(Keys.R); }),
                Workspace.Button("俯仰转 F", "rotate", delegate { SelectionShortcut(Keys.F); }),
                Workspace.Button("X −", delegate { ShiftTransform(-1, 0, 0); }),
                Workspace.Button("X +", delegate { ShiftTransform(1, 0, 0); }),
                Workspace.Button("Y −", delegate { ShiftTransform(0, -1, 0); }),
                Workspace.Button("Y +", delegate { ShiftTransform(0, 1, 0); }),
                Workspace.Button("Z −", delegate { ShiftTransform(0, 0, -1); }),
                Workspace.Button("Z +", delegate { ShiftTransform(0, 0, 1); }),
                Workspace.BarLabel("蓝框为原位置 · 绿色可放置 · 红色重叠 · 回车确认，Esc 放弃")
            };
            foreach (var tool in transformTools) tool.Visible = false;
            moveSelection.Enabled = copySelection.Enabled = false;
            freeGrid.CheckedChanged += delegate
            {
                snapOffsetNudge = 0;
                ClearGhost();
                statusLabel.Text = freeGrid.Checked ? "自由网格 · 可在空地搭建多个独立结构 · Q/E 调层" : "贴面模式 · 新零件须接触已有积木";
            };
        }

        internal string[] SelectedCircuitParts()
        {
            if (assembly.CircuitLinks == null) return new string[0];
            return assembly.CircuitLinks.Where(link => selectedBlocks.Contains(link.Key))
                .SelectMany(link => link.Value).ToArray();
        }

        internal void SelectCircuitParts(string[] ids)
        {
            if (assembly.CircuitLinks == null || runMode) return;
            var matches = assembly.CircuitLinks.Where(link => link.Value.Any(ids.Contains))
                .Select(link => link.Key).ToList();
            selectedBlocks.Clear();
            selectedBlocks.UnionWith(matches);
            var first = assembly.Instances.FirstOrDefault(block => selectedBlocks.Contains(block.Id));
            if (first != null)
            {
                selectingFromViewport = true;
                try { SelectBlockInInspector(first); }
                finally { selectingFromViewport = false; }
                statusLabel.Text = "已定位原理图元件 · " + string.Join("、",
                    assembly.Instances.Where(block => selectedBlocks.Contains(block.Id)).Select(block => block.Designator).ToArray());
            }
            DrawSelection();
            UpdateJointPairHint();
        }

        private void SelectBlocks(BlockInstance hit, bool extend)
        {
            if (!extend) selectedBlocks.Clear();
            if (hit != null)
            {
                if (!selectedBlocks.Add(hit.Id)) selectedBlocks.Remove(hit.Id);
                if (selectedBlocks.Contains(hit.Id))
                {
                    selectingFromViewport = true;
                    try { SelectBlockInInspector(hit); }
                    finally { selectingFromViewport = false; }
                }
            }
            DrawSelection();
            UpdateJointPairHint();
            statusLabel.Text = selectedBlocks.Count == 0 ? "点击积木选择，Ctrl+单击可多选" :
                "已选 " + selectedBlocks.Count + " 块 · Ctrl+单击增减 · G 移动 · Ctrl+D 复制 · Delete 删除";
        }

        private void DrawSelection()
        {
            if (selectionOutline != null) viewport.Children.Remove(selectionOutline);
            selectionOutline = null;
            var selection = assembly.Instances.Where(b => selectedBlocks.Contains(b.Id)).ToList();
            selectedBlocks.IntersectWith(selection.Select(b => b.Id));
            moveSelection.Enabled = copySelection.Enabled = selection.Count != 0;
            if (selection.Count == 0 || runMode) return;
            var points = new Point3DCollection();
            var g = assembly.GridMeters;
            foreach (var b in selection)
            {
                var size = BlockAssembly.EffectiveSize(b);
                var corners = new Point3D[8];
                for (var k = 0; k < 8; k++)
                    corners[k] = new Point3D(
                        (b.X + ((k & 1) == 0 ? -.035 : size[0] + .035)) * g,
                        (b.Y + ((k & 2) == 0 ? -.035 : size[1] + .035)) * g,
                        (b.Z + ((k & 4) == 0 ? -.035 : size[2] + .035)) * g);
                for (var i = 0; i < 8; i++)
                    for (var axis = 1; axis <= 4; axis *= 2)
                        if ((i & axis) == 0) { points.Add(corners[i]); points.Add(corners[i | axis]); }
            }
            selectionOutline = new LinesVisual3D { Points = points, Thickness = 1.8, Color = Color.FromRgb(48, 186, 250) };
            viewport.Children.Add(selectionOutline);
        }

        private void StartTransform(bool copy)
        {
            if (runMode || transformDraft != null || selectedBlocks.Count == 0) return;
            try
            {
                if (wireMode) ToggleWireMode();
                if (placeMode || deleteMode) ExitToSelectMode();
                savedSideScrollY = sideScrollHost.ScrollOffset;
                savedPaletteScrollY = paletteScrollHost.ScrollOffset;
                var draft = new BlockTransform(assembly, selectedBlocks, copy);
                if (copy) draft.MoveTo(draft.X, draft.Y + draft.Depth + 1, draft.Z);
                transformDraft = draft;
                SetTransformTools(true);
                previewOrigin = System.Windows.Input.Mouse.GetPosition(viewport.Viewport);
                DrawTransform();
                host.Focus();
                viewport.Focus();
            }
            catch (Exception ex) { FinishTransform(false); statusLabel.Text = ex.Message; }
        }

        private void SetTransformTools(bool editing)
        {
            topBar.SuspendLayout();
            topBar.MinimumSize = editing ? new System.Drawing.Size(0, topBar.Height) : System.Drawing.Size.Empty;
            foreach (Control c in topBar.Controls)
                if (!driveTools.Contains(c)) c.Visible = transformTools.Contains(c) == editing;
            topBar.ResumeLayout(true);
            sideScrollHost.Enabled = paletteScrollHost.Enabled = !editing;
            sideScrollHost.ScrollOffset = savedSideScrollY;
            paletteScrollHost.ScrollOffset = savedPaletteScrollY;
        }

        private void FinishTransform(bool apply)
        {
            if (transformDraft == null) return;
            var draft = transformDraft;
            BlockAssembly updated = null;
            if (apply)
            {
                try { updated = draft.Commit(); }
                catch (Exception ex) { statusLabel.Text = ex.Message; return; }
            }
            if (transformPreview != null) viewport.Children.Remove(transformPreview);
            transformDraft = null;
            previewOrigin = null;
            grabSelection = false;
            transformPreview = null;
            transformPreviewTranslate = null;
            HideTransformHud();
            SetTransformTools(false);
            if (apply)
            {
                PushUndo();
                assembly = updated;
                selectedBlocks.Clear();
                selectedBlocks.UnionWith(draft.Parts.Select(b => b.Id));
                selectedInspectorBlockId = selectedBlocks.First();
                if (draft.IsCopy) { electricalSynced = false; wireCurrents.Clear(); }
                CommitAndRefresh(false, !draft.IsCopy);
                sideScrollHost.ScrollOffset = savedSideScrollY;
                paletteScrollHost.ScrollOffset = savedPaletteScrollY;
            }
            statusLabel.Text = !apply ? "预览已取消 · 原装配未修改" :
                (draft.IsCopy ? "已复制 " : "已移动 ") + selectedBlocks.Count + " 块 · Ctrl+Z 撤销";
            host.Focus();
            viewport.Focus();
        }

        private void HideTransformHud()
        {
            if (transformHudBorder != null)
                transformHudBorder.Visibility = System.Windows.Visibility.Collapsed;
        }

        private void UpdateTransformHud(BlockTransform edit, bool valid)
        {
            if (transformHudBorder == null || edit == null) return;
            var gMm = (assembly.GridMeters > 0 ? assembly.GridMeters : BlockAssembly.DefaultGrid) * 1000.0;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var modeText = edit.IsCopy ? "复制预览" : "移动预览";
            transformHudHeader.Text = modeText + " · 已选 " + edit.PartCount + " 件";
            transformHudCoords.Text = string.Format(inv,
                "网格: ({0}, {1}, {2})   物理: ({3:0.#}, {4:0.#}, {5:0.#}) mm",
                edit.X, edit.Y, edit.Z, edit.X * gMm, edit.Y * gMm, edit.Z * gMm);
            if (valid)
            {
                transformHudBorder.BorderBrush = HudValidBorder;
                transformHudStatus.Foreground = HudValidText;
                transformHudStatus.Text = "可放置 · Enter/左键确认 · Esc/右键取消 · R/F 旋转 · Q/E 升降";
            }
            else
            {
                var conflicts = edit.GetConflictNames(4);
                var conflictText = conflicts.Length > 0 ? string.Join("、", conflicts) : "已有积木";
                transformHudBorder.BorderBrush = HudInvalidBorder;
                transformHudStatus.Foreground = HudInvalidText;
                transformHudStatus.Text = "位置重叠 · 冲突零件：" + conflictText;
            }
            transformHudBorder.Visibility = System.Windows.Visibility.Visible;
        }

        private static void ApplyGhostTint(Visual3D root, bool valid)
        {
            if (root == null) return;
            var brush = valid ? GhostValidBrush : GhostInvalidBrush;
            var stack = new Stack<Visual3D>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                var meshEl = current as MeshElement3D;
                if (meshEl != null)
                {
                    meshEl.Fill = brush;
                    continue;
                }
                var mv = current as ModelVisual3D;
                if (mv != null)
                {
                    var gm = mv.Content as GeometryModel3D;
                    if (gm != null)
                    {
                        var mat = new DiffuseMaterial(brush);
                        gm.Material = mat;
                        gm.BackMaterial = mat;
                    }
                    var mg = mv.Content as Model3DGroup;
                    if (mg != null)
                    {
                        var mat = new DiffuseMaterial(brush);
                        foreach (var childModel in mg.Children)
                        {
                            var childGm = childModel as GeometryModel3D;
                            if (childGm != null) { childGm.Material = mat; childGm.BackMaterial = mat; }
                        }
                    }
                    for (var i = 0; i < mv.Children.Count; i++)
                        stack.Push(mv.Children[i]);
                }
            }
        }

        private void DrawTransform(bool translationOnly = false)
        {
            var edit = transformDraft;
            if (edit == null) return;
            var valid = !edit.Overlaps;
            if (translationOnly && transformPreview != null)
            {
                var g = assembly.GridMeters;
                if (transformPreviewTranslate == null)
                {
                    transformPreviewTranslate = new TranslateTransform3D();
                    transformPreview.Transform = transformPreviewTranslate;
                }
                transformPreviewTranslate.OffsetX = (edit.X - drawnX) * g;
                transformPreviewTranslate.OffsetY = (edit.Y - drawnY) * g;
                transformPreviewTranslate.OffsetZ = (edit.Z - drawnZ) * g;
                if (drawnValid != valid)
                {
                    drawnValid = valid;
                    ApplyGhostTint(transformPreview, valid);
                }
            }
            else
            {
                if (transformPreview != null) viewport.Children.Remove(transformPreview);
                drawnValid = valid;
                drawnX = edit.X; drawnY = edit.Y; drawnZ = edit.Z;
                transformPreview = new ModelVisual3D();
                transformPreviewTranslate = new TranslateTransform3D();
                transformPreview.Transform = transformPreviewTranslate;
                foreach (var b in edit.Parts)
                    transformPreview.Children.Add(CreateGhostBlockVisual(b, valid));
                viewport.Children.Add(transformPreview);
            }
            UpdateTransformHud(edit, valid);
            if (valid)
            {
                statusLabel.Text = (edit.IsCopy ? "复制" : "移动") +
                    " (" + edit.X + ", " + edit.Y + ", " + edit.Z + ") · 方向键微调 · Q/E 升降 · R/F 旋转 · 左键确认 · 右键取消";
            }
            else
            {
                var conflicts = edit.GetConflictNames(3);
                statusLabel.Text = "位置重叠 (" + edit.X + ", " + edit.Y + ", " + edit.Z + ") · 冲突：" +
                    (conflicts.Length > 0 ? string.Join("、", conflicts) : "已有积木") + " · 移动后再确认";
            }
        }

        private void PositionTransform(Point pos)
        {
            var edit = transformDraft;
            if (edit == null) return;
            if (previewOrigin.HasValue && (pos - previewOrigin.Value).Length < 4) return;
            previewOrigin = null;
            var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, pos);
            if (ray == null || Math.Abs(ray.Direction.Z) < 1e-5) return;
            var g = assembly.GridMeters;
            var t = (edit.Z * g - ray.Origin.Z) / ray.Direction.Z;
            if (t <= 0 || t > 30) return;
            var p = ray.Origin + ray.Direction * t;
            int x = (int)Math.Round(p.X / g - (grabSelection ? grabX : edit.Width * .5));
            int y = (int)Math.Round(p.Y / g - (grabSelection ? grabY : edit.Depth * .5));
            if (x != edit.X || y != edit.Y) ShiftTransform(x - edit.X, y - edit.Y, 0);
        }

        private void ShiftTransform(int dx, int dy, int dz)
        {
            var edit = transformDraft;
            try { edit.MoveTo(edit.X + dx, edit.Y + dy, edit.Z + dz); DrawTransform(true); }
            catch (Exception ex) { statusLabel.Text = ex.Message; }
        }

        private void BeginGrab()
        {
            StartTransform(false);
            if (transformDraft == null) { grabSelection = false; return; }
            var ray = Viewport3DHelper.Point2DtoRay3D(viewport.Viewport, pointerDownPos);
            if (ray == null || Math.Abs(ray.Direction.Z) < 1e-5) { FinishTransform(false); return; }
            var g = assembly.GridMeters;
            var anchor = ray.Origin + ray.Direction * ((transformDraft.Z * g - ray.Origin.Z) / ray.Direction.Z);
            grabX = anchor.X / g - transformDraft.X;
            grabY = anchor.Y / g - transformDraft.Y;
            previewOrigin = null;
        }

        private bool SelectionShortcut(Keys key)
        {
            if (transformDraft != null)
            {
                switch (key)
                {
                    case Keys.Escape: FinishTransform(false); break;
                    case Keys.Enter: FinishTransform(true); break;
                    case Keys.Left: ShiftTransform(-1, 0, 0); break;
                    case Keys.Right: ShiftTransform(1, 0, 0); break;
                    case Keys.Down: ShiftTransform(0, -1, 0); break;
                    case Keys.Up: ShiftTransform(0, 1, 0); break;
                    case Keys.Q: ShiftTransform(0, 0, -1); break;
                    case Keys.E: ShiftTransform(0, 0, 1); break;
                    case Keys.R: case Keys.F: transformDraft.Rotate(key == Keys.F); DrawTransform(); break;
                    default: return (key & Keys.Control) == 0 || key == (Keys.Control | Keys.Z) || key == (Keys.Control | Keys.Y);
                }
                return true;
            }
            if (wireMode || placeMode || deleteMode) return false;
            if (key == (Keys.Control | Keys.A))
            {
                selectedBlocks.UnionWith(assembly.Instances.Select(b => b.Id));
                DrawSelection();
                statusLabel.Text = "全选 " + selectedBlocks.Count + " 块 · G 移动 · Ctrl+D 复制";
                return true;
            }
            if (selectedBlocks.Count == 0) return false;
            if (key == Keys.Escape) { SelectBlocks(null, false); return true; }
            if (key == Keys.G || key == (Keys.Control | Keys.D)) { StartTransform(key != Keys.G); return true; }
            if (key == Keys.R || key == Keys.F)
            {
                StartTransform(false);
                if (transformDraft != null) { transformDraft.Rotate(key == Keys.F); DrawTransform(); }
                return true;
            }
            if (key != Keys.Delete) return false;
            PushUndo();
            foreach (var id in selectedBlocks) assembly.Remove(id);
            selectedBlocks.Clear();
            selectedInspectorBlockId = null;
            electricalSynced = false;
            wireCurrents.Clear();
            CommitAndRefresh(false);
            statusLabel.Text = "已删除所选积木与相关连线 · Ctrl+Z 可恢复";
            return true;
        }
    }
}
