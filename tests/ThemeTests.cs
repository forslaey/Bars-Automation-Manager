using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    // All service data is injected. The test .exe fixture is inert text, never run.
    // No install/remove/start/stop/startup command or elevated process is invoked.
    internal static class ThemeTests
    {
        private const string LongServiceName = "BARS_TariffProcessor_Primary_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        private static int checks;
        private static int exitCode = 1;
        private static string fixtureRoot;
        private static string fixtureExe;
        private static string renderDirectory;

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0) renderDirectory = Path.GetFullPath(args[0]);
            fixtureRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "theme-data-" + Guid.NewGuid().ToString("N"));
            fixtureExe = Path.Combine(fixtureRoot, "BARS Service Example.exe");
            Directory.CreateDirectory(fixtureRoot);
            File.WriteAllText(fixtureExe, "Inert theme-test fixture. Never execute this text file.");
            try
            {
                using (Form host = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    Size = new Size(1, 1),
                    Opacity = 0
                })
                {
                    host.Shown += async delegate
                    {
                        try
                        {
                            await RunAllAsync();
                            Console.WriteLine("PASS: " + checks + " theme/layout assertions. Injected service data only; no service operation or elevated process launched.");
                            exitCode = 0;
                        }
                        catch (Exception ex) { Console.Error.WriteLine(ex); }
                        finally { host.Close(); }
                    };
                    Application.Run(host);
                }
            }
            finally
            {
                string allowedRoot = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string target = Path.GetFullPath(fixtureRoot);
                if (target.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(target).StartsWith("theme-data-", StringComparison.Ordinal) && Directory.Exists(target))
                    Directory.Delete(target, true);
            }
            return exitCode;
        }

        private static async Task RunAllAsync()
        {
            VerifySeaWave();
            VerifyReleaseNotes();
            VerifyPathSelection();
            using (MainForm form = NewForm(delegate { return SampleSnapshot(); }))
            {
                Assert(form.Text == "Менеджер служб", "Service manager window uses the module name");
                VerifyBranding(form);
                VerifyLogoVariantsAndPosition(form);
                VerifyFileSelectionCopy(form);
                VerifyFileSelectionLayout(form, "current system scale");
                VerifyFixedGrid(form);
                VerifyManagementControls(form);
                await InvokeAsync(form, "SetExecutableAsync", fixtureExe);
                Label multipleHint = Field<Label>(form, "hint");
                Assert(!multipleHint.Visible && Field<ToolTip>(form, "toolTips").GetToolTip(Field<Button>(form, "removeButton")).Contains("может удалить"),
                    "Multiple-registration warning is available on the removal button without restoring the removed line");
                VerifySelectedServiceControls(form);
                VerifyWrappedServiceText(form);
                foreach (bool dark in new bool[] { false, true })
                {
                    SetTheme(form, dark);
                    VerifyTheme(form, dark);
                    if (!String.IsNullOrEmpty(renderDirectory)) Render(form, dark);
                }
                Console.WriteLine("PASS: BARS resources, fixed grid, wrapped service names and both themes");
            }
            await VerifySemanticStatusAsync("error");
            await VerifySemanticStatusAsync("warning");
            await VerifySemanticStatusAsync("good");
            VerifyScaledFileSelectionLayout();
        }

        private static void VerifyPathSelection()
        {
            foreach (bool dark in new[] { false, true })
            using (var picker = new BrandPathDialog("Проверка пути", fixtureRoot, null, null, null, true, false, false))
            {
                picker.SetTheme(dark, false);
                picker.Show();
                Application.DoEvents();
                var path = (BrandTextBox)typeof(BrandPathDialog).GetField("path", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(picker);
                path.Focus();
                Application.DoEvents();
                Assert(path.Text.Length > 0 && path.SelectionLength == 0, "Opening the actual path dialog does not select the address");
                path.Select(0, 3);
                Assert(path.SelectionLength == 3, "User selection of the path remains available");
                picker.Close();
            }
        }

        private static void SaveReleaseNotesPreview(Form window, bool dark, string size)
        {
            using (var bitmap = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "release-notes-" + (dark ? "dark" : "light") + "-" + size + ".png"));
            }
        }

        private static void VerifyReleaseNotes()
        {
            var installed = typeof(AboutDialog).Assembly.GetName().Version;
            Assert(!String.IsNullOrWhiteSpace(ReleaseNotesWindow.InstalledNotes(installed)),
                "The installed version has embedded notes");
            Assert(ReleaseNotesWindow.InstalledNotes(new Version(1, 11, 7)).Length == 0,
                "Version lookup does not match a prefix of another version");
            foreach (bool dark in new[] { true, false })
            foreach (int count in new[] { 1, 2, 3, 4 })
            using (var font = new Font("Segoe UI", 10F))
            {
                string notes = "### Службы\n" + String.Join("\n", Enumerable.Range(1, count).Select(i =>
                    "- **Изменение " + i + ".** " + String.Join(" ", Enumerable.Repeat("Содержимое заметки выпуска.", 8)))) +
                    "\n### Интерфейс\n- **Окно.** Текст интерфейса.\n### Прочее\nОбщая запись сохранена.";
                using (var dialog = ManagerUpdates.CreateReleaseNotes(font, ThemePalette.Create(dark), installed, notes))
                {
                    dialog.Show();
                    Application.DoEvents();
                    var viewport = (ReleaseNotesWindow.ReleaseViewport)dialog.Controls.Find("ReleaseViewport", true).Single();
                    var cards = viewport.ActivePage.Controls.OfType<Card>().ToArray();
                    Assert(cards.Length == count, "Services tab shows the expected number of cards");
                    Assert(dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<TableLayoutPanel>()
                        .First().Controls.OfType<PictureBox>().Single().Image != null, "Ferris is embedded in both themes");
                    if (count >= 2)
                        Assert(cards[0].Top == cards[1].Top && cards[0].Right < cards[1].Left &&
                            Math.Abs(cards[0].Width - cards[1].Width) <= 1, "Two cards form an equal-width row");
                    if (count >= 2)
                    {
                        var normalSize = dialog.ClientSize;
                        dialog.ClientSize = new Size(viewport.DeviceDpi * 460 / 96, normalSize.Height);
                        Application.DoEvents();
                        Assert(cards.All(card => card.Left == 0 && card.Width == viewport.ActivePage.ClientSize.Width) &&
                            cards.Skip(1).Select((card, index) => card.Top > cards[index].Bottom).All(value => value),
                            "Narrow release notes stack all cards at full width");
                        if (count == 2) SaveReleaseNotesPreview(dialog, dark, "narrow");
                        dialog.ClientSize = normalSize;
                        Application.DoEvents();
                        Assert(cards[0].Top == cards[1].Top, "Widening restores the two-column view");
                        if (count == 2) SaveReleaseNotesPreview(dialog, dark, "wide");
                    }
                    if ((count & 1) == 1)
                        Assert(cards[count - 1].Left == 0 && Math.Abs(viewport.ActivePage.ClientSize.Width - cards[count - 1].Width) <= 2,
                            "The last unpaired card spans the viewport");
                    if (count == 4)
                        Assert(cards[2].Top == cards[3].Top && cards[2].Top > cards[0].Top &&
                            cards[2].Left == cards[0].Left && viewport.Maximum > 0, "Four cards wrap and can scroll");
                    Assert(cards[0].Controls[0].Text == "Изменение 1:" &&
                        cards.Last().Controls.OfType<Label>().Any(label => label.Text.Contains("Содержимое")), "Markdown text is preserved");
                    var scroll = (JournalScrollBar)dialog.Controls.Find("ReleaseScrollBar", true).Single();
                    Assert(scroll.TrackOnCanvas && scroll.Visible == (viewport.Maximum > 0),
                        "Release notes use the shared canvas scrollbar only when necessary");
                    if (count == 4)
                    {
                        var handlers = (List<TouchScrollSupport>)viewport.GetType().GetField("touchHandlers",
                            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(viewport);
                        var touch = handlers[0];
                        touch.Pan(new Point(0, 95), true, false);
                        touch.Pan(new Point(0, 45), false, true);
                        Assert(viewport.Position == Math.Min(50, viewport.Maximum), "Native touch pan moves the cards in pixel steps");
                        viewport.ScrollTo(0);
                        viewport.ScrollWheel(-120);
                        Assert(SystemInformation.MouseWheelScrollLines == 0 || viewport.Position > 0, "Mouse wheel scrolls the cards");
                    }
                    var interfaceTab = (BrandButton)dialog.Controls.Find("ReleaseTopic2", true).Single();
                    interfaceTab.PerformClick();
                    Application.DoEvents();
                    var one = viewport.ActivePage.Controls.OfType<Card>().Single();
                    Assert(one.Controls[0].Text == "Окно:" && viewport.Position == 0,
                        "Changing topic clears the previous scroll offset and shows the correct card");
                    var general = (BrandButton)dialog.Controls.Find("ReleaseTopic3", true).Single();
                    general.PerformClick();
                    Assert(viewport.ActivePage.Controls.OfType<Card>().Single().Controls.OfType<Label>().Any(label => label.Text == "Общая запись сохранена."),
                        "Unknown headings and unbulleted changes are available under General");
                    var services = (BrandButton)dialog.Controls.Find("ReleaseTopic0", true).Single();
                    services.PerformClick();
                    Assert(ReferenceEquals(cards[0], viewport.ActivePage.Controls[0]) && viewport.Position == 0,
                        "Returning to a section reuses card controls and starts at the top");
                    var closeButton = (BrandButton)dialog.CancelButton;
                    Assert(closeButton.Height >= ModuleNavigation.FooterButtonHeight && closeButton.Parent.Height > closeButton.Height,
                        "The standard button has breathing room in the footer");
                    Color fill, ink, edge;
                    Color? gradientEnd;
                    ((BrandButton)dialog.CancelButton).ResolveColors(out fill, out ink, out edge, out gradientEnd);
                    Assert(fill == Color.FromArgb(211, 69, 22) && ink == Color.White && gradientEnd == Color.FromArgb(184, 34, 0),
                        "Close uses the real Rust Orange palette");
                    dialog.Close();
                }
            }
            using (var owner = new AboutDialog(ThemePalette.Create(true), null))
            using (var timer = new Timer { Interval = 40 })
            {
                owner.Show();
                Application.DoEvents();
                bool opened = false;
                timer.Tick += delegate
                {
                    var notes = Application.OpenForms.OfType<ReleaseNotesWindow>().FirstOrDefault();
                    if (notes == null) return;
                    opened = notes.Text == "Список изменений" && notes.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<TableLayoutPanel>().First().Controls.OfType<Label>().Any(label => label.Text == "Версия менеджера: " + installed.ToString(3));
                    timer.Stop();
                    notes.Close();
                };
                timer.Start();
                var layout = owner.Controls.OfType<TableLayoutPanel>().Single();
                layout.Controls.OfType<LauncherTitleButton>().Single().PerformClick();
                timer.Stop();
                Assert(opened, "Clicking the version in About opens installed release notes");
                owner.Close();
            }
        }

        private static void VerifySeaWave()
        {
            string previews = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "previews");
            Directory.CreateDirectory(previews);
            foreach (bool dark in new[] { false, true })
            {
                var colors = ThemePalette.Create(dark);
                foreach (Color background in new[] { colors.Canvas, colors.Surface, colors.SurfaceAlt, colors.Selection })
                {
                    double first = Luminance(colors.SeaWave), second = Luminance(background);
                    Assert((Math.Max(first, second) + .05) / (Math.Min(first, second) + .05) >= 3,
                        "Interaction accent contrasts with the themed surface");
                }
                foreach (int dpi in new[] { 96, 120, 144, 192 })
                {
                    using (var frame = new Bitmap(100, 40))
                    {
                        frame.SetResolution(dpi, dpi);
                        using (var graphics = Graphics.FromImage(frame))
                        {
                            graphics.Clear(colors.SurfaceAlt);
                            ThemePalette.DrawInputFrame(graphics, frame.Size, colors.SeaWave);
                        }
                        int edge = colors.SeaWave.ToArgb();
                        Assert(frame.GetPixel(50, 0).ToArgb() == edge && frame.GetPixel(50, 39).ToArgb() == edge &&
                            frame.GetPixel(0, 20).ToArgb() == edge && frame.GetPixel(99, 20).ToArgb() == edge &&
                            frame.GetPixel(50, 1).ToArgb() != edge && frame.GetPixel(50, 38).ToArgb() != edge &&
                            frame.GetPixel(1, 20).ToArgb() != edge && frame.GetPixel(98, 20).ToArgb() != edge,
                            "Field outline stays one physical pixel at each DPI");
                    }
                }
                using (var form = new Form { Width = 430, Height = 290, BackColor = colors.Canvas, ShowInTaskbar = false })
                using (var card = new Card { Bounds = new Rectangle(12, 12, 360, 80), BackColor = colors.Surface, BorderColor = colors.Border })
                using (var action = new BrandButton { Text = "Открыть", Palette = colors, Bounds = new Rectangle(100, 12, 160, 38) })
                using (var editor = new BrandTextBox { Palette = colors, BackColor = colors.SurfaceAlt, ForeColor = colors.Text })
                using (var field = new PathFieldFrame(editor) { Bounds = new Rectangle(12, 100, 170, 32) })
                using (var source = new BrandComboBox { Palette = colors, DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(195, 101, 175, 30) })
                using (var grid = new ServiceGrid
                {
                    Bounds = new Rectangle(12, 142, 360, 85), RowHeadersVisible = false, MultiSelect = false,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect, ColumnHeadersVisible = false,
                    AllowUserToAddRows = false, BackgroundColor = colors.Surface
                })
                {
                    card.Controls.Add(action);
                    source.Items.Add("Локальная папка");
                    source.SelectedIndex = 0;
                    grid.DefaultCellStyle.BackColor = colors.Surface;
                    grid.DefaultCellStyle.SelectionBackColor = colors.RowSelection;
                    grid.DefaultCellStyle.ForeColor = colors.Text;
                    grid.DefaultCellStyle.SelectionForeColor = colors.Text;
                    grid.Columns.Add(new DataGridViewTextBoxColumn { AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
                    grid.Rows.Add("Первая строка");
                    grid.Rows.Add("Вторая строка");
                    form.Controls.AddRange(new Control[] { card, field, source, grid });
                    form.Show();
                    card.SetAccent(true);
                    Application.DoEvents();
                    Assert(PaintContains(card, colors.SeaWave, 0, 5) &&
                        PaintContains(card, colors.SeaWave, card.Height - 5, card.Height) &&
                        PaintContains(card, colors.SeaWave, card.Height / 2, card.Height / 2 + 1),
                        "The launcher card paints its border at the top, sides and bottom");
                    form.ActiveControl = editor;
                    Application.DoEvents();
                    Assert(PaintContains(field, colors.SeaWave, 0, 3), "The framed input paints a focus accent");
                    using (var preview = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
                        preview.Save(Path.Combine(previews, "sea-wave-controls-" + dark + ".png"));
                    }
                    card.SetAccent(false);
                    Assert(!PaintContains(card, colors.SeaWave, 0, card.Height),
                        "The inactive launcher card clears its accent border");
                    Assert(PaintContains(source, colors.SeaWave, 0, 1),
                        "The closed, unfocused source list already shows the brand border");
                    form.ActiveControl = source;
                    Application.DoEvents();
                    Assert(PaintContains(source, colors.SeaWave, 0, 3), "The closed source list paints a focus accent");
                    for (int step = 0; step < 8; step++)
                    {
                        int current = step % 2;
                        grid.CurrentCell = grid.Rows[current].Cells[0];
                        var selected = grid.GetRowDisplayRectangle(current, true);
                        var prior = grid.GetRowDisplayRectangle(1 - current, true);
                        Assert(PaintContains(grid, colors.SeaWave, selected.Top, selected.Bottom) &&
                            PaintContains(grid, colors.RowSelection, selected.Top, selected.Bottom),
                            "A rapid selection paints its marker and shared background on the next paint");
                        Assert(!PaintContains(grid, colors.SeaWave, prior.Top, prior.Bottom),
                            "The previous row clears its marker without waiting for animation");
                    }
                }
            }
        }

        private static bool PaintContains(Control control, Color color, int top, int bottom)
        {
            using (var image = new Bitmap(control.Width, control.Height))
            {
                control.DrawToBitmap(image, control.ClientRectangle);
                for (int y = top; y < Math.Min(bottom, image.Height); y++)
                    for (int x = 0; x < image.Width; x++)
                        if (image.GetPixel(x, y).ToArgb() == color.ToArgb()) return true;
            }
            return false;
        }

        private static MainForm NewForm(Func<ServiceSnapshot> reader)
        {
            MainForm form = new MainForm(null, false, reader);
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-20000, -20000);
            IntPtr handle = form.Handle;
            form.Show();
            form.PerformLayout(); Application.DoEvents();
            Application.DoEvents(); // Dispatch the posted Shown event before waiting for its injected refresh.
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (Field<bool>(form, "refreshing"))
            {
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("Initial injected catalog refresh did not complete within five seconds.");
                Application.DoEvents();
                System.Threading.Thread.Sleep(1);
            }
            Application.DoEvents();
            Field<System.Windows.Forms.Timer>(form, "timer").Stop();
            return form;
        }

        private static ServiceSnapshot SampleSnapshot()
        {
            return new ServiceSnapshot
            {
                Complete = true,
                Warning = "",
                Entries = new List<ServiceEntry>
                {
                    new ServiceEntry
                    {
                        Name = LongServiceName,
                        DisplayName = "BARS: обработка тарифов и перерасчёт начислений для объектов с расширенными индивидуальными условиями обслуживания",
                        BinaryPath = "\"" + fixtureExe + "\" --service",
                        State = "Running",
                        StartMode = "Auto",
                        DelayedAutoStart = true,
                        CanStop = true,
                        StartupKnown = true
                    },
                    new ServiceEntry
                    {
                        Name = "BARS_BackgroundWorker",
                        DisplayName = "BARS: фоновая обработка",
                        BinaryPath = "\"" + fixtureExe + "\" --worker",
                        State = "Stopped",
                        StartMode = "Manual",
                        StartupKnown = true
                    }
                }
            };
        }

        private static void VerifyBranding(MainForm form)
        {
            Assembly assembly = typeof(MainForm).Assembly;
            using (Stream logoStream = assembly.GetManifestResourceStream("BARS.Logo.png"))
                Assert(logoStream != null && logoStream.Length > 0, "BARS logo is embedded");
            using (Stream darkLogoStream = assembly.GetManifestResourceStream("BARS.Logo.Dark.png"))
                Assert(darkLogoStream != null && darkLogoStream.Length > 0, "BARS dark-theme logo is embedded");
            using (Stream iconStream = assembly.GetManifestResourceStream("BARS.Icon.ico"))
                Assert(iconStream != null && iconStream.Length > 0, "BARS application icon is embedded");
            PictureBox image = Field<PictureBox>(form, "brandImage");
            Assert(image.Image != null && image.Image.Width > 16 && image.Image.Height > 16, "Header displays a decoded BARS logo");
            Assert(image.SizeMode == PictureBoxSizeMode.Zoom, "BARS logo retains its proportions");
            if (image.Visible)
            {
                using (Graphics graphics = form.CreateGraphics())
                    Assert(image.Width >= Math.Ceiling(60F * graphics.DpiY / 96F * image.Image.Width / image.Image.Height)-1 && image.Height >= Math.Ceiling(60F * graphics.DpiY / 96F),
                        "Visible logo remains readable at current DPI (actual " + image.Width + " x " + image.Height + ")");
                VerifyFitsAncestors(image, "Header logo");
                Assert(image.Height <= image.Parent.ClientSize.Height * 0.95F, "Logo fits within header height with visible breathing room");
            }
            else Assert(form.ClientSize.Height * 96F / form.DeviceDpi < 770, "Only the compact service header hides the logo");
            Assert(image.BorderStyle == BorderStyle.None, "Logo has no picture frame");
            Assert(image.Cursor == Cursors.Hand, "Clickable logo uses a link cursor");
            for (Control parent = image.Parent; parent != null; parent = parent.Parent)
                Assert(!(parent is Card), "Logo is displayed directly without a card frame");
            Assert(form.Icon != null, "Form has an application icon");
            Button toggle = Field<Button>(form, "themeToggleButton");
            Assert(toggle is ThemeToggleButton, "Single theme selector is the custom toggle");
            VerifyFitsAncestors(toggle, "Single theme toggle");
            Assert(typeof(MainForm).GetField("themeLightButton", BindingFlags.Instance | BindingFlags.NonPublic) == null, "Old light-theme button was removed");
            Assert(typeof(MainForm).GetField("themeDarkButton", BindingFlags.Instance | BindingFlags.NonPublic) == null, "Old dark-theme button was removed");
            foreach (Control control in AllControls(form))
            {
                Assert(!(control is Label) || control.Text != "Службы под контролем", "Old header text has been replaced by branding");
                Assert(!(control is Label) || control.Text != "ОФОРМЛЕНИЕ", "Theme toggle needs no appearance caption");
            }
            MethodInfo buildLink = typeof(MainForm).GetMethod("BuildBrandLinkStartInfo", BindingFlags.Static | BindingFlags.NonPublic);
            Assert(buildLink != null, "Logo URL is constructed separately from launching the browser");
            ProcessStartInfo link = (ProcessStartInfo)buildLink.Invoke(null, null);
            Assert(link.FileName == "https://www.datakrat.ru/", "Logo link targets the requested Datakrat HTTPS URL");
            Assert(link.UseShellExecute && String.IsNullOrEmpty(link.Arguments), "Logo link uses the default browser without extra arguments");
        }

        private static void VerifyLogoVariantsAndPosition(MainForm form)
        {
            PictureBox image = Field<PictureBox>(form, "brandImage");
            SetTheme(form, false);
            VerifyTransparentCorners(image.Image, "Light logo");
            string lightPixels = HashPixels(image.Image);
            SetTheme(form, true);
            VerifyTransparentCorners(image.Image, "Dark logo");
            Assert(image is SnowBanner && HashPixels(image.Image) == lightPixels, "Seasonal banner keeps the same artwork in both themes");
            SetTheme(form, false);
            Assert(HashPixels(image.Image) == lightPixels, "Returning to light theme restores the original logo pixels");

            VerifyLogoCentered(form, "normal width");
            Size original = form.ClientSize;
            try
            {
                form.ClientSize = new Size(original.Width + 173, original.Height);
                form.PerformLayout(); Application.DoEvents();
                VerifyLogoCentered(form, "wider window");
                form.ClientSize = new Size(Math.Max(1, original.Width - 61), original.Height);
                form.PerformLayout(); Application.DoEvents();
                VerifyLogoCentered(form, "narrower window");
            }
            finally
            {
                form.ClientSize = original;
                form.PerformLayout(); Application.DoEvents();
            }
        }

        private static void VerifyLogoCentered(MainForm form, string description)
        {
            PictureBox image = Field<PictureBox>(form, "brandImage");
            if (!image.Visible) return;
            float center = image.Left + image.Width / 2F;
            for (Control parent = image.Parent; parent != null && parent != form; parent = parent.Parent)
                center += parent.Left;
            float expected = form.ClientSize.Width / 2F;
            Assert(Math.Abs(center - expected) <= 1F, "Logo is centered within one pixel of the whole window at " + description + " (" + center + " vs " + expected + ")");
        }

        private static void VerifyTransparentCorners(Image image, string description)
        {
            using (Bitmap bitmap = new Bitmap(image))
                Assert(bitmap.GetPixel(0, 0).A == 0 && bitmap.GetPixel(bitmap.Width - 1, 0).A == 0 &&
                    bitmap.GetPixel(0, bitmap.Height - 1).A == 0 && bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A == 0,
                    description + " has transparent corners instead of a rectangular background plate");
        }

        private static string HashPixels(Image image)
        {
            using (Bitmap bitmap = new Bitmap(image))
            using (SHA256 sha = SHA256.Create())
            {
                BitmapData data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] pixels = new byte[Math.Abs(data.Stride) * bitmap.Height];
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                    return Convert.ToBase64String(sha.ComputeHash(pixels));
                }
                finally { bitmap.UnlockBits(data); }
            }
        }

        private static void VerifyFileSelectionCopy(MainForm form)
        {
            Assert(Field<Button>(form, "chooseButton").Text == "Выбрать службу…", "File picker uses the requested service caption");
            FlushLabel fileTitle = Field<FlushLabel>(form, "fileTitle");
            Assert(fileTitle.Text == "Перетащи сюда .exe-файл службы BARS или выбери файл кнопкой.", "File drop zone uses the requested combined wording");
            var monitor = AllControls(form).OfType<BrandButton>().Single(button => button.Text == "Мониторинг служб");
            Assert(fileTitle.SingleLine && fileTitle.Parent == monitor.Parent &&
                ((TableLayoutPanel)fileTitle.Parent).GetRow(fileTitle) == ((TableLayoutPanel)monitor.Parent).GetRow(monitor),
                "Combined instruction stays on one line in the same row as Monitoring");
            int helpCount = 0;
            foreach (Control control in AllControls(form))
            {
                if (control is Label && control.Text.StartsWith("Или выбери файл кнопкой", StringComparison.Ordinal)) helpCount++;
                Assert(control.Text != "Права администратора Windows запросит при выполнении процедуры.", "Removed UAC hint is absent from the UI");
            }
            Assert(helpCount == 0, "File selection has no separate second help label");
            Label hint = Field<Label>(form, "hint");
            Assert(String.IsNullOrEmpty(hint.Text) || !hint.Visible, "Default service hint is empty or hidden");
        }

        private static void VerifyFileSelectionLayout(MainForm form, string scale)
        {
            TextBox path = Field<TextBox>(form, "pathBox");
            Control frame = Field<Control>(form, "pathField");
            Button choose = Field<Button>(form, "chooseButton");
            Assert(path.Parent == frame && frame.Parent == choose.Parent, "Path frame and picker share the same input row at " + scale);
            VerifyFitsAncestors(path, "Path input at " + scale);
            VerifyFitsAncestors(choose, "File-picker button at " + scale);
            VerifyFitsMargins(frame, "Path-frame margins at " + scale);
            VerifyFitsMargins(choose, "File-picker margins at " + scale);
            Assert(frame.Right + frame.Margin.Right <= choose.Left - choose.Margin.Left, "Path and picker do not overlap at " + scale);
            Assert(path.ReadOnly && !path.Multiline && path.BorderStyle == BorderStyle.None && path.AutoSize, "Path retains a native single-line edit at its normal height at " + scale);
            Assert(Math.Abs(path.Top - (frame.ClientSize.Height - path.Bottom)) <= 1, "Native text, caret and selection are vertically centered within the frame at " + scale);
            Assert(frame.Height == Field<ComboBox>(form, "startupCombo").Height, "Outer frame matches the startup-mode height at " + scale);
            path.SelectAll();
            Assert(path.SelectionLength == path.TextLength, "Native path selection remains functional at " + scale);
            int textHeight = TextRenderer.MeasureText(choose.Text, choose.Font,
                new Size(Math.Max(1, choose.ClientSize.Width - 16), Int32.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            Assert(textHeight <= choose.ClientSize.Height - 6, "File-picker text fits its button at " + scale);
            VerifyUnifiedLayout(form, scale);
        }

        private static void VerifyUnifiedLayout(MainForm form, string scale)
        {
            DataGridView grid = Field<DataGridView>(form, "servicesGrid");
            Label title = Field<Label>(form, "statusTitle"), detail = Field<Label>(form, "statusDetail");
            Assert(title.PointToScreen(Point.Empty).X == grid.PointToScreen(Point.Empty).X,
                "Summary aligns with the list without a left inset at " + scale);
            Assert(!detail.Visible, "Removed status detail remains hidden at " + scale);
            CheckBox refresh = Field<RefreshToggle>(form, "autoRefreshToggle");
            VerifyFitsAncestors(refresh, "Autorefresh toggle at " + scale);

            Control[] registration = { Field<Button>(form, "installButton"), Field<Button>(form, "removeButton"), Field<Button>(form, "installProfileButton"),
                Field<Button>(form, "refreshButton"), AllControls(form).OfType<BrandButton>().Single(button => button.Text == "Диагностика") };
            float center = registration[0].Top + registration[0].Height / 2F;
            foreach (Control control in registration)
            {
                Assert(Math.Abs(control.Top + control.Height / 2F - center) <= 1F, "Registration actions share a vertical center at " + scale);
                Assert(Math.Abs(control.Margin.Top - control.Margin.Bottom) <= 1, "Registration actions have symmetric vertical margins at " + scale);
            }
            Control[] management = { Field<Button>(form, "startButton"), Field<Button>(form, "stopButton"), Field<Button>(form, "collectLogsButton"),
                AllControls(form).OfType<BrandButton>().Single(button => button.Text == "Открыть службы"), Field<ComboBox>(form, "startupCombo") };
            center = management[0].PointToScreen(Point.Empty).Y + management[0].Height / 2F;
            foreach (Control control in management)
                Assert(Math.Abs(control.PointToScreen(Point.Empty).Y + control.Height / 2F - center) <= 1F, "Management controls share a vertical center at " + scale);
            PictureBox logo = Field<PictureBox>(form, "brandImage");
            Assert(Math.Abs(logo.Top + logo.Height / 2F - logo.Parent.ClientSize.Height / 2F) <= 1F, "Logo is centered vertically at " + scale);
        }

        private static void VerifyFitsMargins(Control child, string description)
        {
            Rectangle area = child.Bounds;
            area.X -= child.Margin.Left;
            area.Y -= child.Margin.Top;
            area.Width += child.Margin.Horizontal;
            area.Height += child.Margin.Vertical;
            Assert(child.Parent.ClientRectangle.Contains(area), description + " fit the input row");
        }

        private static void VerifyScaledFileSelectionLayout()
        {
            foreach (float targetScale in new float[] { 1F, 1.25F, 1.5F })
            {
                using (MainForm form = NewForm(delegate { return SampleSnapshot(); }))
                {
                    float systemScale;
                    using (Graphics graphics = form.CreateGraphics()) systemScale = graphics.DpiX / 96F;
                    // Simulates layout geometry at each scale; it does not change
                    // the monitor DPI or launch a process with a different DPI.
                    form.AutoScaleMode = AutoScaleMode.None;
                    form.MinimumSize = Size.Empty;
                    form.Scale(new SizeF(targetScale / systemScale, targetScale / systemScale));
                    form.PerformLayout(); Application.DoEvents();
                    VerifyFileSelectionLayout(form, "simulated " + (targetScale * 100F).ToString("0") + "%");
                    VerifyFitsAncestors(Field<Button>(form, "themeToggleButton"), "Theme toggle at simulated " + targetScale);
                    VerifyLogoCentered(form, "simulated " + (targetScale * 100F).ToString("0") + "%");
                }
            }
            Console.WriteLine("PASS: input controls fit and logo stays centered at simulated 100%, 125% and 150% layout geometry");
        }

        private static void VerifyFitsAncestors(Control child, string description)
        {
            Rectangle visible = child.Bounds;
            for (Control parent = child.Parent; parent != null; parent = parent.Parent)
            {
                Rectangle parentBounds = parent.ClientRectangle;
                Assert(parentBounds.Contains(visible), description + " stays inside " + parent.GetType().Name + " viewport (button " + visible + "; parent " + parentBounds + ")");
                visible.Offset(parent.Left, parent.Top);
            }
        }

        private static void VerifyFixedGrid(MainForm form)
        {
            DataGridView grid = Field<DataGridView>(form, "servicesGrid");
            Assert(grid.ReadOnly && !grid.AllowUserToAddRows && !grid.AllowUserToDeleteRows, "Service catalog is read-only");
            Assert(!grid.AllowUserToResizeColumns && !grid.AllowUserToResizeRows && !grid.AllowUserToOrderColumns, "Mouse cannot resize or rearrange table columns and rows");
            Assert(grid.ColumnHeadersHeightSizeMode == DataGridViewColumnHeadersHeightSizeMode.DisableResizing, "Column-header height cannot be dragged");
            Assert(grid.RowHeadersWidthSizeMode == DataGridViewRowHeadersWidthSizeMode.DisableResizing, "Row-header width cannot be dragged");
            Assert(grid.AutoSizeColumnsMode == DataGridViewAutoSizeColumnsMode.Fill, "Columns fill their fixed table area");
            Assert(grid.AutoSizeRowsMode == DataGridViewAutoSizeRowsMode.AllCells, "Rows grow automatically to show all text");
            Assert(grid.DefaultCellStyle.WrapMode == DataGridViewTriState.True, "Service cell text wraps");
            Assert(grid.ColumnHeadersDefaultCellStyle.WrapMode == DataGridViewTriState.True, "Column-header text wraps");
            Assert(!grid.EnableHeadersVisualStyles, "Both themes control header colors");
            Assert(grid.Columns.Count == 4, "Expected four service columns");
            string[] expectedHeaders = { "Название службы", "Системное имя службы", "Состояние", "Режим запуска" };
            for (int i = 0; i < grid.Columns.Count; i++)
            {
                DataGridViewColumn column = grid.Columns[i];
                Assert(column.HeaderText == expectedHeaders[i], "Requested service column " + i);
                Assert(column.Resizable == DataGridViewTriState.False, "Column " + i + " explicitly disables resizing");
                Assert(column.SortMode == DataGridViewColumnSortMode.NotSortable, "Column " + i + " has stable ordering");
                Assert(column.MinimumWidth >= 100, "Column " + i + " cannot collapse below a readable width");
            }
            foreach (Control control in AllControls(form))
                Assert(!(control is Splitter) && !(control is SplitContainer), "Service pane has no draggable splitter");
        }

        private static void VerifyManagementControls(MainForm form)
        {
            Button start = Field<Button>(form, "startButton");
            Button stop = Field<Button>(form, "stopButton");
            ComboBox startup = Field<ComboBox>(form, "startupCombo");
            Assert(!start.Enabled && !stop.Enabled && !startup.Enabled, "Management actions require a selected verified service");
            Assert(startup.DropDownStyle == ComboBoxStyle.DropDownList, "Startup mode is selected from supported values");
            Assert(startup.Items.Count == 4, "Four startup choices include delayed automatic start");
        }

        private static void VerifyWrappedServiceText(MainForm form)
        {
            DataGridView grid = Field<DataGridView>(form, "servicesGrid");
            form.PerformLayout(); Application.DoEvents();
            grid.AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCells);
            Assert(grid.Rows.Count == 2, "Injected matching services are rendered");
            Assert(Convert.ToString(grid.Rows[0].Cells[0].Value) == SampleSnapshot().Entries[0].DisplayName, "Long display name is preserved without truncating data");
            int shortHeight = grid.Rows[1].Height;
            Assert(grid.Rows[0].Height > shortHeight, "Long display name grows beyond a short row");
            Assert(grid.Rows[0].Height >= grid.Font.Height * 2 + grid.DefaultCellStyle.Padding.Vertical, "Long name occupies at least two readable lines");
            DataGridViewCell identity = grid.Rows[0].Cells[1];
            Assert(Convert.ToString(identity.Value) == LongServiceName, "Display wrapping preserves exact system service identity");
            string formatted = Convert.ToString(identity.FormattedValue);
            Assert(formatted.Replace("\r", "").Replace("\n", "") == LongServiceName, "Formatted system identity only adds line breaks");
            Assert(formatted.Contains("\n"), "Long unbroken system identity wraps explicitly");
            int availableWidth = identity.Size.Width - identity.InheritedStyle.Padding.Horizontal - 4;
            foreach (string line in formatted.Replace("\r", "").Split('\n'))
            {
                int measured = TextRenderer.MeasureText(line, identity.InheritedStyle.Font, new Size(Int32.MaxValue, Int32.MaxValue), TextFormatFlags.NoPrefix).Width;
                Assert(measured <= availableWidth, "Formatted system-name line fits its column without clipping (" + measured + " <= " + availableWidth + ")");
            }
            int lineCount = formatted.Split('\n').Length;
            Assert(grid.Rows[0].Height >= lineCount * grid.Font.Height + grid.DefaultCellStyle.Padding.Vertical, "Wrapped system-name row is tall enough for all lines");
        }

        private static void VerifySelectedServiceControls(MainForm form)
        {
            DataGridView grid = Field<DataGridView>(form, "servicesGrid");
            Button start = Field<Button>(form, "startButton");
            Button stop = Field<Button>(form, "stopButton");
            ComboBox startup = Field<ComboBox>(form, "startupCombo");
            grid.CurrentCell = grid.Rows[0].Cells[0];
            Invoke(form, "UpdateServiceControls");
            Assert(!start.Enabled && stop.Enabled, "Running selected service permits stop and prevents redundant start");
            Assert(startup.Enabled && startup.SelectedIndex == 1, "Selected running service exposes delayed automatic startup");
            grid.CurrentCell = grid.Rows[1].Cells[0];
            Invoke(form, "UpdateServiceControls");
            Assert(start.Enabled && !stop.Enabled, "Stopped selected service permits start and prevents redundant stop");
            Assert(startup.SelectedIndex == 2, "Selection change reflects that service's manual startup");
            grid.CurrentCell = grid.Rows[0].Cells[0];
            Assert(startup.SelectedIndex == 1, "Changing service displays its registered startup mode");
        }

        private static void VerifyTheme(MainForm form, bool dark)
        {
            ThemePalette p = Field<ThemePalette>(form, "palette");
            Assert(p.Dark == dark, "Requested theme is active");
            Assert(form.BackColor == p.Canvas && form.ForeColor == p.Text, "Window uses theme colors");
            ThemeToggleButton toggle = Field<ThemeToggleButton>(form, "themeToggleButton");
            Assert(toggle.Dark == dark, "Single theme toggle reflects the active theme");
            Assert(Object.ReferenceEquals(toggle.Palette, p), "Theme toggle receives the current palette");
            Assert(Field<PictureBox>(form, "brandImage").BackColor == p.Canvas, "Logo background matches the window canvas in the active theme");
            Contrast(p.Text, p.Canvas, "Main text on canvas");
            Contrast(p.Text, p.Surface, "Main text on card");
            Contrast(p.Muted, p.Canvas, "Secondary text on canvas");
            Contrast(p.Muted, p.Surface, "Secondary text on card");
            Contrast(p.Text, p.SurfaceAlt, "Header and input text");
            Contrast(p.Text, p.RowSelection, "Selected table text");
            Contrast(p.Muted, p.RowSelection, "Selected muted table text");
            Contrast(p.Danger, p.RowSelection, "Selected error table text");
            Contrast(p.AccentText, p.Accent, "Primary and selected-theme button text");
            Contrast(p.DisabledText, p.DisabledSurface, "Disabled action text");
            Contrast(p.Danger, p.Surface, "Destructive action and error text");
            Contrast(p.Warning, p.Surface, "Warning text");
            Contrast(p.Good, p.Surface, "Success text");
            DataGridView grid = Field<DataGridView>(form, "servicesGrid");
            Assert(grid.BackgroundColor == p.Surface, "Grid background follows theme");
            Contrast(grid.DefaultCellStyle.ForeColor, grid.DefaultCellStyle.BackColor, "Actual grid cell text");
            Contrast(grid.DefaultCellStyle.SelectionForeColor, grid.DefaultCellStyle.SelectionBackColor, "Actual grid selection text");
            Contrast(grid.ColumnHeadersDefaultCellStyle.ForeColor, grid.ColumnHeadersDefaultCellStyle.BackColor, "Actual grid header text");
            foreach (Control control in AllControls(form))
            {
                Label label = control as Label;
                if (label != null && !String.IsNullOrEmpty(label.Text))
                    Contrast(label.ForeColor, EffectiveBackground(label), "Label: " + label.Text.Substring(0, Math.Min(label.Text.Length, 36)));
                BrandButton button = control as BrandButton;
                if (button != null)
                {
                    Assert(Object.ReferenceEquals(button.Palette, p), "Owner-drawn button receives current palette");
                    Assert(button.Font.Name == "Segoe UI" && button.Font.Bold && Math.Abs(button.Font.SizeInPoints - 10F) < .1F,
                        "Service Manager uses the shared button font");
                    Color fill, text, edge;
                    Color? end;
                    button.ResolveColors(out fill, out text, out edge, out end);
                    Assert(!button.LauncherAccent && (!button.Enabled || !button.Primary || fill == BrandButton.SecondaryFill),
                        "Module actions never get the bright launcher fill");
                    if (end.HasValue) Contrast(text, end.Value, "Button gradient end: " + button.Text);
                    Contrast(text, fill, "Button: " + button.Text);
                }
            }
            TextBox path = Field<TextBox>(form, "pathBox");
            TextBox journal = Field<TextBox>(form, "log");
            Assert(path.ReadOnly && journal.ReadOnly, "Path and journal remain read-only");
            Contrast(path.ForeColor, path.BackColor, "Path input text");
            Contrast(journal.ForeColor, journal.BackColor, "Session journal text");
        }

        private static async Task VerifySemanticStatusAsync(string kind)
        {
            using (MainForm form = NewForm(delegate
            {
                if (kind == "error") throw new InvalidOperationException("Injected catalog error for theme verification");
                if (kind == "warning") return new ServiceSnapshot { Complete = false, Warning = "Injected partial catalog warning", Entries = new List<ServiceEntry>() };
                return SampleSnapshot();
            }))
            {
                await InvokeAsync(form, "SetExecutableAsync", fixtureExe);
                string status = Field<Label>(form, "statusTitle").Text;
                if (kind == "warning")
                {
                    Label warningHint = Field<Label>(form, "hint");
                    Assert(!warningHint.Visible && Field<TextBox>(form, "log").Text.Contains("Injected partial catalog warning"),
                        "Partial-catalog warning remains available in the journal without a lower caption");
                }
                foreach (bool dark in new bool[] { false, true, false })
                {
                    SetTheme(form, dark);
                    ThemePalette p = Field<ThemePalette>(form, "palette");
                    Label title = Field<Label>(form, "statusTitle");
                    Color expected = kind == "error" ? p.Danger : (kind == "warning" ? p.Warning : p.Good);
                    Assert(title.Text == status, "Switching theme preserves " + kind + " status message");
                    Assert(title.ForeColor == expected, "Switching theme preserves " + kind + " semantic color");
                    Contrast(title.ForeColor, EffectiveBackground(title), "Semantic " + kind + " status");
                }
            }
            Console.WriteLine("PASS: theme switching preserves " + kind + " status");
        }

        private static void Render(MainForm form, bool dark)
        {
            Directory.CreateDirectory(renderDirectory);
            bool wasVisible = form.Visible;
            if (!wasVisible) form.Show();
            Field<Timer>(form, "timer").Stop();
            Application.DoEvents();
            form.PerformLayout(); Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
            using (Bitmap full = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(full, new Rectangle(Point.Empty, full.Size));
                Point client = form.PointToScreen(Point.Empty);
                Rectangle crop = new Rectangle(client.X - form.Left, client.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height);
                using (Graphics g = Graphics.FromImage(bitmap))
                    g.DrawImage(full, new Rectangle(Point.Empty, bitmap.Size), crop, GraphicsUnit.Pixel);
                bitmap.Save(Path.Combine(renderDirectory, dark ? "theme-dark.png" : "theme-light.png"), ImageFormat.Png);
            }
            if (!wasVisible) form.Hide();
        }

        private static Color EffectiveBackground(Control control)
        {
            for (Control current = control; current != null; current = current.Parent)
                if (current.BackColor.A == 255) return current.BackColor;
            return Color.White;
        }

        private static IEnumerable<Control> AllControls(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in AllControls(child)) yield return descendant;
            }
        }

        private static void SetTheme(MainForm form, bool dark)
        {
            Invoke(form, "SetTheme", dark, false);
            form.PerformLayout(); Application.DoEvents();
        }

        private static object Invoke(MainForm form, string name, params object[] args)
        {
            MethodInfo method = typeof(MainForm).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException(typeof(MainForm).FullName, name);
            return method.Invoke(form, args);
        }

        private static Task InvokeAsync(MainForm form, string name, params object[] args)
        {
            return (Task)Invoke(form, name, args);
        }

        private static T Field<T>(MainForm form, string name)
        {
            FieldInfo field = typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(typeof(MainForm).FullName, name);
            return (T)field.GetValue(form);
        }

        private static void Contrast(Color text, Color background, string description)
        {
            double a = Luminance(text), b = Luminance(background);
            double ratio = (Math.Max(a, b) + 0.05D) / (Math.Min(a, b) + 0.05D);
            Assert(ratio >= 4.5D, description + " contrast " + ratio.ToString("0.00") + ":1 is at least 4.5:1");
        }

        private static double Luminance(Color color)
        {
            return 0.2126D * Linear(color.R) + 0.7152D * Linear(color.G) + 0.0722D * Linear(color.B);
        }

        private static double Linear(byte channel)
        {
            double value = channel / 255D;
            return value <= 0.04045D ? value / 12.92D : Math.Pow((value + 0.055D) / 1.055D, 2.4D);
        }

        private static void Assert(bool condition, string description)
        {
            checks++;
            if (!condition) throw new InvalidOperationException("FAIL: " + description);
        }
    }
}
