using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    /// <summary>Scaled preview of the original KiCad drawing with pin dots.</summary>
    internal sealed class LibraryPreview : Control
    {
        private KiCadLibrarySymbol symbol;

        internal LibraryPreview()
        {
            DoubleBuffered = true;
            BackColor = Theme.Surface;
            AccessibleName = "符号预览";
        }

        internal KiCadLibrarySymbol Symbol
        {
            get { return symbol; }
            set { symbol = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            Theme.FillRounded(g, box, 8, Theme.SurfaceAlt);
            Theme.StrokeRounded(g, box, 8, Theme.Border);
            var drawing = symbol == null ? null : symbol.Preview ?? symbol.Drawing;
            if (drawing == null || drawing.Strokes == null || drawing.Strokes.Count == 0)
            {
                Theme.Label(g, symbol == null ? "符号\n预览" : "无图形", Theme.Small,
                    box, Theme.Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            var scale = Math.Min((Width - 20) / 96f, (Height - 18) / 96f);
            if (scale <= 0) return;
            var state = g.Save();
            try
            {
                g.TranslateTransform((Width - 96 * scale) / 2, (Height - 96 * scale) / 2);
                g.ScaleTransform(scale, scale);
                using (var pen = new Pen(Theme.Symbol, 1.6f))
                using (var dot = new SolidBrush(Theme.Accent))
                {
                    LibraryDrawing.Paint(g, pen, drawing);
                    foreach (var stroke in drawing.Strokes.Where(item => item.PinIndex > 0))
                        if (stroke.XY.Length >= 2)
                            g.FillEllipse(dot, (float)stroke.XY[0] - 3, (float)stroke.XY[1] - 3, 6, 6);
                }
            }
            finally { g.Restore(state); }
        }
    }

    /// <summary>Bottom card of the explorer: preview plus terminals, model status and source.</summary>
    internal sealed class LibraryDetail : TableLayoutPanel
    {
        private readonly LibraryPreview preview = new LibraryPreview { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
        private readonly Label title = new Label { AutoSize = false, Dock = DockStyle.Fill, Font = Theme.BodyBold,
            ForeColor = Theme.Ink, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label meta = new Label { AutoSize = false, Dock = DockStyle.Fill, Font = Theme.Small,
            ForeColor = Theme.Muted, AutoEllipsis = true, TextAlign = ContentAlignment.TopLeft };
        private readonly Label source = new Label { AutoSize = false, Dock = DockStyle.Fill, Font = Theme.Small,
            ForeColor = Theme.Faint, AutoEllipsis = true, TextAlign = ContentAlignment.TopLeft };
        private readonly UiButton favorite = new UiButton { Text = "收藏", AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
        private readonly UiButton place = new UiButton { Text = "放置", Kind = ButtonKind.Primary, AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
        private readonly UiButton map = new UiButton { Text = "模型…", AutoSize = true, Margin = new Padding(0, 0, 6, 0) };
        private readonly Label hint = new Label { Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Faint,
            AutoEllipsis = true, TextAlign = ContentAlignment.TopLeft, Margin = new Padding(0, 4, 0, 0) };
        private KiCadLibrarySymbol symbol;
        private Action placeAction;

        internal string TitleText { get { return title.Text; } }
        internal string MetaText { get { return meta.Text; } }

        internal event Action<KiCadLibrarySymbol> PlaceRequested;
        internal event Action<KiCadLibrarySymbol> MapRequested;
        internal event Action<KiCadLibrarySymbol> FavoriteRequested;
        internal event Action Opened;

        internal LibraryDetail()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Surface;
            ColumnCount = 1;
            RowCount = 3;
            Padding = new Padding(9, 6, 9, 6);
            RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            var head = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.Controls.Add(preview, 0, 0);
            var texts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            texts.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            texts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            texts.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
            texts.Controls.Add(title, 0, 0);
            texts.Controls.Add(meta, 0, 1);
            texts.Controls.Add(source, 0, 2);
            head.Controls.Add(texts, 1, 0);
            Controls.Add(head, 0, 0);
            Controls.Add(hint, 0, 1);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            favorite.Click += delegate { if (symbol != null && FavoriteRequested != null) FavoriteRequested(symbol); };
            place.Click += delegate
            {
                if (symbol != null && PlaceRequested != null) PlaceRequested(symbol);
                else if (placeAction != null) placeAction();
            };
            map.Click += delegate { if (symbol != null && MapRequested != null) MapRequested(symbol); };
            buttons.Controls.AddRange(new Control[] { favorite, place, map });
            Controls.Add(buttons, 0, 2);
            DoubleClick += delegate { if (Opened != null) Opened(); };
            foreach (Control control in new Control[] { preview, title, meta, source, hint })
                control.DoubleClick += delegate { if (Opened != null) Opened(); };
            Show(null);
        }

        internal void ShowInfo(string titleText, string metaText, string footText, bool canPlace, Action onPlace = null)
        {
            symbol = null;
            placeAction = onPlace;
            preview.Symbol = null;
            title.Text = titleText;
            meta.Text = metaText;
            source.Text = footText;
            hint.Text = "";
            favorite.Enabled = false;
            place.Enabled = canPlace;
            map.Enabled = false;
            favorite.Text = "收藏";
        }

        internal void Show(KiCadLibrarySymbol value, bool isFavorite = false)
        {
            symbol = value;
            placeAction = null;
            preview.Symbol = value;
            favorite.Enabled = place.Enabled = map.Enabled = value != null;
            if (value == null)
            {
                title.Text = "元件预览";
                meta.Text = "从上方树或搜索中选择一个元件。";
                source.Text = "";
                hint.Text = "双击符号可打开完整符号库；无模型符号会灰显。";
                favorite.Text = "收藏";
                return;
            }
            var name = value.Id.Substring(value.Id.IndexOf(':') + 1);
            title.Text = name;
            meta.Text = (value.Description == null ? "无描述" : value.Description) + Environment.NewLine +
                LibraryCatalog.CategoryOf(value.Id, value.Kind) + " · " + value.PinSummary;
            source.Text = LibraryCatalog.ModelStatus(value) + " · " + LibraryCatalog.Source(value);
            hint.Text = value.Drawing == null
                ? "该符号缺少双端仿真映射，不能直接放置。可点击“模型…”映射为电阻、电容、电感、二极管或开关。"
                : "双击在画布放置；右键或“模型…”可改用其它双端模型。";
            favorite.Text = isFavorite ? "已收藏" : "收藏";
            place.Enabled = value.Drawing != null;
            map.Enabled = value.Kind == null || value.Drawing == null;
        }
    }
}
