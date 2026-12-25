using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal abstract class ManagerModuleForm : BrandWindow
    {
        protected ThemePalette Colors;
        protected readonly TableLayoutPanel Root;
        private readonly PictureBox logo;
        private readonly ThemeToggleButton theme = new ThemeToggleButton();
        private readonly Image lightLogo;
        private bool initialScaleApplied;
        private readonly ToolTip tips = new DisabledHoverToolTip();
        protected ManagerModuleForm(string title, Size size)
        {
            // Do not let Font/ClientSize trigger DPI scaling before the derived
            // module has added its controls, otherwise only the base header scales.
            logo = new SnowBanner();
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 10F); Text = title; ClientSize = size;
            MinimumSize = new Size(860, 620); StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true; Icon = BrandAssets.LoadIcon();
            Colors = ThemePalette.Create(ThemePreference.LoadDark());
            NativeWindowTheme.Bind(this,()=>Colors.Dark);
            lightLogo = BrandAssets.LoadLogoResource("BARS.NewYear.png") ?? BrandAssets.LoadLogo(false);
            Root = new BufferedLayoutPanel { Size = size, Dock = DockStyle.Fill, Padding = new Padding(26, 12, 26, 12), ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            Root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96)); Root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(Root);
            var header = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12), Padding = new Padding(0, 8, 0, 0) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            logo.Dock = DockStyle.Fill; logo.SizeMode = PictureBoxSizeMode.Zoom; logo.Margin = new Padding(0, 6, 0, 6); logo.Cursor = Cursors.Hand;
            BrandAssets.BindWebsite(logo, tips, this);
            header.Controls.Add(logo, 1, 0);
            theme.Anchor = AnchorStyles.None; theme.AccessibleName = "Сменить тему";
            theme.Click += delegate { SetTheme(!Colors.Dark, true); }; header.Controls.Add(theme, 2, 0); Root.Controls.Add(header, 0, 0);
        }
        protected void HideThemeSelector(){theme.Visible=false;theme.Enabled=false;}
        protected void EnableCompactBanner(int normalHeight, TableLayoutPanel compactHeader = null, bool keepLogo = false)
        {
            Action update = delegate
            {
                if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
                float scale;
                using (var graphics = CreateGraphics()) scale = graphics.DpiY / 96F;
                SetResponsiveBanner(compactHeader, ClientSize.Height / scale < 770, scale, normalHeight, keepLogo);
            };
            Shown += delegate { update(); };
            ClientSizeChanged += delegate { update(); };
        }

        protected void SetResponsiveBanner(TableLayoutPanel compactHeader, bool compact, float scale, int normalHeight = 82, bool keepLogo = false)
        {
            var header = (TableLayoutPanel)Root.GetControlFromPosition(0, 0);
            bool moveToggle = compact && compactHeader != null;
            int height = (int)Math.Round((moveToggle ? 0 : compact ? (keepLogo ? 66 : 46) : normalHeight) * scale);
            var destination = moveToggle ? compactHeader : header;
            Size toggleSize;
            using (var graphics = CreateGraphics()) toggleSize = ThemeToggleButton.StandardSize(graphics.DpiY / 96F);
            if (Root.RowStyles[0].Height == height && theme.Parent == destination && theme.Size == toggleSize) return;
            Root.SuspendLayout();
            try
            {
                Root.RowStyles[0].Height = height;
                logo.Visible = !compact || keepLogo;
                header.Visible = !moveToggle;
                header.Margin = new Padding(0, 0, 0, (int)Math.Round((compact ? 4 : 12) * scale));
                header.Padding = new Padding(0, (int)Math.Round((compact ? 0 : 8) * scale), 0, 0);
                theme.Anchor = moveToggle ? AnchorStyles.Right : AnchorStyles.None;
                theme.Margin = Padding.Empty;
                if (theme.Parent != destination) destination.Controls.Add(theme, moveToggle ? 1 : 2, 0);
                theme.Size = toggleSize;
            }
            finally { Root.ResumeLayout(true); }
        }
        protected override void OnLoad(EventArgs e)
        {
            if(!initialScaleApplied)
            {
                initialScaleApplied=true;
                AutoScaleMode=AutoScaleMode.Dpi;
                AutoScaleDimensions=new SizeF(96,96);
                PerformAutoScale();
                ResumeLayout(true);
                using (var graphics = CreateGraphics()) theme.Size = ThemeToggleButton.StandardSize(graphics.DpiY / 96F);
                if(Root.AutoScroll&&Root.Parent==this)
                {
                    // A Dock.Fill body with a minimum height does not reliably
                    // create scrollbars in TableLayoutPanel.AutoScroll.
                    Control body=Root.GetControlFromPosition(0,1);
                    if(body!=null&&body.MinimumSize.Height>0)
                    {
                        Root.AutoScroll=false;
                        Root.MinimumSize=new Size(Root.MinimumSize.Width,body.MinimumSize.Height+Root.Padding.Vertical+(int)Math.Ceiling(Root.RowStyles[0].Height));
                        Controls.Remove(Root);Controls.Add(new FillContentPanel(Root));
                    }
                }
                Rectangle area=Screen.FromControl(this).WorkingArea;
                MinimumSize=new Size(Math.Min(MinimumSize.Width,area.Width),Math.Min(MinimumSize.Height,area.Height));
                if(WindowState==FormWindowState.Normal)Size=new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
            }
            WindowPlacement.Constrain(this);
            base.OnLoad(e);
        }
        internal virtual void ResumeSession() { SetTheme(ThemePreference.LoadDark(), false); }
        protected override void OnShown(EventArgs e) { WindowPlacement.Constrain(this); base.OnShown(e); }
        protected void LimitContent(Size maximum)
        {
            Controls.Remove(Root);
            Controls.Add(new BoundedContentPanel(Root, maximum));
        }
        protected void Describe(Control control, string description) { tips.SetToolTip(control, description); }
        protected BrandButton Button(string text, bool primary)
        { return new BrandButton { Text = text, Primary = primary, Palette = Colors, Dock = DockStyle.Fill, Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0), Font = Font }; }
        protected Label Label(string text, bool muted)
        { return new InheritedThemeLabel { Text = text, Tag = muted ? "muted" : "", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, AutoEllipsis = true }; }
        protected Label ModuleHeading(string text)
        { return ModuleHeadingStyle.Create(text,true); }
        protected Label Caption(string text, bool muted)
        { return new InputCaptionLabel { Text=text.TrimEnd(':')+":",Tag=muted?"muted":"",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty,AutoEllipsis=true }; }
        public void SetTheme(bool dark, bool persist)
        {
            Colors = ThemePalette.Create(dark);
            BackColor = Colors.Canvas; ForeColor = Colors.Text;
            logo.Image = lightLogo; theme.Palette = Colors; theme.Dark = dark;
            ApplyTree(this, Colors.Canvas); NativeWindowTheme.Apply(this, dark); OnThemeChanged(); Invalidate(true);
            if (persist) ThemePreference.TrySave(dark);
        }
        private void ApplyTree(Control control, Color background)
        {
            var card = control as Card;
            if (card != null) { background = Colors.Surface; card.BorderColor = Colors.Border; }
            control.BackColor = background; control.ForeColor = Convert.ToString(control.Tag) == "muted" ? Colors.Muted : Colors.Text;
            var button = control as BrandButton; if (button != null) button.Palette = Colors;
            var check = control as BrandCheckBox; if(check!=null)check.Palette=Colors;
            var radio = control as BrandRadioButton; if (radio != null) radio.Palette = Colors;
            var journalScroll = control as JournalScrollBar; if (journalScroll != null) journalScroll.Palette = Colors;
            var toggle = control as RefreshToggle; if (toggle != null) toggle.Palette = Colors;
            var input = control as BrandTextBox; if (input != null) { input.Palette = Colors; input.BackColor = Colors.SurfaceAlt; }
            var combo = control as BrandComboBox; if (combo != null) { combo.Palette = Colors; combo.BackColor = Colors.SurfaceAlt; }
            foreach (Control child in control.Controls) ApplyTree(child, background);
        }
        protected virtual void OnThemeChanged() { }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { logo.Image = null; if (lightLogo != null) lightLogo.Dispose(); tips.Dispose(); }
            base.Dispose(disposing);
        }
    }
    internal sealed class ManagerHub : ManagerModuleForm
    {
        [DllImport("user32.dll")] private static extern IntPtr GetMessageExtraInfo();
        private readonly System.Windows.Forms.Timer cardPress = new System.Windows.Forms.Timer { Interval = 160 };
        private Card pointerCard, accentedCard;
        private readonly InitialSystemSettingsForm.SessionState settingsSession;
        private readonly Func<string, Task<LibraryInstallResult>> querySettings;
        private readonly AdminSetupGuide adminGuide;

        public ManagerHub() : this(null) { }

        internal ManagerHub(Func<Task<StartupSettingsSnapshot>> takeStartupSettings, AdminSetupGuide adminGuide = null,
            Task<StartupSettingsSnapshot> startupSettings = null, Func<string, Task<LibraryInstallResult>> querySettings = null) : base("Менеджер автоматизации Барс", new Size(1120, 770))
        {
            settingsSession = new InitialSystemSettingsForm.SessionState(
                startupSettings == null ? takeStartupSettings : () => startupSettings);
            this.querySettings = querySettings;
            this.adminGuide = adminGuide;
            cardPress.Tick += delegate { cardPress.Stop(); SetCardAccent(pointerCard); };
            FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false; MinimumSize = new Size(870, 740); ClientSize = new Size(1120, 770);
            Root.Padding = new Padding(20, 8, 20, 10); Root.RowStyles[0].Height = 84;
            Root.AutoScroll=false;
            var body = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, MinimumSize=new Size(0,602) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 62)); body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var banner = Root.GetControlFromPosition(0, 0);
            var titleHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
            var title = new LauncherTitleButton
            {
                Text = "ИНСТРУМЕНТЫ АВТОМАТИЗАЦИИ",
                AccessibleName = "О программе",
                Font = new Font("Segoe UI Semibold", 17, FontStyle.Regular)
            };
            Describe(title, title.AccessibleName);
            title.Click += delegate { ModuleNavigation.ShowOwnedAsync(this, new AboutDialog(Colors, Icon)); };
            titleHost.Controls.Add(title);
            titleHost.Layout += delegate
            {
                int preferred = TextRenderer.MeasureText(title.Text, title.Font,
                    Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + title.Font.Height;
                int width = Math.Min(titleHost.ClientSize.Width, preferred);
                if (width <= 0) return;
                int center = titleHost.ClientSize.Width / 2;
                if (titleHost.IsHandleCreated && banner.IsHandleCreated)
                    center = titleHost.PointToClient(banner.PointToScreen(new Point(banner.ClientSize.Width / 2, 0))).X;
                int left = Math.Max(0, Math.Min(titleHost.ClientSize.Width - width, center - width / 2));
                title.SetBounds(left, 0, width, titleHost.ClientSize.Height);
            };
            banner.SizeChanged += delegate { titleHost.PerformLayout(); };
            body.Controls.Add(titleHost, 0, 0);
            var modules = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Margin = Padding.Empty };
            for (int i = 0; i < 3; i++)
            {
                modules.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
                modules.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / 3));
            }
            bool columnsPending = false;
            modules.Layout += delegate
            {
                if (columnsPending || !modules.IsHandleCreated || modules.IsDisposed) return;
                int width = modules.ClientSize.Width;
                if (width < 3) return;
                bool matches = true;
                for (int i = 0; i < 3; i++)
                    matches &= modules.ColumnStyles[i].SizeType == SizeType.Absolute &&
                        modules.ColumnStyles[i].Width == width / 3 + (i < width % 3 ? 1 : 0) &&
                        modules.RowStyles[i].SizeType == SizeType.Absolute &&
                        modules.RowStyles[i].Height == modules.Height / 3 + (i < modules.Height % 3 ? 1 : 0);
                if (matches) return;
                columnsPending = true;
                modules.BeginInvoke((MethodInvoker)delegate
                {
                    try
                    {
                        if (modules.IsDisposed) return;
                        int current = modules.ClientSize.Width;
                        modules.SuspendLayout();
                        for (int i = 0; i < 3; i++)
                        {
                            var column = modules.ColumnStyles[i];
                            column.SizeType = SizeType.Absolute;
                            column.Width = current / 3 + (i < current % 3 ? 1 : 0);
                            modules.RowStyles[i].SizeType = SizeType.Absolute;
                            modules.RowStyles[i].Height = modules.Height / 3 + (i < modules.Height % 3 ? 1 : 0);
                        }
                        modules.ResumeLayout(true);
                    }
                    finally { columnsPending = false; }
                });
            };

            modules.Controls.Add(ModuleCard("Менеджер служб", "Установка служб и настройка их запуска.\r\nПроверка состояния и удобный сбор логов.", "Менеджер служб", delegate { OpenModule(() => new MainForm(null, false)); }), 2, 0);
            modules.Controls.Add(ModuleCard("Менеджер библиотек", "Установка и проверка библиотек.\r\nОбновления .NET и Windows.", "Менеджер библиотек", delegate { OpenBundleModule(BundleSection.Libraries, () => new LibraryManagerForm(false)); }), 1, 0);
            modules.Controls.Add(ModuleCard("Прикладные программы", "Установка и удаление программ.\r\nНастройка удалённого доступа.", "Прикладные программы", delegate { OpenBundleModule(BundleSection.Software, () => new SoftwareManagerForm(false)); }), 0, 2);
            modules.Controls.Add(ModuleCard("Утилиты и прошивки", "Скачивание, распаковка, удаление фирменных утилит и прошивок.", "Утилиты и прошивки", delegate { OpenBundleModule(BundleSection.Tools, () => new ToolsDeploymentForm(false)); }), 1, 2);
            var settingsCard = ModuleCard("Первичные системные настройки", "Политики и защита Windows.\r\nПрава папок и режим КСО.",
                "Открыть настройки", delegate { OpenModule(CreateInitialSettings); });
            modules.Controls.Add(settingsCard, 0, 0);
            if (adminGuide != null) BindAdminGuide(settingsCard, titleHost, startupSettings);
            modules.Controls.Add(ModuleCard("Логи программ", "Удобный сбор логов для модулей Барс.", "ЛОГИ ПРОГРАММ", delegate { OpenModule(() => new ApplicationLogsForm()); }), 2, 2);
            modules.Controls.Add(ModuleCard("SQL Server и SQL Server Management Studio", "Комплекты SQL Server и SSMS.", "SQL Server и SSMS", delegate { OpenBundleModule(BundleSection.Sql, () => new SqlModuleForm()); }), 0, 1);
            modules.Controls.Add(ModuleCard("Программы и приложения", "Программы Барс и драйверы ККТ.\r\nКопирование приложений Android.", "Программы и приложения", delegate { OpenBundleModule(BundleSection.BarsPrograms, () => new BarsProgramsForm()); }), 1, 1);
            modules.Controls.Add(ModuleCard("СЛУЖБЫ И АГЕНТЫ", "Загрузка и распаковка архивов служб.", "СЛУЖБЫ И АГЕНТЫ", delegate { OpenBundleModule(BundleSection.BarsServices, () => new BarsServicesForm()); }), 2, 1);
            body.Controls.Add(modules, 0, 1);
            var content = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            content.Controls.Add(new FillContentPanel(body) { Margin = Padding.Empty }, 0, 0);
            var footer = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 12, 0, 12) };

            var guide = Button("Инструкция", true);
            guide.AccessibleName = "Открыть инструкцию";
            guide.Click += async delegate
            {
                using (var dialog = new UserGuideForm()) await ModuleNavigation.ShowOwnedAsync(this, dialog, false);
                if (!IsDisposed) SetTheme(ThemePreference.LoadDark(), false);
            };
            var bundle = Button("Скачать комплект", true);
            bundle.Click += delegate { OpenBundleModule(BundleSection.Any, () => new BundleDownloadForm()); };
            var exit = Button("Закрыть программу", true);
            exit.Click += delegate { Close(); };

            var system = Button("Сведения о системе", true);
            system.Click += async delegate
            {
                using (var dialog = new SystemInformationForm())
                    await ModuleNavigation.ShowOwnedAsync(this, dialog, false);
            };
            var footerButtons = new[] { guide, system, bundle, exit };
            foreach (var button in footerButtons)
            {
                button.Dock = DockStyle.None;
                button.Margin = Padding.Empty;
                button.LauncherAccent = true;
                footer.Controls.Add(button);
            }
            bool layingOutFooter = false;
            EventHandler alignFooter = delegate
            {
                if (layingOutFooter || !footer.IsHandleCreated || !modules.IsHandleCreated) return;
                layingOutFooter = true;
                try
                {
                    var area = footer.DisplayRectangle;
                    var firstCard = modules.GetControlFromPosition(0, 0);
                    var lastCard = modules.GetControlFromPosition(modules.ColumnCount - 1, 0);
                    if (firstCard != null && lastCard != null && firstCard.Width > 0 && lastCard.Width > 0)
                    {
                        int leftEdge = footer.PointToClient(firstCard.PointToScreen(Point.Empty)).X;
                        int rightEdge = footer.PointToClient(lastCard.PointToScreen(new Point(lastCard.Width, 0))).X;
                        if (rightEdge > leftEdge) { area.X = leftEdge; area.Width = rightEdge - leftEdge; }
                    }
                    float scale; using (var graphics = footer.CreateGraphics()) scale = graphics.DpiX / 96F;
                    int height = (int)Math.Round(ModuleNavigation.FooterButtonHeight * scale);
                    int gap = ModuleNavigation.ScaleGap(scale);
                    int minimum = (int)Math.Round(ModuleNavigation.FooterButtonWidth * scale);
                    int columns = Math.Max(1, Math.Min(footerButtons.Length, (area.Width + gap) / (minimum + gap)));
                    int rows = (footerButtons.Length + columns - 1) / columns;
                    int blockHeight = rows * height + (rows - 1) * gap;
                    int required = Math.Max((int)Math.Round(68 * scale), blockHeight + footer.Padding.Vertical);
                    if (content.RowStyles[1].Height != required) content.RowStyles[1].Height = required;
                    int top = area.Top + Math.Max(0, (area.Height - blockHeight) / 2);
                    for (int column = 0; column < footerButtons.Length; column++)
                    {
                        Control card = modules.GetControlFromPosition(0, 0);
                        if (card == null || card.Width <= 0) continue;
                        int row = column / columns, index = column % columns;
                        int count = Math.Min(columns, footerButtons.Length - row * columns);
                        int width = Math.Max(minimum, (area.Width - gap * (columns - 1)) / columns);
                        int remainder = Math.Max(0, area.Width - gap * (columns - 1) - width * columns);
                        int left = count == columns ? area.Left : area.Right - count * width - (count - 1) * gap;
                        footerButtons[column].SetBounds(left + index * (width + gap) + Math.Min(index, remainder), top + row * (height + gap),
                            width + (count == columns && index < remainder ? 1 : 0), height);
                    }
                }
                finally { layingOutFooter = false; }
            };
            footer.Layout += delegate { alignFooter(footer, EventArgs.Empty); };
            for (int column = 0; column < modules.ColumnCount; column++)
            {
                Control card = modules.GetControlFromPosition(column, 0);
                if (card == null) continue;
                card.LocationChanged += alignFooter;
                card.SizeChanged += alignFooter;
            }
            Shown += alignFooter;

            content.Controls.Add(footer, 0, 1);
            Root.Controls.Add(content, 0, 1);
            EnableCompactBanner(84, keepLogo:true);
            LimitContent(new Size(1260, 860));
            FormClosed += delegate { if (bundleSearch != null) bundleSearch.Cancel(); };
            SetTheme(Colors.Dark, false);
        }
        private const int ModuleRowHeight = 160;
        private Card ModuleCard(string title, string description, string action, EventHandler click)
        {
            var card = new Card { Dock = DockStyle.Fill, Padding = new Padding(18, 12, 18, 14), Margin = new Padding(5, 0, 5, 10) };
            var layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            // Compact heading/action rows leave two full description lines visible.
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            var heading = new InheritedThemeLabel { Text = title.ToUpperInvariant(), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty }; heading.Font = new Font("Segoe UI", 13, FontStyle.Bold); layout.Controls.Add(heading, 0, 0);
            var detail = new InheritedThemeLabel { Font = new Font(Font, Font.Style), Text = description.Replace("\r\n", " "), Tag = "muted", Dock = DockStyle.Fill, Margin = Padding.Empty }; detail.TextAlign = ContentAlignment.MiddleCenter; detail.AutoEllipsis = false; layout.Controls.Add(detail, 0, 1);
            BrandButton open = Button(action, true); open.LauncherAccent = true; open.Margin = new Padding(0, 0, 0, 0); open.Dock = DockStyle.None; open.Anchor = AnchorStyles.Bottom; open.Size = new Size(280, 50); open.Click += click;
            layout.Controls.Add(open, 0, 2);
            bool fitting = false;
            layout.Layout += delegate
            {
                if (fitting || layout.ClientSize.Width < 1 || layout.ClientSize.Height < 1) return;
                fitting = true;
                try { FitCardText(layout, heading, detail); }
                finally { fitting = false; }
            };
            layout.Layout+=delegate{int width=Math.Max(1,Math.Min((int)Math.Round(280F*open.Height/50F),layout.ClientSize.Width));if(open.Width!=width)open.Width=width;};
            card.Controls.Add(layout);
            TrackCardPointer(card, card, open);
            return card;
        }

        private void TrackCardPointer(Control element, Card card, BrandButton open)
        {
            element.Cursor = Cursors.Hand;
            Rectangle? clickArea = null;
            EventHandler enter = delegate { if (!IsTouchPointer()) PointAtCard(card); };
            element.MouseEnter += enter;
            element.MouseMove += (sender, e) =>
            {
                if (clickArea.HasValue && !clickArea.Value.Contains(e.Location)) clickArea = null;
                enter(sender, e);
            };
            element.MouseLeave += delegate
            {
                if (pointerCard == card && !card.RectangleToScreen(card.ClientRectangle).Contains(Cursor.Position))
                    PointAtCard(null);
            };
            element.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                clickArea = null;
                if (e.Button != MouseButtons.Left) return;
                if (element != open && e.Clicks == 1)
                {
                    Size drag = SystemInformation.DragSize;
                    clickArea = new Rectangle(e.X - drag.Width / 2, e.Y - drag.Height / 2, drag.Width, drag.Height);
                }
                if (IsTouchPointer()) pointerCard = null;
                if (pointerCard == card) return;
                SetCardAccent(card);
                cardPress.Stop();
                cardPress.Start();
            };
            if (element != open)
                element.MouseUp += delegate(object sender, MouseEventArgs e)
                {
                    bool activate = e.Button == MouseButtons.Left && clickArea.HasValue &&
                        clickArea.Value.Contains(e.Location) && element.ClientRectangle.Contains(e.Location);
                    clickArea = null;
                    if (activate) open.PerformClick();
                };
            foreach (Control child in element.Controls) TrackCardPointer(child, card, open);
        }

        private static bool IsTouchPointer() { return ServiceGrid.IsTouchMouse(GetMessageExtraInfo().ToInt64()); }

        private void PointAtCard(Card card)
        {
            var context = ManagerApplicationContext.ActiveContext;
            if (card != null && context != null && context.CurrentWindow != this) return;
            pointerCard = card;
            cardPress.Stop();
            SetCardAccent(card);
        }

        internal void ClearCardAccent() { PointAtCard(null); }

        private void SetCardAccent(Card card)
        {
            if (accentedCard == card) return;
            if (accentedCard != null) accentedCard.SetAccent(false);
            accentedCard = card;
            if (accentedCard != null) accentedCard.SetAccent(true);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            bool handled = base.ProcessDialogKey(keyData);
            var key = keyData & Keys.KeyCode;
            if (handled && (key == Keys.Tab || key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down))
            {
                pointerCard = null;
                cardPress.Stop();
                Control focus = ActiveControl;
                while (focus != null && !(focus is Card)) focus = focus.Parent;
                SetCardAccent(focus as Card);
            }
            return handled;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            ClearCardAccent();
            base.OnDeactivate(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (cardPress != null && !Disposing && !Visible) PointAtCard(null);
            base.OnVisibleChanged(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) cardPress.Dispose();
            base.Dispose(disposing);
        }
        private void FitCardText(TableLayoutPanel layout, Label heading, Label detail)
        {
            const TextFormatFlags format = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            int available = layout.ClientSize.Height - (int)layout.RowStyles[2].Height;
            if (available < 1) return;
            var bounds = new Size(layout.ClientSize.Width, Int32.MaxValue);
            for (int step = 0; step <= 5; step++)
            {
                using (var headingFont = new Font(Font.Name, 13F - step * .7F, FontStyle.Bold))
                using (var detailFont = new Font(Font.Name, Math.Max(8F, Font.SizeInPoints - step * .5F), FontStyle.Regular))
                {
                    int headingHeight = TextRenderer.MeasureText(heading.Text, headingFont, bounds, format).Height;
                    int detailHeight = TextRenderer.MeasureText(detail.Text, detailFont, bounds, format).Height;
                    if (headingHeight + detailHeight > available && step < 5) continue;
                    int rowHeight = Math.Max(1, Math.Min(available, (available + headingHeight - detailHeight) / 2));
                    if ((int)layout.RowStyles[0].Height != rowHeight) layout.RowStyles[0].Height = rowHeight;
                    SetCardFont(heading, headingFont);
                    SetCardFont(detail, detailFont);
                    return;
                }
            }
        }

        private static void SetCardFont(Label label, Font font)
        {
            if (label.Font.SizeInPoints == font.SizeInPoints) return;
            var previous = label.Font;
            label.Font = (Font)font.Clone();
            previous.Dispose();
        }

        internal Func<Form> RequestedModule { get; private set; }
        internal Type RequestedModuleType { get; private set; }

        private InitialSystemSettingsForm CreateInitialSettings()
        {
            return new InitialSystemSettingsForm(querySettings: querySettings, adminGuide: adminGuide,
                settingsSession: settingsSession);
        }

        private void BindAdminGuide(Card card, Control titleHost, Task<StartupSettingsSnapshot> startup)
        {
            Func<bool> visible = () => adminGuide.HasCue && Visible && ContainsFocus && Enabled &&
                WindowState != FormWindowState.Minimized;
            var animation = new AdminGuideAnimation(this, visible, () =>
            {
                card.Invalidate();
                titleHost.Invalidate(new Rectangle(0, 0, titleHost.Width / 3, titleHost.Height));
            });
            card.Adornment = e =>
            {
                if (adminGuide.HasCue)
                    AdminGuideDrawing.Outline(e.Graphics, card.ClientRectangle, Colors.Dark, animation.Seconds);
            };
            titleHost.Paint += (sender, e) =>
            {
                if (!adminGuide.HasCue || !card.IsHandleCreated) return;
                var tip = titleHost.PointToClient(card.PointToScreen(new Point(card.Width / 2, 0)));
                AdminGuideDrawing.Arrow(e.Graphics, tip.X, titleHost.Height - 2, titleHost.Height - 7, Colors.Dark, animation.Seconds);
            };
            Action changed = delegate
            {
                animation.Refresh();
                AdminSuccessSplash.ShowReward(this, adminGuide);
            };
            adminGuide.Changed += changed;
            Disposed += delegate { adminGuide.Changed -= changed; };
            Shown += async delegate { await adminGuide.Refresh(startup); };
            Activated += delegate { changed(); };
        }

        private CancellationTokenSource bundleSearch;

        private async void OpenBundleModule<T>(BundleSection section, Func<T> factory) where T : Form
        {
            var context = ManagerApplicationContext.ActiveContext;
            if (IsDisposed || (context != null && context.ActivateExisting(typeof(T)))) return;
            if (bundleSearch != null) bundleSearch.Cancel();
            var search = new CancellationTokenSource();
            bundleSearch = search;
            string root = null;
            try { root = await BundleChoiceDialog.Choose(this, Colors, section, search.Token); }
            catch (OperationCanceledException) { return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                if (bundleSearch == search) bundleSearch = null;
                search.Dispose();
            }
            if (IsDisposed || !Visible || (context != null && context.ExitConfirmed)) return;
            if (root != null) BundlePreferences.UseDiscoveredRoot(section, root);
            OpenModule(factory);
        }

        internal void OpenModule<T>(Func<T> factory) where T : Form
        {
            OpenModule(typeof(T), () => factory());
        }
        internal void OpenModule(Type type, Func<Form> factory)
        {
            if (bundleSearch != null) bundleSearch.Cancel();
            if (IsDisposed) return;
            var context = ManagerApplicationContext.ActiveContext;
            if (context != null) { context.OpenModule(type, factory); return; }
            if (RequestedModule != null) return;
            RequestedModuleType = type;
            RequestedModule = factory;
            Close();
            // A cancelled close must not retain a stale navigation request.
            if (!IsDisposed && Visible) RequestedModule = null;
        }
    }
}
