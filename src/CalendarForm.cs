using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PCManager
{
    // ------------------------------------------------------------- calendar UI --
    // The Calendar window: the month on the left, the chosen day's entries on the right, a box to
    // add one (or change one: double-click it), and Quick add across the foot. Holidays and linked
    // calendars' events are shown but can't be changed here.
    class CalendarForm : Form
    {
        readonly MonitorApp app;
        readonly MonthGrid grid;
        readonly Label dayTitle, emptyLabel, status;
        readonly ListBox list;
        readonly TextBox textBox, quickBox;
        readonly CheckBox remind;
        readonly ComboBox timeBox;
        readonly Button addButton, cancelButton, deleteButton;
        readonly Font listFont = new Font("Segoe UI", 9.5F), tagFont = new Font("Segoe UI Semibold", 9.5F);
        CalendarItem editing; // the item being changed, or null when adding
        DateTime day = DateTime.Today;

        public CalendarForm(MonitorApp app)
        {
            this.app = app;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9F);
            Text = AppInfo.Name + " - Calendar";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            TopMost = true; // above the always-on-top widget
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            grid = new MonthGrid(app.Calendar) { Location = new Point(12, 12), Size = new Size(238, 262) };
            grid.DayPicked += d => ShowDay(d, null, false);
            Controls.Add(grid);
            var today = SettingsForm.DarkButton("Today", new Point(12, 284), new Size(80, 26));
            today.Click += delegate { ShowDay(DateTime.Today, null, false); };
            Controls.Add(today);

            const int x = 266, w = 300;
            dayTitle = new Label { Location = new Point(x, 10), Size = new Size(w, 26), Font = new Font("Segoe UI Semibold", 12F), ForeColor = Theme.Text };
            Controls.Add(dayTitle);

            list = new ListBox
            {
                Location = new Point(x, 42), Size = new Size(w, 112), BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
            };
            list.DrawItem += DrawListItem;
            list.SelectedIndexChanged += delegate { deleteButton.Enabled = list.SelectedIndex >= 0; };
            list.DoubleClick += delegate { StartEdit(); };
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete) DeleteSelected();
                else if (e.KeyCode == Keys.Enter) StartEdit();
            };
            emptyLabel = new Label
            {
                Text = "Nothing on this day yet.", Location = new Point(x + 1, 43), Size = new Size(w - 2, 40), BackColor = Theme.Track, ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.MiddleCenter,
            };
            Controls.Add(emptyLabel);
            Controls.Add(list);
            Controls.Add(new Label { Text = "Double-click one to change it.", Location = new Point(x, 160), Size = new Size(200, 18), ForeColor = Theme.Muted });
            deleteButton = SettingsForm.DarkButton("Delete", new Point(x + w - 70, 158), new Size(70, 24));
            deleteButton.Enabled = false;
            deleteButton.Click += delegate { DeleteSelected(); };
            Controls.Add(deleteButton);

            Controls.Add(new Label { Text = "Reminder or note  (Ctrl+Enter for a new line)", Location = new Point(x, 192), Size = new Size(w, 18), ForeColor = Theme.Muted });
            textBox = new TextBox
            {
                Location = new Point(x, 211), Size = new Size(w, 44), Multiline = true, BackColor = Theme.Track, ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle, MaxLength = 500,
            };
            Controls.Add(textBox);

            remind = new CheckBox { Text = "Remind me at", Location = new Point(x, 265), Size = new Size(102, 24), Checked = true, ForeColor = Theme.Text };
            remind.CheckedChanged += delegate { timeBox.Enabled = remind.Checked; };
            Controls.Add(remind);
            timeBox = new ComboBox
            {
                Location = new Point(x + 104, 265), Size = new Size(92, 24), DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Track, ForeColor = Theme.Text, MaxDropDownItems = 12,
            };
            for (int m = 0; m < 24 * 60; m += 30) timeBox.Items.Add(Fmt.Time(DateTime.Today.AddMinutes(m)));
            Controls.Add(timeBox);
            cancelButton = SettingsForm.DarkButton("Cancel", new Point(x + w - 148, 264), new Size(64, 26));
            cancelButton.Visible = false;
            cancelButton.Click += delegate { EndEdit(); };
            Controls.Add(cancelButton);
            addButton = SettingsForm.DarkButton("Add", new Point(x + w - 78, 264), new Size(78, 26));
            addButton.Click += delegate { Commit(); };
            Controls.Add(addButton);
            AcceptButton = addButton;

            status = new Label { Location = new Point(x, 296), Size = new Size(w, 18), ForeColor = Theme.Muted };
            Controls.Add(status);

            // Quick add across the foot: type it as you'd say it.
            Controls.Add(new Label { Location = new Point(12, 324), Size = new Size(x + w - 12, 1), BackColor = Theme.Track });
            Controls.Add(new Label { Text = "Quick add", Location = new Point(12, 337), Size = new Size(70, 20), Font = new Font("Segoe UI Semibold", 9F), ForeColor = Theme.Text });
            quickBox = new TextBox { Location = new Point(84, 334), Size = new Size(x + w - 84 - 86, 24), BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            quickBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { QuickCommit(); e.SuppressKeyPress = true; } };
            quickBox.Enter += delegate { AcceptButton = null; };
            quickBox.Leave += delegate { AcceptButton = addButton; };
            Controls.Add(quickBox);
            var quickButton = SettingsForm.DarkButton("Add", new Point(x + w - 78, 333), new Size(78, 26));
            quickButton.Click += delegate { QuickCommit(); };
            Controls.Add(quickButton);
            Controls.Add(new Label { Text = "e.g.  dentist fri 3pm  ·  call mom tomorrow  ·  rent oct 31  ·  gym in 2 days 6:30am",
                                     Location = new Point(84, 362), Size = new Size(x + w - 84, 18), ForeColor = Theme.Muted });

            ClientSize = new Size(x + w + 14, 388);
            if (Math.Abs(app.Scale - 1f) > 0.01f) Scale(new SizeF(app.Scale, app.Scale));
            list.ItemHeight = app.S(24);
            ResumeLayout(false);
            PerformLayout();

            app.Calendar.Changed += OnCalendarChanged;
            ShowDay(DateTime.Today, null, false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SettingsForm.DarkTitleBar(Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            app.Calendar.Changed -= OnCalendarChanged;
            listFont.Dispose();
            tagFont.Dispose();
            base.OnFormClosed(e);
        }

        void OnCalendarChanged()
        {
            grid.Invalidate();
            RefreshDay();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter) && textBox.Focused)
            {
                textBox.SelectedText = Environment.NewLine;
                return true;
            }
            if (keyData == Keys.Escape)
            {
                if (editing != null) EndEdit();
                else Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Shows a day; with an item, selects it (and starts changing it if it's the user's own);
        // with add, puts the cursor in the box for a new one.
        public void ShowDay(DateTime d, CalendarItem item, bool add)
        {
            day = d.Date;
            grid.Selected = day;
            dayTitle.Text = day.ToString("dddd, MMMM d, yyyy", CultureInfo.CurrentCulture);
            EndEdit();
            var now = DateTime.Now;
            timeBox.Text = Fmt.Time(day == now.Date && now.Hour < 23 ? now.Date.AddHours(now.Hour + 1) : day.AddHours(9));
            status.Text = "";
            RefreshDay();
            if (item != null && list.Items.Contains(item))
            {
                list.SelectedItem = item;
                if (item.Source == CalendarItem.Mine) StartEdit();
                else ReadOnly(item);
            }
            else if (add) textBox.Focus();
        }

        void RefreshDay()
        {
            var selected = list.SelectedItem;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var i in app.Calendar.On(day)) list.Items.Add(i);
            if (selected != null && list.Items.Contains(selected)) list.SelectedItem = selected;
            list.EndUpdate();
            emptyLabel.Visible = list.Items.Count == 0;
            if (emptyLabel.Visible) emptyLabel.BringToFront();
            deleteButton.Enabled = list.SelectedIndex >= 0;
        }

        void DrawListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Track)) e.Graphics.FillRectangle(b, e.Bounds);
            var item = (CalendarItem)list.Items[e.Index];
            string tag = item.Source == CalendarItem.Holiday ? "Holiday" : item.HasTime ? Fmt.Time(item.When) : item.Source == CalendarItem.Linked ? "All day" : "Note";
            var tagColor = item.Done && item.Source == CalendarItem.Mine ? Theme.Muted : CalendarStore.ColorOf(item);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var tagRect = new Rectangle(e.Bounds.X + app.S(8), e.Bounds.Y, app.S(68), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, tag, tagFont, tagRect, tagColor, flags);
            var textRect = new Rectangle(tagRect.Right + app.S(4), e.Bounds.Y, e.Bounds.Right - tagRect.Right - app.S(10), e.Bounds.Height);
            string text = item.Text.Replace("\r\n", " / ").Replace("\n", " / ");
            TextRenderer.DrawText(e.Graphics, text, listFont, textRect, item.Done ? Theme.Muted : Theme.Text, flags | TextFormatFlags.EndEllipsis);
        }

        bool ReadOnly(CalendarItem item)
        {
            if (item.Source == CalendarItem.Mine) return false;
            status.Text = item.Source == CalendarItem.Holiday ? "Public holidays come from Settings > Calendar." : "This is from a linked calendar; change it there.";
            return true;
        }

        void StartEdit()
        {
            var item = list.SelectedItem as CalendarItem;
            if (item == null || ReadOnly(item)) return;
            editing = item;
            textBox.Text = item.Text;
            remind.Checked = item.HasTime;
            if (item.HasTime) timeBox.Text = Fmt.Time(item.When);
            addButton.Text = "Save";
            cancelButton.Visible = true;
            status.Text = "Changing the selected item.";
            textBox.Focus();
            textBox.SelectAll();
        }

        void EndEdit()
        {
            editing = null;
            textBox.Text = "";
            addButton.Text = "Add";
            cancelButton.Visible = false;
        }

        // "9:30 AM", "9:30pm", "9 pm", "21:30" or "21".
        static bool ParseTime(string s, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            s = (s ?? "").Trim().ToUpperInvariant().Replace(".", "");
            DateTime t;
            string[] formats = { "h:mm tt", "h:mmtt", "h tt", "htt", "H:mm", "H" };
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out t) ||
                DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out t))
            {
                time = t.TimeOfDay;
                return true;
            }
            return false;
        }

        void Commit()
        {
            string text = textBox.Text.Trim();
            if (text.Length == 0)
            {
                status.Text = "Type the reminder or note first.";
                textBox.Focus();
                return;
            }
            var when = day;
            bool hasTime = remind.Checked;
            if (hasTime)
            {
                TimeSpan t;
                if (!ParseTime(timeBox.Text, out t))
                {
                    status.Text = "Enter a time like 9:30 AM.";
                    timeBox.Focus();
                    return;
                }
                when = day.Add(t);
            }
            var item = editing ?? new CalendarItem();
            item.When = when;
            item.HasTime = hasTime;
            item.Text = text;
            item.Done = hasTime && when <= DateTime.Now; // a time already gone by won't pop up
            item.Snooze = DateTime.MinValue;
            bool added = editing == null;
            if (added) app.Calendar.Items.Add(item);
            EndEdit();
            app.Calendar.Save(); // refreshes the list (Changed)
            list.SelectedItem = item;
            status.Text = !hasTime ? (added ? "Note added." : "Note saved.")
                        : item.Done ? "Saved. That time has already passed, so it won't pop up."
                        : "Reminder set for " + Fmt.Time(when) + (when.Date == DateTime.Today ? " today." : ", " + when.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ".");
            textBox.Focus();
        }

        void QuickCommit()
        {
            DateTime when; bool hasTime; string text;
            if (!QuickAdd.Parse(quickBox.Text, DateTime.Now, out when, out hasTime, out text))
            {
                status.Text = "Type what it is, and when: e.g. dentist fri 3pm.";
                quickBox.Focus();
                return;
            }
            var item = new CalendarItem { When = when, HasTime = hasTime, Text = char.ToUpper(text[0]) + text.Substring(1) };
            app.Calendar.Items.Add(item);
            app.Calendar.Save();
            quickBox.Text = "";
            ShowDay(when.Date, null, false);
            list.SelectedItem = item;
            status.Text = (hasTime ? "Reminder set for " + when.ToString("ddd d MMM, h:mm tt", CultureInfo.CurrentCulture) : "Note added for " + when.ToString("ddd d MMM", CultureInfo.CurrentCulture)) + ".";
            quickBox.Focus();
        }

        void DeleteSelected()
        {
            var item = list.SelectedItem as CalendarItem;
            if (item == null || ReadOnly(item)) return;
            string what = item.HasTime ? "reminder" : "note";
            if (MessageBox.Show(this, "Delete this " + what + "?\n\n" + item.Text, AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (editing == item) EndEdit();
            app.Calendar.Items.Remove(item);
            app.Calendar.Save();
            status.Text = "Deleted.";
        }
    }
}
