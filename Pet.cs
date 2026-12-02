using System;
using System.Drawing;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace DDtop
{
    internal static class LocalStorage
    {
        internal static string Root
        {
            get
            {
                var configured = Environment.GetEnvironmentVariable("DDTOP_DATA_DIR");
                return String.IsNullOrWhiteSpace(configured)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DDtop")
                    : Path.GetFullPath(configured);
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\DDtop.DesktopPet", out first))
            {
                if (!first)
                {
                    MessageBox.Show("奶娃已经上工了。从系统托盘打开 DDtop 即可。", "DDtop");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { using (var pet = new PetWindow()) Application.Run(pet); }
                catch (Exception error)
                {
                    MessageBox.Show("DDtop 启动失败。\n" + error.Message, "DDtop", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }

    internal sealed class PetWindow : Form
    {
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        private const uint CtrlAltNoRepeat = 0x4003;
        private readonly TaskBook tasks = new TaskBook();
        private readonly AssistantService assistant;
        private readonly NotifyIcon tray;
        private readonly Icon appIcon;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly Timer animation = new Timer { Interval = 64 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly PetAnimator animator;
        private readonly PetSurfaces surfaces;
        private PointF gaze;
        private double attention, faceRight, jaw, spokenAt = -10, swallowedAt = -10, spatAt = -10;
        private bool fileOver, lastBlink, animatedLastFrame, hasDocument;
        private readonly Timer captureDelay = new Timer { Interval = 180 };
        private readonly ToolTip speech = new ToolTip { IsBalloon = true, ToolTipTitle = "奶娃捎话" };

        private readonly string locationFile = Path.Combine(LocalStorage.Root, "position.txt");
        private bool hiddenByUser, restoreAfterGrab, dragging, grabbing;
        private Point mouseDown, petStart;
        private string pendingNudge;
        private readonly ToolStripMenuItem visibility;
        private ToolStripMenuItem captureItem, pinItem;

        public PetWindow()
        {
            Text = "DDtop · 奶娃";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            AllowDrop = true;
            using (var idle = LoadFrame("naiwa"))
            using (var blink = LoadFrame("blink"))
            {
                ClientSize = new Size(176, idle.Height * 176 / idle.Width);
                animator = new PetAnimator(idle, blink, ClientSize);
            }
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 20, area.Bottom - Height - 10);
            RestorePosition();

            assistant = new AssistantService(tasks);
            surfaces = new PetSurfaces(this, assistant, BeginGrab, tasks.ShowTasks);
            hasDocument = assistant.Files.StagedNames.Length > 0;
            assistant.Files.Changed += OnFilesChanged;
            assistant.ChatLine += OnSpoken;
            assistant.ArtifactReady += OnArtifact;
            menu.Font = new Font("Microsoft YaHei UI", 10f);
            menu.ShowImageMargin = false;
            menu.Items.Add("和奶娃聊聊", null, (s, e) => assistant.ShowChat());
            menu.Items.Add("任务清单", null, (s, e) => tasks.ShowTasks());
            menu.Items.Add(new ToolStripSeparator());
            captureItem = (ToolStripMenuItem)menu.Items.Add("截屏 / 翻译", null, (s, e) => BeginGrab());
            pinItem = (ToolStripMenuItem)menu.Items.Add("贴出剪贴板图片", null, (s, e) => ScreenCapture.PinClipboard());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("打开生成文件夹", null, (s, e) => OpenOutputs());
            menu.Items.Add("模型设置", null, (s, e) => assistant.ShowSettings());
            visibility = (ToolStripMenuItem)menu.Items.Add("隐藏奶娃", null, (s, e) => TogglePet());
            menu.Items.Add("关于 DDtop", null, (s, e) => MessageBox.Show(
                "DDtop · 奶娃工位搭子\n\n单击奶娃打开剪刀和清单；悬停聊天，拖文件给它读。\n双击托盘图标打开对话。\n\n奶蛙形象来源：yugh6（握石竹）\nhttps://github.com/yugh6/Naiwa\nPolyForm Noncommercial License 1.0.0\nhttps://polyformproject.org/licenses/noncommercial/1.0.0/", Text));
            menu.Items.Add("退出 DDtop", null, (s, e) => Close());
            ContextMenuStrip = menu;
            appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            tray = new NotifyIcon { Text = Text, Icon = appIcon, ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => assistant.ShowChat();
            tray.BalloonTipClicked += (s, e) => tasks.ShowTasks();
            tasks.Nudge += OnNudge;
            animation.Tick += (s, e) => TickPet();
            captureDelay.Tick += (s, e) => {
                captureDelay.Stop();
                try { ScreenCapture.Start(assistant.Translate, FinishGrab); }
                catch (Exception error)
                {
                    FinishGrab();
                    MessageBox.Show("截屏失败。\n" + error.Message, Text);
                }
            };
        }

        private static Bitmap LoadFrame(string resource)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var original = new Bitmap(stream))
                return new Bitmap(original);
        }

        private void RestorePosition()
        {
            try
            {
                if (!File.Exists(locationFile)) return;
                var parts = File.ReadAllLines(locationFile);
                int x, y;
                if (parts.Length != 2 || !int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y)) return;
                var saved = new Rectangle(x, y, Width, Height);
                foreach (var screen in Screen.AllScreens)
                    if (screen.WorkingArea.Contains(saved)) { Location = saved.Location; break; }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void SavePosition()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(locationFile));
                File.WriteAllLines(locationFile, new string[] { Left.ToString(), Top.ToString() });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x80; return cp; }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            DrawPet();
            animation.Start();
            BindHotkey(captureItem, 1, Keys.A, "Ctrl+Alt+A");
            BindHotkey(pinItem, 2, Keys.V, "Ctrl+Alt+V");
        }
        private void BindHotkey(ToolStripMenuItem item, int id, Keys key, string label)
        {
            item.ShortcutKeyDisplayString = RegisterHotKey(Handle, id, CtrlAltNoRepeat, (uint)key) ? label : "快捷键已占用";
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312)
            {
                if (message.WParam.ToInt32() == 1) BeginGrab();
                if (message.WParam.ToInt32() == 2) ScreenCapture.PinClipboard();
                return;
            }
            base.WndProc(ref message);
        }
        private void BeginGrab()
        {
            if (grabbing) return;
            grabbing = true;
            restoreAfterGrab = Visible;
            surfaces.HideAll();
            speech.Hide(this);
            Hide();
            captureDelay.Start();
        }
        private void FinishGrab()
        {
            grabbing = false;
            if (restoreAfterGrab && !hiddenByUser && !IsDisposed) { Show(); DrawPet(); }
            if (pendingNudge != null && !IsDisposed)
            {
                var message = pendingNudge;
                pendingNudge = null;
                OnNudge(message);
            }
        }
        private void TogglePet()
        {
            hiddenByUser = !hiddenByUser;
            visibility.Text = hiddenByUser ? "显示奶娃" : "隐藏奶娃";
            if (hiddenByUser) { surfaces.HideAll(); Hide(); } else { Show(); DrawPet(); }
        }
        private void OnNudge(string message)
        {
            if (grabbing) { pendingNudge = message; return; }
            if (Visible)
                speech.Show(message, this, Width / 2, 0, 7000);
            else
                tray.ShowBalloonTip(7000, "奶娃捎话", message, ToolTipIcon.Info);
        }
        private void OnFilesChanged()
        {
            hasDocument = assistant.Files.StagedNames.Length > 0;
            animatedLastFrame = true;
        }
        private void OnSpoken(string role, string text)
        {
            if (role == "assistant" && !String.IsNullOrEmpty(text)) spokenAt = clock.Elapsed.TotalSeconds;
        }
        private void OpenOutputs()
        {
            try
            {
                var folder = Directory.CreateDirectory(Path.Combine(LocalStorage.Root, "outputs"));
                Process.Start(new ProcessStartInfo(folder.FullName) { UseShellExecute = true });
            }
            catch (Exception error) { OnNudge(error.Message); }
        }
        private void OnArtifact(string path)
        {
            spatAt = clock.Elapsed.TotalSeconds;
            surfaces.OfferArtifact(path);
            if (!Visible || grabbing) tray.ShowBalloonTip(5000, "奶娃完成了文件", path, ToolTipIcon.Info);
        }

        private void TickPet()
        {
            if (!Visible || grabbing) return;
            surfaces.Tick();
            double now = clock.Elapsed.TotalSeconds;
            var cursor = PointToClient(Cursor.Position);
            double dx = cursor.X - Width * .427, dy = cursor.Y - Height * .184;
            double distance = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            // Explorer announces the file type only on DragEnter. Track a held pointer
            // in the approach zone without placing an invisible window over other apps.
            bool approaching = !Capture && !dragging && !assistant.Busy &&
                (fileOver || ((Control.MouseButtons & MouseButtons.Left) != 0 && distance < Width * 1.9));
            double target = approaching ? Math.Max(.22, Math.Min(1, 1.30 - distance / (Width * 1.8))) : 0;
            attention = Approach(attention, target, .23);
            if (approaching) gaze = new PointF((float)(dx / distance), (float)(dy / distance));
            bool turned = approaching && (dx > Width * .20 || (faceRight > .5 && dx > 0));
            faceRight = Approach(faceRight, turned ? 1 : 0, .24);
            double swallow = (now - swallowedAt) / .76, spit = (now - spatAt) / .88;
            double mouth = fileOver ? 1 : target > .72 ? (target - .72) / .28 : 0;
            if (swallow < 1) mouth = Math.Max(mouth, .9 * (1 - swallow));
            if (spit < 1) mouth = Math.Max(mouth, Math.Sin(Math.PI * spit));
            if (now - spokenAt < .48) mouth = Math.Max(mouth, .18 + .52 * Math.Abs(Math.Sin(now * 13)));
            jaw = Approach(jaw, mouth, .36);
            bool blink = now % 4.85 < .15;
            bool animate = attention > 0 || jaw > 0 || faceRight > 0 || hasDocument || swallow < 1 || spit < 1;
            if (animate || animatedLastFrame || blink != lastBlink)
                DrawPet();
            animatedLastFrame = animate;
            lastBlink = blink;
        }
        private static double Approach(double current, double desired, double step)
        {
            return current + Math.Max(-step, Math.Min(step, desired - current));
        }
        private void DrawPet()
        {
            if (!Visible || !IsHandleCreated) return;
            double now = clock.Elapsed.TotalSeconds;
            double swallow = (now - swallowedAt) / .76, spit = (now - spatAt) / .88;
            var frame = animator.Render(now, now % 4.85 < .15, gaze, attention, faceRight, jaw, hasDocument,
                swallow < 1 ? swallow : -1, spit < 1 ? spit : -1);
            LayeredWindow.Draw(Handle, frame);
        }
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!grabbing && !fileOver && Control.MouseButtons == MouseButtons.None) surfaces.Hover();
        }
        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (surfaces != null) surfaces.UpdatePosition();
        }
        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            fileOver = !assistant.Busy && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop) &&
                (e.AllowedEffect & DragDropEffects.Copy) != 0;
            e.Effect = fileOver ? DragDropEffects.Copy : DragDropEffects.None;
            if (fileOver) TickPet();
        }
        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            e.Effect = fileOver && !assistant.Busy ? DragDropEffects.Copy : DragDropEffects.None;
        }
        protected override void OnDragLeave(EventArgs e)
        {
            fileOver = false;
            base.OnDragLeave(e);
        }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            bool accepted = fileOver && !assistant.Busy;
            fileOver = false;
            if (!accepted) return;
            try
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) return;
                assistant.Files.Stage(paths);
                swallowedAt = clock.Elapsed.TotalSeconds;
                surfaces.ShowAttachmentInput();
                DrawPet();
            }
            catch (Exception error) { OnNudge(error.Message); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            mouseDown = Cursor.Position;
            petStart = Location;
            dragging = false;
            Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Capture || (e.Button & MouseButtons.Left) == 0) return;
            var at = Cursor.Position;
            int dx = at.X - mouseDown.X, dy = at.Y - mouseDown.Y;
            if (!dragging && Math.Abs(dx) + Math.Abs(dy) < 5) return;
            dragging = true;
            var work = Screen.FromPoint(at).WorkingArea;
            Location = new Point(Math.Max(work.Left, Math.Min(work.Right - Width, petStart.X + dx)),
                Math.Max(work.Top, Math.Min(work.Bottom - Height, petStart.Y + dy)));
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Capture = false;
            if (dragging) SavePosition(); else surfaces.ToggleActions();
            dragging = false;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                if (IsHandleCreated) { UnregisterHotKey(Handle, 1); UnregisterHotKey(Handle, 2); }
                tasks.Nudge -= OnNudge;
                animation.Dispose(); captureDelay.Dispose();
                assistant.ChatLine -= OnSpoken;
                assistant.ArtifactReady -= OnArtifact;
                assistant.Files.Changed -= OnFilesChanged;
                surfaces.Dispose();
                tray.Visible = false; tray.Dispose(); appIcon.Dispose();
                assistant.Dispose(); tasks.Dispose(); speech.Dispose(); menu.Dispose();
                animator.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
static class LayeredWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct Pair
    {
        public int X, Y;
        public Pair(int x, int y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Blend
    {
        public byte Operation, Flags, Opacity, AlphaFormat;
    }

    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr destination,
        IntPtr position, ref Pair size, IntPtr source, ref Pair origin, int key, ref Blend blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    public static void Draw(IntPtr window, Bitmap frame)
    {
        var dc = CreateCompatibleDC(IntPtr.Zero);
        var bitmap = frame.GetHbitmap(Color.FromArgb(0));
        var previous = SelectObject(dc, bitmap);
        try
        {
            var size = new Pair(frame.Width, frame.Height);
            var origin = new Pair(0, 0);
            var blend = new Blend { Opacity = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(dc, previous);
            DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }
}
