using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
        private readonly Func<Point> mouthInClient;
        private readonly AssistantService assistant;
        private readonly Layer history, actions, output;
        private readonly Composer composer;
        private readonly Bitmap scissors, book;
        private readonly ToolTip help = new ToolTip();
        private readonly ContextMenuStrip chatMenu = new ContextMenuStrip();
        private readonly List<Line> lines = new List<Line>();
        private readonly Line greeting = new Line("assistant", "我在呢。把文件递给我，或聊两句？");
        private readonly Queue<string> artifacts = new Queue<string>();
        private bool dirty = true, actionOpen, suppressed, disposed, editorOpen;
        private int offset, maxOffset, pulse, actionHot = -1, awayTicks, editorOpening;
        private bool readingDraft;
        private readonly Stopwatch artifactClock = new Stopwatch();
        private double flight = 1;
        private DateTime holdUntil, actionsUntil;
        private Point dragStart;
        private Rectangle inputHit, saveHit, closeHit;
        private string artifact;
        private Bitmap timeline;
        private bool leftOfPet;
        private int emerging;
        private static readonly Color Ink = Color.FromArgb(43, 62, 53);
        private static readonly Color Green = Color.FromArgb(59, 103, 80);
        private static readonly Color Mist = Color.FromArgb(226, 246, 242);
        private static readonly Color PetBubble = Color.FromArgb(239, 249, 245);
        private static readonly Color UserBubble = Color.FromArgb(202, 234, 226);
        internal bool IsEditing { get { return editorOpen; } }
        internal double OutputAge { get { return artifact == null ? double.PositiveInfinity : artifactClock.Elapsed.TotalSeconds; } }
        internal bool OutputLeft { get; private set; }

        internal PetSurfaces(Form owner, AssistantService assistant, Action capture, Action tasks, Func<Point> mouthInClient = null)
        {
            this.owner = owner;
            this.mouthInClient = mouthInClient;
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
                if (e.Button == MouseButtons.Left && readingDraft) { ResumeEditor(); return; }
                if (e.Button == MouseButtons.Left && inputHit.Contains(e.Location)) OpenEditor();
            };
            history.MouseWheel += delegate(object s, MouseEventArgs e)
            {
                ScrollConversation(e.Delta);
            };
            history.ContextMenuStrip = chatMenu;
            chatMenu.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                chatMenu.Items.Clear();
                if (assistant.Busy) chatMenu.Items.Add("停止回复", null, delegate { assistant.CancelChat(); });
                foreach (string file in assistant.Files.StagedNames)
                {
                    string name = file;
                    chatMenu.Items.Add("移除附件 · " + name, null, delegate { assistant.Files.Remove(name); });
                }
                e.Cancel = chatMenu.Items.Count == 0;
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
                if (e.Button != MouseButtons.Left || artifact == null || flight < 1) return;
                if (closeHit.Contains(e.Location)) NextOutput();
                else if (saveHit.Contains(e.Location)) SaveOutput();
            };
            help.SetToolTip(output, "拖动文件到文件夹，或点击「另存」");
            assistant.ChatLine += ChatLine;
            assistant.BusyChanged += BusyChanged;
            assistant.Files.Changed += AttachmentsChanged;
            owner.VisibleChanged += OwnerVisibilityChanged;
            UpdatePosition();
        }

        private void OwnerVisibilityChanged(object sender, EventArgs e)
        {
            if (artifact == null || disposed) return;
            if (!owner.Visible) artifactClock.Stop();
            else
            {
                suppressed = false;
                artifactClock.Start();
            }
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
            dirty = true;
        }

        private void AttachmentsChanged()
        {
            if (disposed) return;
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
            readingDraft = false;
            editorOpening = 4;
            offset = 0;
            dirty = true;
            composer.Opacity = 1;
            composer.Reflow();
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
            readingDraft = false;
            offset = 0;
            composer.Hide();
            dirty = true;
            holdUntil = DateTime.UtcNow.AddSeconds(1);
            UpdatePosition();
        }

        internal void HideAll()
        {
            suppressed = true;
            editorOpen = false;
            readingDraft = false;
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

        private void ResumeEditor()
        {
            if (!editorOpen || !readingDraft) return;
            readingDraft = false;
            offset = 0;
            composer.Opacity = 1;
            dirty = true;
            UpdatePosition();
            composer.FocusInput();
        }

        private void ScrollConversation(int delta)
        {
            if (delta == 0) return;
            if (editorOpen && !readingDraft && delta > 0)
            {
                readingDraft = true;
                // Keep the native edit's focus, selection, undo and IME context. While browsing,
                // the layered timeline draws the entire draft as its last message.
                composer.Opacity = 0;
                UpdatePosition();
                dirty = true;
                history.Render();
            }
            offset = Clamp(offset + delta / 2, 0, maxOffset);
            if (readingDraft && offset == 0) ResumeEditor();
            dirty = true;
            history.Render();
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
            if (editorOpen && !composer.ContainsFocus && !chatMenu.Visible && editorOpening == 0 && awayTicks > 7) CloseEditor();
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
                double t = (artifactClock.Elapsed.TotalSeconds - .28) / .65;
                if (t < 0) return;
                bool moving = flight < 1;
                flight = Math.Min(1, t);
                if (moving) UpdatePosition();
                if (!output.Visible) output.Present();
                else if (moving) output.Render();
            }
        }

        internal void UpdatePosition()
        {
            if (disposed) return;
            Rectangle work = Screen.FromRectangle(owner.Bounds).WorkingArea;
            Point mouth = mouthInClient != null ? mouthInClient() : new Point(owner.Width * 35 / 100, owner.Height * 23 / 100);
            mouth.Offset(owner.Location);
            int totalHeight = Math.Min(252, work.Height);
            int width = Math.Min(304, work.Width);
            bool left = mouth.X - work.Left >= width + 8 || work.Right - mouth.X < width;
            if (leftOfPet != left) dirty = true;
            leftOfPet = left;
            int x = left ? mouth.X - width - 6 : owner.Left + owner.Width * 68 / 100 + 6;
            int bottom = mouth.Y + 16;
            bool above = mouth.Y - work.Top > totalHeight * .65;
            int y = above ? bottom - totalHeight : mouth.Y;
            x = Clamp(x, work.Left, work.Right - width);
            y = Clamp(y, work.Top, work.Bottom - totalHeight);
            var oldSize = history.Size;
            int editorHeight = editorOpen && !readingDraft ? composer.Height + 3 : 0;
            history.Bounds = new Rectangle(x, y, width, Math.Max(1, totalHeight - editorHeight));
            if (oldSize != history.Size) dirty = true;
            composer.Location = new Point(x + width - composer.Width - 4, y + totalHeight - composer.Height);
            int actionY = owner.Top + owner.Height / 9 - actions.Height;
            if (actionY < work.Top) actionY = owner.Top + owner.Height * 58 / 100;
            actions.Location = new Point(Clamp(owner.Left + (owner.Width - actions.Width) / 2, work.Left, work.Right - actions.Width),
                Clamp(actionY, work.Top, work.Bottom - actions.Height));
            bool cardLeft = flight < 1 ? OutputLeft : left;
            int cardX = Clamp(cardLeft ? mouth.X - output.Width - 20 : mouth.X + 18, work.Left, work.Right - output.Width);
            int cardY = Clamp(above ? mouth.Y + 24 : mouth.Y - output.Height - 6, work.Top, work.Bottom - output.Height);
            double travel = 1 - Math.Pow(1 - flight, 2);
            double lift = Math.Sin(Math.PI * flight) * 44;
            int startX = mouth.X - output.Width / 2, startY = mouth.Y - output.Height / 2;
            output.Location = new Point((int)(startX + (cardX - startX) * travel), (int)(startY + (cardY - startY) * travel - lift));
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
            UpdatePosition();
            OutputLeft = leftOfPet;
            flight = 0;
            artifactClock.Restart();
            if (!owner.Visible) artifactClock.Stop();
            output.Hide();
            UpdatePosition();
        }

        private void DragOutput(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || artifact == null || flight < 1 || saveHit.Contains(dragStart) || closeHit.Contains(dragStart)) return;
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
            if (flight < 1)
            {
                if (flight < .5)
                {
                    float t = (float)flight * 2f;
                    int alpha = (int)(190 * (1 - t));
                    using (var spark = new Pen(Color.FromArgb(alpha, 220, 163, 68), 2))
                    {
                        spark.StartCap = spark.EndCap = LineCap.Round;
                        for (int i = 0; i < 3; i++)
                        {
                            double angle = (i - 1) * .64 + (OutputLeft ? 0 : Math.PI);
                            float dx = (float)Math.Cos(angle), dy = (float)Math.Sin(angle);
                            float r = 13 + 25 * t, cx = frame.Width / 2f, cy = frame.Height / 2f;
                            g.DrawLine(spark, cx + r * dx, cy + r * dy, cx + (r + 4) * dx, cy + (r + 4) * dy);
                        }
                    }
                }
                float scale = .1f + .9f * (float)Math.Min(1, flight * 1.65);
                g.TranslateTransform(frame.Width / 2, frame.Height / 2);
                g.RotateTransform((OutputLeft ? -15f : 15f) * (1 - (float)flight));
                g.ScaleTransform(scale, scale);
                g.TranslateTransform(-frame.Width / 2, -frame.Height / 2);
            }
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
            Bubble(g, inputHit, Color.FromArgb(246, Mist), 14);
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
                if (editorOpen)
                {
                    string[] rows = composer.DraftRows(readingDraft);
                    if (rows.Length > 0)
                    {
                        int step = composer.RowHeight;
                        int block = rows.Length * step + 16;
                        int x = width - composer.Width - 4;
                        y -= block;
                        Bubble(g, new RectangleF(x, y, composer.Width, block), Mist, 15);
                        using (Font textFont = Face(15, FontStyle.Regular))
                        using (Brush ink = new SolidBrush(Ink))
                        {
                            int first = Math.Max(0, (-y - 8) / step);
                            for (int j = first; j < rows.Length && y + 8 + j * step < bottom; j++)
                                g.DrawString(rows[j], textFont, ink, x + 15, y + 8 + j * step, format);
                        }
                        y -= 6; heightOfAll += block + 6;
                    }
                }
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
                            Bubble(g, new RectangleF(x, y, boxWidth, block), Color.FromArgb(alpha, user ? UserBubble : PetBubble), 14);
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
            private readonly DraftEdit input = new DraftEdit();
            private readonly Font face = Face(15, FontStyle.Regular);
            private bool sending, arranging;
            private int firstVisible, rowCount = 1;
            internal int RowHeight { get { return face.Height; } }

            internal Composer(PetSurfaces surfaces)
            {
                this.surfaces = surfaces;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Text = "与奶娃对话";
                BackColor = Mist;
                ClientSize = new Size(272, face.Height + 20);
                input.Multiline = true;
                input.WordWrap = true;
                input.AcceptsReturn = true;
                input.MaxLength = 12000;
                input.ScrollBars = ScrollBars.None;
                input.BorderStyle = BorderStyle.None;
                input.Font = face;
                input.BackColor = Mist;
                input.ForeColor = Ink;
                input.AccessibleName = "给奶娃的消息";
                input.AccessibleDescription = "回车发送，Shift 加回车换行，Esc 收起。";
                Controls.Add(input);
                input.SetBounds(15, 10, Width - 30, RowHeight + 1);
                input.ScrollTimeline = surfaces.ScrollConversation;
                input.Resume = surfaces.ResumeEditor;
                input.TextChanged += delegate { Reflow(); };
                input.KeyUp += delegate { Reflow(); };
                input.MouseUp += delegate { Reflow(); };
                input.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Enter && input.ConfirmingIme)
                    {
                        // The IME uses Enter to accept a candidate. That physical key never submits.
                        if (!input.InIme) e.SuppressKeyPress = true;
                        return;
                    }
                    if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
                    {
                        e.SuppressKeyPress = true;
                        Submit();
                    }
                    else if (e.KeyCode == Keys.Escape && !input.InIme)
                    {
                        e.SuppressKeyPress = true;
                        surfaces.CloseEditor();
                    }
                };
                RoundWindow();
            }

            private void RoundWindow()
            {
                using (GraphicsPath path = new GraphicsPath())
                {
                    const int arc = 30;
                    path.AddArc(0, 0, arc, arc, 180, 90);
                    path.AddArc(Width - arc, 0, arc, arc, 270, 90);
                    path.AddArc(Width - arc, Height - arc, arc, arc, 0, 90);
                    path.AddArc(0, Height - arc, arc, arc, 90, 90);
                    path.CloseFigure();
                    Region previous = Region;
                    Region = new Region(path);
                    if (previous != null) previous.Dispose();
                }
            }

            internal void Reflow()
            {
                if (arranging || input.IsDisposed || !input.IsHandleCreated) return;
                arranging = true;
                try
                {
                    rowCount = Math.Max(1, input.LineCount);
                    int visibleLines = Math.Min(7, rowCount);
                    int targetHeight = visibleLines * RowHeight + 20;
                    if (Height != targetHeight)
                    {
                        Height = targetHeight;
                        input.Height = visibleLines * RowHeight + 1;
                        RoundWindow();
                    }
                    firstVisible = input.FirstVisible;
                    surfaces.dirty = true;
                    if (surfaces.editorOpen) surfaces.UpdatePosition();
                }
                finally { arranging = false; }
            }

            internal string[] DraftRows(bool entire)
            {
                if (!input.IsHandleCreated) return new string[0];
                string text = input.Text;
                if (text.Length == 0) return new string[0];
                int count = entire ? rowCount : Math.Min(firstVisible, rowCount);
                if (count == 0) return new string[0];
                var result = new List<string>(count);
                int start = 0;
                for (int i = 1; i <= count; i++)
                {
                    int end = i == rowCount ? text.Length : input.GetFirstCharIndexFromLine(i);
                    if (end < start) break;
                    result.Add(text.Substring(start, end - start).TrimEnd('\r', '\n'));
                    start = end;
                }
                return result.ToArray();
            }

            private async void Submit()
            {
                if (surfaces.assistant.Busy || sending) return;
                string message = input.Text.Trim();
                if (message.Length == 0 && !surfaces.assistant.Files.StagedNames.Any()) return;
                if (message.Length == 0) message = "请帮我看看这些附件。";
                sending = true;
                try
                {
                    input.Clear();
                    await surfaces.assistant.SendFromPet(message);
                }
                catch (Exception ex)
                {
                    if (!surfaces.disposed) { input.Text = message; MessageBox.Show(this, ex.Message, "消息未能发送"); }
                }
                finally { sending = false; }
            }

            internal void FocusInput() { input.Focus(); Reflow(); }

            protected override void Dispose(bool disposing)
            {
                if (disposing) face.Dispose();
                base.Dispose(disposing);
            }

            private sealed class DraftEdit : TextBox
            {
                [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);
                [DllImport("user32.dll")] private static extern short GetKeyState(int key);
                internal Action<int> ScrollTimeline;
                internal Action Resume;
                internal bool InIme;
                private bool commitKeyHeld;
                internal bool ConfirmingIme { get { return InIme || commitKeyHeld; } }
                internal int LineCount { get { return SendMessage(Handle, 0x00ba, IntPtr.Zero, IntPtr.Zero).ToInt32(); } }
                internal int FirstVisible { get { return SendMessage(Handle, 0x00ce, IntPtr.Zero, IntPtr.Zero).ToInt32(); } }

                protected override void WndProc(ref Message m)
                {
                    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_MOUSEWHEEL = 0x20a;
                    const int WM_IME_STARTCOMPOSITION = 0x10d, WM_IME_ENDCOMPOSITION = 0x10e;
                    if (m.Msg == WM_MOUSEWHEEL && ScrollTimeline != null)
                    {
                        ScrollTimeline(unchecked((short)((m.WParam.ToInt64() >> 16) & 0xffff)));
                        return;
                    }
                    if (m.Msg == WM_KEYDOWN || m.Msg == WM_IME_STARTCOMPOSITION)
                        if (Resume != null) Resume();
                    if (m.Msg == WM_IME_STARTCOMPOSITION) InIme = true;
                    if (m.Msg == WM_IME_ENDCOMPOSITION)
                    {
                        commitKeyHeld = GetKeyState((int)Keys.Enter) < 0;
                        InIme = false;
                    }
                    if (m.Msg == WM_KEYUP && m.WParam.ToInt32() == (int)Keys.Enter) commitKeyHeld = false;
                    base.WndProc(ref m);
                }
            }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            owner.VisibleChanged -= OwnerVisibilityChanged;
            assistant.ChatLine -= ChatLine;
            assistant.BusyChanged -= BusyChanged;
            assistant.Files.Changed -= AttachmentsChanged;
            chatMenu.Dispose(); help.Dispose(); composer.Dispose(); history.Dispose(); output.Dispose(); actions.Dispose(); scissors.Dispose(); book.Dispose();
            if (timeline != null) timeline.Dispose();
        }
    }
}
