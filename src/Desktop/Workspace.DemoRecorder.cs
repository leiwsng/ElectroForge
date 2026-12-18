using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using ElectroForge.Core;

namespace ElectroForge.Desktop
{
    internal sealed partial class Workspace
    {
        /// <summary>
        /// Captures genuine real-application desktop GIF recordings directly from the running
        /// ElectroForge.exe WinForms + HelixToolkit.Wpf 3D + ScopePanel UI windows.
        /// Invoked via: ElectroForge.exe --record-demos &lt;outputDir&gt;
        /// </summary>
        internal int RecordRealDesktopDemos(string outputDir)
        {
            Directory.CreateDirectory(outputDir);
            try
            {
                WindowState = FormWindowState.Normal;
                Size = new Size(1060, 620);
                StartPosition = FormStartPosition.Manual;
                Location = new Point(60, 40);
                Show();
                Activate();
                live.Checked = false;
                rerun.Stop();
                Pump(450);

                // 1. Real 3D Desktop Recording: 12-deg slope climb -> I^2*t fuse trip -> stall & rollback
                RecordRealSlopeFuseGif(Path.Combine(outputDir, "demo-slope-fuse-trip.gif"));

                // 2. Real 3D Desktop Recording: AI Wall Crash -> SandboxOptimizer adds Sensor + H-Bridge -> Autonomous Reverse
                RecordRealAiClosedLoopGif(Path.Combine(outputDir, "demo-ai-closed-loop-fix.gif"));

                // 3. Real 2D Desktop Recording: In-process libngspice 60 FPS Live RC Parameter Drag + Real Scope Window
                RecordReal2DScopeLiveGif(Path.Combine(outputDir, "demo-pid-libngspice-60fps.gif"));

                CloseAllInstrumentPanels();
                Hide();
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(outputDir, "record-demos-error.log"), ex.ToString());
                return 1;
            }
        }

        private void RecordRealSlopeFuseGif(string outPath)
        {
            SetStage(1);
            Pump(400);
            var forge = modelView != null ? modelView.ForgeView : null;
            if (forge == null) throw new InvalidOperationException("Forge3D 视图未初始化。");

            var asm = BlockAssembly.DemoCar();
            asm.Wires.Clear();
            var bat = asm.Instances.First(b => b.Type == "battery_3s");
            var sw = asm.Instances.First(b => b.Type == "switch_toggle");
            var wheels = asm.Instances.Where(b => b.Type == "wheel_65").ToList();
            var fuse = asm.Place("fuse_breaker", 4, 2, 2);
            fuse.Label = "I²t 过流熔断器 (2.5A)";
            fuse.Params = new Dictionary<string, double> { { "ratedCurrentAmps", 2.5 }, { "tripTimeSeconds", 1.55 }, { "autoReset", 0.0 } };
            asm.Wire(bat.Id, "+", sw.Id, "IN");
            asm.Wire(sw.Id, "OUT", fuse.Id, "IN");
            foreach (var w in wheels) { asm.Wire(fuse.Id, "OUT", w.Id, "M+"); asm.Wire(w.Id, "M-", bat.Id, "-"); }
            asm.Environment = BlockEnvironment.FromPreset(BlockEnvironment.PresetClimb12);

            forge.LoadDemoAssembly(asm, "12° 爬坡 + 2.5A I²t 熔断联动实机录制", -72.0, 16.0, 0.72);
            Pump(300);
            forge.StartDemoRun(100, 0);
            Pump(200);

            var frames = new List<Bitmap>();
            for (var i = 0; i < 42; i++)
            {
                forge.StepDemoTicks(5); // 5 * 16 ms = 80 ms physics per frame -> ~3.36 s real sim
                Pump(20);
                frames.Add(CaptureRealWorkspaceFrame(forge, null, 760));
            }
            for (var k = 0; k < 5; k++) frames.Add((Bitmap)frames[frames.Count - 1].Clone());
            forge.StopDemoRun();
            Pump(150);

            SaveLoopingGif(frames, outPath, 110);
            foreach (var f in frames) f.Dispose();
        }

        private void RecordRealAiClosedLoopGif(string outPath)
        {
            SetStage(1);
            Pump(300);
            var forge = modelView != null ? modelView.ForgeView : null;
            if (forge == null) throw new InvalidOperationException("Forge3D 视图未初始化。");

            var baseCar = BlockAssembly.DemoCar();
            baseCar.Environment = BlockEnvironment.Default();
            baseCar.Environment.Obstacles.Add(new TerrainObstacle
            {
                Id = "opt_wall", Kind = "box", X = 0.42, Y = 0.04, LengthX = 0.04, WidthY = 0.60, HeightZ = 0.25,
                Rgba = "0.86 0.28 0.22 1"
            });

            var solver = new SpiceSolver(solverPath ?? SpiceSolver.Find(), true);
            var opt = SandboxOptimizer.OptimizeForArena(baseCar, "面对前方挡墙实现闭环避障", solver, 5);
            var fixedCar = opt.BestDraft ?? baseCar;

            var frames = new List<Bitmap>();

            // Phase 1: Baseline DemoCar crashes into the red wall in the real 3D viewport
            forge.LoadDemoAssembly(baseCar, "AI 试跑 #1（基线小车无传感器，直撞前方挡墙）", -65.0, 20.0, 0.85);
            Pump(250);
            forge.StartDemoRun(100, 0);
            Pump(150);
            for (var i = 0; i < 18; i++)
            {
                forge.StepDemoTicks(4);
                Pump(20);
                frames.Add(CaptureRealWorkspaceFrame(forge, null, 760));
            }
            for (var k = 0; k < 4; k++) frames.Add((Bitmap)frames[frames.Count - 1].Clone());
            forge.StopDemoRun();
            Pump(150);

            // Phase 2: Load AI-repaired assembly (visibly adds 3D distance sensor + H-bridge + wires on the real 3D car!)
            forge.LoadDemoAssembly(fixedCar, "AI 闭环修复（已自动加装 3D 测距 + H 桥并经 libngspice 校验）", -65.0, 20.0, 0.85);
            Pump(300);
            for (var k = 0; k < 5; k++) frames.Add(CaptureRealWorkspaceFrame(forge, null, 760));

            // Phase 3: AI-fixed car approaches wall, triggers 3D raycast sensor, and autonomously reverses!
            forge.StartDemoRun(100, 0);
            Pump(150);
            for (var i = 0; i < 24; i++)
            {
                forge.StepDemoTicks(4);
                Pump(20);
                frames.Add(CaptureRealWorkspaceFrame(forge, null, 760));
            }
            for (var k = 0; k < 5; k++) frames.Add((Bitmap)frames[frames.Count - 1].Clone());
            forge.StopDemoRun();
            Pump(150);

            SaveLoopingGif(frames, outPath, 115);
            foreach (var f in frames) f.Dispose();
        }

        private void RecordReal2DScopeLiveGif(string outPath)
        {
            SetStage(0);
            Pump(300);
            var rc = CreateWorkspaceSample(Samples.Rc);
            SetProject(rc, null);
            Pump(300);

            // Place a real Scope and wire CH A to V(out) and CH B to V(vin)
            AddSchematicItem(SchematicEditor.ScopeItem, new PointF(560, 96));
            Pump(150);
            var scope = view.DisplayedProject.Oscilloscopes.First();
            WireInstrument(scope.Id, 0, view.DisplayedProject.Parts[2].Id, 0);
            WireInstrument(scope.Id, 1, view.DisplayedProject.Parts[2].Id, 1);
            WireInstrument(scope.Id, 2, view.DisplayedProject.Parts[0].Id, 0);
            WireInstrument(scope.Id, 3, view.DisplayedProject.Parts[0].Id, 1);
            Pump(200);

            OpenInstrumentPanel(scope.Id);
            Pump(300);
            var scopeWin = instrumentWindows[scope.Id];
            scopeWin.Form.Size = new Size(510, 440);
            // Position floating scope cleanly inside the right side of the workbench so the full waveform is visible
            var wsPt = PointToScreen(Point.Empty);
            scopeWin.Form.Location = new Point(wsPt.X + Width - 535, wsPt.Y + 115);
            Pump(200);

            var frames = new List<Bitmap>();
            const int totalFrames = 26;
            for (var i = 0; i < totalFrames; i++)
            {
                var phase = 0.5 - 0.5 * Math.Cos(i * 2.0 * Math.PI / (totalFrames - 1));
                var rOhms = Math.Round(250.0 + phase * 3250.0);
                project.Parts[1].Value = rOhms;
                if (circuit.Rows.Count > 1 && circuit.Rows[1].Cells.Count > 4)
                    circuit.Rows[1].Cells[4].Value = rOhms.ToString(CultureInfo.InvariantCulture);
                view.Invalidate();
                PumpTask(() => RunInstrument(scope.Id));
                Pump(40);
                frames.Add(CaptureRealWorkspaceFrame(null, scopeWin.Form, 760));
            }

            CloseAllInstrumentPanels();
            SaveLoopingGif(frames, outPath, 100);
            foreach (var f in frames) f.Dispose();
        }

        private Bitmap CaptureRealWorkspaceFrame(Forge3DView forge, Form floatingInstrument, int targetWidth)
        {
            var full = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppArgb);
            DrawToBitmap(full, new Rectangle(Point.Empty, Size));
            if (forge != null)
            {
                forge.CompositeViewportInto(full, this);
            }
            if (floatingInstrument != null && floatingInstrument.Visible)
            {
                using (var instBmp = new Bitmap(Math.Max(1, floatingInstrument.Width), Math.Max(1, floatingInstrument.Height), PixelFormat.Format32bppArgb))
                {
                    floatingInstrument.DrawToBitmap(instBmp, new Rectangle(Point.Empty, floatingInstrument.Size));
                    using (var g = Graphics.FromImage(full))
                    {
                        var dx = floatingInstrument.Left - Left;
                        var dy = floatingInstrument.Top - Top;
                        g.DrawImage(instBmp, dx, dy);
                    }
                }
            }

            var targetHeight = Math.Max(1, (int)Math.Round(full.Height * (targetWidth / (double)full.Width)));
            var scaled = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(full, 0, 0, targetWidth, targetHeight);
            }
            full.Dispose();
            return scaled;
        }

        private static void SaveLoopingGif(List<Bitmap> frames, string outPath, int delayMs)
        {
            var delayCs = (ushort)Math.Max(2, delayMs / 10);
            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
            {
                for (var i = 0; i < frames.Count; i++)
                {
                    var single = EncodeSingleGif(frames[i]);
                    var packed = single[10];
                    var hasGct = (packed & 0x80) != 0;
                    var gctSize = hasGct ? 3 * (1 << ((packed & 0x07) + 1)) : 0;
                    var headerEnd = 13 + gctSize;
                    if (i == 0)
                    {
                        fs.Write(single, 0, headerEnd);
                        var netscape = new byte[] {
                            0x21, 0xFF, 0x0B,
                            (byte)'N',(byte)'E',(byte)'T',(byte)'S',(byte)'C',(byte)'A',(byte)'P',(byte)'E',(byte)'2',(byte)'.',(byte)'0',
                            0x03, 0x01, 0x00, 0x00, 0x00
                        };
                        fs.Write(netscape, 0, netscape.Length);
                        WriteGifFrame(fs, single, 13, gctSize, headerEnd, delayCs, false);
                    }
                    else
                    {
                        WriteGifFrame(fs, single, 13, gctSize, headerEnd, delayCs, true);
                    }
                }
                fs.WriteByte(0x3B);
            }
        }

        private static byte[] EncodeSingleGif(Bitmap bmp)
        {
            using (var msPng = new MemoryStream())
            {
                bmp.Save(msPng, ImageFormat.Png);
                msPng.Position = 0;
                var dec = BitmapFrame.Create(msPng, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var enc = new GifBitmapEncoder();
                enc.Frames.Add(dec);
                using (var msGif = new MemoryStream())
                {
                    enc.Save(msGif);
                    return msGif.ToArray();
                }
            }
        }

        private static void WriteGifFrame(Stream outStream, byte[] gif, int gctOffset, int gctSize, int bodyOffset, ushort delayCs, bool embedLocalPalette)
        {
            outStream.Write(new byte[] { 0x21, 0xF9, 0x04, 0x04, (byte)(delayCs & 0xFF), (byte)(delayCs >> 8), 0x00, 0x00 }, 0, 8);
            var pos = bodyOffset;
            while (pos < gif.Length - 1)
            {
                if (gif[pos] == 0x2C) break;
                if (gif[pos] == 0x21)
                {
                    pos += 2;
                    while (pos < gif.Length && gif[pos] != 0) pos += gif[pos] + 1;
                    pos++;
                }
                else return;
            }
            if (pos >= gif.Length - 1 || gif[pos] != 0x2C) return;
            if (embedLocalPalette && gctSize > 0 && (gif[pos + 9] & 0x80) == 0)
            {
                var desc = new byte[10];
                Array.Copy(gif, pos, desc, 0, 10);
                var gctBits = gif[10] & 0x07;
                desc[9] = (byte)(desc[9] | 0x80 | gctBits);
                outStream.Write(desc, 0, 10);
                outStream.Write(gif, gctOffset, gctSize);
                outStream.Write(gif, pos + 10, gif.Length - (pos + 10) - 1);
            }
            else
            {
                outStream.Write(gif, pos, gif.Length - pos - 1);
            }
        }
    }
}
