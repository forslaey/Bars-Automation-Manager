using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class TableIconsTests
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly MethodInfo PaintCell = typeof(DataGridView).GetMethod("OnCellPainting", Hidden);
        private static readonly FieldInfo PaintingGrid = typeof(DataGridViewCellPaintingEventArgs).GetField("dataGridView", Hidden);
        private static readonly int[] Dpis = { 96, 120, 144, 192 };
        private static int assertions;

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                CheckMappings();
                CheckVersionedTools();
                foreach (bool dark in new[] { false, true })
                {
                    CheckAtlas(dark);
                    CheckSoftware(dark, false);
                    CheckSoftware(dark, true);
                    CheckBars(dark, false);
                    CheckBars(dark, true);
                    CheckLibraries(dark);
                    CheckUpdates(dark);
                    CheckServices(dark);
                    CheckProgramLogs(dark);
                    CheckSql(dark);
                    CheckInitialSettings(dark);
                    CheckTools(dark);
                }
                Console.WriteLine("PASS: " + assertions + " table icon, alignment, and atlas assertions across two themes and four DPIs.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        private static void CheckMappings()
        {
            foreach (var app in SoftwareCatalog.Apps.Concat(SoftwareCatalog.ServiceApps))
                Check(TableIcons.Software(app.Id) != TableIcon.None, app.Name + " has an embedded icon");
            foreach (var package in LibraryCatalog.All().Where(p => p.Kind != LibraryKind.Composite))
                Check(TableIcons.Library(package) != TableIcon.None, package.Name + " has a family icon");
            Check(TableIcons.BarsPackage("Bars.CashDesk_v2.12.2.168.exe", false) == TableIcon.CashDesk &&
                TableIcons.BarsPackage("Bars.Cashdesk.CustomerDisplay_v2.12.3.170.exe", false) == TableIcon.CashDesk,
                "Same vendor artwork across version and shared CashDesk products");
            Check(TableIcons.BarsPackage("Bars.Lease.Reservation.Manager_v2.12.2.168.exe", false) == TableIcon.DataExchange,
                "Reservation and DataExchange share the vendor artwork");
            Check(TableIcons.BarsPackage("Any file.apk", true) == TableIcon.BarsLight, "All APKs use the light Bars mark");
        }

        private static void CheckVersionedTools()
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-tool-icons-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                WriteToolZip(root, "WinSCP-99.12.3.zip", "WinSCP old wrapper/WinSCP.exe", explorer);
                WriteToolZip(root, "Termite_42.7.7.zip", "Termite_42.7.7/Termite-v42.7.7.exe", explorer);
                WriteToolZip(root, "Future utility 90.1.zip", "App.exe", explorer);
                var packages = ToolsWorkspaceGrid.ReadPackages(root, new[] { "WinSCP-100.0.zip" },
                    System.Threading.CancellationToken.None).ToDictionary(package => package.Name);
                var winscp = packages["WinSCP-99.12.3.zip"];
                Check(winscp.Executables.SequenceEqual(new[] { "WinSCP old wrapper/WinSCP.exe" }) &&
                    winscp.PackageIcon != null, "A new WinSCP release keeps its actual shortcut target and extracts artwork");
                var termite = packages["Termite_42.7.7.zip"];
                Check(termite.Executables.SequenceEqual(new[] { "Termite-v42.7.7.exe" }) &&
                    termite.Artwork.ContainsKey(termite.Executables[0]), "Versioned Termite launchers and normalized artwork paths");
                Check(packages["Future utility 90.1.zip"].PackageIcon != null &&
                    packages["Future utility 90.1.zip"].Executables.Length == 0, "A new family with one EXE gets artwork");
                Check(!packages["WinSCP-100.0.zip"].Exists && TableIcons.ToolPackage("WinSCP-100.0.zip") == TableIcon.WinScp,
                    "A visible online-only release has family artwork before download");
                Check(ToolExecutableIcons.Preferred(new[] { "R-Tool_V2.9.4/R-Tool.exe", "R_Tool_V2.10.0/R-Tool.exe" }) ==
                    "R_Tool_V2.10.0/R-Tool.exe", "R-Tool chooses the package artwork by numeric version");
                foreach (bool dark in new[] { false, true })
                using (var workspace = new ToolsWorkspaceGrid { Size = new Size(920, 500) })
                using (var artwork = ToolExecutableIcons.Decode(winscp.PackageIcon))
                {
                    workspace.SetPalette(ThemePalette.Create(dark));
                    workspace.LoadRows(new[] { winscp }, new System.Collections.Generic.Dictionary<string, Tuple<string, bool, bool>>());
                    CheckCell(workspace.Grid, 0, 1, dark, TableIcon.WinScp, "Extracted WinSCP artwork", artwork);
                }

                string actual = Environment.GetEnvironmentVariable("BARS_TEST_TOOLS_FOLDER");
                if (!String.IsNullOrEmpty(actual))
                {
                    var observed = ToolsWorkspaceGrid.ReadPackages(actual, new string[0], System.Threading.CancellationToken.None);
                    foreach (var package in observed.Where(package => package.Executables.Length > 0))
                    {
                        Check(package.PackageIcon != null && package.Executables.All(package.Artwork.ContainsKey),
                            package.Name + " has artwork from all selectable EXEs");
                        Console.WriteLine("OK tool artwork: " + package.Name + " (" + package.Executables.Length + ")");
                    }
                    Check(observed.Any(package => package.Name.StartsWith("WinSCP", StringComparison.OrdinalIgnoreCase) &&
                        package.PackageIcon != null), "The current on-disk WinSCP package has extracted artwork");
                }
            }
            finally { Directory.Delete(root, true); }
        }

        private static void WriteToolZip(string root, string archive, string member, string source)
        {
            using (var file = File.Create(Path.Combine(root, archive)))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            using (var output = zip.CreateEntry(member).Open())
            using (var input = File.OpenRead(source))
                input.CopyTo(output);
        }

        private static void CheckAtlas(bool dark)
        {
            Color background = ThemePalette.Create(dark).Surface;
            foreach (int dpi in Dpis)
            foreach (TableIcon icon in Enum.GetValues(typeof(TableIcon)))
            {
                if (icon == TableIcon.None) continue;
                using (var bitmap = ImageAtDpi(dpi))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(background);
                    TableIcons.Draw(graphics, new Rectangle(Point.Empty, bitmap.Size), new Rectangle(Point.Empty, bitmap.Size), icon);
                    int left = (int)Math.Round(10 * dpi / 96F), size = (int)Math.Round(18 * dpi / 96F);
                    Check(HasInk(bitmap, background, new Rectangle(left, (bitmap.Height - size) / 2, size, size)),
                        icon + " remains visible at " + dpi + " dpi");
                    Check(!HasInk(bitmap, background, new Rectangle(0, 0, left, bitmap.Height)),
                        icon + " respects the gutter at " + dpi + " dpi");
                }
            }
        }

        private static void CheckSoftware(bool dark, bool additional)
        {
            using (var form = new SoftwareManagerForm(true, _ => null, additional))
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                var apps = additional ? SoftwareCatalog.ServiceApps : SoftwareCatalog.Apps;
                for (int i = 0; i < apps.Length; i++)
                    CheckCell(grid, i, 1, dark, TableIcons.Software(apps[i].Id), apps[i].Name);
                Capture(form, additional ? "additional-apps" : "applications", dark);
            }
        }

        private static void CheckBars(bool dark, bool services)
        {
            using (BarsPackagesForm form = services ? (BarsPackagesForm)new BarsServicesForm() : new BarsProgramsForm())
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                var package = typeof(BarsPackagesForm).GetNestedType("Package", BindingFlags.NonPublic);
                var group = typeof(BarsPackagesForm).GetNestedType("VersionGroup", BindingFlags.NonPublic);
                string name = services ? "DKLinkMark.zip" : "Bars.Video_v2.12.2.168.exe";
                var file = Activator.CreateInstance(package, true);
                package.GetField("Name", Hidden).SetValue(file, name);
                int fileIndex = grid.Rows.Add(false, name);
                grid.Rows[fileIndex].Tag = file;
                CheckCell(grid, fileIndex, 1, dark, services ? TableIcon.CommandPrompt : TableIcon.Video, name);
                if (services) return;

                var apk = Activator.CreateInstance(package, true);
                package.GetField("Name", Hidden).SetValue(apk, "BarsTerminal.apk");
                package.GetField("AndroidRelative", Hidden).SetValue(apk, "BarsTerminal.apk");
                int apkIndex = grid.Rows.Add(false, "BarsTerminal.apk");
                grid.Rows[apkIndex].Tag = apk;
                CheckCell(grid, apkIndex, 1, dark, TableIcon.BarsLight, "Android file");
                int groupIndex = grid.Rows.Add(false, "Выпуск 168");
                grid.Rows[groupIndex].Tag = Activator.CreateInstance(group, true);
                CheckCell(grid, groupIndex, 1, dark, TableIcon.None, "Group caption");
            }
        }

        private static void CheckLibraries(bool dark)
        {
            using (var form = new LibraryManagerForm(true))
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                foreach (var package in LibraryCatalog.All().GroupBy(TableIcons.Library).Select(items => items.First()))
                {
                    int index = grid.Rows.Add(false, package.Name);
                    grid.Rows[index].Tag = package;
                    CheckCell(grid, index, 1, dark, TableIcons.Library(package), package.Name);
                }
                Capture(form, "libraries", dark);
            }
        }

        private static void CheckUpdates(bool dark)
        {
            using (var form = new DotNetUpdatesForm(() => null))
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                foreach (var family in new[] { "Microsoft.NETCore.App", "Microsoft.AspNetCore.App" })
                {
                    var row = grid.Rows.Cast<DataGridViewRow>().First(r => ((DotNetUpdate)r.Tag).Local.RuntimeFamily == family);
                    CheckCell(grid, row.Index, 1, dark, TableIcons.Library(((DotNetUpdate)row.Tag).Local), family);
                }
            }
        }

        private static void CheckServices(bool dark)
        {
            using (var form = new MainForm(null, true))
            {
                form.SetTheme(dark, false);
                var grid = Children(form).OfType<ServiceGrid>().Single(item => item.Columns.Contains("DisplayName"));
                int index = grid.Rows.Add("DKLinkMark", "DKLinkMark", "Работает", "Автоматически");
                CheckCell(grid, index, 0, dark, TableIcon.CommandPrompt, "Windows service");
            }
        }

        private static void CheckProgramLogs(bool dark)
        {
            using (var form = new ApplicationLogsForm())
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                int cash = grid.Rows.Add("Bars.CashDesk", @"C:\Bars\CashDesk\Bars.CashDesk.exe");
                int video = grid.Rows.Add("Bars.Video_v2.12.2.168", @"C:\Bars\Bars.Video_v2.12.2.168.exe");
                int other = grid.Rows.Add("Bars.NewProduct", @"C:\Bars\Bars.NewProduct.exe");
                CheckCell(grid, cash, 0, dark, TableIcon.CashDesk, "CashDesk log");
                CheckCell(grid, video, 0, dark, TableIcon.Video, "Versioned Video log");
                CheckCell(grid, other, 0, dark, TableIcon.BarsLight, "Unmapped Bars log");
            }
        }

        private static void CheckSql(bool dark)
        {
            using (var form = new Form { ClientSize = new Size(920, 540) })
            using (var page = new SqlManagerPage(form, () => null, delegate { }, ThemePalette.Create(dark)))
            {
                form.Controls.Add(page);
                var grid = Grid(form);
                foreach (string version in new[] { "2019", "2022", "2025" })
                {
                    int row = grid.Rows.Add("Microsoft® SQL Server® " + version, "Установка", "Файл на месте");
                    CheckCell(grid, row, 0, dark, TableIcon.SqlServer, "SQL Server " + version);
                }
                int management = grid.Rows.Add("SQL Server Management Studio", "SSMS 22", "Файл на месте");
                CheckCell(grid, management, 0, dark, TableIcon.Ssms, "Management Studio 22");
            }
        }

        private static void CheckInitialSettings(bool dark)
        {
            using (var form = new InitialSystemSettingsForm(true))
            {
                form.SetTheme(dark, false);
                var grid = Grid(form);
                var expected = new[] { TableIcon.AdminShield, TableIcon.SmartScreen, TableIcon.Firewall,
                    TableIcon.PowerPlan, TableIcon.PasswordLock, TableIcon.ThisPc, TableIcon.AdminShield,
                    TableIcon.FolderPermissions, TableIcon.TouchKiosk };
                Check(grid.Rows.Count == expected.Length, "Every primary Windows setting has an icon");
                for (int i = 0; i < expected.Length; i++)
                    CheckCell(grid, i, 0, dark, expected[i], Convert.ToString(grid.Rows[i].Cells[0].Value));
                Capture(form, "primary-settings", dark);
            }
        }

        private static void CheckTools(bool dark)
        {
            using (var workspace = new ToolsWorkspaceGrid { Size = new Size(920, 500) })
            {
                workspace.SetPalette(ThemePalette.Create(dark));
                var catalog = new System.Collections.Generic.Dictionary<string, Tuple<string, bool, bool>>();
                var samples = new[]
                {
                    Tuple.Create("Fiddler.zip", TableIcon.Fiddler), Tuple.Create("fiLinn_V0.3.zip", TableIcon.FiLinn),
                    Tuple.Create("mfgtools.zip", TableIcon.MfgTools), Tuple.Create("Piglet_V0.12.zip", TableIcon.Piglet),
                    Tuple.Create("Termite.zip", TableIcon.Termite), Tuple.Create("TurboWriter V2.zip", TableIcon.TurboWriter),
                    Tuple.Create("WinSCP 6.6.2.zip", TableIcon.WinScp),
                    Tuple.Create("Резервное копирование БД Барса.zip", TableIcon.DatabaseBackup)
                };
                foreach (var sample in samples) catalog.Add(sample.Item1, Tuple.Create("Яндекс Диск", false, true));
                var packages = samples.Select(sample => new ToolsWorkspaceGrid.LocalPackage
                    { Name = sample.Item1, Executables = new string[0] }).ToList();
                packages.Add(new ToolsWorkspaceGrid.LocalPackage { Name = "R-Tool's.zip", Exists = true,
                    State = ToolArchives.ReadState.Ready, Executables = new[]
                    { "R-Tool_V0.15.12.31/R-Tool.exe", "R_Tool_V2.2.4.28/R-Tool.exe" } });
                workspace.LoadRows(packages.ToArray(), catalog);
                var grid = workspace.Grid;
                for (int i = 0; i < samples.Length; i++)
                    CheckCell(grid, i, 1, dark, samples[i].Item2, samples[i].Item1);
                CheckCell(grid, samples.Length, 1, dark, TableIcon.RTool, "R-Tool package");
                CheckCell(grid, samples.Length + 1, 1, dark, TableIcon.RTool, "R-Tool fallback before scanning artwork");
                CheckCell(grid, samples.Length + 2, 1, dark, TableIcon.RTool, "R-Tool 2.2.4.28");
            }
        }

        private static void CheckCell(DataGridView grid, int row, int column, bool dark, TableIcon icon, string label, Image artwork = null)
        {
            var palette = ThemePalette.Create(dark);
            foreach (int dpi in Dpis)
            foreach (bool selected in new[] { false, true })
            using (var actual = ImageAtDpi(dpi))
            using (var expected = ImageAtDpi(dpi))
            {
                var bounds = new Rectangle(Point.Empty, actual.Size);
                var background = selected ? palette.RowSelection : palette.Surface;
                Rectangle slot;
                using (var graphics = Graphics.FromImage(actual))
                {
                    graphics.Clear(background);
                    var style = new DataGridViewCellStyle(grid.Rows[row].Cells[column].InheritedStyle)
                    {
                        BackColor = palette.Surface, SelectionBackColor = palette.RowSelection
                    };
                    string value = Convert.ToString(grid.Rows[row].Cells[column].Value);
                    var state = selected ? DataGridViewElementStates.Selected : DataGridViewElementStates.None;
                    var args = new DataGridViewCellPaintingEventArgs(grid, graphics, bounds, bounds, row, column,
                        state, value, value, "", style, grid.AdvancedCellBorderStyle,
                        DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                        DataGridViewPaintParts.ContentForeground);
                    PaintingGrid.SetValue(args, grid);
                    PaintCell.Invoke(grid, new object[] { args });
                    Check(args.Handled == (icon != TableIcon.None), label + ": only file rows have custom name painting");
                    if (icon == TableIcon.None) continue;
                    Check(args.CellStyle.Padding.Left == (int)Math.Round(36 * dpi / 96F), label + ": text has the common gutter");
                    int size = (int)Math.Round(18 * dpi / 96F);
                    slot = new Rectangle((int)Math.Round(10 * dpi / 96F), (actual.Height - size) / 2, size, size);
                }
                using (var graphics = Graphics.FromImage(expected))
                {
                    graphics.Clear(background);
                    if (artwork == null) TableIcons.Draw(graphics, bounds, bounds, icon);
                    else
                    {
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                        graphics.DrawImage(artwork, slot, new Rectangle(Point.Empty, artwork.Size), GraphicsUnit.Pixel);
                    }
                }
                for (int y = slot.Top; y < slot.Bottom; y++)
                for (int x = slot.Left; x < slot.Right; x++)
                    if (actual.GetPixel(x, y).ToArgb() != expected.GetPixel(x, y).ToArgb())
                        throw new InvalidOperationException(label + ": icon differs in the rendered table at " + dpi + " dpi.");
                assertions++;
            }
        }

        private static Bitmap ImageAtDpi(int dpi)
        {
            var bitmap = new Bitmap(500, (int)Math.Round(34 * dpi / 96F), PixelFormat.Format32bppArgb);
            bitmap.SetResolution(dpi, dpi);
            return bitmap;
        }

        private static bool HasInk(Bitmap bitmap, Color background, Rectangle bounds)
        {
            for (int y = bounds.Top; y < bounds.Bottom; y++)
            for (int x = bounds.Left; x < bounds.Right; x++)
                if (bitmap.GetPixel(x, y).ToArgb() != background.ToArgb()) return true;
            return false;
        }

        private static DataGridView Grid(Form form) { return Children(form).OfType<ServiceGrid>().Single(); }

        private static System.Collections.Generic.IEnumerable<Control> Children(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control item in Children(child)) yield return item;
            }
        }

        private static void Capture(Form form, string name, bool dark)
        {
            if (Environment.GetEnvironmentVariable("BARS_CAPTURE_TABLE_ICON_PREVIEWS") != "1") return;
            form.Show();
            Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + (dark ? "-dark.png" : "-light.png")));
            }
        }

        private static void Check(bool state, string description)
        {
            if (!state) throw new InvalidOperationException(description);
            assertions++;
        }
    }
}

