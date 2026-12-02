using System;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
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
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                if (args.Length==2 && args[0]=="--locate-icon") return DesktopItemLocator.WorkerMain(args[1]);
                if (args[0] != "--pet" || args.Length < 2) return 2;
                return GestureIpc.Forward(String.Join(" ", args, 1, args.Length - 1));
            }
            bool first;
            using (var instance = new Mutex(true, @"Local\DDtop.DesktopPet", out first))
            {
                if (!first)
                {
                    MessageBox.Show("奶娃已经上工了。从系统托盘打开 DDtop 即可。", "DDtop");
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try { using (var pet = new PetWindow()) Application.Run(pet); }
                catch (Exception error)
                {
                    MessageBox.Show("DDtop 启动失败。\n" + error.Message, "DDtop", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
            return 0;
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
        private readonly Timer animation = new Timer { Interval = 24 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly PetAnimator animator;
        private readonly PetSurfaces surfaces;
        private readonly MotionTrack motion = new MotionTrack();
        private sealed class Cue
        {
            internal string Action, Target;
            internal Point Focus;
        }
        private readonly Queue<Cue> cues = new Queue<Cue>();
        private CancellationTokenSource search;
        private int motionGeneration;
        private Rectangle? patReleaseArea;
        private int patSide;
        private readonly Dictionary<int,Point> patContact = new Dictionary<int,Point>();
        private double nextSurfaceTick, lastTick, interest, spokenAt = -10, swallowedAt = -10;
        private double gulpX, gulpY, roamAfter;
        private readonly Random roaming = new Random();
        private readonly ToolStripMenuItem roam = new ToolStripMenuItem("闲时自由活动") { CheckOnClick = true };
        private string pose = "idle";
        private double phase, eyeX = -.35, eyeY;
        private bool fileOver, hasDocument;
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
            ClientSize = new Size(232, 232);
            animator = new PetAnimator(ClientSize);
            var area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 20, area.Bottom - Height - 10);
            RestorePosition();

            assistant = new AssistantService(tasks);
            assistant.PlayGesture = RequestGesture;
            surfaces = new PetSurfaces(this, assistant, BeginGrab, tasks.ShowTasks, MouthInClient);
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
            menu.Items.Add("记忆和性格", null, (s, e) => assistant.ShowCompanionMemory());
            string roamSetting = Path.Combine(LocalStorage.Root, "free-roam.enabled");
            roam.Checked = File.Exists(roamSetting);
            roamAfter = 70;
            roam.CheckedChanged += delegate {
                roamAfter = clock.Elapsed.TotalSeconds + 50;
                try
                {
                    if (roam.Checked)
                    {
                        Directory.CreateDirectory(LocalStorage.Root);
                        File.WriteAllText(roamSetting, "1");
                    }
                    else File.Delete(roamSetting);
                }
                catch (IOException e) { OnNudge(e.Message); }
                catch (UnauthorizedAccessException e) { OnNudge(e.Message); }
            };
            menu.Items.Add(roam);
            visibility = (ToolStripMenuItem)menu.Items.Add("隐藏奶娃", null, (s, e) => TogglePet());
            menu.Items.Add("关于 DDtop", null, (s, e) => MessageBox.Show(
                "DDtop · 奶娃工位搭子\n\n单击奶娃打开剪刀和清单；悬停聊天，拖文件给它读。\n双击托盘图标打开对话。\n\n当前角色由 DDtop 的三维模型实时渲染。\n动作示例：/pet wave、/pet run left。\n历史版本的参考素材来源：yugh6 / Naiwa。", Text));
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

        private Point MouthInClient()
        {
            var mouth = animator.Mouth;
            return mouth.IsEmpty ? new Point(Width/2, Height/2) : Point.Round(mouth);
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
            GestureIpc.Register(Handle);
            BindHotkey(captureItem, 1, Keys.A, "Ctrl+Alt+A");
            BindHotkey(pinItem, 2, Keys.V, "Ctrl+Alt+V");
        }
        private void BindHotkey(ToolStripMenuItem item, int id, Keys key, string label)
        {
            item.ShortcutKeyDisplayString = RegisterHotKey(Handle, id, CtrlAltNoRepeat, (uint)key) ? label : "快捷键已占用";
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == GestureIpc.StatusMessage)
            {
                message.Result = GestureIpc.Status(message.WParam);
                return;
            }
            if (message.Msg == GestureIpc.MessageId)
            {
                string action, target;
                if (GestureIpc.Receive(message.LParam,out action,out target))
                {
                    message.Result = GestureIpc.Accept(AdmitExternalGesture(action,target));
                }
                return;
            }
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
            StopMotion();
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
            if (hiddenByUser) { StopMotion(); surfaces.HideAll(); Hide(); } else if (!grabbing) { Show(); DrawPet(); } else restoreAfterGrab=true;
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
            if (Visible && IsHandleCreated) DrawPet();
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
            surfaces.OfferArtifact(path);
            if (!Visible || grabbing) tray.ShowBalloonTip(5000, "奶娃完成了文件", path, ToolTipIcon.Info);
        }

        private sealed class GestureReply
        {
            internal readonly bool Accepted;
            internal readonly string Message;
            internal GestureReply(string message,bool accepted=false){Message=message;Accepted=accepted;}
        }
        private async Task<bool> AdmitExternalGesture(string action,string target)
        {
            try { return (await RouteGesture(action,target)).Accepted; }
            catch (Exception) { return false; }
        }
        private async Task<string> RequestGesture(string action,string target)
        { return (await RouteGesture(action,target)).Message; }

        private async Task<GestureReply> RouteGesture(string action, string target)
        {
            if (!PetCommand.IsValid(action,target)) return new GestureReply("不支持这个动作。");
            if (IsDisposed || Disposing) return new GestureReply("动作窗口未就绪。");
            if (action == "idle") { StopMotion(); return new GestureReply("奶娃已停下。",true); }
            if (!Visible) return new GestureReply("奶娃当前隐藏。");
            if (dragging || Capture || fileOver || grabbing) return new GestureReply("正在拖动或截图，动作稍后再试。");
            if (cues.Count >= 5) return new GestureReply("动作队列已满。");
            target = (target ?? "").Trim();
            Point point = Cursor.Position;
            int generation = motionGeneration;
            if ((action == "pat" || action == "look") && target.Length > 0 && target != "cursor")
            {
                if (search != null) return new GestureReply("正在定位另一个文件。");
                using(var lookup=new CancellationTokenSource())
                {
                    search=lookup;
                    try
                    {
                        var found=await Task.Run(()=>DesktopItemLocator.LocateIsolated(target,lookup.Token));
                        if (!found.HasValue) return new GestureReply("没有找到可见图标，请使用桌面或资源管理器上显示的完整名称。");
                        point=found.Value;
                    }
                    catch(OperationCanceledException){return new GestureReply("这个动作已取消。");}
                    catch(TimeoutException){return new GestureReply("图标定位超时，可重新尝试。");}
                    catch(SystemException){return new GestureReply("无法读取桌面图标。");}
                    finally { if (ReferenceEquals(search,lookup)) search=null; }
                }
            }
            if (generation!=motionGeneration || IsDisposed || Disposing || !Visible || grabbing || dragging || Capture || fileOver)
                return new GestureReply("这个动作已取消。");
            if (cues.Count>=5) return new GestureReply("动作队列已满。");
            cues.Enqueue(new Cue { Action=action, Target=target, Focus=point });
            return new GestureReply("奶娃已接到动作："+action,true);
        }

        private Point PatDestination(Point focus, Rectangle work)
        {
            // Pick the side with room for the body, even on negative-coordinate displays.
            patSide=focus.X-work.Left>work.Right-focus.X ? 1 : -1;
            Point contact;
            if(!patContact.TryGetValue(patSide,out contact))
            {
                // Calibrate at the downbeat using the actual rendered hand of this rig.
                double downbeat=(Math.PI*.5-patSide*.85)/9.0;
                animator.Render("pat",.5,patSide,0,downbeat);
                contact=Point.Round(animator.Hand);
                patContact.Add(patSide,contact);
            }
            patReleaseArea=work;
            return new Point(focus.X-contact.X,focus.Y-contact.Y);
        }
        private void StartNextCue(double now)
        {
            var cue = cues.Dequeue();
            var work = Screen.FromRectangle(Bounds).WorkingArea;
            Point focus = cue.Focus, end = Location;
            bool direction = cue.Action == "run" && (cue.Target == "left" || cue.Target == "right" || cue.Target == "");
            if(cue.Action=="pat")
                end=PatDestination(focus,Screen.FromPoint(focus).WorkingArea);
            else if (direction)
            {
                bool left = cue.Target == "left" || (cue.Target == "" && Left - work.Left > work.Right - Right);
                int stride = Math.Min(340, Math.Max(120, work.Width/3));
                end.X = Left + (left ? -stride : stride);
                end = Constrain(end,work);
                focus = new Point(end.X + (left ? 0 : Width), Top + Height/2);

            }
            else if (cue.Action == "run")
            {
                work = Screen.FromPoint(focus).WorkingArea;
                bool leftSide = focus.X - work.Left > Width * .76;
                end = new Point(focus.X - (int)(Width * (leftSide ? .80 : .20)), focus.Y - (int)(Height * .60));
                end = Constrain(end, work);
            }
            if (cue.Action != "run" && cue.Action != "pat") end = Location;
            motion.Play(cue.Action,Location,end,focus,now);
        }
        private Point Constrain(Point p, Rectangle work)
        {
            return new Point(Math.Max(work.Left, Math.Min(work.Right - Width,p.X)),
                Math.Max(work.Top, Math.Min(work.Bottom - Height,p.Y)));
        }
        private void StopMotion()
        {
            ++motionGeneration;
            if(search!=null){search.Cancel();search=null;}
            cues.Clear(); motion.Stop();
            if(patReleaseArea.HasValue)
            {
                Location=Constrain(Location,Screen.FromRectangle(Bounds).WorkingArea);
                patReleaseArea=null;
            }
        }
        private void TickPet()
        {
            if (!Visible || grabbing || IsDisposed) return;
            double now = clock.Elapsed.TotalSeconds;
            double dt = Math.Min(.12,Math.Max(.001,now-lastTick));
            lastTick = now;
            Point cursor = Cursor.Position;
            double dx = cursor.X - (Left + Width*.5), dy = cursor.Y - (Top + Height*.4);
            double distance = Math.Sqrt(dx*dx + dy*dy);
            bool pressed = (Control.MouseButtons & MouseButtons.Left) != 0;
            bool approach = !Capture && !dragging && !assistant.Busy &&
                (fileOver || (pressed && distance < Width*1.65));
            double outputAge = surfaces.OutputAge;
            bool eating = now - swallowedAt < .94, spitting = outputAge < 1.05;
            bool occupied = eating || spitting || assistant.Busy || surfaces.IsEditing || menu.Visible ||
                (Form.ActiveForm != null && Form.ActiveForm != this) || pressed || distance < Width*1.25 || hasDocument;
            if (occupied || motion.Running || cues.Count != 0) roamAfter = Math.Max(roamAfter,now+40);
            else if (roam.Checked && now >= roamAfter)
            {
                cues.Enqueue(new Cue { Action=roaming.Next(3)==0 ? "wave" : "run", Target="", Focus=cursor });
                roamAfter = now+roaming.Next(65,121);
            }
            if (approach && motion.Running) StopMotion();
            if (!motion.Running && cues.Count > 0 && !approach && !eating && !spitting && !Capture) StartNextCue(now);
            if (motion.Running && !approach)
            {
                motion.Advance(now);
                if (Location != motion.Position) Location = motion.Position;
                if(!motion.Running && patReleaseArea.HasValue)
                {
                    Point home=Constrain(Location,patReleaseArea.Value);
                    patReleaseArea=null;
                    motion.Play("run",Location,home,new Point(home.X+Width/2,home.Y+Height/2),now);
                }
            }
            double targetInterest = fileOver ? 1 : approach ? Clamp(1.34 - distance/(Width*1.22)) : 0;
            interest += (targetInterest-interest) * (1-Math.Exp(-dt*(approach ? 13 : 7)));
            Point look = motion.Running ? motion.Focus : cursor;
            double aimX = Math.Max(-1, Math.Min(1,(look.X - (Left+Width*.5))/(Width*.39)));
            double aimY = Math.Max(-1, Math.Min(1,(look.Y - (Top+Height*.40))/(Height*.42)));
            if (!motion.Running && !approach && distance > Width*1.8) { aimX = -.55; aimY = -.04; }
            if (eating) { aimX = gulpX; aimY = gulpY; }
            if (spitting) { aimX = surfaces.OutputLeft ? -1 : 1; aimY = -.13; }
            eyeX += (aimX-eyeX)*(1-Math.Exp(-dt*14));
            eyeY += (aimY-eyeY)*(1-Math.Exp(-dt*14));
            pose = "idle"; phase = 0;
            if (spitting) { pose="spit"; phase=outputAge/1.05; }
            else if (eating) { pose="swallow"; phase=(now-swallowedAt)/.94; }
            else if (interest > .04)
            {
                if (interest>.34) { pose="reach"; phase=Clamp((interest-.34)/.66); }
                else { pose="look"; phase=interest/.34; }
            }
            else if (motion.Running)
            {
                pose=motion.Action; phase=pose=="look" ? Math.Min(1, Math.Min(motion.Phase*7,(1-motion.Phase)*7)) : motion.Phase;
            }
            else if (distance < Width*.95 && !dragging) { pose="look"; phase=.22; }
            DrawPet();
            if (now >= nextSurfaceTick)
            {
                // Keep the message editor still while the character breathes.
                if (!surfaces.IsEditing && (pose=="reach" || pose=="spit" || pose=="swallow")) surfaces.UpdatePosition();
                surfaces.Tick();
                nextSurfaceTick = now+.045;
            }
            int interval = pose=="idle" && Math.Abs(eyeX-aimX)<.03 && now-spokenAt>.55 ? 105 : 20;
            if (animation.Interval != interval) animation.Interval = interval;
        }
        private static double Clamp(double value) { return Math.Max(0,Math.Min(1,value)); }
        private void DrawPet()
        {
            if (!Visible || !IsHandleCreated) return;
            double now = clock.Elapsed.TotalSeconds;
            double talking = now-spokenAt < .55 ? .18+.64*Math.Abs(Math.Sin(now*13.5)) : 0;
            var frame = animator.Render(pose,phase,pose=="pat" ? patSide : eyeX,pose=="pat" ? 0 : eyeY,now,hasDocument,talking);
            LayeredWindow.Draw(Handle,frame);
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
            if (fileOver) { StopMotion(); TickPet(); }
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
                StopMotion();
                gulpX = eyeX; gulpY = eyeY;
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
            StopMotion();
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
                StopMotion();
                if (IsHandleCreated) { GestureIpc.Unregister(Handle); UnregisterHotKey(Handle, 1); UnregisterHotKey(Handle, 2); }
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
