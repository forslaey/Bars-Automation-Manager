using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class DownloadAvailabilityTests
    {
        private static int checks;
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly int[] Dpis = { 96, 120, 144, 192 };
        private static readonly MethodInfo PaintCell = typeof(DataGridView).GetMethod("OnCellPainting", Hidden);

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                foreach (bool dark in new[] { false, true })
                {
                    foreach (int dpi in Dpis) CheckCross(dark, dpi);
                    CheckBundle(dark);
                    CheckDotNet(dark);
                    CheckModuleTables(dark);
                    CheckNewerVersion(dark);
                }
                Console.WriteLine("PASS: " + checks + " download availability, recheck, and theme assertions.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void CheckNewerVersion(bool dark)
        {
            var palette = ThemePalette.Create(dark);
            var check = new SoftwareCheck { Version = "2.0.0", State = LibraryState.Installed };
            foreach (bool internalPrograms in new[] { false, true })
            using (var form = new SoftwareManagerForm(true, _ => null, internalPrograms))
            {
                form.SetTheme(dark, false);
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var row = grid.Rows[0];
                var id = (string)row.Tag;
                var available = new SoftwarePackage { Id = id, Version = "1.9" };
                var type = typeof(SoftwareManagerForm);
                ((Dictionary<string, SoftwareCheck>)type.GetField("checks", Hidden).GetValue(form))[id] = check;
                ((Dictionary<string, SoftwarePackage>)type.GetField("packages", Hidden).GetValue(form))[id] = available;
                var style = type.GetMethod("StyleProgramStatus", Hidden);
                style.Invoke(form, new object[] { row });
                Check(row.DefaultCellStyle.BackColor == TableRowStatus.NewerBackground(dark) &&
                    row.DefaultCellStyle.SelectionBackColor != palette.RowSelection &&
                    row.Cells[2].Style.SelectionForeColor == TableRowStatus.Foreground(palette, RowStatusTone.Newer) &&
                    ((string)row.Cells[2].Value).Contains("В системе версия новее"), "Newer software uses the purple row in both states");
                available.Version = "2.0";
                style.Invoke(form, new object[] { row });
                Check(row.DefaultCellStyle.BackColor == TableRowStatus.Background(palette, RowStatusTone.Ready), "Equivalent software versions stay green");
                available.Version = "0.0";
                Check(!SoftwareManagerForm.InstalledAheadOfPackage(check, available), "Unknown installer version cannot trigger a downgrade indicator");
            }
            using (var form = new LibraryManagerForm(true))
            {
                form.SetTheme(dark, false);
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var package = LibraryCatalog.All().First();
                grid.Rows.Clear();
                var found = new LibraryCheck { Package = package, State = LibraryState.Installed, Relation = LibraryRelation.Newer };
                ((Dictionary<string, LibraryCheck>)typeof(LibraryManagerForm).GetField("checks", Hidden).GetValue(form))[package.Id] = found;
                var row = grid.Rows[grid.Rows.Add(false, package.Name)];
                row.Tag = package;
                typeof(LibraryManagerForm).GetMethod("StyleLibraryStatus", Hidden).Invoke(form, new object[] { row });
                Check(found.Caption == "В системе версия новее" && row.DefaultCellStyle.BackColor == TableRowStatus.NewerBackground(dark) &&
                    !row.DefaultCellStyle.SelectionBackColor.IsEmpty, "A newer library keeps its purple row under selection");
            }
        }

        private static void CheckBundle(bool dark)
        {
            var ready = new BundleDifferenceItem { Path = "_barsmanager/Framework.exe", State = "Проверено — файл на месте", Ready = true };
            var failed = new BundleDifferenceItem { Path = "Unreadable.exe", State = "Не удалось прочитать файл", Failed = true };
            var available = new BundleDifferenceItem { Path = "Available.exe", State = "Проверено — файл на месте", Ready = true };
            using (var form = new BundleDifferencesForm(new[] { ready, failed, available }, recheck: token =>
            {
                available.Ready = false;
                available.Allowed = true;
                available.State = "Отсутствует — скачать";
                return Task.FromResult(0);
            }))
            {
                form.SetTheme(dark, false);
                form.Show();
                Application.DoEvents();
                var palette = ThemePalette.Create(dark);
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var all = Button(form, "Выбрать всё");
                var clear = Button(form, "Снять выбор");
                Check(!all.Enabled && !clear.Enabled, "No available rows means no selection actions");
                using (var button = new Bitmap(all.Width, all.Height))
                {
                    all.DrawToBitmap(button, new Rectangle(0, 0, button.Width, button.Height));
                    Color top = button.GetPixel(10, 4), bottom = button.GetPixel(10, button.Height - 5);
                    Check(top.G > bottom.G && top.R >= 44 && top.R <= 50 && bottom.R >= 32 && bottom.R <= 37,
                        "Disabled bulk action paints the same muted gradient in both themes");
                }
                Check(Button(form, "Закрыть").Enabled, "An unchanged list can be closed");
                Check(grid.Rows[0].DefaultCellStyle.ForeColor.ToArgb() == palette.Muted.ToArgb(), "Ready rows are muted");
                Check(grid.Rows[0].DefaultCellStyle.BackColor == TableRowStatus.Background(palette, RowStatusTone.Unavailable), "A ready bundle row that cannot be selected uses the common red tint");
                Check(grid.Rows[1].DefaultCellStyle.BackColor == TableRowStatus.Background(palette, RowStatusTone.Unavailable) &&
                    grid.Rows[1].Cells[2].Style.SelectionForeColor == TableRowStatus.Foreground(palette, RowStatusTone.Unavailable),
                    "A failed bundle row uses the common red tint and stays prominent on selection");
                Check(HasCross(grid, 0, palette), "Ready bundle row is unavailable for selection and shows a red cross");
                Check(HasCross(grid, 1, palette), "Unavailable bundle row shows a red cross");
                Capture(form, "bundle", dark);
                Button(form, "Перепроверить файлы").PerformClick();
                Application.DoEvents();
                Check(all.Enabled && !clear.Enabled, "Recheck restores only applicable actions");
                Check(!HasCross(grid, 2, palette), "A row made selectable by recheck loses its red cross");
                all.PerformClick();
                Check(!all.Enabled && clear.Enabled && available.Selected && !ready.Selected && !failed.Selected, "Select all excludes finished and unavailable files");
                CheckTable(grid, 0, 2, dark, "Результат проверки комплекта");
                clear.PerformClick();
                Check(all.Enabled && !clear.Enabled && !available.Selected, "Clear only operates on marked rows");
            }
        }

        private static void CheckDotNet(bool dark)
        {
            using (var form = new DotNetUpdatesForm(() => null))
            {
                form.SetTheme(dark, false);
                form.Show();
                Application.DoEvents();
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var all = Button(form, "Выбрать всё");
                var download = Button(form, "Обновить выбранные");
                Check(!all.Enabled && !download.Enabled, "Unverified .NET rows cannot be selected");
                Check(Button(form, "Проверить версии в сети").Enabled, ".NET version check stays available");
                Check(!HasCross(grid, 0, ThemePalette.Create(dark)) && grid.Rows[0].DefaultCellStyle.BackColor.IsEmpty, "Before the network check, .NET rows have neutral styling");
                Capture(form, "dotnet-unchecked", dark);
                while (grid.Rows.Count > 3) grid.Rows.RemoveAt(grid.Rows.Count - 1);
                var ready = grid.Rows[0];
                var available = grid.Rows[1];
                var failed = grid.Rows[2];
                var type = typeof(DotNetUpdatesForm);
                var missing = (HashSet<string>)type.GetField("missing", Hidden).GetValue(form);
                missing.Remove(((DotNetUpdate)ready.Tag).Local.Id);
                ready.Cells[2].Value = ((DotNetUpdate)ready.Tag).Local.Version;
                var titles = grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Cells[1].Value)).ToArray();
                var heights = grid.Rows.Cast<DataGridViewRow>().Select(row => row.Height).ToArray();
                var results = grid.Rows.Cast<DataGridViewRow>().Select(row => new DotNetUpdate
                {
                    Local = ((DotNetUpdate)row.Tag).Local,
                    Version = row == ready ? ((DotNetUpdate)row.Tag).Local.Version : Increment(((DotNetUpdate)row.Tag).Local.Version),
                    Url = "https://builds.dotnet.microsoft.com/fixture.exe"
                }).ToArray();
                type.GetMethod("ApplyVersionResults", Hidden).Invoke(form, new object[] { results });
                Application.DoEvents();
                Check(titles.SequenceEqual(grid.Rows.Cast<DataGridViewRow>().Select(row => Convert.ToString(row.Cells[1].Value))) &&
                    heights.SequenceEqual(grid.Rows.Cast<DataGridViewRow>().Select(row => row.Height)) &&
                    ReferenceEquals(grid.Rows[0], ready), "Network results preserve titles, rows and heights");
                failed.Cells[4].Value = "Ошибка скачивания";
                var failures = (HashSet<string>)type.GetField("failedDownloads", Hidden).GetValue(form);
                failures.Add(((DotNetUpdate)failed.Tag).Local.Id);
                type.GetMethod("Decorate", Hidden).Invoke(form, null);
                type.GetMethod("UpdateButtons", Hidden).Invoke(form, null);
                var palette = ThemePalette.Create(dark);
                Check(ready.DefaultCellStyle.ForeColor.ToArgb() == palette.Muted.ToArgb(), "Current .NET installer is muted");
                Check(ready.DefaultCellStyle.BackColor == TableRowStatus.Background(palette, RowStatusTone.Unavailable) &&
                    ready.Cells[4].InheritedStyle.SelectionBackColor != palette.RowSelection &&
                    failed.DefaultCellStyle.BackColor == TableRowStatus.Background(palette, RowStatusTone.Unavailable) &&
                    failed.Cells[4].Style.SelectionForeColor == TableRowStatus.Foreground(palette, RowStatusTone.Unavailable),
                    ".NET current and unavailable rows are red, including under selection");
                Capture(form, "dotnet", dark);
                Check(all.Enabled && !download.Enabled, "Available .NET rows can be marked");
                all.PerformClick();
                Check(all.Text == "Снять выбор" && download.Enabled && !Convert.ToBoolean(ready.Cells[0].Value), "Only downloadable .NET rows are marked");
                CheckTable(grid, 0, 1, dark, "Обновление установщиков .NET");
                all.PerformClick();
                Check(!download.Enabled && all.Text == "Выбрать всё", "Clearing .NET selection disables download");
                Check(HasCross(grid, 0, palette), "Current .NET installer shows a red cross because there is nothing to select");
                Check(!HasCross(grid, 1, palette), "Available .NET update keeps its checkbox");
                Check(!HasCross(grid, 2, palette), "A failed transfer that can be retried keeps its checkbox");
                var unavailable = (DotNetUpdate)failed.Tag;
                unavailable.Version = unavailable.Local.Version;
                failures.Remove(unavailable.Local.Id);
                failed.Cells[3].Value = unavailable.Version;
                failed.Cells[4].Value = "Файл недоступен для скачивания";
                type.GetMethod("Decorate", Hidden).Invoke(form, null);
                type.GetMethod("UpdateButtons", Hidden).Invoke(form, null);
                Check(HasCross(grid, 2, palette), "Missing .NET installer with no remote update shows a red cross");
                Capture(form, "dotnet-unavailable", dark);
            }
        }

        private static void CheckModuleTables(bool dark)
        {
            foreach (bool services in new[] { false, true })
            {
                using (BarsPackagesForm form = services ? (BarsPackagesForm)new BarsServicesForm() : new BarsProgramsForm())
                {
                    form.SetTheme(dark, false);
                    var grid = Children(form).OfType<ServiceGrid>().Single();
                    var package = typeof(BarsPackagesForm).GetNestedType("Package", BindingFlags.NonPublic);
                    grid.Rows[grid.Rows.Add(false, "Недоступный пакет")].Tag = Activator.CreateInstance(package, true);
                    var available = Activator.CreateInstance(package, true);
                    package.GetField("Local", Hidden).SetValue(available, true);
                    grid.Rows[grid.Rows.Add(true, "Доступный пакет")].Tag = available;
                    grid.Rows[0].Cells[4].Tag = true;
                    typeof(BarsPackagesForm).GetMethod("StylePackageStatus", Hidden).Invoke(form, new[] { grid.Rows[0], grid.Rows[0].Tag });
                    CheckTable(grid, 0, 1, dark, services ? "Службы и агенты Барс" : "Программы Барс");
                    if (!services)
                    {
                        var androidPath = package.GetField("AndroidRelative", Hidden);
                        androidPath.SetValue(grid.Rows[0].Tag, "Unavailable.apk");
                        androidPath.SetValue(grid.Rows[1].Tag, "Available.apk");
                        CheckTable(grid, 0, 1, dark, "Приложения для Android");
                    }
                }

                using (var form = new SoftwareManagerForm(true, _ => null, services))
                {
                    form.SetTheme(dark, false);
                    var grid = Children(form).OfType<ServiceGrid>().Single();
                    var selectable = (HashSet<string>)typeof(SoftwareManagerForm).GetField("selectable", Hidden).GetValue(form);
                    var checks = (Dictionary<string, SoftwareCheck>)typeof(SoftwareManagerForm).GetField("checks", Hidden).GetValue(form);
                    var blocked = (string)grid.Rows[0].Tag;
                    checks[blocked] = new SoftwareCheck { Id = blocked, State = LibraryState.Missing };
                    selectable.Remove(blocked);
                    selectable.Add((string)grid.Rows[1].Tag);
                    grid.Rows[1].Cells[0].Value = true;
                    typeof(SoftwareManagerForm).GetMethod("StyleProgramStatus", Hidden).Invoke(form, new object[] { grid.Rows[0] });
                    CheckTable(grid, 0, 1, dark, services ? "Установка программ" : "Прикладные программы");
                }
            }

            using (var form = new LibraryManagerForm(true))
            {
                form.SetTheme(dark, false);
                var grid = Children(form).OfType<ServiceGrid>().Single();
                var fixtures = LibraryCatalog.All().Take(2).ToArray();
                var states = (Dictionary<string, LibraryCheck>)typeof(LibraryManagerForm).GetField("checks", Hidden).GetValue(form);
                grid.Rows.Clear();
                for (int i = 0; i < fixtures.Length; i++)
                {
                    var package = fixtures[i];
                    states[package.Id] = new LibraryCheck
                    {
                        Package = package,
                        State = i == 0 ? LibraryState.NotApplicable : LibraryState.Missing
                    };
                    grid.Rows[grid.Rows.Add(i != 0, package.Name)].Tag = package;
                }
                typeof(LibraryManagerForm).GetMethod("StyleLibraryStatus", Hidden).Invoke(form, new object[] { grid.Rows[0] });
                CheckTable(grid, 0, 1, dark, "Менеджер библиотек");
            }

            using (var form = new BundleSqlFoldersForm(new[] { "Unavailable", "Available" },
                new HashSet<string> { "Available" }))
                CheckPackagePicker(form, dark, "Наборы SQL в облаке");

            using (var form = new ToolsPickerForm(new[] { "Unavailable.zip", "Available.zip" }))
                CheckPackagePicker(form, dark, "Наборы для распаковки");

            using (var workspace = new ToolsWorkspaceGrid())
            {
                workspace.SetPalette(ThemePalette.Create(dark));
                workspace.LoadRows(new[]
                {
                    new ToolsWorkspaceGrid.LocalPackage { Name = "Unavailable.zip", Exists = true,
                        State = ToolArchives.ReadState.Unavailable, Executables = new string[0] },
                    new ToolsWorkspaceGrid.LocalPackage { Name = "Available.zip", Executables = new string[0] }
                }, new Dictionary<string, Tuple<string, bool, bool>>
                {
                    { "Available.zip", Tuple.Create("Яндекс Диск", false, true) }
                });
                CheckTable(workspace.Grid, 0, 1, dark, "Утилиты и прошивки");
            }
        }

        private static void CheckPackagePicker(BundleDifferencesForm form, bool dark, string module)
        {
            form.SetTheme(dark, false);
            var grid = Children(form).OfType<ServiceGrid>().Single();
            var unavailable = (BundleDifferenceItem)grid.Rows[0].Tag;
            unavailable.Allowed = false;
            unavailable.Selected = false;
            typeof(BundleDifferencesForm).GetMethod("StyleRow", Hidden).Invoke(form, new object[] { grid.Rows[0], unavailable });
            CheckTable(grid, 0, 1, dark, module);
        }

        private static void CheckTable(ServiceGrid grid, int unavailableRow, int checkedRow, bool dark, string module)
        {
            var palette = ThemePalette.Create(dark);
            var unavailable = grid.Rows[unavailableRow].DefaultCellStyle;
            Check(unavailable.BackColor == TableRowStatus.Background(palette, RowStatusTone.Unavailable) &&
                !unavailable.SelectionBackColor.IsEmpty && unavailable.SelectionBackColor != palette.RowSelection,
                module + ": unavailable row keeps distinct red backgrounds in normal and selected states");
            foreach (int dpi in Dpis)
            foreach (bool selected in new[] { false, true })
            {
                string scenario = module + ", " + (dark ? "dark" : "light") + ", " + dpi + " DPI" +
                    (selected ? ", selected row" : ", normal row");
                using (var cross = PaintChoice(grid, unavailableRow, palette, dpi, selected))
                using (var checkbox = PaintChoice(grid, checkedRow, palette, dpi, selected))
                {
                    Check(HasInk(cross, palette.Danger) && HasInk(cross, palette.UnavailableChoiceSurface),
                        scenario + ": cross uses the theme's glyph and square colors");
                    Check(HasInk(checkbox, palette.Accent) && HasInk(checkbox, palette.AccentText),
                        scenario + ": selected choice is painted as a checkbox");
                    Rectangle crossBox = MarkBounds(cross);
                    Rectangle checkboxBox = MarkBounds(checkbox);
                    Check(!crossBox.IsEmpty && crossBox == checkboxBox && Math.Abs(crossBox.Width - crossBox.Height) <= 1,
                        scenario + ": markers have equal square bounds and alignment (" + crossBox + " vs " + checkboxBox + ")");
                    int widestDifference = 0;
                    for (int y = crossBox.Top; y < crossBox.Bottom; y++)
                    {
                        var crossSpan = MarkSpan(cross, y, crossBox);
                        var checkboxSpan = MarkSpan(checkbox, y, checkboxBox);
                        widestDifference = Math.Max(widestDifference, Math.Max(
                            Math.Abs(crossSpan.X - checkboxSpan.X), Math.Abs(crossSpan.Y - checkboxSpan.Y)));
                    }
                    Check(widestDifference <= 1 && CornersAreRounded(cross, crossBox) && CornersAreRounded(checkbox, checkboxBox),
                        scenario + ": corresponding rounded outlines agree within one antialiased pixel (" + widestDifference + ")");
                }
            }
        }

        private static Bitmap PaintChoice(ServiceGrid grid, int rowIndex, ThemePalette palette, int dpi, bool selected)
        {
            float scale = dpi / 96F;
            var bounds = new Rectangle(0, 0, (int)Math.Round(grid.Columns[0].Width * scale),
                (int)Math.Round(Math.Max(grid.RowTemplate.Height, 28) * scale));
            var bitmap = new Bitmap(bounds.Width, bounds.Height);
            bitmap.SetResolution(dpi, dpi);
            var style = new DataGridViewCellStyle(grid.Rows[rowIndex].Cells[0].InheritedStyle)
            {
                BackColor = palette.Surface,
                SelectionBackColor = palette.RowSelection
            };
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(selected ? palette.RowSelection : palette.Surface);
                object value = grid.Rows[rowIndex].Cells[0].Value;
                var state = selected ? DataGridViewElementStates.Selected : DataGridViewElementStates.None;
                var args = new DataGridViewCellPaintingEventArgs(grid, graphics, bounds, bounds, rowIndex, 0,
                    state, value, value, String.Empty, style, grid.AdvancedCellBorderStyle,
                    DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                    DataGridViewPaintParts.ContentForeground);
                // In .NET Framework the public event-args constructor leaves the backing grid unset.
                typeof(DataGridViewCellPaintingEventArgs).GetField("dataGridView", Hidden).SetValue(args, grid);
                PaintCell.Invoke(grid, new object[] { args });
                Check(args.Handled, grid.Columns[0].Name + ": the table handles the choice cell painting");
            }
            return bitmap;
        }

        private static bool HasInk(Bitmap bitmap, Color ink)
        {
            for (int y = 2; y < bitmap.Height - 2; y++)
            for (int x = 2; x < bitmap.Width - 2; x++)
                if (bitmap.GetPixel(x, y).ToArgb() == ink.ToArgb()) return true;
            return false;
        }

        private static Rectangle MarkBounds(Bitmap bitmap)
        {
            int left = bitmap.Width, top = bitmap.Height, right = -1, bottom = -1;
            for (int y = 2; y < bitmap.Height - 2; y++)
            for (int x = 2; x < bitmap.Width - 2; x++)
            {
                if (!IsMarkPixel(bitmap, x, y)) continue;
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x); bottom = Math.Max(bottom, y);
            }
            return right < left ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        private static Point MarkSpan(Bitmap bitmap, int y, Rectangle bounds)
        {
            int left = bounds.Left, right = bounds.Right - 1;
            while (left < right && !IsMarkPixel(bitmap, left, y)) left++;
            while (right > left && !IsMarkPixel(bitmap, right, y)) right--;
            return new Point(left, right);
        }
        private static bool CornersAreRounded(Bitmap bitmap, Rectangle bounds)
        {
            return !IsMarkPixel(bitmap, bounds.Left, bounds.Top) &&
                !IsMarkPixel(bitmap, bounds.Right - 1, bounds.Top) &&
                !IsMarkPixel(bitmap, bounds.Left, bounds.Bottom - 1) &&
                !IsMarkPixel(bitmap, bounds.Right - 1, bounds.Bottom - 1);
        }

        private static bool IsMarkPixel(Bitmap bitmap, int x, int y)
        {
            Color pixel = bitmap.GetPixel(x, y), background = bitmap.GetPixel(2, 2);
            return Math.Abs(pixel.R - background.R) + Math.Abs(pixel.G - background.G) +
                Math.Abs(pixel.B - background.B) > 16;
        }

        private static void CheckCross(bool dark, int dpi)
        {
            var palette = ThemePalette.Create(dark);
            const int cellWidth = 64, cellHeight = 48;
            using (var bitmap = new Bitmap(2 * cellWidth, cellHeight))
            {
                bitmap.SetResolution(dpi, dpi);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(palette.RowSelection);
                    ChoiceMark.DrawUnavailable(graphics, new Rectangle(0, 0, cellWidth, cellHeight), palette);
                    ChoiceMark.DrawCell(graphics, new Rectangle(cellWidth, 0, cellWidth, cellHeight), palette, true);
                }
                int x = cellWidth / 2, y = cellHeight / 2;
                int offset = 3 * dpi / 96;
                Check(bitmap.GetPixel(x - offset, y - offset).ToArgb() == palette.Danger.ToArgb() &&
                      bitmap.GetPixel(x - offset, y + offset).ToArgb() == palette.Danger.ToArgb() &&
                      bitmap.GetPixel(x, y - offset).ToArgb() == palette.UnavailableChoiceSurface.ToArgb(),
                    "Unavailable marker draws two diagonals inside the themed square at " + dpi + " DPI");
                int edge = (int)Math.Round(18 * dpi / 96F) / 2;
                Check(bitmap.GetPixel(x + edge + 2, y).ToArgb() == palette.RowSelection.ToArgb() &&
                      bitmap.GetPixel(x + edge - 3, y).ToArgb() == palette.UnavailableChoiceSurface.ToArgb() &&
                      bitmap.GetPixel(cellWidth + x + edge + 2, y).ToArgb() == palette.RowSelection.ToArgb() &&
                      bitmap.GetPixel(cellWidth + x + edge - 3, y).ToArgb() == palette.Accent.ToArgb(),
                    "Cross and checkbox share their size and leave the selection background visible at " + dpi + " DPI");
            }
        }

        private static bool HasCross(ServiceGrid grid, int row, ThemePalette palette)
        {
            Rectangle cell = grid.GetCellDisplayRectangle(0, row, false);
            using (var bitmap = new Bitmap(grid.Width, grid.Height))
            {
                grid.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                int x = cell.Left + cell.Width / 2;
                int y = cell.Top + cell.Height / 2;
                int ink = 0, fill = 0;
                for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int color = bitmap.GetPixel(x + dx, y + dy).ToArgb();
                    if (color == palette.Danger.ToArgb()) ink++;
                    if (color == palette.UnavailableChoiceSurface.ToArgb()) fill++;
                }
                return ink >= 4 && fill >= 4;
            }
        }

        private static string Increment(string value)
        {
            var version = new Version(value.Split('-')[0]);
            return version.Major + "." + version.Minor + "." + (version.Build + 1);
        }

        private static IEnumerable<Control> Children(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control nested in Children(child)) yield return nested;
            }
        }

        private static BrandButton Button(Form form, string name)
        {
            return Children(form).OfType<BrandButton>().Single(button => button.Text == name);
        }

        private static void Check(bool state, string description)
        {
            if (!state) throw new InvalidOperationException(description);
            checks++;
        }

        private static void Capture(Form form, string name, bool dark)
        {
            if (Environment.GetEnvironmentVariable("BARS_CAPTURE_CHOICE_PREVIEW") != "1") return;
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    name + "-" + (dark ? "dark" : "light") + ".png"));
            }
        }
    }
}
