using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DDtop
{
    internal sealed class PetSurfaces : IDisposable
    {
        private readonly Form owner;
        private readonly AssistantService assistant;
        private readonly Layer history, actions, output;
        private readonly Composer composer;
        private readonly Bitmap scissors, book;
        private readonly ToolTip help = new ToolTip();
        private readonly List<Line> lines = new List<Line>();
        private readonly Line greeting = new Line("assistant", "我在呢。把文件递给我，或聊两句？");
        private readonly Queue<string> artifacts = new Queue<string>();
        private bool dirty = true, actionOpen, suppressed, disposed, editorOpen;
        private int offset, maxOffset, pulse, actionHot = -1, artifactStep, awayTicks, editorOpening;
        private DateTime holdUntil, actionsUntil;
        private Point dragStart;
        private Rectangle inputHit, saveHit, closeHit;
        private string artifact;
        private Bitmap timeline;
        private bool leftOfPet;
        private int emerging;
        private static readonly Color Ink = Color.FromArgb(43, 62, 53);
        private static readonly Color Green = Color.FromArgb(59, 103, 80);

        internal PetSurfaces(Form owner, AssistantService assistant, Action capture, Action tasks)
        {
            this.owner = owner;
            this.assistant = assistant;
            scissors = Load("FrogScissors");
            book = Load("FrogBook");
            history = new Layer(owner, DrawHistory) { Size = new Size(304, 232), Text = "奶娃的对话" };
            actions = new Layer(owner, DrawActions) { Size = new Size(110, 56), Text = "奶娃工具" };
            output = new Layer(owner, DrawOutput) { Size = new Size(202, 58), Text = "奶娃生成的文件" };
            composer = new Composer(this);
            composer.Owner = owner;
            foreach (var entry in assistant.RecentEntries)
                if (entry != null && !String.IsNullOrWhiteSpace(entry.content)) lines.Add(new Line(entry.role, entry.content));
            history.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && inputHit.Contains(e.Location)) OpenEditor();
            };
            history.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                offset = Math.Max(0, Math.Min(maxOffset, offset + e.Delta / 2));
                dirty = true;
            };
            actions.MouseMove += delegate(object s, MouseEventArgs e)
            {
                int hit = e.X < 55 ? 0 : 1;
                if (actionHot == hit) return;
                actionHot = hit;
                help.SetToolTip(actions, hit == 0 ? "截图 / 贴图 / 翻译" : "我的任务");
                actions.Render();
            };
            actions.MouseLeave += delegate { actionHot = -1; if (actions.Visible) actions.Render(); };
            actions.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                HideAll();
                if (e.X < 55) capture(); else tasks();
            };
            output.MouseDown += delegate(object s, MouseEventArgs e) { dragStart = e.Location; };
            output.MouseMove += DragOutput;
            output.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || artifact == null) return;
                if (closeHit.Contains(e.Location)) NextOutput();
                else if (saveHit.Contains(e.Location)) SaveOutput();
            };
            help.SetToolTip(output, "拖动文件到文件夹，或点击「另存」");
            assistant.ChatLine += ChatLine;
            assistant.BusyChanged += BusyChanged;
            assistant.Files.Changed += AttachmentsChanged;
            UpdatePosition();
        }

        private static Bitmap Load(string name)
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidDataException("缺少桌宠图标 " + name);
                using (Bitmap source = new Bitmap(stream)) return new Bitmap(source);
            }
        }

        private void ChatLine(string role, string text)
        {
            if (disposed) return;
            if (owner.Visible) suppressed = false;
            bool updating = role == "assistant" && lines.Count > 0 && lines[lines.Count - 1].Role == "assistant";
            if (updating) lines[lines.Count - 1].SetText(text);
            else lines.Add(new Line(role, text));
            if (role == "assistant" && !updating) emerging = 4;
            if (role == "user") offset = 0;
            if (lines.Count > 160) lines.RemoveAt(0);
            holdUntil = DateTime.UtcNow.AddSeconds(9);
            dirty = true;
        }

        private void BusyChanged(bool busy)
        {
            if (disposed) return;
            composer.SetBusy(busy);
            dirty = true;
        }

        private void AttachmentsChanged()
        {
            if (disposed) return;
            composer.SyncFiles();
            dirty = true;
            UpdatePosition();
        }

        internal void Hover()
        {
            if (disposed || !owner.Visible) return;
            if (!assistant.Busy)
            {
                var recent = assistant.RecentEntries.Where(e => e != null && !String.IsNullOrWhiteSpace(e.content)).ToList();
                if (recent.Count != lines.Count || recent.Where((e, i) => e.content != lines[i].Text || e.role != lines[i].Role).Any())
                {
                    lines.Clear();
                    foreach (var e in recent) lines.Add(new Line(e.role, e.content));
                    offset = 0; dirty = true;
                }
            }
            suppressed = false;
            awayTicks = 0;
            if (holdUntil < DateTime.UtcNow.AddMilliseconds(650)) holdUntil = DateTime.UtcNow.AddMilliseconds(650);
            ShowHistory();
        }

        internal void ToggleActions()
        {
            if (disposed || !owner.Visible) return;
            actionOpen = !actions.Visible;
            if (actionOpen)
            {
                actionsUntil = DateTime.UtcNow.AddSeconds(4);
                suppressed = false;
                UpdatePosition();
                actions.Present();
            }
            else actions.Hide();
        }

        internal void ShowAttachmentInput()
        {
            if (!disposed && owner.Visible) OpenEditor();
        }

        private void OpenEditor()
        {
            suppressed = false;
            editorOpen = true;
            editorOpening = 4;
            offset = 0;
            dirty = true;
            composer.SyncFiles();
            composer.SetBusy(assistant.Busy);
            UpdatePosition();
            ShowHistory();
            if (!composer.Visible) composer.Show();
            composer.Activate();
            composer.FocusInput();
        }

        private void CloseEditor()
        {
            if (!editorOpen) return;
            editorOpen = false;
            composer.Hide();
            dirty = true;
            holdUntil = DateTime.UtcNow.AddSeconds(1);
            UpdatePosition();
        }

        internal void HideAll()
        {
            suppressed = true;
            editorOpen = false;
            actionOpen = false;
            holdUntil = DateTime.MinValue;
            history.Hide(); actions.Hide(); composer.Hide(); output.Hide();
        }

        private void ShowHistory()
        {
            if (!history.Visible)
            {
                history.Present();
                dirty = false;
            }
        }

        internal void Tick()
        {
            if (disposed || !owner.Visible || suppressed) return;
            Point p = Cursor.Position;
            bool near = (history.Visible && history.Bounds.Contains(p)) || (actions.Visible && actions.Bounds.Contains(p))
                || (composer.Visible && composer.Bounds.Contains(p)) || (output.Visible && output.Bounds.Contains(p));
            // Only the host's hit-tested Hover opens a hidden preview; this bridge spans the transparent gap.
            bool crossing = history.Visible && Rectangle.Inflate(owner.Bounds, 8, 8).Contains(p);
            if (near || crossing) awayTicks = 0; else awayTicks++;
            if (editorOpening > 0) editorOpening--;
            if (editorOpen && !composer.ContainsFocus && !composer.MenuOpen && editorOpening == 0 && awayTicks > 7) CloseEditor();
            bool show = editorOpen || assistant.Busy || DateTime.UtcNow < holdUntil || (history.Visible && awayTicks < 8);
            if (show)
            {
                ShowHistory();
                if (emerging > 0) { emerging--; dirty = true; }
                pulse = (pulse + 1) % 32;
                if (dirty || (!editorOpen && pulse % 2 == 0)) { history.Render(); dirty = false; }
            }
            else history.Hide();
            if (actionOpen)
            {
                if (actions.Bounds.Contains(p) || owner.Bounds.Contains(p)) actionsUntil = DateTime.UtcNow.AddSeconds(2);
                if (DateTime.UtcNow > actionsUntil) { actionOpen = false; actions.Hide(); }
            }
            if (artifact != null)
            {
                if (artifactStep < 8) { artifactStep++; UpdatePosition(); }
                if (!output.Visible) output.Present();
            }
        }

        internal void UpdatePosition()
        {
            if (disposed) return;
            Rectangle work = Screen.FromRectangle(owner.Bounds).WorkingArea;
            Point mouth = new Point(owner.Left + owner.Width * 35 / 100, owner.Top + owner.Height * 23 / 100);
            int totalHeight = Math.Min(232, work.Height);
            int width = Math.Min(304, work.Width);
            bool left = mouth.X - work.Left >= width + 8 || work.Right - mouth.X < width;
            if (leftOfPet != left) dirty = true;
            leftOfPet = left;
            int x = left ? mouth.X - width - 6 : owner.Left + owner.Width * 68 / 100 + 6;
            int bottom = mouth.Y + 16;
            bool above = mouth.Y - work.Top > totalHeight * .65;
            int blockHeight = totalHeight + (editorOpen ? composer.Height + 2 : 0);
            int y = above ? bottom - blockHeight : mouth.Y;
            x = Clamp(x, work.Left, work.Right - width);
            y = Clamp(y, work.Top, work.Bottom - blockHeight);
            var oldSize = history.Size;
            history.Bounds = new Rectangle(x, y, width, totalHeight);
            if (oldSize != history.Size) dirty = true;
            composer.Location = new Point(x, Clamp(y + totalHeight + 2, work.Top, work.Bottom - composer.Height));
            int actionY = owner.Top + owner.Height / 9 - actions.Height;
            if (actionY < work.Top) actionY = owner.Top + owner.Height * 58 / 100;
            actions.Location = new Point(Clamp(owner.Left + (owner.Width - actions.Width) / 2, work.Left, work.Right - actions.Width),
                Clamp(actionY, work.Top, work.Bottom - actions.Height));
            int cardX = left ? mouth.X - output.Width - 8 : mouth.X + 10;
            int cardY = above ? mouth.Y + 24 : mouth.Y - output.Height - 6;
            float fraction = 1f - (float)Math.Pow(1 - artifactStep / 8f, 2);
            output.Location = new Point(Clamp((int)(mouth.X + (cardX - mouth.X) * fraction), work.Left, work.Right - output.Width),
                Clamp((int)(mouth.Y + (cardY - mouth.Y) * fraction), work.Top, work.Bottom - output.Height));
        }

        private static int Clamp(int n, int low, int high) { return Math.Max(low, Math.Min(n, high)); }

        internal void OfferArtifact(string fullPath)
        {
            if (disposed || !File.Exists(fullPath)) return;
            if (owner.Visible) suppressed = false;
            artifacts.Enqueue(fullPath);
            if (artifact == null) NextOutput();
        }

        private void NextOutput()
        {
            artifact = artifacts.Count == 0 ? null : artifacts.Dequeue();
            if (artifact == null) { output.Hide(); return; }
            artifactStep = 0;
            UpdatePosition();
            if (owner.Visible && !suppressed) output.Present();
        }

        private void DragOutput(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || artifact == null || saveHit.Contains(dragStart) || closeHit.Contains(dragStart)) return;
            Size size = SystemInformation.DragSize;
            if (Math.Abs(e.X - dragStart.X) < size.Width / 2 && Math.Abs(e.Y - dragStart.Y) < size.Height / 2) return;
            DataObject data = new DataObject(DataFormats.FileDrop, new string[] { artifact });
            output.DoDragDrop(data, DragDropEffects.Copy);
        }

        private void SaveOutput()
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.FileName = Path.GetFileName(artifact);
                dialog.Title = "保存奶娃生成的文件";
                if (dialog.ShowDialog(owner) != DialogResult.OK) return;
                try
                {
                    if (!String.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(artifact), StringComparison.OrdinalIgnoreCase))
                        File.Copy(artifact, dialog.FileName, true);
                    NextOutput();
                }
                catch (Exception ex) { MessageBox.Show(owner, ex.Message, "文件未能保存"); }
            }
        }

        private void DrawActions(Graphics g, Bitmap frame)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            for (int i = 0; i < 2; i++)
            {
                int inset = actionHot == i ? 0 : 2;
                g.DrawImage(i == 0 ? scissors : book, new Rectangle(i * 55 + inset, inset, 54 - inset * 2, 54 - inset * 2));
            }
        }

        private void DrawOutput(Graphics g, Bitmap frame)
        {
            if (artifact == null) return;
            Bubble(g, new RectangleF(1, 2, frame.Width - 3, 53), Color.FromArgb(250, 253, 252, 240), 14);
            using (Font icon = Face(15, FontStyle.Bold))
            using (Font file = Face(12, FontStyle.Bold))
            using (Font small = Face(11, FontStyle.Regular))
            using (Brush text = new SolidBrush(Ink))
            using (Brush accent = new SolidBrush(Green))
            using (StringFormat format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                Bubble(g, new RectangleF(8, 12, 32, 32), Color.FromArgb(246, 224, 151), 8);
                g.DrawString("↓", icon, text, 15, 17);
                g.DrawString(Path.GetFileName(artifact), file, text, new RectangleF(46, 9, 133, 19), format);
                saveHit = new Rectangle(42, 27, 47, 23); closeHit = new Rectangle(178, 3, 23, 24);
                g.DrawString("另存…", small, accent, 45, 30);
                g.DrawString("拖到文件夹", small, text, 94, 30);
                g.DrawString("×", icon, accent, 180, 6);
            }
        }

        private static Font Face(float pixels, FontStyle style) { return new Font("Microsoft YaHei UI", pixels, style, GraphicsUnit.Pixel); }
        private static void Bubble(Graphics g, RectangleF r, Color color, int radius)
        {
            float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
            using (GraphicsPath path = new GraphicsPath())
            using (Brush fill = new SolidBrush(color))
            {
                path.AddArc(r.Left, r.Top, d, d, 180, 90);
                path.AddArc(r.Right-d, r.Top, d, d, 270, 90);
                path.AddArc(r.Right-d, r.Bottom-d, d, d, 0, 90);
                path.AddArc(r.Left, r.Bottom-d, d, d, 90, 90);
                path.CloseFigure(); g.FillPath(fill, path);
            }
        }

        private sealed class Line
        {
            internal readonly string Role;
            internal string Text;
            private string[] rows;
            private int lastWidth;
            private float lastSize;
            internal Line(string role, string text) { Role = role; SetText(text); }
            internal void SetText(string text) { Text = text ?? ""; rows = null; }

            internal string[] Wrap(Graphics g, Font font, int width)
            {
                if (rows != null && width == lastWidth && font.Size == lastSize) return rows;
                lastWidth = width; lastSize = font.Size;
                var result = new List<string>();
                foreach (string paragraph in Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                {
                    if (paragraph.Length == 0) { result.Add(""); continue; }
                    int pos = 0;
                    using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
                    {
                        format.Trimming = StringTrimming.Word;
                        format.FormatFlags |= StringFormatFlags.LineLimit;
                        while (pos < paragraph.Length)
                        {
                            int count, fitted;
                            // A bounded prefix avoids repeatedly measuring a long message in its entirety.
                            string sample = paragraph.Substring(pos, Math.Min(256, paragraph.Length - pos));
                            g.MeasureString(sample, font, new SizeF(width, font.GetHeight(g) * 1.7f), format, out count, out fitted);
                            count = Math.Min(sample.Length, Math.Max(1, count));
                            if (pos + count < paragraph.Length && Char.IsLowSurrogate(paragraph[pos + count])) count++;
                            result.Add(paragraph.Substring(pos, count).TrimEnd());
                            pos += count;
                        }
                    }
                }
                rows = result.ToArray();
                return rows;
            }
        }

        private void DrawHistory(Graphics g, Bitmap frame)
        {
            if (timeline == null || timeline.Size != frame.Size)
            {
                if (timeline != null) timeline.Dispose();
                timeline = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppPArgb);
                dirty = true;
            }
            if (dirty)
            {
                using (var content = Graphics.FromImage(timeline))
                {
                    content.Clear(Color.Transparent); content.SmoothingMode = SmoothingMode.AntiAlias;
                    content.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    DrawTimeline(content, timeline.Size);
                }
                FadeTop(timeline);
            }
            g.DrawImageUnscaled(timeline, 0, 0);
            inputHit = Rectangle.Empty;
            if (editorOpen) return;
            inputHit = new Rectangle(leftOfPet ? frame.Width - 101 : 5, frame.Height - 33, 96, 29);
            Bubble(g, inputHit, Color.FromArgb(245, 246, 251, 241), 14);
            int radius = 4 + (int)Math.Round((1 + Math.Cos(pulse * Math.PI / 16)));
            using (Brush dot = new SolidBrush(Color.FromArgb(104, 167, 126)))
                g.FillEllipse(dot, inputHit.X + 15 - radius, inputHit.Y + 14 - radius, radius * 2, radius * 2);
            using (Font font = Face(12, FontStyle.Regular))
            using (Brush ink = new SolidBrush(Green))
                g.DrawString(assistant.Busy ? "正在回复…" : "说句话…", font, ink, inputHit.X + 26, inputHit.Y + 6);
        }

        private void DrawTimeline(Graphics g, Size size)
        {
            int width = size.Width, bottom = size.Height - (editorOpen ? 2 : 36), y = bottom + offset;
            int heightOfAll = 0;
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                int count = Math.Max(1, lines.Count);
                for (int i = count - 1; i >= 0; --i)
                {
                    Line line = lines.Count == 0 ? greeting : lines[i];
                    if (String.IsNullOrEmpty(line.Text)) continue;
                    int age = Math.Min(4, count - 1 - i);
                    bool user = line.Role == "user";
                    int alpha = 249 - age * 21;
                    using (Font font = Face(15f - age * .75f, FontStyle.Regular))
                    {
                        int lineHeight = (int)Math.Ceiling(font.GetHeight(g)) + 1;
                        int maxText = width - 61;
                        string[] rows = line.Wrap(g, font, maxText);
                        int block = 12 + rows.Length * lineHeight;
                        y -= block;
                        heightOfAll += block + 6;
                        if (y < bottom && y + block > 0)
                        {
                            int contentWidth = maxText;
                            if (rows.Length == 1) contentWidth = Math.Min(maxText, (int)Math.Ceiling(g.MeasureString(rows[0], font).Width));
                            int boxWidth = Math.Max(34, contentWidth + 20);
                            int x = user ? width - boxWidth - 4 : 4;
                            if (!user && age == 0 && offset == 0) x += (leftOfPet ? 1 : -1) * 2 * emerging;
                            GraphicsState state = g.Save();
                            g.SetClip(new Rectangle(0, 0, width, bottom));
                            Bubble(g, new RectangleF(x, y, boxWidth, block), Color.FromArgb(alpha, user ? Color.FromArgb(201, 232, 209) : Color.FromArgb(251, 246, 221)), 10);
                            using (Font mid = Face(font.Size * .94f, FontStyle.Regular))
                            using (Font far = Face(font.Size * .86f, FontStyle.Regular))
                            {
                                int first = Math.Max(0, (-y - 6) / lineHeight);
                                for (int j = first; j < rows.Length && y + 6 + j * lineHeight < bottom; j++)
                                {
                                    int rowY = y + 5 + j * lineHeight;
                                    float depth = Math.Max(0, Math.Min(1, rowY / (float)bottom));
                                    Font rowFont = depth < .33f ? far : depth < .67f ? mid : font;
                                    using (var ink = new SolidBrush(Color.FromArgb((int)(alpha * (.7f + .3f * depth)), Ink)))
                                        g.DrawString(rows[j], rowFont, ink, x + 10, rowY, format);
                                }
                            }
                            g.Restore(state);
                        }
                        y -= 6;
                    }
                }
            }
            maxOffset = Math.Max(0, heightOfAll - bottom + 28);
            offset = Math.Min(offset, maxOffset);
        }

        private static void FadeTop(Bitmap frame)
        {
            // Premultiplied color channels and alpha fade together to transparent desktop.
            Rectangle band = new Rectangle(0, 0, frame.Width, Math.Min(46, frame.Height));
            BitmapData data = frame.LockBits(band, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] bytes = new byte[data.Stride * band.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                for (int y = 0; y < band.Height; y++)
                    for (int p = y * data.Stride; p < (y + 1) * data.Stride; p++)
                        bytes[p] = (byte)(bytes[p] * y / band.Height);
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            }
            finally { frame.UnlockBits(data); }
        }

        internal sealed class Layer : Form
        {
            private readonly Action<Graphics, Bitmap> painter;
            internal Layer(Form owner, Action<Graphics, Bitmap> paint)
            {
                Owner = owner; painter = paint;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                TopMost = true; ShowInTaskbar = false;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { var p = base.CreateParams; p.ExStyle |= 0x80000 | 0x08000000 | 0x80; return p; }
            }
            internal void Present()
            {
                if (!Visible) Show();
                Render();
            }
            internal void Render()
            {
                if (IsDisposed || !IsHandleCreated || Width < 1 || Height < 1) return;
                using (Bitmap frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(frame))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        painter(g, frame);
                    }
                    LayeredWindow.Draw(Handle, frame);
                }
            }
        }

        private sealed class Composer : Form
        {
            private readonly PetSurfaces surfaces;
            private readonly TextBox input = new TextBox();
            private readonly Button send = new Button(), files = new Button(), close = new Button();
            private readonly ContextMenuStrip fileMenu = new ContextMenuStrip();
            internal bool MenuOpen { get { return fileMenu.Visible || sendingDialog; } }
            private bool sendingDialog;
            internal Composer(PetSurfaces surfaces)
            {
                this.surfaces = surfaces;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false; TopMost = true;
                Text = "与奶娃对话";
                BackColor = Color.FromArgb(246, 250, 241);
                ClientSize = new Size(304, 84);
                Font = new Font("Microsoft YaHei UI", 9);
                input.Multiline = true; input.AcceptsReturn = true; input.ScrollBars = ScrollBars.Vertical;
                input.BorderStyle = BorderStyle.None; input.BackColor = BackColor; input.ForeColor = Ink;
                input.AccessibleName = "消息输入框";
                input.SetBounds(10, 8, 280, 38);
                input.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter && !e.Shift && !e.Control && !e.Alt)
                    {
                        e.SuppressKeyPress = true;
                        if (!surfaces.assistant.Busy) Submit();
                    }
                    if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; surfaces.CloseEditor(); }
                };
                Configure(files, 8, 50, 124, 26, "附件", BackColor, Green);
                Configure(send, 231, 49, 63, 27, "发送 ↗", Green, Color.White);
                Configure(close, 171, 49, 56, 27, "收起", BackColor, Green);
                send.Click += delegate { if (surfaces.assistant.Busy) surfaces.assistant.CancelChat(); else Submit(); };
                close.Click += delegate { surfaces.CloseEditor(); };
                files.Click += delegate
                {
                    fileMenu.Items.Clear();
                    foreach (string item in surfaces.assistant.Files.StagedNames)
                    {
                        string name = item;
                        fileMenu.Items.Add("移除 " + name, null, delegate { surfaces.assistant.Files.Remove(name); });
                    }
                    if (fileMenu.Items.Count > 0) fileMenu.Show(files, new Point(0, files.Height));
                };
                Controls.AddRange(new Control[] { input, files, close, send });
            }

            private static void Configure(Button button, int x, int y, int w, int h, string text, Color back, Color fore)
            {
                button.Text = text; button.ForeColor = fore; button.BackColor = back;
                button.FlatStyle = FlatStyle.Flat; button.FlatAppearance.BorderSize = 0; button.Cursor = Cursors.Hand;
                button.TextAlign = ContentAlignment.MiddleCenter; button.SetBounds(x, y, w, h);
            }
            private async void Submit()
            {
                if (surfaces.assistant.Busy || sendingDialog) return;
                string message = input.Text.Trim();
                if (message.Length == 0 && !surfaces.assistant.Files.StagedNames.Any()) return;
                if (message.Length == 0) message = "请帮我看看这些附件。";
                sendingDialog = true;
                try
                {
                    input.Clear();
                    await surfaces.assistant.SendFromPet(message);
                }
                catch (Exception ex)
                {
                    if (!surfaces.disposed) { input.Text = message; MessageBox.Show(this, ex.Message, "消息未能发送"); }
                }
                finally { sendingDialog = false; }
            }
            internal void FocusInput() { input.Focus(); }
            internal void SetBusy(bool busy) { send.Text = busy ? "停止" : "发送 ↗"; }
            internal void SyncFiles()
            {
                var names = surfaces.assistant.Files.StagedNames.ToArray();
                files.Visible = names.Length != 0;
                if (files.Visible)
                {
                    files.Text = "附件 " + names.Length + " ▾";
                    files.AccessibleDescription = String.Join("、", names);
                }
            }
            protected override bool ProcessCmdKey(ref Message msg, Keys key)
            {
                if (key == Keys.Escape) { surfaces.CloseEditor(); return true; }
                return base.ProcessCmdKey(ref msg, key);
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) fileMenu.Dispose();
                base.Dispose(disposing);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            assistant.ChatLine -= ChatLine;
            assistant.BusyChanged -= BusyChanged;
            assistant.Files.Changed -= AttachmentsChanged;
            help.Dispose(); composer.Dispose(); history.Dispose(); output.Dispose(); actions.Dispose(); scissors.Dispose(); book.Dispose();
            if (timeline != null) timeline.Dispose();
        }
    }
}
