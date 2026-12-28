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
    // ------------------------------------------------------------- settings UI --
    class SettingsForm : Form
    {
        readonly MonitorApp app;
        readonly Settings settings;
        static int lastTab; // reopens on the tab used last, until the app exits
        int currentTab;
        readonly List<Button> tabButtons = new List<Button>();
        readonly List<Panel> pages = new List<Panel>();
        readonly Panel tabLine = new Panel { BackColor = Theme.Cyan, Size = new Size(10, 3) };
        static readonly Color[] TabColors = { PCManager.Ui.HPink, PCManager.Ui.HGold, PCManager.Ui.HCyan, PCManager.Ui.HBlue, PCManager.Ui.HOrange, PCManager.Ui.HViolet, PCManager.Ui.HGreen };
        readonly ToolTip tips = new ToolTip();
        readonly Font tabFont = new Font("Segoe UI", 9.5F), tabFontOn = new Font("Segoe UI Semibold", 9.5F);
        readonly Button closeButton = DarkButton("Close", Point.Empty, new Size(80, 28));
        Label weatherPlace, weatherStatus, holidayStatus, linkedStatus;
        List<Button> sizeSeg;
        bool loading = true;
        Control target; // where the Add* helpers put new controls
        int pageHeight = 330;

        const int Wide = 520, PageTop = 40, ContentX = 16, ContentW = 488;
        public const int ToolsTab = 5, DownloadsTab = 3;

        public SettingsForm(MonitorApp app)
        {
            this.app = app;
            settings = app.Settings;

            SuspendLayout();
            // Laid out in 96-dpi pixels and scaled once at the end.
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9F);
            Text = AppInfo.Name + " Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            TopMost = true; // stay above the always-on-top widget
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception logEx) { Log.Error(logEx); }

            string[] tabs = { "General", "Widgets", "Weather & Calendar", "Downloads", "Alerts", "Tools", "About" };
            int[] widths = { 66, 66, 128, 82, 56, 54, 60 };
            int tx = 8;
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                var b = new TabButton
                {
                    Text = tabs[i].Replace("&", "&&"), Location = new Point(tx, 4), Size = new Size(widths[i], 34), FlatStyle = FlatStyle.Flat,
                    BackColor = Theme.Panel, ForeColor = Theme.Muted, Font = tabFont,
                };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.Card;
                b.FlatAppearance.MouseDownBackColor = Theme.Track;
                b.Click += delegate { ShowTab(index); };
                tabButtons.Add(b);
                Controls.Add(b);
                tx += widths[i];
            }
            Controls.Add(tabLine);
            Controls.Add(new Panel { BackColor = Theme.Track, Location = new Point(0, 38), Size = new Size(Wide, 1) });

            foreach (var t in tabs)
            {
                var page = new CardPage { Location = new Point(0, PageTop), Size = new Size(Wide, pageHeight), BackColor = Theme.Panel, Visible = false };
                pages.Add(page);
                Controls.Add(page);
            }
            BuildGeneral(pages[0]);
            BuildMini(pages[1]);
            BuildWeather(pages[2]);
            BuildCalendar(pages[2], 236);
            BuildDownloads(pages[3]);
            BuildAlerts(pages[4]);
            BuildTools(pages[5]);
            BuildAbout(pages[6]);
            foreach (var page in pages) BoxSections((CardPage)page);
            foreach (var page in pages) page.Height = pageHeight;

            int footY = PageTop + pageHeight + 8;
            closeButton.Location = new Point(ContentX + ContentW - 80, footY);
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);
            AcceptButton = closeButton;
            CancelButton = closeButton;
            ClientSize = new Size(Wide, footY + 38);
            tabLine.BringToFront();

            if (Math.Abs(app.Scale - 1f) > 0.01f) Scale(new SizeF(app.Scale, app.Scale));
            ResumeLayout(false);
            PerformLayout();
            loading = false;
            ShowTab(lastTab);
        }

        public void ShowTab(int index)
        {
            currentTab = lastTab = index;
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                tabButtons[i].ForeColor = i == index ? Theme.Text : Theme.Muted;
                tabButtons[i].Font = i == index ? tabFontOn : tabFont;
                tabButtons[i].BackColor = i == index ? PCManager.Ui.Mix(TabColors[i], Theme.Panel, 0.16) : Theme.Panel;
            }
            var b = tabButtons[index];
            tabLine.BackColor = TabColors[index];
            tabLine.SetBounds(b.Left, b.Bottom - tabLine.Height, b.Width, tabLine.Height);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int step = keyData == (Keys.Control | Keys.Tab) ? 1 : keyData == (Keys.Control | Keys.Shift | Keys.Tab) ? -1 : 0;
            if (step == 0) return base.ProcessCmdKey(ref msg, keyData);
            ShowTab((currentTab + step + pages.Count) % pages.Count);
            tabButtons[currentTab].Focus();
            return true;
        }

        // ---- General ------------------------------------------------------
        void BuildGeneral(Panel page)
        {
            target = page;
            int y = 10;
            AddSection("STARTUP && WINDOW", Theme.Magenta, y);
            var startup = AddCheck("Run when Windows starts (after 2 minutes)", Startup.Enabled, ContentX + 4, y + 28, null);
            startup.CheckedChanged += delegate
            {
                if (loading) return;
                try { Startup.Enabled = startup.Checked; }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not change the startup setting: " + ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                loading = true;
                startup.Checked = Startup.Enabled;
                loading = false;
            };
            AddCheck("Always on top", settings.TopMost, ContentX + 4, y + 52, v => settings.TopMost = v);
            AddCheck("Power button on the widget", settings.PowerButton, ContentX + 290, y + 28, v => settings.PowerButton = v);
            AddLabel("Sleep, restart, shut down: asks first.", ContentX + 306, y + 52, Theme.Muted);

            y = 96;
            AddSection("POP-OUT SIZE", Theme.Cyan, y);
            sizeSeg = new List<Button>();
            for (int i = 0; i < Settings.SizeSteps.Length; i++)
            {
                float v = Settings.SizeSteps[i];
                var b = new UiButton
                {
                    Accent = PCManager.Ui.HCyan, Text = Settings.SizeNames[i], Location = new Point(ContentX + 4 + i * 88, y + 26), Size = new Size(84, 26),
                    FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Muted,
                };
                b.FlatAppearance.BorderColor = Theme.MenuHover;
                b.Click += delegate
                {
                    app.SetSize(v);
                    MarkSize();
                };
                page.Controls.Add(b);
                sizeSeg.Add(b);
            }
            MarkSize();
            AddLabel("The widget itself: drag its bottom-right corner, or hold Ctrl and scroll over it.", ContentX + 4, y + 56, Theme.Muted);

            y = 172;
            AddSection("TRANSPARENCY", Theme.Cyan, y);
            AddLabel("See-through", ContentX + 4, y + 29, Theme.Muted);
            var opacity = new TrackBar
            {
                Minimum = 0, Maximum = 60, TickFrequency = 10, SmallChange = 5, LargeChange = 10,
                Location = new Point(ContentX + 84, y + 23), Width = 290, BackColor = Theme.Panel, AutoSize = false, Height = 30,
                Value = Math.Max(0, Math.Min(60, 100 - settings.OpacityPercent)),
            };
            var opacityValue = AddLabel(opacity.Value == 0 ? "Solid" : opacity.Value + "%", ContentX + 384, y + 29, Theme.Text);
            opacity.ValueChanged += delegate
            {
                opacityValue.Text = opacity.Value == 0 ? "Solid" : opacity.Value + "%";
                if (loading) return;
                settings.OpacityPercent = 100 - opacity.Value;
                app.ApplySettings();
            };
            page.Controls.Add(opacity);

            y = 232;
            AddSection("NETWORK", Theme.Green, y);
            AddLabel("Adapter:", ContentX + 4, y + 30, Theme.Muted);
            var adapters = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Track, ForeColor = Theme.Text, Location = new Point(ContentX + 64, y + 26), Width = ContentW - 64,
            };
            foreach (var a in NetworkMonitor.AdapterChoices()) adapters.Items.Add(a);
            var current = adapters.Items.Cast<AdapterItem>().FirstOrDefault(a => a.Id == settings.NetAdapterId);
            if (current == null && settings.NetAdapterId.Length > 0)
            {
                current = new AdapterItem { Id = settings.NetAdapterId, Text = "(saved adapter, not connected)" };
                adapters.Items.Add(current);
            }
            adapters.SelectedItem = current ?? adapters.Items[0];
            adapters.SelectedIndexChanged += delegate
            {
                if (loading) return;
                settings.NetAdapterId = ((AdapterItem)adapters.SelectedItem).Id;
                app.Data.Net.ResetBaseline();
                app.ApplySettings();
            };
            page.Controls.Add(adapters);

            y = 290;
            var reset = DarkButton("Move the widget back to the top right", new Point(ContentX + 4, y), new Size(236, 28));
            reset.Click += delegate { app.ResetPosition(); };
            page.Controls.Add(reset);
            // Which view: Full (the tall column) or Taskbar only (the strip by the tray).
            AddLabel("Layout", ContentX + 250, y + 6, Theme.Muted);
            layoutSeg = new List<Button>();
            string[] faces = { "Full", "Taskbar" }; // view numbers 1 and 2 (Mini was removed)
            for (int i = 0; i < faces.Length; i++)
            {
                int view = i + 1;
                var b = new UiButton
                {
                    Accent = PCManager.Ui.HCyan, Text = faces[i], Location = new Point(ContentX + 296 + i * 62, y + 1), Size = new Size(58, 26),
                    FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Muted,
                };
                b.FlatAppearance.BorderColor = Theme.MenuHover;
                b.Click += delegate
                {
                    app.SetView(view);
                    MarkLayout();
                };
                page.Controls.Add(b);
                layoutSeg.Add(b);
            }
            MarkLayout();
            pageHeight = Math.Max(pageHeight, y + 40);
        }

        // ---- Widgets: what shows on the Full monitor and in the taskbar (Mini was removed in 2.3.3) ----
        void BuildMini(Panel page)
        {
            target = page;
            int y = 10;
            var cardChecks = new List<CheckBox>();
            AddSection("FULL MONITOR", Theme.Magenta, y);
            string[] fullCards = { "System", "Battery", "Weather", "Network", "Music", "Volume" }; // no Downloads card since 2.3.5
            for (int i = 0; i < fullCards.Length; i++)
            {
                string card = fullCards[i];
                var c = AddCheck(card, settings.FullShows(card), ContentX + 4 + i % 4 * 110, y + 28 + i / 4 * 26, null);
                c.CheckedChanged += delegate
                {
                    if (loading) return;
                    settings.SetFullShows(card, c.Checked);
                    app.ApplySettings();
                };
                cardChecks.Add(c);
            }
            AddLabel("Music shows only while something plays.", ContentX + 4, y + 84, Theme.Muted);
            var resetCards = DarkButton("Reset card layout", new Point(ContentX + ContentW - 130, y + 80), new Size(130, 28));
            resetCards.Click += delegate
            {
                settings.FullHidden = "";
                loading = true;
                foreach (var cc in cardChecks) cc.Checked = true;
                loading = false;
                app.ApplySettings();
                ShowTab(1);
            };
            page.Controls.Add(resetCards);
            AddLabel("Text size", ContentX + 4, y + 120, Theme.Muted);
            var textSize = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Track, ForeColor = Theme.Text, Location = new Point(ContentX + 64, y + 116), Width = 100,
            };
            foreach (var n in Settings.TextSizeNames) textSize.Items.Add(n);
            textSize.SelectedIndex = settings.TextSize;
            textSize.SelectedIndexChanged += delegate { if (!loading) app.SetTextSize(textSize.SelectedIndex); };
            page.Controls.Add(textSize);

            // The taskbar monitor (Layout: Taskbar): its own cards and one of three sizes.
            y += 156;
            AddSection("TASKBAR MONITOR", Theme.Green, y);
            AddLabel("Each tick is a card in the taskbar (General > Layout > Taskbar).", ContentX + 4, y + 26, Theme.Muted);
            var choices = TaskbarStrip.Choices;
            for (int i = 0; i < choices.Length; i++)
            {
                var kind = choices[i];
                AddCheck(CardSetting.Title(kind), settings.TaskbarShows(kind), ContentX + 4 + i % 3 * 146, y + 50 + i / 3 * 26, v => settings.SetTaskbarCard(kind, v));
            }
            int sy = y + 50 + (choices.Length + 2) / 3 * 26 + 6;
            AddLabel("Size", ContentX + 4, sy + 6, Theme.Muted);
            var sizeSeg = new List<Button>();
            Action markSeg = delegate
            {
                for (int i = 0; i < sizeSeg.Count; i++)
                {
                    bool on = settings.TaskbarSize == i;
                    sizeSeg[i].BackColor = on ? Theme.Selected : Theme.Card;
                    sizeSeg[i].ForeColor = on ? Color.White : Theme.Muted;
                }
            };
            for (int i = 0; i < TaskbarStrip.SizeNames.Length; i++)
            {
                int size = i;
                var b = new UiButton
                {
                    Accent = PCManager.Ui.HCyan, Text = TaskbarStrip.SizeNames[i], Location = new Point(ContentX + 44 + i * 74, sy + 1), Size = new Size(70, 26),
                    FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Muted,
                };
                b.FlatAppearance.BorderColor = Theme.MenuHover;
                b.Click += delegate
                {
                    settings.TaskbarSize = size;
                    markSeg();
                    app.ApplySettings();
                };
                page.Controls.Add(b);
                sizeSeg.Add(b);
            }
            markSeg();

            // The bar's text size, apart from its height (the user asked for it on 2026-12-27).
            int ty = sy + 34;
            AddLabel("Text", ContentX + 4, ty + 6, Theme.Muted);
            var textSeg = new List<Button>();
            Action markText = delegate
            {
                for (int i = 0; i < textSeg.Count; i++)
                {
                    bool on = settings.TaskbarText == i;
                    textSeg[i].BackColor = on ? Theme.Selected : Theme.Card;
                    textSeg[i].ForeColor = on ? Color.White : Theme.Muted;
                }
            };
            for (int i = 0; i < TaskbarStrip.TextNames.Length; i++)
            {
                int ts = i;
                var b = new UiButton
                {
                    Accent = PCManager.Ui.HCyan, Text = TaskbarStrip.TextNames[i], Location = new Point(ContentX + 44 + i * 92, ty + 1), Size = new Size(88, 26),
                    FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Muted,
                };
                b.FlatAppearance.BorderColor = Theme.MenuHover;
                b.Click += delegate
                {
                    settings.TaskbarText = ts;
                    markText();
                    app.ApplySettings();
                };
                page.Controls.Add(b);
                textSeg.Add(b);
            }
            markText();
            pageHeight = Math.Max(pageHeight, ty + 44);
        }

        List<Button> layoutSeg;

        // Called by the app too, when the layout is switched from a menu.
        public void MarkLayout()
        {
            if (layoutSeg == null) return;
            for (int i = 0; i < layoutSeg.Count; i++)
            {
                bool on = app.View == i + 1;
                layoutSeg[i].BackColor = on ? Theme.Selected : Theme.Card;
                layoutSeg[i].ForeColor = on ? Color.White : Theme.Muted;
            }
        }

        void MarkSize()
        {
            int chosen = -1;
            for (int i = 0; i < Settings.SizeSteps.Length; i++) if (Math.Abs(settings.PopupSizeOrDefault - Settings.SizeSteps[i]) < 0.02f) chosen = i;
            for (int i = 0; i < sizeSeg.Count; i++)
            {
                bool on = i == chosen;
                sizeSeg[i].BackColor = on ? Theme.Selected : Theme.Card;
                sizeSeg[i].ForeColor = on ? Color.White : Theme.Muted;
            }
        }

        // ---- Weather ------------------------------------------------------
        void BuildWeather(Panel page)
        {
            target = page;
            int y = 10;
            AddSection("LOCATION", Theme.Cyan, y);
            weatherPlace = new Label { AutoSize = false, AutoEllipsis = true, Location = new Point(ContentX + 4, y + 26), Size = new Size(ContentW - 4, 20), ForeColor = Theme.Text };
            page.Controls.Add(weatherPlace);
            var city = new TextBox { Location = new Point(ContentX + 4, y + 51), Width = 210, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
            var search = DarkButton("Search", new Point(ContentX + 222, y + 49), new Size(96, 26));
            var mine = DarkButton("My location", new Point(ContentX + 324, y + 49), new Size(114, 26));
            tips.SetToolTip(mine, "Finds your city from your internet connection.");
            weatherStatus = new Label { AutoSize = false, Location = new Point(ContentX + 4, y + 82), Size = new Size(ContentW - 4, 34), ForeColor = Theme.Muted, Text = "Type a city and press Search, or use your location." };
            var results = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Track, ForeColor = Theme.Text,
                Location = new Point(ContentX + 4, y + 81), Width = ContentW - 4, Visible = false,
            };
            city.Enter += delegate { AcceptButton = search; };
            city.Leave += delegate { AcceptButton = closeButton; };
            search.Click += delegate
            {
                string query = city.Text.Trim();
                if (query.Length == 0) { city.Focus(); return; }
                results.Visible = false;
                Busy(search, mine, weatherStatus, "Searching for \"" + query + "\"...");
                RunInBackground(() => WeatherService.Search(query), places =>
                {
                    Busy(search, mine, weatherStatus, null);
                    if (places == null) weatherStatus.Text = "Couldn't reach the weather service. Check your internet connection.";
                    else if (places.Count == 0) weatherStatus.Text = "No places found for \"" + query + "\". Try another spelling.";
                    else
                    {
                        weatherStatus.Text = "";
                        results.Items.Clear();
                        foreach (var place in places) results.Items.Add(place);
                        results.Visible = true;
                        results.Focus();
                        results.DroppedDown = true;
                    }
                });
            };
            results.SelectionChangeCommitted += delegate
            {
                var place = results.SelectedItem as Place;
                if (place == null) return;
                results.Visible = false;
                weatherStatus.Text = "Showing the weather for " + place.Text + ".";
                app.SetWeatherPlace(place);
                UpdateWeatherPlace();
            };
            mine.Click += delegate
            {
                results.Visible = false;
                Busy(search, mine, weatherStatus, "Finding your location...");
                RunInBackground(() => WeatherService.Locate(), place =>
                {
                    Busy(search, mine, weatherStatus, null);
                    if (place == null) { weatherStatus.Text = "Couldn't find your location. Search for your city instead."; return; }
                    weatherStatus.Text = "Showing the weather for " + place.Name + ".";
                    app.SetWeatherPlace(place);
                    UpdateWeatherPlace();
                });
            };
            page.Controls.Add(city);
            page.Controls.Add(search);
            page.Controls.Add(mine);
            page.Controls.Add(results);
            page.Controls.Add(weatherStatus);
            UpdateWeatherPlace();

            y = 140;
            AddSection("OPTIONS", Theme.Cyan, y);
            AddCheck("Fahrenheit (°F)", settings.WeatherFahrenheit, ContentX + 4, y + 28, v => { settings.WeatherFahrenheit = v; app.SetWeatherPlace(null); });
            AddCheck("Pop up weather warnings, and rain less than an hour away", settings.WeatherNotify, ContentX + 4, y + 52, v => settings.WeatherNotify = v);
            AddLabel("Warnings: Environment Canada or the US weather service. Forecast: Open-Meteo.", ContentX + 4, y + 76, Theme.Muted);
        }

        void UpdateWeatherPlace()
        {
            weatherPlace.Text = "Location: " + (settings.HasWeatherPlace ? settings.WeatherName + (settings.WeatherCountry.Length > 0 ? ", " + settings.WeatherCountry : "") : "not set");
        }

        // ---- Calendar -----------------------------------------------------
        // Under the weather, after a divider (the two share a tab).
        void BuildCalendar(Panel page, int top)
        {
            target = page;
            page.Controls.Add(new Panel { BackColor = Theme.MenuHover, Location = new Point(0, top), Size = new Size(Wide, 2) });
            int y = top + 12;
            AddSection("CALENDAR", Color.FromArgb(255, 132, 102), y);
            AddLabel("Full monitor: a red dot on the date means something is on.", ContentX + 4, y + 28, Theme.Muted);
            var open = DarkButton("Open calendar", new Point(ContentX + ContentW - 110, y + 22), new Size(110, 26));
            open.Click += delegate { app.OpenCalendar(DateTime.Today, null, false); };
            page.Controls.Add(open);

            y += 58;
            AddSection("PUBLIC HOLIDAYS", Color.FromArgb(185, 120, 255), y);
            AddCheck("Show public holidays", settings.Holidays, ContentX + 4, y + 28, v => { settings.Holidays = v; app.LoadHolidays(n => ShowHolidayCount(n)); });
            AddLabel("Country", ContentX + 4, y + 58, Theme.Muted);
            var country = new TextBox { Location = new Point(ContentX + 60, y + 55), Width = 44, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, MaxLength = 2, CharacterCasing = CharacterCasing.Upper, Text = settings.HolidayCountryOrDefault };
            AddLabel("Province / state", ContentX + 116, y + 58, Theme.Muted);
            var region = new TextBox { Location = new Point(ContentX + 214, y + 55), Width = 44, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, MaxLength = 3, CharacterCasing = CharacterCasing.Upper, Text = settings.HolidayRegionOrDefault };
            var apply = DarkButton("Apply", new Point(ContentX + 270, y + 53), new Size(70, 26));
            tips.SetToolTip(country, "Two letters, e.g. CA, US, GB, IN (India isn't covered by the holiday service; link a Google holiday calendar below instead)");
            apply.Click += delegate
            {
                settings.HolidayCountry = country.Text.Trim();
                settings.HolidayRegion = region.Text.Trim();
                settings.Save();
                holidayStatus.Text = "Loading...";
                app.LoadHolidays(n => ShowHolidayCount(n));
            };
            page.Controls.Add(country);
            page.Controls.Add(region);
            page.Controls.Add(apply);
            holidayStatus = AddLabel("", ContentX + 4, y + 86, Theme.Muted);

            y += 100;
            AddSection("LINKED CALENDARS", Color.FromArgb(70, 170, 255), y);
            AddLabel("iCal addresses, one per line (Google: Settings > your calendar > \"Secret address in iCal format\").", ContentX + 4, y + 26, Theme.Muted);
            var links = new TextBox
            {
                Location = new Point(ContentX + 4, y + 46), Size = new Size(ContentW - 4, 56), Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
                BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Text = string.Join(Environment.NewLine, settings.LinkedUrls),
            };
            page.Controls.Add(links);
            var load = DarkButton("Save and load", new Point(ContentX + ContentW - 120, y + 108), new Size(120, 26));
            linkedStatus = AddLabel(settings.LinkedUrls.Count == 0 ? "" : settings.LinkedUrls.Count + " linked.", ContentX + 4, y + 113, Theme.Muted);
            load.Click += delegate
            {
                settings.LinkedUrls = links.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                settings.Save();
                linkedStatus.Text = settings.LinkedUrls.Count == 0 ? "No linked calendars." : "Loading...";
                app.RefreshLinked(msg => { if (!IsDisposed && msg.Length > 0) linkedStatus.Text = msg; });
            };
            page.Controls.Add(load);
            pageHeight = Math.Max(pageHeight, y + 144);
        }

        // A folder shortened in the middle to fit its box, so its end (the folder itself) shows:
        // "C:\Users\Me\…\PC Manager\Video".
        static string FitPath(string path, TextBox box)
        {
            int w = box.ClientSize.Width - 6;
            if (TextRenderer.MeasureText(path, box.Font).Width <= w) return path;
            var parts = path.Split('\\');
            for (int i = 1; i < parts.Length - 1; i++)
            {
                var t = parts[0] + "\\\u2026\\" + string.Join("\\", parts.Skip(i + 1));
                if (TextRenderer.MeasureText(t, box.Font).Width <= w) return t;
            }
            return "\u2026\\" + parts[parts.Length - 1];
        }

        // ---- Downloads ----------------------------------------------------
        // PC Manager's download settings: saving, the browser takeover and the button on sites. Taller
        // than the window, so this tab scrolls.
        void BuildDownloads(Panel page)
        {
            target = page;
            page.AutoScroll = true;
            var s = app.Downloads != null ? app.Downloads.Settings : new PCManager.Downloads.Settings();
            Action changed = () => { if (!loading) app.DownloadSettingsChanged(); };
            int y = 10;

            AddSection("SAVING", Theme.Green, y);
            // One folder per category (the user asked on 2026-12-28). The default is
            // Downloads\PC Manager\<Category>; a folder picked here is used as it is: files go
            // straight into it, no category folder is made inside.
            string[] cats = PCManager.Downloads.Categories.All;
            for (int i = 0; i < cats.Length; i++)
            {
                string cat = cats[i];
                int ry = y + 27 + i * 30;
                AddLabel(cat, ContentX + 4, ry + 3, Theme.Muted);
                var box = new TextBox { Location = new Point(ContentX + 84, ry), Width = 220, ReadOnly = true, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                box.Text = FitPath(s.FolderFor(cat), box);
                var change = DarkButton("Change", new Point(ContentX + 310, ry - 2), new Size(70, 26));
                var reset = DarkButton("Default", new Point(ContentX + 384, ry - 2), new Size(70, 26));
                reset.Enabled = s.Folders != null && s.Folders.ContainsKey(cat);
                change.Click += delegate
                {
                    using (var d = new FolderBrowserDialog { SelectedPath = s.FolderFor(cat), Description = "Where " + cat.ToLowerInvariant() + " downloads are saved (straight into this folder)" })
                    {
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                        s.SetFolder(cat, d.SelectedPath);
                        box.Text = FitPath(s.FolderFor(cat), box);
                        reset.Enabled = s.Folders.ContainsKey(cat);
                        changed();
                    }
                };
                reset.Click += delegate
                {
                    s.SetFolder(cat, null);
                    box.Text = FitPath(s.FolderFor(cat), box);
                    reset.Enabled = false;
                    changed();
                };
                page.Controls.Add(box);
                page.Controls.Add(change);
                page.Controls.Add(reset);
            }
            y += 4 * 30 - 34; // the rows below move down by what the four folders took beyond the old one
            AddCheck("Ask before each browser download (otherwise it starts at once)", s.AskFirst, ContentX + 4, y + 82, v => { s.AskFirst = v; changed(); }, false);
            AddLabel("At the same time", ContentX + 4, y + 112, Theme.Muted);
            AddNumber(ContentX + 104, y + 109, s.MaxActive, 1, 10, v => { s.MaxActive = v; changed(); });
            AddLabel("Connections each", ContentX + 164, y + 112, Theme.Muted);
            AddNumber(ContentX + 268, y + 109, s.Connections, 1, 32, v => { s.Connections = v; changed(); });
            AddLabel("Speed limit", ContentX + 4, y + 140, Theme.Muted);
            AddNumber(ContentX + 104, y + 137, s.SpeedLimitKB, 0, 1000000, v => { s.SpeedLimitKB = v; changed(); }, 80);
            AddLabel("KB/s in all (0 = no limit)", ContentX + 190, y + 140, Theme.Muted);

            y = 264;
            AddSection("BROWSER", Theme.Cyan, y);
            var browsers = app.LinkedBrowsers;
            AddLabel(browsers.Count == 0 ? "No browser is linked yet." : "Linked: " + string.Join(", ", browsers), ContentX + 4, y + 30, browsers.Count == 0 ? Theme.Amber : Theme.Text);
            var setup = DarkButton("Set up a browser", new Point(ContentX + ContentW - 148, y + 25), new Size(130, 26));
            setup.Click += delegate { app.OpenBrowserSetup(); };
            page.Controls.Add(setup);
            AddCheck("Take over the browser's downloads", s.CaptureBrowser, ContentX + 4, y + 58, v => { s.CaptureBrowser = v; changed(); }, false);
            AddLabel("Only files bigger than", ContentX + 22, y + 86, Theme.Muted);
            AddNumber(ContentX + 150, y + 83, s.CaptureMinKB, 0, 10000000, v => { s.CaptureMinKB = v; changed(); }, 80);
            AddLabel("KB (0 = any size)", ContentX + 236, y + 86, Theme.Muted);
            AddLabel("Only these file types (empty = all)", ContentX + 22, y + 112, Theme.Muted);
            AddList(ContentX + 22, y + 130, ContentW - 44, 24, s.CaptureExts, false, v => { s.CaptureExts = v; changed(); }, "e.g.  zip exe iso mp4 pdf");
            AddLabel("Never take over downloads from these sites (one per line)", ContentX + 22, y + 162, Theme.Muted);
            AddList(ContentX + 22, y + 180, ContentW - 44, 48, s.SkipSites, true, v => { s.SkipSites = v; changed(); }, "e.g.  drive.google.com");

            y = 504;
            AddSection("DOWNLOAD BUTTON ON WEBSITES", Theme.Magenta, y);
            AddCheck("Show a Download button on videos and audio", s.SiteButton, ContentX + 4, y + 28, v => { s.SiteButton = v; changed(); }, false);
            AddLabel("Where", ContentX + 22, y + 56, Theme.Muted);
            string[] places = { "top", "right", "bottom", "corner" };
            string[] placeNames = { "Top of the video", "Top-right corner", "Bottom of the video", "Pop-out in the page corner" };
            for (int i = 0; i < places.Length; i++)
            {
                string place = places[i];
                var r = new RadioButton
                {
                    Text = placeNames[i], AutoSize = true, ForeColor = Theme.Text, Checked = (s.ButtonPlace ?? "top") == place,
                    Location = new Point(ContentX + 70 + i % 2 * 170, y + 54 + i / 2 * 22),
                };
                r.CheckedChanged += delegate { if (r.Checked && !loading) { s.ButtonPlace = place; changed(); } };
                page.Controls.Add(r);
            }
            AddLabel("Hide the button on these sites", ContentX + 22, y + 104, Theme.Muted);
            AddList(ContentX + 22, y + 122, ContentW - 44, 48, s.ButtonHiddenSites, true, v => { s.ButtonHiddenSites = v; changed(); }, "e.g.  netflix.com");

            y = 690;
            AddSection("WHEN DONE", Theme.Amber, y);
            AddCheck("Download pop-ups: progress while it downloads, then done or failed", s.ShowToasts, ContentX + 4, y + 28, v => { s.ShowToasts = v; changed(); }, false);
            AddCheck("A chime when a download finishes (a low tone if one fails)", s.PlaySounds, ContentX + 4, y + 52, v => { s.PlaySounds = v; changed(); if (v && !loading) Chime.Done(); }, false);
            AddCheck("Keep yt-dlp (the video downloader) up to date", s.UpdateYtDlp, ContentX + 4, y + 76, v => { s.UpdateYtDlp = v; changed(); }, false);
            AddLabel("Take finished downloads off the list after", ContentX + 4, y + 106, Theme.Muted);
            var forget = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Track, ForeColor = Theme.Text,
                Location = new Point(ContentX + 236, y + 102), Width = 100,
            };
            int[] days = { 0, 1, 7, 30, 90 };
            foreach (var d in days) forget.Items.Add(d == 0 ? "Never" : d == 1 ? "1 day" : d + " days");
            forget.SelectedIndex = Math.Max(0, Array.IndexOf(days, s.ForgetFinishedDays));
            forget.SelectedIndexChanged += delegate { if (!loading) { s.ForgetFinishedDays = days[forget.SelectedIndex]; changed(); } };
            page.Controls.Add(forget);
            AddLabel("Files stay on disk.", ContentX + 4, y + 130, Theme.Muted);

            // Schedule, the clipboard offer, and what to do once everything has finished.
            y += 160;
            AddSection("SCHEDULE AND LINKS", Theme.Cyan, y);
            var sched = AddCheck("Only start downloads between", s.ScheduleOn, ContentX + 4, y + 28, v => { s.ScheduleOn = v; changed(); }, false);
            Func<string, int, DateTimePicker> timeBox = (value, x) =>
            {
                TimeSpan ts;
                if (!TimeSpan.TryParse(value, out ts)) ts = TimeSpan.Zero;
                var pick = new DateTimePicker
                {
                    Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 62,
                    Location = new Point(x, y + 26), Value = DateTime.Today + ts,
                };
                page.Controls.Add(pick);
                return pick;
            };
            var from = timeBox(s.ScheduleFrom, ContentX + 190);
            AddLabel("and", ContentX + 258, y + 30, Theme.Muted);
            var to = timeBox(s.ScheduleTo, ContentX + 286);
            from.ValueChanged += delegate { if (!loading) { s.ScheduleFrom = from.Value.ToString("HH:mm"); changed(); } };
            to.ValueChanged += delegate { if (!loading) { s.ScheduleTo = to.Value.ToString("HH:mm"); changed(); } };
            AddLabel("Outside those hours downloads wait in the queue; one you start by hand still runs.", ContentX + 22, y + 54, Theme.Muted);
            AddCheck("Offer to download file links I copy", s.WatchClipboard, ContentX + 4, y + 78, v => { s.WatchClipboard = v; changed(); }, false);
            AddLabel("When every download has finished", ContentX + 4, y + 110, Theme.Muted);
            var after = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Track, ForeColor = Theme.Text,
                Location = new Point(ContentX + 236, y + 106), Width = 130,
            };
            string[] keys = { "none", "sleep", "hibernate", "shutdown" };
            after.Items.AddRange(new object[] { "Do nothing", "Sleep", "Hibernate", "Shut down" });
            after.SelectedIndex = Math.Max(0, Array.IndexOf(keys, s.AfterAll));
            after.SelectedIndexChanged += delegate { if (!loading) { s.AfterAll = keys[after.SelectedIndex]; changed(); } };
            page.Controls.Add(after);
            AddLabel("One time only. A 60-second countdown lets you cancel.", ContentX + 4, y + 134, Theme.Muted);
            page.Controls.Add(new Panel { Location = new Point(0, y + 158), Size = new Size(1, 12) }); // room under the last row when scrolled down
        }

        NumericUpDown AddNumber(int x, int y, int value, int min, int max, Action<int> onChange, int width = 52)
        {
            var box = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), Width = width,
                Location = new Point(x, y), BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            };
            box.ValueChanged += delegate { if (!loading) onChange((int)box.Value); };
            target.Controls.Add(box);
            return box;
        }

        // A list typed into a box: sites or file types, split on spaces, commas and new lines.
        void AddList(int x, int y, int w, int h, List<string> values, bool sites, Action<List<string>> onChange, string hint)
        {
            var box = new TextBox
            {
                Location = new Point(x, y), Size = new Size(w, h), Multiline = h > 30, ScrollBars = h > 30 ? ScrollBars.Vertical : ScrollBars.None,
                BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Text = string.Join(h > 30 ? Environment.NewLine : " ", values ?? new List<string>()),
            };
            tips.SetToolTip(box, hint);
            Action commit = () =>
            {
                var list = box.Text.Split(new[] { ' ', ',', ';', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => sites ? SiteName(v) : v.Trim().TrimStart('.').ToLowerInvariant())
                    .Where(v => v.Length > 0).Distinct().ToList();
                onChange(list);
            };
            box.Leave += delegate { commit(); };
            FormClosing += delegate { if (box.Modified) commit(); };
            target.Controls.Add(box);
        }

        // "https://www.example.com/page" -> "example.com".
        static string SiteName(string v)
        {
            v = v.Trim().ToLowerInvariant();
            Uri u;
            if (Uri.TryCreate(v.Contains("://") ? v : "https://" + v, UriKind.Absolute, out u)) v = u.Host;
            return v.StartsWith("www.") ? v.Substring(4) : v;
        }

        void ShowHolidayCount(int n)
        {
            if (IsDisposed) return;
            holidayStatus.Text = !settings.Holidays ? "Holidays are hidden." : n < 0 ? "No holidays for " + settings.HolidayCountryOrDefault + " (not covered, or offline)." : n + " holidays this year.";
        }

        // ---- Alerts -------------------------------------------------------
        void BuildAlerts(Panel page)
        {
            target = page;
            int y = 10;
            AddSection("TRAY ALERTS", Theme.Amber, y);
            AddLabel("A pop-up from the tray icon when something needs attention: once, and again\nonly after things have gone back to normal.", ContentX + 4, y + 26, Theme.Muted);
            y += 66;
            AlertRow(y, "CPU busy for 5 minutes, at or above", settings.AlertCpu, v => settings.AlertCpu = v, settings.AlertCpuPercent, 50, 100, v => settings.AlertCpuPercent = v, "%");
            AlertRow(y + 34, "Memory in use for a minute, at or above", settings.AlertMemory, v => settings.AlertMemory = v, settings.AlertMemoryPercent, 50, 99, v => settings.AlertMemoryPercent = v, "%");
            AlertRow(y + 68, "A drive is full to, or above", settings.AlertDisk, v => settings.AlertDisk = v, settings.AlertDiskPercent, 50, 99, v => settings.AlertDiskPercent = v, "%");
            AddCheck("Internet connection lost (no answer for 30 seconds), and back", settings.AlertInternet, ContentX + 4, y + 104, v => settings.AlertInternet = v);
            AlertRow(y + 136, "Battery low (not charging), at or below", settings.AlertBattery, v => settings.AlertBattery = v, settings.AlertBatteryPercent, 5, 60, v => settings.AlertBatteryPercent = v, "%");
            AddCheck("Battery fully charged (you can unplug)", settings.AlertBatteryFull, ContentX + 4, y + 172, v => settings.AlertBatteryFull = v);
            AlertRow(y + 202, "The PC has been on for", settings.AlertUptime, v => settings.AlertUptime = v, settings.AlertUptimeDays, 1, 60, v => settings.AlertUptimeDays = v, "days");
            AddCheck("Casting to a speaker stopped by itself", settings.AlertCast, ContentX + 4, y + 238, v => settings.AlertCast = v);
            pageHeight = Math.Max(pageHeight, y + 284);
        }

        // A check box with its threshold beside it.
        void AlertRow(int y, string text, bool on, Action<bool> setOn, int value, int min, int max, Action<int> setValue, string unit)
        {
            AddCheck(text, on, ContentX + 4, y + 2, setOn);
            var box = new NumericUpDown
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), Width = 56,
                Location = new Point(ContentX + 300, y), BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
            };
            box.ValueChanged += delegate
            {
                if (loading) return;
                setValue((int)box.Value);
                app.ApplySettings();
            };
            target.Controls.Add(box);
            AddLabel(unit, ContentX + 360, y + 3, Theme.Muted);
        }

        // ---- Tools: Today ----------------------------------------------------
        void BuildTools(Panel page)
        {
            target = page;
            int y = 10;
            AddSection("TODAY", Theme.Amber, y);
            AddCheck("Screen time: which apps you use, and for how long", settings.ScreenTime, ContentX + 4, y + 28, v => settings.ScreenTime = v);
            AddLabel("Counted only while you use the PC (not idle for 2 minutes, not locked).", ContentX + 22, y + 49, Theme.Muted);
            AddCheck("Daily report (an HTML page for each day)", settings.DailyReport, ContentX + 4, y + 72, v => settings.DailyReport = v);
            AddLabel("Kept " + DayLog.KeepDays + " days, on this PC only.", ContentX + 22, y + 93, Theme.Muted);
            var folder = DarkButton("Open the reports folder", new Point(ContentX + 4, y + 120), new Size(170, 28));
            folder.Click += delegate
            {
                try { System.IO.Directory.CreateDirectory(DayLog.ReportFolder); MonitorApp.Open(DayLog.ReportFolder); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            page.Controls.Add(folder);
            pageHeight = Math.Max(pageHeight, y + 160);
        }

        // ---- updates (on the About tab) -------------------------------------
        // Checked only when the button is clicked; Update now installs and restarts the widget.
        void AddUpdates(Panel page, int y)
        {
            AddSection("UPDATES", Theme.Cyan, y);
            var check = DarkButton("Check for updates", new Point(ContentX + 4, y + 28), new Size(150, 28));
            var install = DarkButton(Settings.Portable ? "Download" : "Update now", new Point(ContentX + 164, y + 28), new Size(110, 28));
            install.Visible = false;
            var status = new Label
            {
                AutoSize = false, Location = new Point(ContentX + 4, y + 64), Size = new Size(ContentW - 4, 22), ForeColor = Theme.Muted, UseMnemonic = false, AutoEllipsis = true,
                Text = "From the public GitHub releases; each update is checked against its published checksum before it installs.",
            };
            page.Controls.Add(status);
            var notes = new Label { AutoSize = false, Location = new Point(ContentX + 4, y + 88), Size = new Size(ContentW - 4, 52), ForeColor = Theme.Muted, UseMnemonic = false };
            page.Controls.Add(check);
            page.Controls.Add(install);
            page.Controls.Add(notes);
            AddCheck("Look for updates in the background and tell me", settings.UpdateCheck, ContentX + 4, y + 146, v => settings.UpdateCheck = v);
            AddLabel("YOUR SETTINGS", ContentX + 4, y + 182, Theme.Muted);
            var export = DarkButton("Export settings...", new Point(ContentX + 4, y + 204), new Size(150, 28));
            var import = DarkButton("Import settings...", new Point(ContentX + 164, y + 204), new Size(150, 28));
            page.Controls.Add(export);
            page.Controls.Add(import);
            AddLabel("One .zip with settings, calendar, queue, playlists and downloads.", ContentX + 4, y + 238, Theme.Muted);
            export.Click += delegate
            {
                using (var dlg = new SaveFileDialog { Filter = "PC Manager backup (*.zip)|*.zip", FileName = "PCManager-settings-" + DateTime.Now.ToString("yyyyMMdd") + ".zip" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    try { int n = SettingsBackup.Export(dlg.FileName); MessageBox.Show(this, n + " files saved to " + dlg.FileName, AppInfo.Name); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
            };
            import.Click += delegate
            {
                using (var dlg = new OpenFileDialog { Filter = "PC Manager backup (*.zip)|*.zip" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    if (MessageBox.Show(this, "Replace this PC's settings with the ones in that file? PC Manager restarts afterwards.", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    try
                    {
                        SettingsBackup.Import(dlg.FileName);
                        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & start \"\" \"" + Application.ExecutablePath + "\"") { CreateNoWindow = true, UseShellExecute = false };
                        Launch.Run(psi);
                        Environment.Exit(0);
                    }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                }
            };
            Updater.Release found = null;

            check.Click += delegate
            {
                Busy(check, install, status, "Checking…");
                notes.Text = "";
                string error = null;
                RunInBackground(() =>
                {
                    try { return Updater.Latest(); }
                    catch (System.Net.WebException) { error = "Couldn't reach GitHub. Check the internet connection."; return null; }
                    catch (Exception ex) { error = ex.Message; return null; }
                }, r =>
                {
                    Busy(check, install, status, null);
                    found = r;
                    install.Visible = r != null && Updater.IsNewer(r);
                    if (r == null) { status.Text = error ?? "Couldn't check for updates."; status.ForeColor = Theme.Amber; return; }
                    status.ForeColor = install.Visible ? Theme.Green : Theme.Muted;
                    status.Text = install.Visible ? AppInfo.Name + " " + r.Version + " is available" + (r.Date.Length > 0 ? " (" + r.Date + ")" : "") + "."
                                                  : "You have the latest version (" + r.Version + ").";
                    if (install.Visible) notes.Text = r.Notes + (Settings.Portable ? "\n\nThis is a portable copy: Download opens the new portable exe in your browser." : "");
                });
            };

            install.Click += delegate
            {
                if (found == null) return;
                if (Settings.Portable) { MonitorApp.Open("https://github.com/" + Updater.Repo + "/releases/latest"); return; }
                var r = found;
                status.ForeColor = Theme.Muted;
                Busy(check, install, status, "Downloading " + r.Version + "…");
                new Thread(() =>
                {
                    string path = null, error = null;
                    try { path = Updater.Download(r, pct => Ui(() => status.Text = "Downloading " + r.Version + "…  " + pct + "%")); }
                    catch (Exception ex) { error = ex.Message; }
                    Ui(() =>
                    {
                        if (path == null)
                        {
                            Busy(check, install, status, null);
                            status.ForeColor = Theme.Amber;
                            status.Text = "Download failed: " + error;
                            return;
                        }
                        status.Text = "Installing… " + AppInfo.Name + " restarts by itself in a few seconds.";
                        status.Refresh();
                        try { Updater.Install(path); }
                        catch (Exception ex) { Busy(check, install, status, null); status.ForeColor = Theme.Amber; status.Text = "Couldn't start the installer: " + ex.Message; return; }
                        app.Exit();
                    });
                }) { IsBackground = true }.Start();
            };
        }

        // Runs a on the UI thread, unless the window has closed.
        void Ui(Action a)
        {
            try { BeginInvoke(new MethodInvoker(delegate { if (!IsDisposed) a(); })); }
            catch (InvalidOperationException logEx) { Log.Error(logEx); }
        }

        // ---- About --------------------------------------------------------
        void BuildAbout(Panel page)
        {
            target = page;
            int y = 10;
            AddSection("ABOUT", Theme.Amber, y);
            page.Controls.Add(new Label
            {
                Text = AppInfo.Name + "  " + AppInfo.Version + (Settings.Portable ? "  (portable)" : ""), Font = new Font("Segoe UI Semibold", 10F),
                AutoSize = true, Location = new Point(ContentX + 4, y + 26),
            });
            AddLabel(AppInfo.Credit, ContentX + 4, y + 50, Theme.Text);
            page.Controls.Add(new Label
            {
                Text = AppInfo.Disclaimer, AutoSize = false, Location = new Point(ContentX + 4, y + 74), Size = new Size(ContentW - 4, 64), ForeColor = Theme.Muted,
            });
            AddLabel("Settings and calendar: " + Settings.Folder, ContentX + 4, y + 146, Theme.Muted);
            if (Migration.Report.Length > 0) AddLabel("From Colors of Life: " + Migration.Report, ContentX + 4, y + 168, Theme.Muted);
            AddUpdates(page, y + 196);
            pageHeight = Math.Max(pageHeight, y + 196 + 270);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            DarkTitleBar(Handle);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tips.Dispose();
            base.OnFormClosed(e);
        }

        static void Busy(Button a, Button b, Label status, string text)
        {
            a.Enabled = b.Enabled = text == null;
            if (text != null) status.Text = text;
        }

        // Runs slow work (network) off the UI thread; done gets null if it threw.
        void RunInBackground<T>(Func<T> work, Action<T> done) where T : class
        {
            new Thread(() =>
            {
                T result = null;
                try { result = work(); }
                catch (Exception logEx) { Log.Error(logEx); }
                try { BeginInvoke(new MethodInvoker(delegate { if (!IsDisposed) done(result); })); }
                catch (InvalidOperationException logEx) { Log.Error(logEx); } // window closed meanwhile
            }) { IsBackground = true }.Start();
        }

        // ---- building blocks ----------------------------------------------
        void AddSection(string title, Color color, int y)
        {
            var l = new Label { Text = title, Font = new Font("Segoe UI Semibold", 9F), ForeColor = PCManager.Ui.Mix(color, Color.White, 0.85), AutoSize = true, Location = new Point(ContentX + 10, y), BackColor = Color.Transparent };
            target.Controls.Add(l);
            var page = target as CardPage;
            if (page != null) page.Sections.Add(new CardPage.Section { Title = l, Color = color });
        }

        // Turns each section of a page into a card: moves the sections apart enough for a gap between
        // the cards, and lets the labels and ticks show the card through.
        void BoxSections(CardPage page)
        {
            var secs = page.Sections.OrderBy(s => s.Title.Top).ToList();
            if (secs.Count == 0) return;
            var all = page.Controls.Cast<Control>().ToList();
            for (int i = 0; i < secs.Count; i++)
            {
                int from = secs[i].Title.Top, to = i + 1 < secs.Count ? secs[i + 1].Title.Top : int.MaxValue;
                secs[i].Members = all.Where(c => c.Top >= from && c.Top < to).ToList();
            }
            const int padTop = 9, padBottom = 10, gap = 10;
            int shift = 4, prevBottom = -1;
            foreach (var s in secs)
            {
                if (prevBottom >= 0) shift += Math.Max(0, padBottom + gap + padTop - (s.Title.Top - prevBottom));
                prevBottom = s.Members.Max(c => c.Bottom);
                foreach (var c in s.Members) c.Top += shift;
                foreach (var c in s.Members)
                {
                    if (c is Label) c.BackColor = Color.Transparent;
                    else if (c is CheckBox || c is RadioButton) c.BackColor = Theme.Card;
                    else if (c is Panel && c.Height <= 2) c.Visible = false; // the old line under a title
                    else if (c is TrackBar || (c is Panel && c.BackColor == Theme.Panel)) c.BackColor = Theme.Card;
                }
            }
            int end = secs.Last().Members.Max(c => c.Bottom) + padBottom + 6;
            if (page.AutoScroll) page.Controls.Add(new Label { AutoSize = false, Size = new Size(1, 1), Location = new Point(0, end + 4), BackColor = Color.Transparent }); // room under the last card
            else pageHeight = Math.Max(pageHeight, end);
        }

        Label AddLabel(string text, int x, int y, Color color)
        {
            var l = new Label { Text = text, AutoSize = true, Location = new Point(x, y), ForeColor = color, UseMnemonic = false };
            target.Controls.Add(l);
            return l;
        }

        // apply: the widget's settings (saved and applied); false for others that save themselves.
        CheckBox AddCheck(string text, bool value, int x, int y, Action<bool> onChange, bool apply = true)
        {
            var c = new CheckBox { Text = text, Checked = value, AutoSize = true, Location = new Point(x, y), ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
            c.FlatAppearance.BorderColor = Theme.Muted;
            c.FlatAppearance.CheckedBackColor = Theme.Track;
            if (onChange != null)
                c.CheckedChanged += delegate
                {
                    if (loading) return;
                    onChange(c.Checked);
                    if (apply) app.ApplySettings();
                };
            target.Controls.Add(c);
            return c;
        }

        public static Button DarkButton(string text, Point location, Size size)
        {
            return new UiButton { Text = text, Location = location, Size = size };
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void DarkTitleBar(IntPtr hwnd)
        {
            int on = 1;
            try { DwmSetWindowAttribute(hwnd, 20, ref on, 4); } catch (Exception logEx) { Log.Error(logEx); }
        }

        // A tab in the strip: never drawn with the "default button" border.
        sealed class TabButton : Button
        {
            public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
        }
    }
}
