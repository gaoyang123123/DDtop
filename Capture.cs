using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace DDtop
{
    // Call from the STA UI thread. The app manifest opts into physical, per-monitor coordinates.
    public static class ScreenCapture
    {
        private static SnipWindow active;

        public static void Start(Action<Bitmap> translate, Action finished = null)
        {
            if (active != null && !active.IsDisposed)
            {
                active.Activate();
                if (finished != null) finished();
                return;
            }

            Bitmap desktop = null;
            try
            {
                Screen[] screens = Screen.AllScreens;
                Rectangle area = screens[0].Bounds;
                foreach (Screen screen in screens) area = Rectangle.Union(area, screen.Bounds);
                desktop = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
                using (Graphics graphics = Graphics.FromImage(desktop))
                {
                    foreach (Screen screen in screens)
                    {
                        Rectangle bounds = screen.Bounds;
                        Point destination = new Point(bounds.X - area.X, bounds.Y - area.Y);
                        graphics.CopyFromScreen(bounds.Location, destination, bounds.Size);
                    }
                }
                active = new SnipWindow(desktop, area, translate);
                desktop = null;
                active.FormClosed += delegate { active = null; if (finished != null) finished(); };
                active.Show();
                active.Activate();
            }
            catch (Exception ex)
            {
                if (desktop != null) desktop.Dispose();
                if (active != null) active.Dispose();
                active = null;
                if (finished != null) finished();
                Error("无法读取桌面", ex);
            }
        }

        public static void PinClipboard()
        {
            try
            {
                using (Image clipboard = Clipboard.GetImage())
                {
                    if (clipboard == null)
                    {
                        MessageBox.Show("剪贴板里还没有图片。先复制图片，或截取一个区域。", "奶娃贴图");
                        return;
                    }
                    Pin(new Bitmap(clipboard), Cursor.Position);
                }
            }
            catch (Exception ex) { Error("无法读取剪贴板图片", ex); }
        }

        internal static void Pin(Bitmap image, Point anchor)
        {
            PinWindow window = null;
            try
            {
                window = new PinWindow(image, anchor);
                window.Show();
            }
            catch
            {
                if (window == null) image.Dispose();
                else window.Dispose();
                throw;
            }
        }

        internal static bool Save(IWin32Window owner, Image image)
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "保存截图";
                dialog.Filter = "PNG 图片 (*.png)|*.png";
                dialog.DefaultExt = "png";
                dialog.FileName = "DDtop-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
                image.Save(dialog.FileName, ImageFormat.Png);
                return true;
            }
        }

        internal static void Error(string action, Exception ex)
        {
            MessageBox.Show(action + "。\n" + ex.Message, "DDtop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal sealed class SnipWindow : Form
    {
        private enum MarkTool { Pen, Box, Arrow, Redact }
        [Flags]
        private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }
        private sealed class Mark
        {
            internal MarkTool Tool;
            internal readonly List<Point> Points = new List<Point>();

            internal void Draw(Graphics g, Pen pen)
            {
                Point a = Points[0], b = Points[Points.Count - 1];
                if (Tool == MarkTool.Redact)
                {
                    // Paint every selected pixel fully opaque, including both drag endpoints.
                    Rectangle fill = OrderedRect(a, b);
                    SmoothingMode previousMode = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.None;
                    g.FillRectangle(Brushes.Black, fill.X, fill.Y, fill.Width + 1, fill.Height + 1);
                    g.SmoothingMode = previousMode;
                    return;
                }
                if (a == b && Points.Count < 3)
                {
                    g.FillEllipse(pen.Brush, a.X - 2, a.Y - 2, 4, 4);
                    return;
                }
                if (Tool == MarkTool.Pen) g.DrawLines(pen, Points.ToArray());
                else if (Tool == MarkTool.Box)
                {
                    Rectangle rectangle = OrderedRect(a, b);
                    if (rectangle.Width > 0 && rectangle.Height > 0) g.DrawRectangle(pen, rectangle);
                    else g.DrawLine(pen, a, b);
                }
                else
                {
                    using (Pen arrow = (Pen)pen.Clone())
                    using (AdjustableArrowCap cap = new AdjustableArrowCap(4, 5))
                    {
                        arrow.CustomEndCap = cap;
                        g.DrawLine(arrow, a, b);
                    }
                }
            }
        }

        private readonly Bitmap desktop;
        private readonly Rectangle monitorUnion;
        private readonly Action<Bitmap> translate;
        private readonly FlowLayoutPanel toolbar = new FlowLayoutPanel();
        private readonly ToolTip tips = new ToolTip();
        private readonly Dictionary<MarkTool, Button> toolButtons = new Dictionary<MarkTool, Button>();
        private readonly List<Mark> marks = new List<Mark>();
        private Rectangle selection;
        private Point anchor;
        private bool selecting;
        private Edge resizing;
        private Rectangle beforeResize;
        private Mark current;
        private MarkTool tool = MarkTool.Pen;
        private static readonly Color Accent = Color.FromArgb(85, 228, 168);

        internal SnipWindow(Bitmap image, Rectangle area, Action<Bitmap> translateCallback)
        {
            desktop = image;
            monitorUnion = area;
            translate = translateCallback;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = area;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            Text = "奶娃截图";
            KeyPreview = true;
            toolbar.AutoSize = true;
            toolbar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            toolbar.WrapContents = true;
            toolbar.BackColor = Color.FromArgb(35, 43, 49);
            toolbar.Padding = new Padding(3);
            toolbar.Visible = false;
            toolbar.Cursor = Cursors.Default;
            Controls.Add(toolbar);
            AddTool("画笔", MarkTool.Pen);
            AddTool("方框", MarkTool.Box);
            AddTool("箭头", MarkTool.Arrow);
            AddTool("遮挡", MarkTool.Redact);
            AddButton("撤销", "Ctrl+Z", Undo);
            AddButton("重选", "重新框选", Reset);
            AddButton("复制", "Enter / Ctrl+C", delegate { Finish("copy"); });
            AddButton("保存", "Ctrl+S", delegate { Finish("save"); });
            AddButton("贴图", "P", delegate { Finish("pin"); });
            if (translate != null) AddButton("翻译", "T", delegate { Finish("translate"); });
            AddButton("取消", "Esc", Close);
            UpdateTool();
        }

        private Button AddButton(string label, string tip, Action click)
        {
            Button button = new Button();
            button.Text = label;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.ForeColor = Color.White;
            button.Padding = new Padding(4, 2, 4, 2);
            button.Margin = new Padding(1);
            button.Click += delegate { click(); };
            tips.SetToolTip(button, tip);
            toolbar.Controls.Add(button);
            return button;
        }

        private void AddTool(string name, MarkTool value)
        {
            toolButtons[value] = AddButton(name, "在选区内拖动以绘制" + name, delegate { tool = value; UpdateTool(); });
        }

        private void UpdateTool()
        {
            foreach (KeyValuePair<MarkTool, Button> entry in toolButtons)
                entry.Value.BackColor = entry.Key == tool ? Color.FromArgb(42, 121, 89) : toolbar.BackColor;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = monitorUnion;
        }

        private static Rectangle OrderedRect(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X,b.X), Math.Min(a.Y,b.Y), Math.Max(a.X,b.X), Math.Max(a.Y,b.Y));
        }

        private void ShowTools()
        {
            Rectangle screen = RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
            toolbar.MaximumSize = new Size(screen.Width, 0);
            toolbar.Visible = true;
            toolbar.PerformLayout();
            int x = Math.Min(selection.Right - toolbar.Width, screen.Right - toolbar.Width);
            int y = selection.Bottom + 5;
            if (y + toolbar.Height > screen.Bottom) y = selection.Top - toolbar.Height - 5;
            toolbar.Location = new Point(Math.Max(screen.Left, x), Math.Max(screen.Top, Math.Min(screen.Bottom - toolbar.Height, y)));
        }

        private Edge EdgeAt(Point p)
        {
            const int tolerance = 4;
            if (selection.IsEmpty || !Rectangle.Inflate(selection, tolerance + 1, tolerance + 1).Contains(p))
                return Edge.None;
            Edge edge = Edge.None;
            if (Math.Abs(p.X - selection.Left) <= tolerance) edge |= Edge.Left;
            else if (Math.Abs(p.X - selection.Right + 1) <= tolerance) edge |= Edge.Right;
            if (Math.Abs(p.Y - selection.Top) <= tolerance) edge |= Edge.Top;
            else if (Math.Abs(p.Y - selection.Bottom + 1) <= tolerance) edge |= Edge.Bottom;
            return edge;
        }

        private void UpdateCursor(Edge edge)
        {
            switch (edge)
            {
                case Edge.Left: case Edge.Right: Cursor = Cursors.SizeWE; break;
                case Edge.Top: case Edge.Bottom: Cursor = Cursors.SizeNS; break;
                case Edge.Left | Edge.Top: case Edge.Right | Edge.Bottom: Cursor = Cursors.SizeNWSE; break;
                case Edge.Right | Edge.Top: case Edge.Left | Edge.Bottom: Cursor = Cursors.SizeNESW; break;
                default: Cursor = Cursors.Cross; break;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { Close(); return; }
            if (e.Button != MouseButtons.Left) return;
            resizing = EdgeAt(e.Location);
            if (!selection.IsEmpty && resizing == Edge.None && !selection.Contains(e.Location)) return;
            toolbar.Visible = false;
            Capture = true;
            if (resizing != Edge.None)
            {
                beforeResize = selection;
                anchor = e.Location;
            }
            else if (selection.Contains(e.Location))
            {
                current = new Mark();
                current.Tool = tool;
                current.Points.Add(e.Location);
            }
            else
            {
                marks.Clear();
                anchor = e.Location;
                selecting = true;
                selection = Rectangle.Empty;
            }
            Invalidate();
        }

        private void UpdateDrag(Point p)
        {
            if (resizing != Edge.None)
            {
                int dx = p.X - anchor.X, dy = p.Y - anchor.Y;
                int l = beforeResize.Left, r = beforeResize.Right, t = beforeResize.Top, b = beforeResize.Bottom;
                if ((resizing & Edge.Left) != 0) l = Math.Max(0, Math.Min(r - 1, l + dx));
                if ((resizing & Edge.Right) != 0) r = Math.Min(desktop.Width, Math.Max(l + 1, r + dx));
                if ((resizing & Edge.Top) != 0) t = Math.Max(0, Math.Min(b - 1, t + dy));
                if ((resizing & Edge.Bottom) != 0) b = Math.Min(desktop.Height, Math.Max(t + 1, b + dy));
                selection = Rectangle.FromLTRB(l, t, r, b);
            }
            else if (selecting)
            {
                Point edge = new Point(Math.Max(0, Math.Min(desktop.Width, p.X)), Math.Max(0, Math.Min(desktop.Height, p.Y)));
                selection = OrderedRect(anchor, edge);
            }
            else if (current != null)
            {
                p.X = Math.Max(selection.Left, Math.Min(selection.Right - 1, p.X));
                p.Y = Math.Max(selection.Top, Math.Min(selection.Bottom - 1, p.Y));
                if (current.Tool != MarkTool.Pen && current.Points.Count > 1) current.Points[1] = p;
                else if (current.Points[current.Points.Count - 1] != p) current.Points.Add(p);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!selecting && current == null && resizing == Edge.None)
            {
                UpdateCursor(EdgeAt(e.Location));
                return;
            }
            UpdateDrag(e.Location);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || (!selecting && current == null && resizing == Edge.None)) return;
            UpdateDrag(e.Location);
            if (current != null) { marks.Add(current); current = null; }
            selecting = false;
            resizing = Edge.None;
            Capture = false;
            if (selection.Width > 0 && selection.Height > 0) ShowTools();
            else Reset();
            Invalidate();
        }

        private void Reset()
        {
            selecting = false;
            resizing = Edge.None;
            Capture = false;
            selection = Rectangle.Empty;
            current = null;
            marks.Clear();
            toolbar.Visible = false;
            Invalidate();
        }

        private void Undo()
        {
            if (marks.Count > 0) marks.RemoveAt(marks.Count - 1);
            Invalidate();
        }

        private void DrawMarks(Graphics g)
        {
            GraphicsState state = g.Save();
            g.SetClip(selection, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Color.FromArgb(249, 85, 71), 3))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                foreach (Mark mark in marks) mark.Draw(g, pen);
                if (current != null) current.Draw(g, pen);
            }
            g.Restore(state);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(desktop, 0, 0);
            using (Region mask = new Region(ClientRectangle))
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(105, Color.Black)))
            {
                if (!selection.IsEmpty) mask.Exclude(selection);
                g.FillRegion(shade, mask);
            }
            if (selection.Width > 0 && selection.Height > 0)
            {
                DrawMarks(g);
                using (Pen pen = new Pen(Accent)) g.DrawRectangle(pen, selection.X, selection.Y, selection.Width - 1, selection.Height - 1);
                LabelAt(g, selection.Width + " × " + selection.Height, new Point(selection.X, Math.Max(0, selection.Y - 24)));
            }
            else
            {
                Rectangle screen = RectangleToClient(Screen.FromPoint(Cursor.Position).Bounds);
                LabelAt(g, "拖动框选截图    ·    Esc 退出", new Point(screen.X + 20, screen.Y + 20));
            }
        }

        private void LabelAt(Graphics g, string text, Point point)
        {
            Size size = TextRenderer.MeasureText(text, Font);
            Rectangle label = new Rectangle(point, new Size(size.Width + 10, size.Height + 8));
            using (Brush brush = new SolidBrush(Color.FromArgb(36, 44, 48))) g.FillRectangle(brush, label);
            TextRenderer.DrawText(g, text, Font, label, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void Finish(string action)
        {
            if (selecting || resizing != Edge.None || current != null || selection.Width < 1 || selection.Height < 1) return;
            try
            {
                using (Bitmap result = desktop.Clone(selection, PixelFormat.Format32bppRgb))
                {
                    using (Graphics graphics = Graphics.FromImage(result))
                    {
                        graphics.TranslateTransform(-selection.X, -selection.Y);
                        DrawMarks(graphics);
                    }

                    if (action == "copy") Clipboard.SetImage(result);
                    else if (action == "save" && !ScreenCapture.Save(this, result)) return;
                    else if (action == "pin") ScreenCapture.Pin(new Bitmap(result), PointToScreen(selection.Location));
                    else if (action == "translate")
                    {
                        if (translate == null) return;
                        Hide();
                        Bitmap owned = new Bitmap(result);
                        try { translate(owned); }
                        catch { owned.Dispose(); throw; }
                    }
                }
                Close();
            }
            catch (Exception ex)
            {
                Show();
                ScreenCapture.Error("截图操作失败", ex);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Enter || key == (Keys.Control | Keys.C)) { Finish("copy"); return true; }
            if (key == (Keys.Control | Keys.S)) { Finish("save"); return true; }
            if (key == (Keys.Control | Keys.Z)) { Undo(); return true; }
            if (key == Keys.P) { Finish("pin"); return true; }
            if (key == Keys.T) { Finish("translate"); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tips.Dispose(); desktop.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class PinWindow : Form
    {
        private readonly Bitmap image;
        private readonly ContextMenuStrip actions = new ContextMenuStrip();
        private Point dragOffset;
        private bool dragging;
        private double zoom;

        internal PinWindow(Bitmap bitmap, Point anchor)
        {
            image = bitmap;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Text = "奶娃贴图";
            Cursor = Cursors.SizeAll;
            Rectangle work = Screen.FromPoint(anchor).WorkingArea;
            zoom = Math.Min(1.0, Math.Min((double)work.Width / image.Width, (double)work.Height / image.Height));
            ResizeImage();
            Location = new Point(Math.Max(work.Left, Math.Min(work.Right - Width, anchor.X)),
                                 Math.Max(work.Top, Math.Min(work.Bottom - Height, anchor.Y)));
            actions.Items.Add("复制原图", null, delegate { DoAction(delegate { Clipboard.SetImage(image); }); });
            actions.Items.Add("保存原图…", null, delegate { DoAction(delegate { ScreenCapture.Save(this, image); }); });
            actions.Items.Add("实际大小", null, delegate { zoom = 1; ResizeImage(); });
            actions.Items.Add("关闭贴图", null, delegate { Close(); });
            ContextMenuStrip = actions;
        }

        private void DoAction(Action action)
        {
            try { action(); }
            catch (Exception ex) { ScreenCapture.Error("贴图操作失败", ex); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(image, ClientRectangle);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.FromArgb(96, 181, 148), ButtonBorderStyle.Solid);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragOffset = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Point pointer = Cursor.Position;
            Location = new Point(pointer.X - dragOffset.X, pointer.Y - dragOffset.Y);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            Capture = false;
        }

        private void ResizeImage()
        {
            ClientSize = new Size(Math.Max(1, (int)Math.Round(image.Width * zoom)), Math.Max(1, (int)Math.Round(image.Height * zoom)));
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            zoom = Math.Max(0.05, Math.Min(4.0, zoom * Math.Pow(1.15, e.Delta / 120.0)));
            ResizeImage();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            if (key == (Keys.Control | Keys.C)) { DoAction(delegate { Clipboard.SetImage(image); }); return true; }
            if (key == (Keys.Control | Keys.S)) { DoAction(delegate { ScreenCapture.Save(this, image); }); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { actions.Dispose(); image.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
