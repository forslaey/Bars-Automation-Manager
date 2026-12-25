using System;
using System.Collections.Generic;
using System.Drawing;

using System.IO;
using System.Linq;

using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class ReleaseNotesWindow : BrandWindow
    {
        private static readonly string[] Topics = { "Службы", "Данные и файлы", "Интерфейс", "Общее" };
        private const int General = 3;
        private static readonly Regex Heading = new Regex(@"^#{1,6}\s+(.+?)\s*#*\s*$");
        private static readonly Regex Bullet = new Regex(@"^(?:[-+*]|\d+[.)])\s+(.+)$");
        private static readonly Regex Emphasis = new Regex(@"^(?:\*\*|__)(.+?)(?:\*\*|__)(?:\s*[:—–-]\s*|\s+|$)");
        private readonly Font titleFont, versionFont, entryFont;
        private readonly ReleaseViewport viewport;
        private readonly BufferedLayoutPanel tabs;
        private readonly ThemePalette palette;
        private readonly Dictionary<int, ReleasePage> pages = new Dictionary<int, ReleasePage>();
        private int activeTopic = -1;
        private bool arranging;

        internal ReleaseNotesWindow(Font font, ThemePalette colors, Version version, string notes)
        {
            palette = colors;
            var entries = Parse(notes);
            titleFont = new Font(font.FontFamily, 18F, FontStyle.Bold);
            versionFont = new Font(font.FontFamily, 10F, FontStyle.Bold);
            entryFont = new Font(font, FontStyle.Bold);
            Text = "Список изменений";
            BackColor = palette.Canvas;
            ForeColor = palette.Text;
            Font = font;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(740, 454);
            MinimumSize = new Size(360, 290);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            var icon = BrandAssets.LoadIcon();
            Icon = icon;
            var happy = BrandAssets.LoadLogoResource("BARS.FerrisHappy.png");
            Disposed += delegate { if (icon != null) icon.Dispose(); if (happy != null) happy.Dispose(); };
            NativeWindowTheme.Bind(this, () => palette.Dark);

            var host = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            host.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
            host.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            host.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            host.Controls.Add(CreateHeader(version, happy), 0, 0);

            tabs = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(15, 11, 15, 11), RowCount = 1 };
            int[] available = entries.Select(entry => entry.Topic).Distinct().OrderBy(topic => topic).ToArray();
            tabs.ColumnCount = available.Length;
            for (int i = 0; i < available.Length; i++)
            {
                int topic = available[i];
                tabs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / available.Length));
                var tab = new BrandButton
                {
                    Name = "ReleaseTopic" + topic, Text = Topics[topic], Tag = topic, Palette = palette,
                    Dock = DockStyle.Fill, Margin = new Padding(0, 0, i == available.Length - 1 ? 0 : ModuleNavigation.ActionGap, 0),
                    BackColor = palette.Canvas
                };
                tab.Click += delegate { ShowTopic(topic); };
                tabs.Controls.Add(tab, i, 0);
            }
            host.Controls.Add(tabs, 0, 1);

            viewport = new ReleaseViewport(palette)
            {
                Name = "ReleaseViewport", Dock = DockStyle.Fill, Margin = new Padding(15, 0, 15, 0),
                BackColor = palette.Canvas, AccessibleName = "Изменения выпуска"
            };
            foreach (var group in entries.GroupBy(entry => entry.Topic)) pages.Add(group.Key, CreatePage(group));
            viewport.ClientSizeChanged += delegate { LayoutCards(); };
            host.Controls.Add(viewport, 0, 2);

            var footer = new BufferedLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(15, 12, 15, 13) };
            footer.Paint += delegate(object sender, PaintEventArgs args)
            {
                using (var line = new Pen(palette.Border)) args.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
            };
            var close = new BrandButton { Text = "Закрыть", Palette = palette, BackColor = palette.Canvas, DialogResult = DialogResult.Cancel };
            ModuleNavigation.RightAlignedFooter(footer, close);
            host.Controls.Add(footer, 0, 3);
            Controls.Add(host);
            CancelButton = close;
            ActiveControl = close;
            ShowTopic(available[0]);
            Shown += delegate { LayoutCards(); };
        }

        private Control CreateHeader(Version version, Image happy)
        {
            var surface = BrandMotion.Mix(palette.Canvas, palette.SeaWave, palette.Dark ? .11F : .09F);
            var header = new BufferedLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3,
                Margin = Padding.Empty, Padding = new Padding(15, 10, 17, 12), BackColor = surface
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 75));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.Controls.Add(new InputCaptionLabel
            {
                Text = "Что нового?", Font = titleFont, Dock = DockStyle.Fill, Margin = Padding.Empty,
                ForeColor = palette.Text, TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);
            header.Controls.Add(new InputCaptionLabel
            {
                Text = "Версия менеджера: " + version.ToString(3), Font = versionFont, Dock = DockStyle.Fill, Margin = Padding.Empty,
                ForeColor = palette.SeaWave, TextAlign = ContentAlignment.MiddleLeft
            }, 0, 2);
            var mascot = new PictureBox
            {
                Image = happy, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 3), AccessibleName = "Крабик Феррис",
                AccessibleDescription = "Happy Ferris, Karen Rustad Tölva, CC0"
            };
            header.Controls.Add(mascot, 1, 0);
            header.SetRowSpan(mascot, 3);
            return header;
        }

        private void ShowTopic(int topic)
        {
            if (activeTopic == topic) return;
            activeTopic = topic;
            foreach (var tab in tabs.Controls.OfType<BrandButton>())
            {
                bool selected = (int)tab.Tag == topic;
                if (tab.Selected == selected && tab.AccessibleDescription != null) continue;
                tab.Selected = selected;
                tab.AccessibleDescription = selected ? "Выбранный раздел" : "Перейти к разделу";
                tab.Invalidate();
            }
            LayoutCards();
        }

        private ReleasePage CreatePage(IEnumerable<Entry> items)
        {
            var panel = new BufferedPanel { BackColor = palette.Canvas, Visible = false };
            var cards = new List<Card>();
            foreach (var entry in items)
            {
                var card = new Card { Name = "ReleaseCard", BackColor = palette.SurfaceAlt, BorderColor = palette.Border, Padding = Padding.Empty };
                if (!String.IsNullOrEmpty(entry.Title)) card.Controls.Add(MakeText(entry.Title, entryFont, palette.Text));
                if (!String.IsNullOrEmpty(entry.Body)) card.Controls.Add(new JustifiedText { Text = entry.Body, Font = Font, ForeColor = palette.Muted, UseMnemonic = false, MaximumSpaceMultiplier = 1.8F });
                cards.Add(card);
                panel.Controls.Add(card);
            }
            viewport.AddPage(panel);
            return new ReleasePage(panel, cards.ToArray());
        }

        private static Label MakeText(string value, Font font, Color ink)
        {
            return new HoverFreeLabel { Text = value, Font = font, ForeColor = ink, Margin = Padding.Empty, UseMnemonic = false, TextAlign = ContentAlignment.TopCenter };
        }

        private void LayoutCards()
        {
            if (arranging || !viewport.IsHandleCreated || viewport.ClientSize.Width <= 0 || activeTopic < 0) return;
            arranging = true;
            try
            {
                var page = pages[activeTopic];
                var available = viewport.ClientSize;
                if (page.Available != available || page.Dpi != viewport.DeviceDpi)
                {
                    int gap = ScalePixels(8), inset = ScalePixels(12);
                    int width = available.Width;
                    int minimumColumnWidth = ScalePixels(312);
                    int height = MeasureCards(page.Cards, width, gap, inset, minimumColumnWidth);
                    if (height > available.Height)
                    {
                        width = Math.Max(1, width - viewport.ScrollBarWidth);
                        height = MeasureCards(page.Cards, width, gap, inset, minimumColumnWidth);
                    }
                    page.Panel.Size = new Size(width, height);
                    page.Available = available;
                    page.Dpi = viewport.DeviceDpi;
                }
                viewport.ShowPage(page.Panel);
            }
            finally { arranging = false; }
        }

        private int ScalePixels(int pixels) { return (int)Math.Round(pixels * viewport.DeviceDpi / 96F); }

        private static int MeasureCards(Card[] cards, int width, int gap, int inset, int minimumColumnWidth)
        {
            int y = 0;
            bool twoColumns = width >= 2 * minimumColumnWidth + gap;
            for (int i = 0; i < cards.Length;)
            {
                bool pair = twoColumns && i + 1 < cards.Length;
                int left = pair ? Math.Max(1, (width - gap) / 2) : width;
                int right = Math.Max(1, width - left - gap);
                int rowHeight = MeasureCard(cards[i], left, inset);
                if (pair) rowHeight = Math.Max(rowHeight, MeasureCard(cards[i + 1], right, inset));
                cards[i].SetBounds(0, y, left, rowHeight);
                if (pair) cards[i + 1].SetBounds(left + gap, y, right, rowHeight);
                y += rowHeight + gap;
                i += pair ? 2 : 1;
            }
            return Math.Max(0, y - gap);
        }

        private static int MeasureCard(Card card, int width, int inset)
        {
            int y = inset, contentWidth = Math.Max(1, width - inset * 2);
            foreach (Label label in card.Controls)
            {
                int height = TextRenderer.MeasureText(label.Text, label.Font, new Size(contentWidth, Int32.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
                var prose = label as JustifiedText;
                if (prose != null)
                    using (var graphics = card.CreateGraphics()) height = prose.LayoutText(graphics, contentWidth, false);
                label.SetBounds(inset, y, contentWidth, height + 2);
                y += height + inset / 2;
            }
            return y + inset;
        }

        private sealed class ReleasePage
        {
            internal readonly Panel Panel;
            internal readonly Card[] Cards;
            internal Size Available;
            internal int Dpi;
            internal ReleasePage(Panel panel, Card[] cards) { Panel = panel; Cards = cards; }
        }

        internal static string InstalledNotes(Version version)
        {
            using (var stream = typeof(ReleaseNotesWindow).Assembly.GetManifestResourceStream("BARS.Changelog.md"))
            {
                if (stream == null) return String.Empty;
                using (var reader = new StreamReader(stream))
                {
                    string prefix = "## " + version.ToString(3);
                    var lines = new List<string>();
                    bool found = false;
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                    {
                        if (line.StartsWith("## ", StringComparison.Ordinal))
                        {
                            if (found) break;
                            found = line == prefix || line.StartsWith(prefix + " ", StringComparison.Ordinal);
                        }
                        else if (found) lines.Add(line);
                    }
                    return String.Join(Environment.NewLine, lines);
                }
            }
        }

        private static List<Entry> Parse(string notes)
        {
            var entries = new List<Entry>();
            var lines = new List<string>();
            int topic = General;
            string heading = String.Empty;
            bool inBullet = false, inCode = false;
            Action add = () =>
            {
                string body = String.Join(Environment.NewLine, lines).Trim();
                lines.Clear();
                if (body.Length == 0) return;
                var emphasis = Emphasis.Match(body);
                string title = emphasis.Success ? emphasis.Groups[1].Value : heading;
                if (emphasis.Success) body = body.Substring(emphasis.Length).TrimStart();
                var opening = Regex.Match(body, @"^([^\r\n]{35,109}?)\.(?=\s)");
                if (title.Length == 0 && opening.Success && body.Length > opening.Length + 1)
                {
                    title = opening.Groups[1].Value;
                    body = body.Substring(opening.Length).TrimStart();
                }
                entries.Add(new Entry(topic, FormatTitle(title), Clean(body)));
            };
            foreach (string raw in (notes ?? String.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    inCode = !inCode;
                    lines.Add(line);
                    continue;
                }
                if (!inCode)
                {
                    var section = Heading.Match(line);
                    if (section.Success)
                    {
                        add();
                        heading = Clean(section.Groups[1].Value);
                        int sectionTopic = Array.FindIndex(Topics, label => String.Equals(heading, label, StringComparison.OrdinalIgnoreCase));
                        topic = sectionTopic < 0 ? General : sectionTopic;
                        if (sectionTopic >= 0) heading = String.Empty;
                        inBullet = false;
                        continue;
                    }
                    var item = Bullet.Match(line);
                    if (item.Success)
                    {
                        add();
                        lines.Add(item.Groups[1].Value);
                        inBullet = true;
                        continue;
                    }
                    if (line.Length == 0 && !inBullet)
                    {
                        add();
                        continue;
                    }
                }
                lines.Add(line);
            }
            add();
            if (entries.Count == 0)
                entries.Add(new Entry(General, heading, "Для этого выпуска описание отсутствует."));
            return entries;
        }

        private static string FormatTitle(string title)
        {
            string value = Clean(title).Trim().TrimEnd('.', ':');
            return value.Length == 0 ? value : value + ":";
        }

        private static string Clean(string text)
        {
            return Regex.Replace(text, @"\*\*([^*]+)\*\*|__([^_]+)__|`([^`\r\n]+)`",
                match => match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            titleFont.Dispose();
            versionFont.Dispose();
            entryFont.Dispose();
        }

        private sealed class Entry
        {
            internal readonly int Topic;
            internal readonly string Title, Body;
            internal Entry(int topic, string title, string body) { Topic = topic; Title = title; Body = body; }
        }

        internal sealed class ReleaseViewport : Panel, IScrollBarViewport
        {
            private readonly BufferedPanel clip;
            private readonly JournalScrollBar scroll;
            private readonly List<TouchScrollSupport> touchHandlers = new List<TouchScrollSupport>();
            private int wheelRemainder;
            internal Panel ActivePage { get; private set; }
            internal int ScrollBarWidth { get { return (int)Math.Round(18F * DeviceDpi / 96F); } }
            public int Position { get { return ActivePage == null ? 0 : -ActivePage.Top; } }
            public int Maximum { get { return ActivePage == null ? 0 : Math.Max(0, ActivePage.Height - ClientSize.Height); } }
            public int LineStep { get { return Math.Max(1, Font.Height); } }
            public int PageStep { get { return Math.Max(LineStep, ClientSize.Height - LineStep); } }
            public event EventHandler ViewportChanged;

            internal ReleaseViewport(ThemePalette palette)
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
                clip = new BufferedPanel { BackColor = palette.Canvas };
                scroll = new JournalScrollBar
                {
                    Name = "ReleaseScrollBar", Palette = palette, TrackOnCanvas = true, AlwaysVisible = false,
                    AccessibleName = "Прокрутка изменений выпуска", BackColor = palette.Canvas,
                    AccessibleDescription = "Стрелки прокручивают карточки. Page Up и Page Down — на страницу, Home и End — в начало и конец."
                };
                Controls.Add(clip);
                Controls.Add(scroll);
                scroll.Bind(this);
                AttachScroll(clip);
            }

            internal void AddPage(Panel page)
            {
                clip.Controls.Add(page);
                AttachScroll(page);
            }

            private void AttachScroll(Control control)
            {
                touchHandlers.Add(new TouchScrollSupport(control, ScrollBy, true));
                control.MouseWheel += delegate(object sender, MouseEventArgs args)
                {
                    var handled = args as HandledMouseEventArgs;
                    if (handled != null)
                    {
                        if (handled.Handled) return;
                        handled.Handled = true;
                    }
                    ScrollWheel(args.Delta);
                };
                foreach (Control child in control.Controls) AttachScroll(child);
            }

            internal void ShowPage(Panel page)
            {
                bool changed = ActivePage != page;
                if (changed)
                {
                    if (ActivePage != null) ActivePage.Hide();
                    ActivePage = page;
                    page.Location = Point.Empty;
                    wheelRemainder = 0;
                }
                int gutter = Maximum > 0 ? ScrollBarWidth : 0;
                clip.SetBounds(0, 0, Math.Max(0, ClientSize.Width - gutter), ClientSize.Height);
                scroll.SetBounds(clip.Right, 0, ScrollBarWidth, ClientSize.Height);
                page.Top = -Math.Min(Position, Maximum);
                if (changed) page.Show();
                NotifyScroll();
            }

            public void ScrollTo(int position)
            {
                if (ActivePage == null) return;
                int target = Math.Max(0, Math.Min(Maximum, position));
                if (Position == target) return;
                ActivePage.Top = -target;
                NotifyScroll();
            }

            public void ScrollBy(int delta) { ScrollTo(Position + delta); }

            public void ScrollWheel(int delta)
            {
                wheelRemainder += delta;
                int detents = wheelRemainder / 120;
                if (detents == 0) return;
                wheelRemainder -= detents * 120;
                int lines = SystemInformation.MouseWheelScrollLines;
                ScrollBy(-detents * (lines < 0 ? PageStep : lines * LineStep));
            }

            private void NotifyScroll()
            {
                var handler = ViewportChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    foreach (var handler in touchHandlers) handler.Dispose();
                    touchHandlers.Clear();
                }
                base.Dispose(disposing);
            }
        }

    }
}
