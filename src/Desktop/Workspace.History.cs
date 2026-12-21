using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        private readonly List<Project> schematicUndo = new List<Project>();
        private readonly List<Project> schematicRedo = new List<Project>();
        private readonly UiButton undoButton;
        private readonly UiButton redoButton;
        private Project beforePartEdit;
        private bool schematicHistoryChange;

        private void ClearSchematicHistory()
        {
            schematicUndo.Clear();
            schematicRedo.Clear();
            beforePartEdit = null;
            UpdateHistoryButtons();
        }

        private void UpdateHistoryButtons()
        {
            undoButton.Enabled = schematicUndo.Count > 0;
            redoButton.Enabled = schematicRedo.Count > 0;
        }

        private bool RememberSchematic(Project previous, Project next)
        {
            if (Json.ToString(previous) == Json.ToString(next)) return false;
            schematicUndo.Add(previous);
            if (schematicUndo.Count > 100) schematicUndo.RemoveAt(0);
            schematicRedo.Clear();
            UpdateHistoryButtons();
            return true;
        }

        private void BeginPartHistory(object sender, DataGridViewCellCancelEventArgs args)
        {
            if (loading) return;
            try { beforePartEdit = ReadProject(true); }
            catch (InvalidDataException) { beforePartEdit = null; }
        }

        private void EndPartHistory(object sender, DataGridViewCellEventArgs args)
        {
            var previous = beforePartEdit;
            beforePartEdit = null;
            if (loading) return;
            if (previous == null)
            {
                Changed();
                RefreshConnections();
                return;
            }

            try
            {
                var next = ReadProject(true);
                var row = args.RowIndex >= 0 && args.RowIndex < circuit.Rows.Count ? circuit.Rows[args.RowIndex] : null;
                if (row != null)
                {
                    row.ErrorText = "";
                    if (args.RowIndex < next.Parts.Count)
                    {
                        loading = true;
                        try { row.Cells[4].Value = next.Parts[args.RowIndex].Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture); }
                        finally { loading = false; }
                    }
                }
                if (!RememberSchematic(previous, next))
                {
                    // Even if value unchanged after a previous error, clear stale error bar.
                    if (status.Error) ShowMessage("参数已确认");
                    return;
                }
                schematicHistoryChange = true;
                try { Changed(); }
                finally { schematicHistoryChange = false; }
                RefreshConnections(next);
                var editedDesignator = args.RowIndex >= 0 && args.RowIndex < next.Parts.Count ? next.Parts[args.RowIndex].Designator : "";
                ShowMessage(string.IsNullOrEmpty(editedDesignator) ? "已更新元件参数" : "已更新 " + editedDesignator + " 参数");
            }
            catch (InvalidDataException error)
            {
                var part = previous.Parts[args.RowIndex];
                var row = circuit.Rows[args.RowIndex];
                loading = true;
                try
                {
                    row.Cells[0].Value = part.Designator;
                    row.Cells[2].Value = part.Positive;
                    row.Cells[3].Value = part.Negative;
                    row.Cells[4].Value = part.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                }
                finally { loading = false; }
                row.ErrorText = error.Message;
                ShowMessage(error.Message, true);
            }
        }

        private void UndoSchematic() { RestoreSchematic(schematicUndo, schematicRedo, "已撤销原理图修改"); }
        private void RedoSchematic() { RestoreSchematic(schematicRedo, schematicUndo, "已重做原理图修改"); }

        private void RestoreSchematic(List<Project> source, List<Project> destination, string message)
        {
            if (running || instrumentRunning || source.Count == 0) return;
            try
            {
                var current = Snapshot();
                if (source.Count == 0) return;
                var target = source[source.Count - 1];
                schematicHistoryChange = true;
                try { ApplySchematic(target); }
                finally { schematicHistoryChange = false; }
                source.RemoveAt(source.Count - 1);
                destination.Add(current);
                UpdateHistoryButtons();
                ShowMessage(message);
            }
            catch (Exception error) { ShowMessage(error.Message, true); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (currentStage == 1 && modelView != null && modelView.HandleDriveKey(keyData)) return true;
            if (keyData == (Keys.Control | Keys.F))
            {
                FocusPartSearch();
                return true;
            }
            if (keyData == Keys.Escape && view.CancelPlacement()) return true;
            if (view.ContainsFocus && keyData == Keys.Escape && view.ClearInteraction()) return true;
            if (view.ContainsFocus && HandleCanvasShortcut(keyData)) return true;
            if (view.ContainsFocus && !running && !instrumentRunning && view.SelectedItems.Length > 0 &&
                keyData == (Keys.Control | Keys.D))
            {
                var ids = view.SelectedItems;
                CanvasCommand(() =>
                {
                    var next = Snapshot();
                    var copies = new List<string>();
                    foreach (var item in LayoutItem.For(next).Where(item => ids.Contains(item.Id) && !item.Junction))
                        copies.Add(SchematicConnections.DuplicateItem(next, item.Id, item.Center.X + 32, item.Center.Y + 48));
                    if (copies.Count == 0) return;
                    ApplySchematic(next);
                    view.SelectItems(copies);
                });
                return true;
            }
            var historyFocus = view.ContainsFocus || actions.ContainsFocus ||
                (circuit.ContainsFocus && !circuit.IsCurrentCellInEditMode);
            if (historyFocus && keyData == (Keys.Control | Keys.Z))
            {
                UndoSchematic();
                return true;
            }
            if (historyFocus && (keyData == (Keys.Control | Keys.Y) ||
                keyData == (Keys.Control | Keys.Shift | Keys.Z)))
            {
                RedoSchematic();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
