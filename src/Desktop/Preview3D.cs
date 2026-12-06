using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ElectroForge.Core;
using HelixToolkit.Wpf;

namespace ElectroForge.Desktop
{
    internal sealed class Preview3D : System.Windows.Forms.UserControl
    {
        private readonly HelixViewport3D viewport = new HelixViewport3D();
        private ModelVisual3D attached;

        public Preview3D()
        {
            Dock = System.Windows.Forms.DockStyle.Fill;
            viewport.ShowCoordinateSystem = true;
            viewport.ShowViewCube = true;
            viewport.Background = new LinearGradientBrush(Color.FromRgb(247, 249, 252), Color.FromRgb(226, 233, 242),
                new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
            viewport.Camera = new PerspectiveCamera(new Point3D(6, -11, 10), new Vector3D(-6, 11, -8),
                new Vector3D(0, 0, 1), 42);
            Controls.Add(new ElementHost { Dock = System.Windows.Forms.DockStyle.Fill, Child = viewport, AccessibleName = "三维装配预览" });
            var bar = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Top, Height = 34, BackColor = Theme.SurfaceAlt };
            bar.Paint += delegate(object sender, System.Windows.Forms.PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Theme.DrawIcon(e.Graphics, "cube", new System.Drawing.RectangleF(14, 9, 16, 16), Theme.Accent);
                Theme.Label(e.Graphics, "根据原理图生成的布局示意 · 右键拖动旋转，滚轮缩放", Theme.Small,
                    new System.Drawing.Rectangle(38, 0, bar.Width - 44, bar.Height), Theme.Muted,
                    System.Windows.Forms.TextFormatFlags.VerticalCenter | System.Windows.Forms.TextFormatFlags.SingleLine);
                using (var pen = new System.Drawing.Pen(Theme.Border))
                    e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
            };
            Controls.Add(bar);
        }

        public void Render(Project project)
        {
            var items = LayoutItem.For(project);
            viewport.Children.Clear();
            viewport.Children.Add(new DefaultLights());
            if (items.Count == 0) return;
            var spanX = Math.Max(4, items.Max(item => item.Center.X) / 46 + 1.8);
            var spanY = Math.Max(4, items.Max(item => item.Center.Y) / 46 + 1.6);
            viewport.Children.Add(new BoxVisual3D { Center = new Point3D(spanX / 2 - 1, 1 - spanY / 2, -0.15),
                Length = spanX, Width = spanY, Height = 0.24, Fill = new SolidColorBrush(Color.FromRgb(25, 85, 76)) });
            var nets = new Dictionary<string, List<Point3D>>();
            foreach (var item in items)
            {
                var fill = item.Device ? Color.FromRgb(32, 60, 72) :
                    item.Kind == Circuit.Led ? Color.FromRgb(202, 59, 77) : Color.FromRgb(230, 169, 92);
                viewport.Children.Add(new BoxVisual3D { Center = new Point3D(item.Center.X / 46, -item.Center.Y / 46, 0.18),
                    Length = 1.38, Width = item.Device ? Math.Max(0.75, item.Height / 60) : 0.55, Height = 0.42,
                    Fill = new SolidColorBrush(fill) });
                for (var i = 0; i < item.Nets.Length; i++)
                {
                    var point = item.Pin(i);
                    var p = new Point3D(point.X / 46, -point.Y / 46, 0.13);
                    List<Point3D> pins;
                    if (!nets.TryGetValue(item.Nets[i], out pins)) nets.Add(item.Nets[i], pins = new List<Point3D>());
                    pins.Add(p);
                    viewport.Children.Add(new SphereVisual3D { Center = p, Radius = 0.09, Fill = Brushes.Orange });
                }
            }
            foreach (var group in nets)
                for (var i = 1; i < group.Value.Count; i++)
                    viewport.Children.Add(new LinesVisual3D { Color = group.Key == "0" ? Colors.SlateGray : Colors.Gold,
                        Thickness = 2, Points = new Point3DCollection { group.Value[i - 1], group.Value[i] } });
            if (attached != null) viewport.Children.Add(attached);
            viewport.ZoomExtents();
        }

        public void Import(string file)
        {
            var info = new FileInfo(file);
            if (info.Length == 0 || info.Length > 20 * 1024 * 1024 ||
                !new[] { ".obj", ".stl" }.Contains(info.Extension.ToLowerInvariant()))
                throw new InvalidDataException("选择小于 20 MiB 的本地 OBJ 或 STL 文件。");
            var model = new ModelImporter().Load(file);
            if (model == null || model.Bounds.IsEmpty) throw new InvalidDataException("模型缺少可显示的几何。");
            if (attached != null) viewport.Children.Remove(attached);
            attached = new ModelVisual3D { Content = model };
            viewport.Children.Add(attached);
            viewport.ZoomExtents();
        }

        public void ClearImported()
        {
            if (attached != null) viewport.Children.Remove(attached);
            attached = null;
        }
    }
}
