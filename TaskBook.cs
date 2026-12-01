using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Linq;

namespace DDtop
{
    internal sealed class TaskBook : IDisposable
    {
        private sealed class Entry
        {
            internal Guid Id = Guid.NewGuid();
            internal string Title;
            internal DateTime? Due;
            internal DateTime? NextReminder;
            internal bool Done;

            internal Entry Copy() { return (Entry)MemberwiseClone(); }
        }

        private readonly string path;
        private List<Entry> entries = new List<Entry>();
        private readonly Timer timer;
        private Form window;
        private ListView list;
        private Label status;
        private Button edit, complete, snooze, remove;
        private string loadError;
        private DateTime retryAfter;
        public event Action<string> Nudge;

        public TaskBook()
            : this(Path.Combine(LocalStorage.Root, "tasks.xml")) { }

        internal TaskBook(string storagePath)
        {
            path = storagePath;
            try
            {
                if (File.Exists(path))
                {
                    XElement root = XElement.Load(path);
                    if (root.Name != "tasks") throw new InvalidDataException("任务文件格式有误。");
                    entries = root.Elements("task").Select(x => new Entry {
                        Id = Guid.Parse((string)x.Attribute("id")),
                        Title = CleanTitle((string)x.Element("title")),
                        Due = ReadTime(x, "due"), NextReminder = ReadTime(x, "next"),
                        Done = (bool)x.Attribute("done")
                    }).ToList();
                }
            }
            catch (Exception ex) { loadError = "无法读取原清单：" + ex.Message; }

            timer = new Timer { Interval = 15000 };
            timer.Tick += delegate { CheckReminders(DateTime.Now); };
            timer.Start();
        }

        private static DateTime? ReadTime(XElement element, string name)
        {
            string value = (string)element.Attribute(name);
            return value == null ? (DateTime?)null :
                DateTime.ParseExact(value, "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind).ToLocalTime();
        }

        private static XAttribute TimeAttribute(string name, DateTime? time)
        {
            return time.HasValue ? new XAttribute(name,
                time.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)) : null;
        }

        private static string CleanTitle(string title)
        {
            title = (title ?? "").Trim();
            if (title.Length == 0 || title.Length > 200 || title.Any(Char.IsControl))
                throw new ArgumentException("请用 1 至 200 个字符描述一件事，标题需在一行内。");
            return title;
        }

        // Write the entire new state before publishing it to the UI or reminder loop.
        private void Save(List<Entry> next)
        {
            if (loadError != null) throw new IOException(loadError);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                new XElement("tasks", next.Select(t => new XElement("task",
                    new XAttribute("id", t.Id), new XAttribute("done", t.Done),
                    TimeAttribute("due", t.Due), TimeAttribute("next", t.NextReminder),
                    new XElement("title", t.Title)))).Save(temp);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                entries = next;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            RefreshList();
        }

        public void Add(string title, DateTime? due)
        {
            if (due < DateTimePicker.MinimumDateTime || due > DateTimePicker.MaximumDateTime)
                throw new ArgumentOutOfRangeException("due", "提醒日期超出日历支持的范围。");
            Entry entry = new Entry { Title = CleanTitle(title), Due = due, NextReminder = due };
            Save(new List<Entry>(entries) { entry });
        }

        private IEnumerable<Entry> Ordered()
        {
            return entries.OrderBy(t => t.Done).ThenBy(t => t.Due ?? DateTime.MaxValue);
        }

        public string Summary()
        {
            if (loadError != null) return "本地清单暂时无法读取。";
            if (entries.Count == 0) return "本地任务清单为空。";
            return String.Join("\n", Ordered().Take(50).Select(t =>
                (t.Done ? "[完成] " : "[待办] ") + t.Title + " · " +
                (t.Due.HasValue ? t.Due.Value.ToString("yyyy-MM-dd HH:mm") : "未设时间"))) +
                (entries.Count > 50 ? "\n（其余 " + (entries.Count - 50) + " 项请查看本地清单）" : "");
        }

        internal void CheckReminders(DateTime now)
        {
            Action<string> speak = Nudge;
            if (speak == null || loadError != null || now < retryAfter) return;
            List<Entry> due = entries.Where(t => !t.Done && t.NextReminder <= now)
                .OrderBy(t => t.NextReminder).ToList();
            if (due.Count == 0) return;
            HashSet<Guid> ids = new HashSet<Guid>(due.Select(t => t.Id));
            List<Entry> next = entries.Select(t => {
                if (!ids.Contains(t.Id)) return t;
                Entry copy = t.Copy();
                copy.NextReminder = now.AddMinutes(30);
                return copy;
            }).ToList();
            try { Save(next); }
            catch (Exception ex)
            {
                retryAfter = now.AddMinutes(5);
                speak("奶娃发现清单保存失败：" + ex.Message);
                return;
            }
            string title = due[0].Title;
            if (title.Length > 28) title = title.Substring(0, 27) + "…";
            speak("奶娃敲了敲桌子：「" + title + "」到提醒时间啦！" +
                (due.Count > 1 ? "还有 " + (due.Count - 1) + " 项也在等你。" : "") +
                "打开清单可以完成或稍后提醒。");
        }

        private Entry Selected()
        {
            return list.SelectedItems.Count == 0 ? null : (Entry)list.SelectedItems[0].Tag;
        }

        private void UpdateButtons()
        {
            Entry selected = Selected();
            edit.Enabled = complete.Enabled = remove.Enabled = selected != null;
            snooze.Enabled = selected != null && !selected.Done;
            complete.Text = selected != null && selected.Done ? "重新打开" : "标记完成";
        }

        private void RefreshList()
        {
            if (window == null || window.IsDisposed) return;
            Entry selected = Selected();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Entry t in Ordered())
            {
                bool overdue = !t.Done && t.Due < DateTime.Now;
                string state = t.Done ? "已完成" : overdue ? "已到期" : "待办";
                ListViewItem row = new ListViewItem(state) { Tag = t };
                row.SubItems.Add(t.Title);
                row.SubItems.Add(t.Due.HasValue ? t.Due.Value.ToString("MM-dd HH:mm") : "—");
                row.SubItems.Add(!t.Done && t.NextReminder.HasValue ?
                    t.NextReminder.Value.ToString("MM-dd HH:mm") : "—");
                row.ForeColor = t.Done ? Color.DimGray : overdue ? Color.Maroon : Color.Black;
                list.Items.Add(row);
                if (selected != null && selected.Id == t.Id) row.Selected = true;
            }
            list.EndUpdate();
            UpdateButtons();
            status.Text = loadError ?? String.Format("待办 {0} 项   ·   已完成 {1} 项",
                entries.Count(t => !t.Done), entries.Count(t => t.Done));
        }

        private Button MakeButton(string text, Action clicked)
        {
            Button button = new Button { Text = text, AutoSize = true, Height = 32,
                FlatStyle = FlatStyle.System };
            button.Click += delegate {
                try { clicked(); }
                catch (Exception ex) {
                    MessageBox.Show(window, ex.Message, "任务清单", MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            };
            return button;
        }

        private void ReplaceEntry(Entry changed)
        {
            Save(entries.Select(t => t.Id == changed.Id ? changed : t).ToList());
        }

        public void ShowTasks()
        {
            if (window != null && !window.IsDisposed)
            {
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Show(); window.Activate(); return;
            }
            window = new Form { Text = "奶娃 · 任务清单", StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(780, 390), MinimumSize = new Size(620, 280),
                AutoScaleMode = AutoScaleMode.Dpi };
            window.FormClosed += delegate { window = null; };
            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3,
                ColumnCount = 1, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            status = new Label { AutoSize = true, Padding = new Padding(0, 3, 0, 9) };
            list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                HideSelection = false, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            list.Columns.Add("状态", 70); list.Columns.Add("任务", 340);
            list.Columns.Add("截止", 108); list.Columns.Add("下次提醒", 108);
            FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill,
                Padding = new Padding(0, 5, 0, 0) };
            buttons.Controls.Add(MakeButton("添加任务", delegate { EditEntry(null); }));
            edit = MakeButton("编辑", delegate { EditEntry(Selected()); });
            complete = MakeButton("标记完成", delegate {
                Entry t = Selected().Copy();
                t.Done = !t.Done;
                t.NextReminder = t.Done ? null : t.Due;
                ReplaceEntry(t);
                if (t.Done && Nudge != null) Nudge("啪！奶娃给「" + t.Title + "」盖了一枚完工章。");
            });
            snooze = MakeButton("10 分钟后提醒", delegate {
                Entry t = Selected().Copy();
                t.NextReminder = DateTime.Now.AddMinutes(10);
                ReplaceEntry(t);
            });
            remove = MakeButton("删除", delegate {
                Entry t = Selected();
                if (MessageBox.Show(window, "删除「" + t.Title + "」？", "删除任务",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
                    == DialogResult.Yes) Save(entries.Where(x => x.Id != t.Id).ToList());
            });
            buttons.Controls.AddRange(new Control[] { edit, complete, snooze, remove });
            list.SelectedIndexChanged += delegate { UpdateButtons(); };
            list.DoubleClick += delegate { if (edit.Enabled) edit.PerformClick(); };
            layout.Controls.Add(status, 0, 0); layout.Controls.Add(list, 0, 1);
            layout.Controls.Add(buttons, 0, 2); window.Controls.Add(layout);
            RefreshList(); window.Show();
        }

        private void EditEntry(Entry original)
        {
            using (Form dialog = new Form { Text = original == null ? "添加任务" : "编辑任务",
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(404, 190),
                AutoScaleMode = AutoScaleMode.Dpi })
            {
                Label caption = new Label { Text = "想记下什么？", AutoSize = true, Left = 16, Top = 16 };
                TextBox title = new TextBox { Left = 16, Top = 42, Width = 370, MaxLength = 200,
                    Text = original == null ? "" : original.Title };
                CheckBox timed = new CheckBox { Text = "截止时提醒我", AutoSize = true, Left = 16, Top = 85,
                    Checked = original != null && original.Due.HasValue };
                DateTimePicker due = new DateTimePicker { Format = DateTimePickerFormat.Custom,
                    CustomFormat = "yyyy-MM-dd HH:mm", Enabled = timed.Checked, Left = 150, Top = 80,
                    Width = 235, Value = original != null && original.Due.HasValue ?
                        original.Due.Value : DateTime.Now.AddHours(1) };
                timed.CheckedChanged += delegate { due.Enabled = timed.Checked; };
                Button save = new Button { Text = "保存", Left = 222, Top = 134, Width = 78 };
                Button cancel = new Button { Text = "取消", Left = 307, Top = 134, Width = 78,
                    DialogResult = DialogResult.Cancel };
                save.Click += delegate {
                    try
                    {
                        DateTime local = due.Value;
                        DateTime? date = timed.Checked ? new DateTime(local.Year, local.Month, local.Day,
                            local.Hour, local.Minute, 0, DateTimeKind.Local) : (DateTime?)null;
                        if (original == null) Add(title.Text, date);
                        else
                        {
                            // A reminder may have fired while this modal dialog was open.
                            Entry t = entries.First(item => item.Id == original.Id).Copy();
                            t.Title = CleanTitle(title.Text);
                            if (t.Due != date) t.NextReminder = t.Done ? null : date;
                            t.Due = date;
                            ReplaceEntry(t);
                        }
                        dialog.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "任务清单"); }
                };
                dialog.Controls.AddRange(new Control[] { caption, title, timed, due, save, cancel });
                dialog.AcceptButton = save; dialog.CancelButton = cancel;
                dialog.ShowDialog(window);
            }
        }

        public void Dispose()
        {
            timer.Stop(); timer.Dispose();
            if (window != null) window.Dispose();
        }
    }
}
