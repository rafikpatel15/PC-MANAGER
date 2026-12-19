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
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            string[] tabs = { "General", "Mini", "Weather & Calendar", "Downloads", "Alerts", "Tools", "About" };
            int[] widths = { 70, 50, 136, 86, 60, 56, 60 };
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
            AddCheck("Power button on the widget", settings.PowerButton, ContentX + 200, y + 28, v => settings.PowerButton = v);
            AddLabel("Sleep, Restart, Shut down; each asks first.", ContentX + 216, y + 52, Theme.Muted);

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
            // Which face shows: Mini (the card row) or Full (the tall column).
            AddLabel("Layout", ContentX + 254, y + 6, Theme.Muted);
            layoutSeg = new List<Button>();
            string[] faces = { "Mini", "Full" };
            for (int i = 0; i < faces.Length; i++)
            {
                var face = (FaceLayout)i;
                var b = new UiButton
                {
                    Accent = PCManager.Ui.HCyan, Text = faces[i], Location = new Point(ContentX + 302 + i * 70, y + 1), Size = new Size(66, 26),
                    FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Muted,
                };
                b.FlatAppearance.BorderColor = Theme.MenuHover;
                b.Click += delegate
                {
                    app.SetLayout(face);
                    MarkLayout();
                };
                page.Controls.Add(b);
                layoutSeg.Add(b);
            }
            MarkLayout();
            pageHeight = Math.Max(pageHeight, y + 40);
        }

        // ---- Mini monitor: what shows on the card row (and the Full monitor) ----------------
        void BuildMini(Panel page)
        {
            target = page;
            int y = 10;
            var cardChecks = new List<CheckBox>();
            AddSection("MINI MONITOR: PICK WHAT YOU SEE", Theme.Amber, y);
            AddLabel("Each tick is a card on the Mini row.", ContentX + 4, y + 26, Theme.Muted);
            string[] about = { "CPU load graph", "Today's date and next event", "Weather now", "Download and upload speed", "Opens the PC tools panel", "Memory in use", "Free space on the fullest drive", "Charge, plugged in or not", "How long since the last restart", "Delay to the internet", "Your next timer" };
            for (int i = 0; i < settings.Cards.Count; i++)
            {
                var kind = settings.Cards[i].Kind;
                var c = AddCheck(CardSetting.Title(kind), settings.Cards[i].Show, ContentX + 4 + i % 3 * 146, y + 50 + i / 3 * 26, null);
                c.CheckedChanged += delegate
                {
                    if (loading) return;
                    settings.Cards.First(x => x.Kind == kind).Show = c.Checked;
                    app.EndLayout();
                };
                c.Tag = kind;
                cardChecks.Add(c);
            }
            int rows = (settings.Cards.Count + 2) / 3;
            int by = y + 50 + rows * 26 + 2;
            AddLabel("Drag a card on the widget to move it, its edges to size it; right-click it for its colour.", ContentX + 4, by, Theme.Muted);

            y = by + 32;
            AddSection("MINI ROW OPTIONS", Theme.Cyan, y);
            var compact = AddCheck("Compact cards (just the reading)", settings.CompactCards, ContentX + 4, y + 28, null);
            compact.CheckedChanged += delegate { if (!loading) app.SetCompact(compact.Checked); };
            AddCheck("Music strip above the cards (song, play, previous / next, library)", settings.MusicStrip, ContentX + 4, y + 54, v => settings.MusicStrip = v);
            AddCheck("Power button (sleep, restart, shut down)", settings.PowerButton, ContentX + 4, y + 80, v => settings.PowerButton = v);
            AddLabel("Text size", ContentX + 4, y + 112, Theme.Muted);
            var textSize = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Track, ForeColor = Theme.Text, Location = new Point(ContentX + 64, y + 108), Width = 100,
            };
            foreach (var n in Settings.TextSizeNames) textSize.Items.Add(n);
            textSize.SelectedIndex = settings.TextSize;
            textSize.SelectedIndexChanged += delegate { if (!loading) app.SetTextSize(textSize.SelectedIndex); };
            page.Controls.Add(textSize);

            y += 148;
            AddSection("FULL MONITOR", Theme.Magenta, y);
            string[] fullCards = { "System", "Battery", "Weather", "Network", "Music", "Volume", "Downloads" };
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
                settings.Cards = CardSetting.Defaults();
                settings.RowHeight = Settings.DefaultRowHeight;
                settings.FullHidden = "";
                loading = true;
                foreach (var cc in cardChecks)
                    cc.Checked = cc.Tag is CardKind ? settings.Cards.First(x => x.Kind == (CardKind)cc.Tag).Show : true;
                loading = false;
                app.EndLayout();
                app.ApplySettings();
                ShowTab(1);
            };
            page.Controls.Add(resetCards);
            pageHeight = Math.Max(pageHeight, y + 120);
        }

        List<Button> layoutSeg;

        // Called by the app too, when the layout is switched from a menu.
        public void MarkLayout()
        {
            if (layoutSeg == null) return;
            for (int i = 0; i < layoutSeg.Count; i++)
            {
                bool on = (int)settings.Layout == i;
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
            AddLabel("Save to", ContentX + 4, y + 30, Theme.Muted);
            var root = new TextBox { Location = new Point(ContentX + 56, y + 27), Width = 268, ReadOnly = true, BackColor = Theme.Track, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Text = s.Root };
            var change = DarkButton("Change", new Point(ContentX + 330, y + 25), new Size(84, 26));
            change.Click += delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = s.Root, Description = "Where downloads are saved" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    s.Root = d.SelectedPath;
                    root.Text = s.Root;
                    changed();
                }
            };
            page.Controls.Add(root);
            page.Controls.Add(change);
            AddCheck("Sort into folders by type (Video, Audio, Documents, Programs...)", s.SortByCategory, ContentX + 4, y + 58, v => { s.SortByCategory = v; changed(); }, false);
            AddCheck("Ask before each browser download (otherwise it starts at once)", s.AskFirst, ContentX + 4, y + 82, v => { s.AskFirst = v; changed(); }, false);
            AddLabel("At the same time", ContentX + 4, y + 112, Theme.Muted);
            AddNumber(ContentX + 104, y + 109, s.MaxActive, 1, 10, v => { s.MaxActive = v; changed(); });
            AddLabel("Connections each", ContentX + 164, y + 112, Theme.Muted);
            AddNumber(ContentX + 268, y + 109, s.Connections, 1, 32, v => { s.Connections = v; changed(); });
            AddLabel("Speed limit", ContentX + 4, y + 140, Theme.Muted);
            AddNumber(ContentX + 104, y + 137, s.SpeedLimitKB, 0, 1000000, v => { s.SpeedLimitKB = v; changed(); }, 80);
            AddLabel("KB/s in all (0 = no limit)", ContentX + 190, y + 140, Theme.Muted);

            y = 178;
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

            y = 418;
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

            y = 604;
            AddSection("WHEN DONE", Theme.Amber, y);
            AddCheck("A notice when a download finishes or fails", s.ShowToasts, ContentX + 4, y + 28, v => { s.ShowToasts = v; changed(); }, false);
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
                        // A backup can carry "Run a program" Auto actions; never bring those in unseen.
                        bool keepOwn = false;
                        var runs = SettingsBackup.RunRulesIn(dlg.FileName);
                        if (runs.Count > 0)
                        {
                            var ask = MessageBox.Show(this, "This backup has Auto actions that start programs:\n\n" + string.Join("\n", runs.Take(8).ToArray()) +
                                "\n\nOnly bring them in if you made this backup yourself.\n\nYes: import them too.   No: import everything except the Auto actions.",
                                AppInfo.Name, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                            if (ask == DialogResult.Cancel) return;
                            keepOwn = ask == DialogResult.No;
                        }
                        SettingsBackup.Import(dlg.FileName, keepOwn);
                        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & start \"\" \"" + Application.ExecutablePath + "\"") { CreateNoWindow = true, UseShellExecute = false };
                        System.Diagnostics.Process.Start(psi);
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
            catch (InvalidOperationException) { }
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
                catch (Exception) { }
                try { BeginInvoke(new MethodInvoker(delegate { if (!IsDisposed) done(result); })); }
                catch (InvalidOperationException) { } // window closed meanwhile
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
            try { DwmSetWindowAttribute(hwnd, 20, ref on, 4); } catch (Exception) { }
        }

        // A tab in the strip: never drawn with the "default button" border.
        sealed class TabButton : Button
        {
            public override void NotifyDefault(bool value) { base.NotifyDefault(false); }
        }
    }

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
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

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

    // The Calendar window's month: ‹ month › across the top, weekday initials, then the days, with
    // today ringed, the chosen day filled, and a dot under days for each kind of entry.
    sealed class MonthGrid : Control
    {
        readonly CalendarStore cal;
        DateTime month, selected = DateTime.Today;
        int hot = -1; // the cell under the mouse; -2 / -3 the previous / next arrow
        readonly Font titleFont = new Font("Segoe UI Semibold", 10.5F), dayFont = new Font("Segoe UI", 9.5F),
                      boldFont = new Font("Segoe UI", 9.5F, FontStyle.Bold), smallFont = new Font("Segoe UI", 8F);
        public event Action<DateTime> DayPicked;

        public MonthGrid(CalendarStore cal)
        {
            this.cal = cal;
            month = First(DateTime.Today);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        static DateTime First(DateTime d) { return new DateTime(d.Year, d.Month, 1); }

        public DateTime Selected
        {
            get { return selected; }
            set { selected = value.Date; month = First(selected); Invalidate(); }
        }

        static DayOfWeek FirstDay { get { return CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek; } }
        DateTime GridStart { get { return month.AddDays(-(((int)month.DayOfWeek - (int)FirstDay + 7) % 7)); } }

        float U { get { return Width / 238f; } }
        RectangleF Prev { get { return new RectangleF(6 * U, 6 * U, 28 * U, 26 * U); } }
        RectangleF Next { get { return new RectangleF(Width - 34 * U, 6 * U, 28 * U, 26 * U); } }

        RectangleF Cell(int i)
        {
            float top = 58 * U, w = (Width - 12 * U) / 7, h = (Height - top - 6 * U) / 6;
            return new RectangleF(6 * U + i % 7 * w, top + i / 7 * h, w, h);
        }

        int HitTest(Point pt)
        {
            if (Prev.Contains(pt)) return -2;
            if (Next.Contains(pt)) return -3;
            for (int i = 0; i < 42; i++)
                if (Cell(i).Contains(pt) && GridStart.AddDays(i).Month == month.Month) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float u = U;
            var center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(g, month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), titleFont,
                Rectangle.Round(new RectangleF(Prev.Right, Prev.Y, Next.X - Prev.Right, Prev.Height)), Theme.Text, center);
            TextRenderer.DrawText(g, "‹", titleFont, Rectangle.Round(Prev), hot == -2 ? Theme.Cyan : Theme.Muted, center);
            TextRenderer.DrawText(g, "›", titleFont, Rectangle.Round(Next), hot == -3 ? Theme.Cyan : Theme.Muted, center);

            var names = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
            for (int i = 0; i < 7; i++)
            {
                var c = Cell(i);
                string n = names[((int)FirstDay + i) % 7];
                TextRenderer.DrawText(g, n.Substring(0, Math.Min(2, n.Length)), smallFont, Rectangle.Round(new RectangleF(c.X, 36 * u, c.Width, 18 * u)), Theme.Muted, center);
            }

            var today = DateTime.Today;
            var start = GridStart;
            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                if (d.Month != month.Month) continue;
                var c = Cell(i);
                float r = Math.Min(c.Width, c.Height) / 2 - 2 * u;
                var circle = new RectangleF(c.X + c.Width / 2 - r, c.Y + c.Height / 2 - r, 2 * r, 2 * r);
                bool sel = d == selected;
                if (sel) using (var b = new SolidBrush(Theme.Selected)) g.FillEllipse(b, circle);
                else if (i == hot) using (var b = new SolidBrush(Theme.MenuHover)) g.FillEllipse(b, circle);
                if (d == today) using (var pen = new Pen(MainWidget.DateColor, 1.5f * u)) g.DrawEllipse(pen, circle);
                bool holiday = cal.Has(CalendarItem.Holiday, d);
                var col = sel ? Color.White : holiday ? CalendarStore.HolidayColor : d < today ? Theme.Muted : Theme.Text;
                TextRenderer.DrawText(g, d.Day.ToString(CultureInfo.InvariantCulture), sel || d == today ? boldFont : dayFont,
                    Rectangle.Round(new RectangleF(c.X, c.Y - 2 * u, c.Width, c.Height)), col, center);
                var dots = cal.Dots(d);
                float ds = 3.4f * u, gap = 1.6f * u, total = dots.Count * ds + Math.Max(0, dots.Count - 1) * gap;
                float dx = c.X + c.Width / 2 - total / 2, dy = circle.Bottom - 5 * u;
                foreach (var dc in dots)
                {
                    using (var b = new SolidBrush(dc)) g.FillEllipse(b, dx, dy, ds, ds);
                    dx += ds + gap;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitTest(e.Location);
            Cursor = h != -1 ? Cursors.Hand : Cursors.Default;
            if (h == hot) return;
            hot = h;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot == -1) return;
            hot = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitTest(e.Location);
            if (h == -2 || h == -3) { month = month.AddMonths(h == -2 ? -1 : 1); hot = HitTest(e.Location); Invalidate(); return; }
            if (h < 0) return;
            selected = GridStart.AddDays(h);
            Invalidate();
            if (DayPicked != null) DayPicked(selected);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            month = month.AddMonths(e.Delta < 0 ? 1 : -1);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                titleFont.Dispose();
                dayFont.Dispose();
                boldFont.Dispose();
                smallFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Due reminders: a small window at the bottom right of the screen, above everything but not
    // taking the focus, with a chime. Snooze brings them back in 10 minutes; Dismiss marks them done.
    class ReminderPopup : Form
    {
        readonly MonitorApp app;
        readonly List<CalendarItem> items = new List<CalendarItem>();
        readonly Label title, body;
        readonly Button open, snooze, dismiss;
        const int Wide = 330, Pad = 16;

        public ReminderPopup(MonitorApp app)
        {
            this.app = app;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true; // a taskbar button too, so it isn't missed
            TopMost = true;
            Text = "Reminder";
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5F);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            title = new Label { Text = "REMINDER", AutoSize = true, Font = new Font("Segoe UI Semibold", 10F), ForeColor = Theme.Amber, Location = new Point(app.S(Pad), app.S(12)) };
            body = new Label { AutoSize = false, Location = new Point(app.S(Pad), app.S(38)), ForeColor = Theme.Text, UseMnemonic = false };
            open = SettingsForm.DarkButton("Open calendar", Point.Empty, new Size(app.S(104), app.S(28)));
            snooze = SettingsForm.DarkButton("Snooze 10 min", Point.Empty, new Size(app.S(100), app.S(28)));
            dismiss = SettingsForm.DarkButton("Dismiss", Point.Empty, new Size(app.S(78), app.S(28)));
            open.Click += delegate { if (items.Count > 0) app.OpenCalendar(items[0].When.Date, null, false); };
            snooze.Click += delegate { Snooze(); };
            dismiss.Click += delegate { Dismiss(); };
            Controls.AddRange(new Control[] { title, body, open, snooze, dismiss });
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Amber, 1f)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        public void Add(List<CalendarItem> due)
        {
            foreach (var i in due)
            {
                i.Showing = true;
                items.Add(i);
            }
            Arrange();
            if (!Visible) Show();
            System.Media.SystemSounds.Exclamation.Play();
        }

        void Arrange()
        {
            var today = DateTime.Today;
            var lines = items.Select(i =>
                (i.When.Date == today ? "" : i.When.ToString("ddd d MMM", CultureInfo.CurrentCulture) + ", ") + Fmt.Time(i.When) + "    " + i.Text);
            body.Text = string.Join("\n\n", lines);
            title.Text = items.Count == 1 ? "REMINDER" : items.Count + " REMINDERS";
            int w = app.S(Wide), textW = w - 2 * app.S(Pad);
            var size = TextRenderer.MeasureText(body.Text, body.Font, new Size(textW - app.S(12), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            body.Size = new Size(textW, Math.Min(size.Height + app.S(8), app.S(320)));
            int by = body.Bottom + app.S(14);
            dismiss.Location = new Point(w - app.S(Pad) - dismiss.Width, by);
            snooze.Location = new Point(dismiss.Left - app.S(8) - snooze.Width, by);
            open.Location = new Point(app.S(Pad), by);
            ClientSize = new Size(w, by + dismiss.Height + app.S(14));
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - app.S(12), wa.Bottom - Height - app.S(12));
            Invalidate();
        }

        void Snooze()
        {
            var until = DateTime.Now.AddMinutes(10);
            foreach (var i in items) { i.Snooze = until; i.Showing = false; }
            items.Clear();
            Hide();
        }

        void Dismiss()
        {
            var now = DateTime.Now;
            foreach (var i in items)
            {
                if (i.When <= now) i.Done = true; // unless it was moved to a later time meanwhile
                i.Showing = false;
            }
            items.Clear();
            Hide();
            app.Calendar.Save();
        }

        // Alt+F4 counts as Snooze, so a reminder is never lost by closing the window.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (items.Count > 0) Snooze();
            base.OnFormClosing(e);
        }
    }

    class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
        public override Color MenuBorder { get { return Theme.Track; } }
        public override Color MenuItemBorder { get { return Theme.MenuHover; } }
        public override Color MenuItemSelected { get { return Theme.MenuHover; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
        public override Color SeparatorDark { get { return Theme.Track; } }
        public override Color SeparatorLight { get { return Theme.Track; } }
    }

    // Dark menus: light text, soft arrows and a cyan tick, since the stock ones vanish on the dark background.
    class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.Cyan, Math.Max(1.6f, r.Height / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                e.Graphics.DrawLines(pen, new[]
                {
                    new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
                    new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
                    new PointF(r.Left + r.Width * 0.8f, r.Top + r.Height * 0.28f),
                });
        }
    }

    // ------------------------------------------------------------ power panel --
    // From the widget's power button: Sleep, Restart and Shut down as three large coloured tiles.
    // Picking one turns the panel into "Are you sure?" with that action's own question, Cancel and
    // the action itself; nothing happens until that second click. Esc goes back, then closes, and
    // clicking anywhere else closes it. It follows the pop-out size.
    class PowerPanel : Form
    {
        public static readonly string[] Names = { "Sleep", "Restart", "Shut down" };
        static readonly string[] Glyphs = { "", "", "" };
        static readonly Color[] Colors = { Color.FromArgb(92, 92, 240), Color.FromArgb(232, 140, 20), Color.FromArgb(226, 50, 70) };
        static readonly string[] Questions =
        {
            "Put the computer to sleep?",
            "Restart the computer?",
            "Shut down the computer?",
        };
        static readonly string[] Notes =
        {
            "Your apps stay open.",
            "Open apps will close. Save your work first.",
            "Open apps will close. Save your work first.",
        };

        const float W = 212, Pad = 10, TileTop = 32, TileH = 66, TileGap = 6, ButtonW = 84, ButtonH = 26;
        const int CancelPart = 10, ConfirmPart = 11;
        static readonly Color Back = Color.FromArgb(16, 18, 32);

        readonly MonitorApp app;
        readonly Rectangle button; // the widget's power button, on screen
        readonly Rectangle? beside; // the tall Full face, on screen: the panel opens beside it
        readonly float k;
        readonly FontSet fonts;
        int chosen = -1, hot = -1;
        bool above;

        // chosen: 1 Restart or 2 Shut down to open straight at "Are you sure?" (the Full face's
        // Restart / Shut down icons), -1 for the three choices.
        public PowerPanel(MonitorApp app, Rectangle button, int chosen = -1, Rectangle? beside = null)
        {
            this.app = app;
            this.button = button;
            this.beside = beside;
            this.chosen = chosen;
            k = app.PopupK;
            fonts = new FontSet(k);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Back;
            KeyPreview = true;
            Text = "Power";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Place();
        }

        static float H(int chosen) { return chosen < 0 ? TileTop + TileH + Pad : 140; }

        // Above the button when there's room, otherwise below it; right edges lined up.
        void Place()
        {
            var size = new Size((int)Math.Ceiling(W * k), (int)Math.Ceiling(H(chosen) * k));
            var wa = Screen.FromRectangle(button).WorkingArea;
            int gap = (int)(6 * k);
            if (beside != null)
            {
                // Beside the tall face (its left when that fits), level with the button.
                var f = beside.Value;
                int bx = f.Left - gap - size.Width >= wa.Left ? f.Left - gap - size.Width : f.Right + gap;
                bx = Math.Max(wa.Left, Math.Min(wa.Right - size.Width, bx));
                int by = Math.Max(wa.Top, Math.Min(wa.Bottom - size.Height, button.Top));
                Bounds = new Rectangle(bx, by, size.Width, size.Height);
                return;
            }
            if (Width == 0 || !Visible) above = button.Top - gap - size.Height >= wa.Top;
            int x = Math.Max(wa.Left, Math.Min(wa.Right - size.Width, button.Right - size.Width));
            int y = above ? button.Top - gap - size.Height : button.Bottom + gap;
            y = Math.Max(wa.Top, Math.Min(wa.Bottom - size.Height, y));
            Bounds = new Rectangle(x, y, size.Width, size.Height);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Windows 11: rounded corners and a violet edge (ignored on older Windows).
            try
            {
                int round = 2, edge = ColorTranslator.ToWin32(MainWidget.EdgeB);
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
                DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (chosen >= 0) Choose(-1); else Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Choose(int which)
        {
            chosen = which;
            hot = -1;
            Place();
            Invalidate();
        }

        // ---- parts, in units
        static RectangleF Tile(int i)
        {
            float w = (W - 2 * Pad - 2 * TileGap) / 3;
            return new RectangleF(Pad + i * (w + TileGap), TileTop, w, TileH);
        }
        static RectangleF CancelRect { get { return new RectangleF(W - Pad - 2 * ButtonW - 6, H(0) - Pad - ButtonH, ButtonW, ButtonH); } }
        static RectangleF ConfirmRect { get { return new RectangleF(W - Pad - ButtonW, H(0) - Pad - ButtonH, ButtonW, ButtonH); } }

        int PartAt(Point p)
        {
            var u = new PointF(p.X / k, p.Y / k);
            if (chosen < 0)
            {
                for (int i = 0; i < 3; i++) if (Tile(i).Contains(u)) return i;
                return -1;
            }
            if (CancelRect.Contains(u)) return CancelPart;
            if (ConfirmRect.Contains(u)) return ConfirmPart;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int part = PartAt(e.Location);
            if (part == hot) return;
            hot = part;
            Cursor = part >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != -1) { hot = -1; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int part = PartAt(e.Location);
            if (chosen < 0) { if (part >= 0) Choose(part); return; }
            if (part == CancelPart) Close();
            else if (part == ConfirmPart)
            {
                int what = chosen;
                Close();
                app.DoPower(what);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Draw(e.Graphics, k, fonts, chosen, hot);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) fonts.Dispose();
            base.Dispose(disposing);
        }

        // For --snapshot.
        public static Bitmap Snapshot(float k, int chosen)
        {
            var bmp = new Bitmap((int)Math.Ceiling(W * k), (int)Math.Ceiling(H(chosen) * k));
            using (var g = Graphics.FromImage(bmp))
            using (var f = new FontSet(k))
            {
                g.Clear(Back);
                Draw(g, k, f, chosen, -1);
            }
            return bmp;
        }

        static RectangleF S(RectangleF r, float k) { return new RectangleF(r.X * k, r.Y * k, r.Width * k, r.Height * k); }

        static void Draw(Graphics g, float k, FontSet f, int chosen, int hot)
        {
            Gfx.Prepare(g);
            float h = H(chosen);
            var all = new RectangleF(0, 0, W * k, h * k);
            using (var b = Gfx.Vertical(all, Color.FromArgb(24, 26, 46), Color.FromArgb(10, 11, 20))) g.FillRectangle(b, all);
            var sheen = new RectangleF(0, 0, W * k, h * k * 0.4f);
            using (var b = Gfx.Vertical(sheen, Color.FromArgb(20, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))) g.FillRectangle(b, sheen);

            if (chosen < 0)
            {
                Gfx.Text(g, "Power", f.Bold, Gfx.Ink, (Pad + 2) * k, (Pad - 2) * k);
                for (int i = 0; i < 3; i++)
                {
                    var r = S(Tile(i), k);
                    bool isHot = hot == i;
                    Gfx.SolidCard(g, r, 10 * k, k, Colors[i], isHot);
                    Gfx.Icon(g, Glyphs[i], new RectangleF(r.X, r.Y + 7 * k, r.Width, 32 * k), Color.White, 22 * k);
                    Gfx.Text(g, Names[i], f.Tiny, Color.White, r.X + r.Width / 2, r.Bottom - 21 * k, StringAlignment.Center);
                }
                return;
            }

            var c = Colors[chosen];
            Gfx.Text(g, "Are you sure?", f.Bold, Gfx.Ink, (Pad + 2) * k, (Pad - 2) * k);
            // The action's icon on a disc in its colour, the question beside it.
            var disc = S(new RectangleF(Pad + 2, 36, 40, 40), k);
            using (var b = Gfx.Vertical(disc, Gfx.Lighten(c, 0.2f), Gfx.Mix(c, Color.Black, 0.25f))) g.FillEllipse(b, disc);
            using (var pen = new Pen(Gfx.Lighten(c, 0.4f), 1.2f * k)) g.DrawEllipse(pen, disc);
            Gfx.Icon(g, Glyphs[chosen], disc, Color.White, 19 * k);
            float tx = (Pad + 52) * k, tw = (W - Pad - 52 - Pad) * k;
            using (var b = new SolidBrush(Gfx.Ink))
                g.DrawString(Questions[chosen], f.SmallBold, b, new RectangleF(tx, 34 * k, tw, 36 * k));
            using (var b = new SolidBrush(Gfx.InkSoft))
                g.DrawString(Notes[chosen], f.Tiny, b, new RectangleF(tx, 70 * k, tw, 32 * k));

            // Cancel, then the action in its colour.
            var cr = S(CancelRect, k);
            using (var p = Gfx.Rounded(cr, cr.Height / 2))
            {
                using (var b = new SolidBrush(Color.FromArgb(hot == CancelPart ? 50 : 22, 255, 255, 255))) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(hot == CancelPart ? 220 : 120, 255, 255, 255), 1f * k)) g.DrawPath(pen, p);
            }
            Gfx.Text(g, "Cancel", f.SmallBold, Gfx.Ink, cr.X + cr.Width / 2, cr.Y + (cr.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
            var ar = S(ConfirmRect, k);
            Gfx.SolidCard(g, ar, ar.Height / 2, k, c, hot == ConfirmPart);
            Gfx.Text(g, Names[chosen], f.SmallBold, Color.White, ar.X + ar.Width / 2, ar.Y + (ar.Height - f.SmallBold.GetHeight(g)) / 2, StringAlignment.Center);
        }
    }
}
