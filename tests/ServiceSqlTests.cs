using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class ServiceSqlTests
    {
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        private const string Integrated = "Server=PLACEHOLDER;Database=master;Integrated Security=true;TrustServerCertificate=true";
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-service-sql-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                if (args.Contains("--sql-only")) { Live(); return 0; }
                Application.EnableVisualStyles();
                if (args.Contains("--preview-only")) { PreviewPair(root); return 0; }
                if (args.Length == 2 && args[0] == "--native-ui") { NativeUi(root, UInt32.Parse(args[1])); return 0; }
                ChoiceLists();
                DataTests(root);
                SupplementalTests(root);
                foreach (bool dark in new[] { false, true })
                {
                    DialogTest(root, dark);
                    Layout(root, dark);
                    CatalogEntry(root, dark);
                }
                ManagerEntry(root);
                if (args.Contains("--live")) Live();
                return 0;
            }
            catch (Exception error) { Console.WriteLine(error); return 1; }
            finally { Directory.Delete(root, true); }
        }

        private static void NativeUi(string root, uint dpi)
        {
            string tag = Environment.GetEnvironmentVariable("BARS_DPI_LABEL") ?? "dpi-" + dpi;
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            string singleRoot = Path.Combine(root, "single");
            Write(singleRoot, "appsettings.json", json.Serialize(new Dictionary<string, object>
            {
                { "BarsDbConnectionString", @"Server=PAVEL\SQLSERVER;Database=BarsMain;User ID=fixture;Password=fixture" }
            }));
            string single = Path.Combine(singleRoot, "Bars.PaymentProcessing.Service.exe");
            string pair = Path.Combine(root, "Bars.Access.Service.exe");
            Write(root, @"configs\appsettings.Production.json", json.Serialize(new Dictionary<string, object>
            {
                { "BarsDbConnectionString", @"Server=PAVEL\SQLSERVER;Database=BarsMain;User ID=fixture;Password=fixture" },
                { "ConnectionString", @"Server=FIXTURE\SQLSERVER;Database=BS2;User ID=fixture;Password=fixture" },
                { "EnableAutoCreateDb", true }
            }));
            foreach (bool dark in new[] { false, true })
            {
                var palette = ThemePalette.Create(dark);
                string theme = dark ? "dark" : "light";
                var profile = ServiceInstallProfile.Default(single);
                profile.Mode = ServiceInstallMode.ManagedDotNet;
                profile.Account = InstallAccountKind.User;
                profile.UserName = Environment.MachineName + Path.DirectorySeparatorChar + Environment.UserName;
                using (var dialog = new ServiceAccountDialog(palette, profile, false))
                {
                    ShowAtNativeDpi(dialog, dpi);
                    var notes = Descendants(dialog).OfType<FlushLabel>().Where(label => label.Text.Contains("мастер-пароль") ||
                        label.Text.Contains("под которой будет работать") || label.Text.StartsWith("Сохраняются настройки")).ToArray();
                    Assert(notes.Length == 3, "Missing service account notes");
                    var viewport = Descendants(dialog).OfType<FillContentPanel>().Single();
                    var formRows = viewport.Controls.OfType<TableLayoutPanel>().Single();
                    Assert(Math.Abs(formRows.Padding.Left - 24 * dpi / 96.0) <= 1,
                        "Account dialog padding must scale once at DPI " + dpi + ", actual " + formRows.Padding.Left);
                    var client = dialog.RectangleToScreen(dialog.ClientRectangle);
                    foreach (var button in Descendants(dialog).OfType<BrandButton>().Where(action => action.Text == "Сохранить" || action.Text == "Отмена"))
                        Assert(client.Contains(button.RectangleToScreen(button.ClientRectangle)) && button.Height >= 39 * dpi / 96.0,
                            "Account footer clips or shrinks at DPI " + dpi);
                    Capture(dialog, Path.Combine(Environment.CurrentDirectory, tag + "-account-" + theme + ".png"));
                    foreach (var note in notes)
                    {
                        viewport.RevealContent(note);
                        Application.DoEvents();
                        using (var graphics = note.CreateGraphics())
                        {
                            int height = TextRenderer.MeasureText(graphics, note.Text, note.Font, new Size(note.Width, Int32.MaxValue),
                                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;
                            var visible = viewport.RectangleToScreen(viewport.ClientRectangle);
                            var text = note.RectangleToScreen(new Rectangle(0, 0, Math.Max(1, note.Width - 2), height));
                            Assert(height <= note.Height && visible.Contains(text),
                                "Service-account note at DPI " + dpi + ", " + note.Text + ", ink=" + text +
                                ", labelHeight=" + note.Height + ", viewport=" + visible);
                        }
                    }
                    dialog.Close();
                }
                foreach (string exe in new[] { single, pair })
                using (var dialog = new ServiceSqlDialog(palette, BrandAssets.LoadIcon(), exe, ServiceSqlConfiguration.Open(exe)))
                {
                    ShowAtNativeDpi(dialog, dpi);
                    var viewport = Descendants(dialog).OfType<FillContentPanel>().Single();
                    Point initialScroll = viewport.AutoScrollPosition;
                    var firstField = Control<SqlChoiceField>(dialog, "ServiceSqlServer0");
                    var firstInput = firstField.Controls.OfType<TextBox>().Single();
                    Assert(viewport.RectangleToScreen(viewport.ClientRectangle).Contains(firstInput.RectangleToScreen(firstInput.ClientRectangle)),
                        "The first SQL input must be fully visible before scrolling at DPI " + dpi);
                    foreach (var field in Descendants(dialog).OfType<SqlChoiceField>())
                    {
                        viewport.ScrollControlIntoView(field);
                        Application.DoEvents();
                        var input = field.Controls.OfType<TextBox>().Single();
                        using (var graphics = input.CreateGraphics())
                            Assert(TextRenderer.MeasureText(graphics, input.Text, input.Font, Size.Empty,
                                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width <= input.Width,
                                "An SQL name is clipped at native DPI " + dpi + ", " + field.Name + ", input " + input.Width);
                    }
                    foreach (var action in Descendants(dialog).OfType<BrandButton>().Where(button => button.Name.StartsWith("ServiceSqlFind") || button.Name.StartsWith("ServiceSqlList")))
                        using (var graphics = action.CreateGraphics())
                            Assert(action.MeasureCaptionHeight(graphics) <= action.Height, "Search control caption is clipped");
                    viewport.AutoScrollPosition = new Point(-initialScroll.X, -initialScroll.Y);
                    Capture(dialog, Path.Combine(Environment.CurrentDirectory, tag + (exe == single ? "-sql-single-" : "-sql-pair-") + theme + ".png"));
                    dialog.Close();
                }
            }
            Console.WriteLine("PASS 6 native UI cases. DPI=" + dpi + ", screen=" + Screen.PrimaryScreen.Bounds.Size);
        }

        private static void ShowAtNativeDpi(Form dialog, uint expected)
        {
            dialog.Show();
            Application.DoEvents();
            WindowPlacement.Constrain(dialog);
            for (int i = 0; i < 10; i++) Application.DoEvents();
            uint actual = GetDpiForWindow(dialog.Handle);
            Assert(actual == expected, "Unexpected HWND DPI " + actual + " (expected " + expected + ") for " + dialog.Text);
        }

        private static void ChoiceLists()
        {
            var colors = ThemePalette.Create(false);
            using (var server = new SqlChoiceField(colors, liveItems: true))
            using (var database = new SqlChoiceField(colors))
            {
                server.Fill(new[] { " PAVEL\\SQLSERVER", "pavel\\sqlserver" });
                server.Append("PAVEL\\sqlserver");
                server.Append("OTHER");
                var serverItems = server.Controls.OfType<BrandComboBox>().Single().Items.Cast<string>();
                Assert(serverItems.SequenceEqual(new[] { "PAVEL\\SQLSERVER", "OTHER" }), "SQL server choices contain duplicates");
                database.Fill(new[] { "Main", "main" });
                var databaseItems = database.Controls.OfType<BrandComboBox>().Single().Items.Cast<string>();
                Assert(databaseItems.SequenceEqual(new[] { "Main", "main" }), "The database list merged distinct names");
            }
        }

        private static string Write(string folder, string relative, string data)
        {
            string path = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, data, new UTF8Encoding(true));
            return path;
        }

        private static SqlConnectionStringBuilder[] Change(ServiceSqlConfiguration config)
        {
            return config.Targets.Select((target, index) => new SqlConnectionStringBuilder(target.Settings.ConnectionString)
                { DataSource = "sql-test-" + index, InitialCatalog = index == 0 ? "Bars_RoundTrip" : "Agent_RoundTrip" }).ToArray();
        }

        private static void DataTests(string root)
        {
            foreach (string exe in new[] { "Bars.MobileService.exe", "Bars.Mobile.CashDesk.Service.exe", "Bars.Access.Service.exe",
                "Bars.AccessControllers.Agent.Service.exe", "Bars.WebStore.Service.exe" })
            {
                string folder = Path.Combine(root, exe);
                bool mobile = exe.IndexOf("Mobile", StringComparison.Ordinal) >= 0;
                bool webStore = exe.IndexOf("WebStore", StringComparison.Ordinal) >= 0;
                string path = Write(folder, mobile ? "Config.xml" : webStore ? "Bars.WebStore.Service.config.json"
                    : @"configs\appsettings.Production.json", mobile
                    ? "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Config><!-- intact --><Connection>" + Integrated + "</Connection><Port>5580</Port></Config>"
                    : "{\r\n  // intact\r\n  \"" + (webStore ? "SkiBars2DbConnectionString" : "BarsDbConnectionString") +
                      "\": \"" + Integrated + "\",\r\n  \"" + (webStore ? "WebStoreDbConnectionString" : "ConnectionString") +
                      "\": \"" + Integrated + "\",\r\n  \"other\": {\"ConnectionString\": \"nested\"},\r\n}");
                byte[] original = File.ReadAllBytes(path);
                string executable = Path.Combine(folder, exe);
                var config = ServiceSqlConfiguration.Open(executable);
                Assert(config.Targets.Length == (mobile ? 1 : 2), exe + " number of SQL roles");
                Assert(!config.CanRollback, "Fresh config should not have a previous copy");
                config.Save(Change(config));
                var reopened = ServiceSqlConfiguration.Open(executable);
                Assert(reopened.Targets[0].Settings.InitialCatalog == "Bars_RoundTrip", exe + " primary catalog");
                Assert(reopened.CanRollback, exe + " persistent rollback");
                Assert(reopened.Targets[0].Settings.TrustServerCertificate, exe + " preserved option");
                if (!mobile) Assert(reopened.Targets[1].Settings.DataSource == "sql-test-1" &&
                    reopened.Targets[1].Settings.InitialCatalog == "Agent_RoundTrip", exe + " independent secondary");
                string updated = File.ReadAllText(path);
                Assert(updated.Contains("intact") && (mobile ? updated.Contains("<Port>5580</Port>") : updated.Contains("\"nested\"")),
                    exe + " unrelated XML/JSON content changed");
                reopened.Save(Change(reopened));
                reopened.Rollback();
                Assert(original.SequenceEqual(File.ReadAllBytes(path)) && !reopened.CanRollback, exe + " byte-for-byte rollback");
                File.AppendAllText(path, Environment.NewLine);
                bool blocked = false;
                try { reopened.Save(Change(reopened)); } catch (IOException) { blocked = true; }
                Assert(blocked, exe + " external edit was overwritten");
            }
            string freshRoot = Path.Combine(root, "first-agent");
            string defaults = Write(freshRoot, @"defaults\configs\appsettings.Production.json",
                "{\"BarsDbConnectionString\":\"" + Integrated + "\",\"EnableAutoCreateDb\":true}");
            byte[] template = File.ReadAllBytes(defaults);
            var fresh = ServiceSqlConfiguration.Open(Path.Combine(freshRoot, "Bars.AccessControllers.Agent.Service.exe"));
            Assert(fresh.Targets[1].Settings.InitialCatalog == "BS2" &&
                fresh.Targets[1].Missing == ServiceSqlConfiguration.MissingDatabase.CreateOnAgentStart, "Fresh agent default catalog");
            fresh.Save(Change(fresh));
            Assert(File.Exists(fresh.Path) && fresh.CanRollback && template.SequenceEqual(File.ReadAllBytes(defaults)),
                "Fresh override or template preservation");
            fresh.Rollback();
            Assert(!File.Exists(fresh.Path) && !fresh.CanRollback, "Rollback of new override");

            string externalRoot = Path.Combine(root, "bars3");
            Write(externalRoot, @"configs\appsettings.Production.json",
                "{\"UseBars3\":true,\"ConnectionString\":\"" + Integrated + "\",\"EnableAutoCreateDb\":false}");
            var bars3 = ServiceSqlConfiguration.Open(Path.Combine(externalRoot, "Bars.Access.Service.exe"));
            Assert(bars3.Targets.Length == 1 && bars3.Targets[0].Missing == ServiceSqlConfiguration.MissingDatabase.Block &&
                bars3.Targets[0].Key == "ConnectionString", "Bars 3 roles");
            Write(externalRoot, @"configs\appsettings.Production.json",
                "{\"ConnectionString\":\"Host=localhost;Username=fixture;Database=agent\"}");
            bool rejected = false;
            try { ServiceSqlConfiguration.Open(Path.Combine(externalRoot, "Bars.Access.Service.exe")); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected, "PostgreSQL must never be treated as SQL Server");
            Console.WriteLine("PASS all five profiles, preserved fields and comments, exact rollback, missing overrides and external edits");
        }

        private static void SupplementalTests(string root)
        {
            string path = Path.Combine(root, "Bars.PlaceSelection.Service.exe");
            string xml = "<configuration><!-- keep --><connectionStrings>" +
                "<add name=\"Sql2005\" connectionString=\"" + Integrated.Replace("master", "unused") + "\"/>" +
                "<add name=\"active'key\" connectionString=\"" + Integrated + "\"/>" +
                "</connectionStrings><bltoolkit defaultConfiguration=\"active'key\"/></configuration>";
            Write(root, Path.GetFileName(path) + ".config", xml);
            byte[] baseline = File.ReadAllBytes(path + ".config");
            var place = ServiceSqlConfiguration.Open(path);
            Assert(place.Targets.Single().Key == "active'key", "PlaceSelection must follow the configured alias literally");
            place.Save(Change(place));
            Assert(File.ReadAllText(place.Path).Contains(Integrated.Replace("master", "unused")) &&
                File.ReadAllText(place.Path).Contains("defaultConfiguration=\"active'key\""), "Inactive alias or selector changed");
            place.Reopen().Rollback();
            Assert(baseline.SequenceEqual(File.ReadAllBytes(place.Path)), "PlaceSelection rollback");
            Write(root, Path.GetFileName(path) + ".config", xml.Replace("defaultConfiguration=\"active'key\"", "defaultConfiguration=\"missing\""));
            ExpectInvalid(() => ServiceSqlConfiguration.Open(path), "PlaceSelection must reject missing aliases");
            Write(root, Path.GetFileName(path) + ".config", xml.Replace("<bltoolkit defaultConfiguration=\"active'key\"/>", ""));
            ExpectInvalid(() => ServiceSqlConfiguration.Open(path), "PlaceSelection must not guess an alias");

            var modern = Path.Combine(root, "pms");
            string seed = Write(modern, @"defaults\configs\appsettings.json",
                "{\n // keep\n \"Bars\": {\"ConnectionString\":\"" + Integrated + "\", \"Keep\":17}," +
                "\"ConnectionStrings\":{\"DefaultConnection\":\"" + Integrated.Replace("master", "PMS") + "\",\"Other\":\"inert\"},\"Other\":true}");
            var pms = ServiceSqlConfiguration.Open(Path.Combine(modern, "Bars.Integrations.PMS.Service.exe"));
            Assert(pms.Targets[0].Settings.InitialCatalog == "master" && pms.Targets[1].Settings.InitialCatalog == "PMS", "PMS roles");
            pms.Save(Change(pms));
            Assert(File.ReadAllText(pms.Path).Contains("\"Keep\":17") && File.ReadAllText(pms.Path).Contains("\"Other\":\"inert\"") &&
                File.ReadAllText(pms.Path).Contains("// keep"), "Nested SQL change affected a sibling");
            Assert(pms.Reopen().Targets[1].Settings.InitialCatalog == "Agent_RoundTrip", "Nested SQL field did not persist");
            pms.Reopen().Rollback();
            Assert(!File.Exists(pms.Path) && File.Exists(seed), "New hosted file rollback changed its template");

            var payment = Path.Combine(root, "payment");
            Write(payment, "appsettings.json", "{\"BarsDbConnectionString\":\"" + Integrated + "\"}");
            string oldEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
            try
            {
                Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Fixture");
                Write(payment, "appsettings.Fixture.json", "{\"BarsDbConnectionString\":\"" + Integrated.Replace("master", "overridden") + "\"}");
                Assert(ServiceSqlConfiguration.Open(Path.Combine(payment, "Bars.PaymentProcessing.Service.exe"))
                    .Targets.Single().Settings.InitialCatalog == "overridden", "Legacy PaymentProcessing active environment");
            }
            finally { Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", oldEnvironment); }
            Write(payment, @"configs\appsettings.json", "{\"ConnectionString\":\"Host=localhost;Username=fixture\",\"DbProvider\":1}");
            ExpectInvalid(() => ServiceSqlConfiguration.Open(Path.Combine(payment, "Bars.PaymentProcessing.Service.exe")), "PaymentProcessing PostgreSQL");
            Assert(ServiceSqlConfiguration.ExecutableForPackage("Bars_AccessControllers_Agent_Service_v1_3_0_build_242_win_x64.zip")
                == "Bars.AccessControllers.Agent.Service.exe", "AccessControllers archive mapping");
            Assert(ServiceSqlConfiguration.ExecutableForPackage("Bars.SyncExternal.WebApiSelfHost_2.12.1.168.zip") == null, "SyncExternal remains excluded");
            Console.WriteLine("PASS active XML alias only, missing and quoted aliases, nested JSON roles, fallback template and PaymentProcessing variants");
        }

        private static void ExpectInvalid(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception(message);
        }

        private sealed class ServicesFixture : BarsPackagesForm
        {
            internal ServicesFixture(string folder) : base(true, folder) { }
        }

        private static void CatalogEntry(string root, bool dark)
        {
            foreach (string exe in new[] { "Bars.Access.Service.exe", "Bars.Mobile.CashDesk.Service.exe", "Bars.MobileService.exe" })
            {
                string folder = Path.Combine(root, exe);
                string name = Path.GetFileNameWithoutExtension(exe) + "_v2.12.2.168.zip";
                string bundle = Path.Combine(root, "catalog", (dark ? "dark" : "light") + exe);
                Directory.CreateDirectory(bundle);
                string selected = Path.Combine(folder, exe);
                if (!File.Exists(selected)) File.Copy(typeof(ServiceSqlTests).Assembly.Location, selected);
                using (var stream = File.Create(Path.Combine(bundle, name)))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
                using (var contents = File.OpenRead(selected))
                using (var entry = archive.CreateEntry(exe).Open()) contents.CopyTo(entry);
                string older = Path.Combine(bundle, "other-release");
                Directory.CreateDirectory(older);
                File.WriteAllText(Path.Combine(older, exe), "different release");
                string archivePath = Path.Combine(bundle, name);
                Assert(ServiceSqlConfiguration.FindPackageExecutables(exe, older, archivePath, new[] { older, folder })
                    .SequenceEqual(new[] { selected }), "A same-name binary from a different release is rejected");
                Assert(ServiceSqlConfiguration.IsExecutableFromPackage(selected, exe, archivePath) &&
                    !ServiceSqlConfiguration.IsExecutableFromPackage(Path.Combine(older, exe), exe, archivePath),
                    "A manually chosen copy must match the archive too");
                Assert(ServiceSqlConfiguration.FindPackageExecutables(exe, folder, archivePath + ".missing", new[] { folder }).Length == 0,
                    "An available EXE alone does not establish archive identity");
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = typeof(BarsPackagesForm);
                using (var form = new ServicesFixture(bundle))
                {
                    var locations = (Dictionary<string, string>)type.GetField("deployedFolders", flags).GetValue(form);
                    locations[name] = folder;
                    form.SetTheme(dark, false);
                    form.Show();
                    var grid = (ServiceGrid)type.GetField("grid", flags).GetValue(form);
                    var button = (BrandButton)type.GetField("sql", flags).GetValue(form);
                    Pump(() => grid.Rows.Count > 0);
                    Assert(!button.Enabled, "The group row must not enable SQL");
                    var toggle = type.GetMethod("Toggle", flags);
                    for (int attempts = 0; attempts < 5 && !grid.Rows.Cast<DataGridViewRow>().Any(row => Equals(row.Cells[1].Value, name)); attempts++)
                    {
                        var group = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[1].Value, attempts == 0 ? "Службы" : "Services"));
                        toggle.Invoke(form, new object[] { group.Index, 1 });
                    }
                    var package = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[1].Value, name));
                    if (exe == "Bars.Access.Service.exe")
                    {
                        toggle.Invoke(form, new object[] { package.Index, 1 });
                        toggle.Invoke(form, new object[] { 0, 1 });
                        Application.DoEvents();
                        Assert(Convert.ToString(grid.Rows[0].Cells[1].Value).Contains("Выбрано: 1"), "Collapsed group lost its selection count");
                        using (var bitmap = new Bitmap(grid.Width, grid.Height))
                        {
                            grid.DrawToBitmap(bitmap, new Rectangle(Point.Empty, grid.Size));
                            var rect = grid.GetCellDisplayRectangle(1, 0, true);
                            var red = ThemePalette.Create(dark).Danger;
                            bool found = false;
                            for (int y = rect.Top; y < rect.Bottom && !found; y++)
                            for (int x = rect.Left; x < rect.Right && !found; x++)
                            {
                                Color pixel = bitmap.GetPixel(x, y);
                                found = Math.Abs(pixel.R - red.R) + Math.Abs(pixel.G - red.G) + Math.Abs(pixel.B - red.B) < 38;
                            }
                            Assert(found, "Collapsed selection count was not painted with the theme's red");
                        }
                        toggle.Invoke(form, new object[] { 0, 1 });
                        package = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[1].Value, name));
                        toggle.Invoke(form, new object[] { package.Index, 1 });
                    }
                    grid.CurrentCell = package.Cells[1];
                    Assert(button.Enabled, "Selecting a service package enables its SQL editor");
                    button.PerformClick();
                    Pump(() => form.OwnedForms.OfType<ServiceSqlDialog>().Any(dialog => dialog.Visible));
                    var editor = form.OwnedForms.OfType<ServiceSqlDialog>().Single();
                    Assert(Control<SqlChoiceField>(editor, "ServiceSqlDatabase0").Text == "master", "Catalog opened an unbound SQL window");
                    editor.Close();
                    Pump(() => button.Enabled && form.Enabled);
                    form.Close();
                }
            }
            Console.WriteLine("PASS catalog opens the same editor for Access and both mobile ZIP packages, collapsed selection has theme red (" +
                (dark ? "dark" : "light") + ")");
        }

        private static void DialogTest(string root, bool dark)
        {
            string folder = Path.Combine(root, dark ? "dark" : "light");
            string executable = Path.Combine(folder, "Bars.WebStore.Service.exe");
            string file = Write(folder, "Bars.WebStore.Service.config.json",
                "{\"SkiBars2DbConnectionString\":\"" + Integrated +
                "\",\"WebStoreDbConnectionString\":\"" + Integrated.Replace("master", "tempdb") + "\"}");
            byte[] original = File.ReadAllBytes(file);
            var probes = new List<string>();
            bool failSecond = true;
            using (var dialog = new ServiceSqlDialog(ThemePalette.Create(dark), null, executable,
                ServiceSqlConfiguration.Open(executable), (settings, create, token) =>
                {
                    probes.Add(settings.InitialCatalog);
                    if (failSecond && settings.InitialCatalog == "tempdb")
                        throw new InvalidOperationException("Тестовая ошибка второй базы.");
                    return Task.FromResult(true);
                }))
            {
                dialog.Show();
                Application.DoEvents();
                var save = Control<Button>(dialog, "ServiceSqlSave");
                var rollback = Control<Button>(dialog, "ServiceSqlRollback");
                var result = Control<Label>(dialog, "ServiceSqlResult");
                var server = Control<SqlChoiceField>(dialog, "ServiceSqlServer0");
                var viewport = Descendants(dialog).OfType<FillContentPanel>().Single();
                var initialBounds = server.RectangleToScreen(server.ClientRectangle);
                bool initialScroll = viewport.VerticalScroll.Visible;
                Assert(!rollback.Enabled && save.Enabled, "Initial button state");
                Control<Button>(dialog, "ServiceSqlCheck0").PerformClick();
                Assert(probes.SequenceEqual(new[] { "master" }), "Primary check");
                Assert(result.Text == "Основная база Барса: подключение подтверждено.",
                    "SQL result uses a colon and no decorative marker");
                Application.DoEvents();
                Assert(initialBounds == server.RectangleToScreen(server.ClientRectangle) &&
                    viewport.VerticalScroll.Visible == initialScroll, "Showing a SQL result moved the fields");
                Control<Button>(dialog, "ServiceSqlCheck1").PerformClick();
                Assert(probes.SequenceEqual(new[] { "master", "tempdb" }), "Secondary check");
                save.PerformClick();
                Pump(() => save.Enabled);
                Assert(original.SequenceEqual(File.ReadAllBytes(file)) && result.Text.Contains("Тестовая ошибка") && !rollback.Enabled,
                    "Saving accepted a failed secondary check");
                failSecond = false;
                Control<SqlChoiceField>(dialog, "ServiceSqlServer1").Text = "SECOND-FIXTURE";
                save.PerformClick();
                Pump(() => save.Enabled && rollback.Enabled);
                Assert(result.Height >= result.Padding.Vertical + 3 * result.Font.Height &&
                    result.RectangleToScreen(result.ClientRectangle).Bottom <= save.RectangleToScreen(save.ClientRectangle).Top,
                    "The save result must show all three lines above the lower buttons");
                Assert(ServiceSqlConfiguration.Open(executable).Targets[1].Settings.DataSource == "SECOND-FIXTURE",
                    "Successful save through the button");
                using (var answer = new System.Windows.Forms.Timer { Interval = 30 })
                {
                    answer.Tick += delegate
                    {
                        var confirm = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Откат настроек SQL");
                        if (confirm == null) return;
                        var yes = Descendants(confirm).OfType<Button>().FirstOrDefault(btn => btn.DialogResult == DialogResult.Yes);
                        if (yes != null) yes.PerformClick();
                    };
                    answer.Start();
                    rollback.PerformClick();
                    Pump(() => save.Enabled && !rollback.Enabled);
                }
                Assert(original.SequenceEqual(File.ReadAllBytes(file)) &&
                    Control<SqlChoiceField>(dialog, "ServiceSqlServer1").Text == "PLACEHOLDER", "Rollback through button and reload");
                Assert(save.Bottom <= save.Parent.ClientSize.Height && rollback.Width > 100 && save.Height >= 25,
                    "Footer is clipped");
                dialog.Close();
            }
            Console.WriteLine("PASS " + (dark ? "dark" : "light") + " separate checks, failed save, successful save and rollback buttons");
        }

        private static void Live()
        {
            string server = Environment.GetEnvironmentVariable("BARS_LIVE_SQL_SERVER");
            var settings = new SqlConnectionStringBuilder(Integrated)
                { DataSource = String.IsNullOrWhiteSpace(server) ? @"PAVEL\SQLSERVER" : server };
            Func<object> historyStamp = () =>
            {
                using (var history = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(BarsSqlDiscovery.HistoryKey))
                    return history == null ? null : history.GetValue(settings.DataSource);
            };
            object historyBefore = historyStamp();
            foreach (string name in new[] { "master", "tempdb" })
            {
                settings.InitialCatalog = name;
                Assert(ServiceSqlConfiguration.CheckDatabase(settings, ServiceSqlConfiguration.MissingDatabase.Block, CancellationToken.None).GetAwaiter().GetResult(),
                    "Actual SQL did not open " + name);
            }
            settings.InitialCatalog = "BARS_SQL_TEST_MISSING_" + Guid.NewGuid().ToString("N");
            bool missingDenied = false;
            try { ServiceSqlConfiguration.CheckDatabase(settings, ServiceSqlConfiguration.MissingDatabase.Block, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (SqlException) { missingDenied = true; }
            Assert(missingDenied, "Missing database was accepted without explicit permission");
            Assert(!ServiceSqlConfiguration.CheckDatabase(settings, ServiceSqlConfiguration.MissingDatabase.CreateOnAgentStart, CancellationToken.None).GetAwaiter().GetResult(),
                "Missing database was not distinguished from working SQL");
            Assert(!ServiceSqlConfiguration.CheckDatabase(settings, ServiceSqlConfiguration.MissingDatabase.PrepareWebStore, CancellationToken.None).GetAwaiter().GetResult(),
                "Unavailable WebStore database must remain an explicit pending state");
            var list = BarsSqlConfiguration.Connect(settings, true, CancellationToken.None).GetAwaiter().GetResult();
            Assert(!list.Contains(settings.InitialCatalog), "The connectivity test unexpectedly created a database");
            Assert(Equals(historyBefore, historyStamp()), "Running low-level SQL tests changed the user's connection history");
            Console.WriteLine("PASS actual local SQL, separate master and tempdb opens and read-only validation for a missing agent database");
        }

        private static void ManagerEntry(string root)
        {
            string path = Path.Combine(root, "dark", "Bars.WebStore.Service.exe");
            File.Copy(typeof(ServiceSqlTests).Assembly.Location, path);
            Func<ServiceSnapshot> catalog = () => new ServiceSnapshot { Complete = true, Entries = new List<ServiceEntry>() };
            using (var manager = new MainForm(path, false, catalog))
            {
                manager.Show();
                var button = Control<Button>(manager, "ConfigureServiceSql");
                Pump(() => button.Enabled);
                button.PerformClick();
                Pump(() => manager.OwnedForms.OfType<ServiceSqlDialog>().Any(form => form.Visible));
                var sql = manager.OwnedForms.OfType<ServiceSqlDialog>().Single();
                Assert(Control<SqlChoiceField>(sql, "ServiceSqlDatabase0").Text == "master",
                    "Manager did not open the selected service configuration");
                sql.Close();
                Pump(() => manager.Enabled && button.Enabled);
                manager.Close();
            }
            using (var manager = new MainForm(null, true, catalog))
                Assert(!Control<Button>(manager, "ConfigureServiceSql").Enabled, "SQL action enabled with no selected executable");
            Console.WriteLine("PASS manager entry point opens the selected service config and returns to the service list");
        }

        private static void Layout(string root, bool dark)
        {
            string executable = Path.Combine(root, dark ? "dark" : "light", "Bars.WebStore.Service.exe");
            string previews = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "previews");
            Directory.CreateDirectory(previews);
            foreach (float scale in new[] { 1F, 1.25F, 1.5F, 1.75F, 2F, 2.25F, 2.5F })
            using (var dialog = new ServiceSqlDialog(ThemePalette.Create(dark), null, executable,
                ServiceSqlConfiguration.Open(executable)))
            {
                dialog.Show();
                Application.DoEvents();
                float native;
                using (var graphics = dialog.CreateGraphics()) native = graphics.DpiX / 96F;
                if (Math.Abs(scale - native) > .001F) dialog.Scale(new SizeF(scale / native, scale / native));
                WindowPlacement.Center(dialog, new Rectangle(0, 0, 1024, 728));
                Application.DoEvents();
                var area = dialog.RectangleToScreen(dialog.ClientRectangle);
                foreach (var name in new[] { "ServiceSqlCheckAll", "ServiceSqlSave", "ServiceSqlRollback" })
                {
                    var button = Control<BrandButton>(dialog, name);
                    Assert(button.Palette.Accent == ThemePalette.Create(dark).Accent, "SQL editor footer uses the app palette: " + name);
                    Assert(area.Contains(button.RectangleToScreen(button.ClientRectangle)) && button.Height >= 25,
                        "SQL tab/footer clipped at " + scale + " dark=" + dark + " " + name);
                }
                var field = Control<SqlChoiceField>(dialog, "ServiceSqlDatabase1");
                var server = Control<SqlChoiceField>(dialog, "ServiceSqlServer1");
                var viewport = Descendants(dialog).OfType<FillContentPanel>().Single();
                var left = Control<Card>(dialog, "ServiceSqlRole0");
                var right = Control<Card>(dialog, "ServiceSqlRole1");
                Assert(!Descendants(dialog).OfType<Label>().Any(label => label.Text.EndsWith(".json", StringComparison.OrdinalIgnoreCase)),
                    "The editor displays a configuration filename");
                Assert(left.Width == right.Width || Math.Abs(left.Width - right.Width) == 1, "SQL cards are not the same width");
                Assert(!left.Bounds.IntersectsWith(right.Bounds), "SQL cards overlap");
                if (scale == 1F) Assert(left.Left < right.Left, "Both databases must be side by side at normal scale");
                if (left.Left != right.Left)
                    Assert(left.Top == right.Top && left.Right < right.Left, "SQL cards are not aligned side by side");
                using (var graphics = dialog.CreateGraphics())
                    foreach (var button in Descendants(dialog).OfType<BrandButton>()
                        .Where(item => item.Name.StartsWith("ServiceSqlFind", StringComparison.Ordinal) ||
                            item.Name.StartsWith("ServiceSqlList", StringComparison.Ordinal)))
                        Assert(button.MeasureCaptionHeight(graphics) <= button.Height, "Truncated SQL caption: " + button.Text + " at " + scale +
                            " size " + button.Size + " required height " + button.MeasureCaptionHeight(graphics));
                foreach (int i in new[] { 0, 1 })
                {
                    var login = Control<BrandTextBox>(dialog, "ServiceSqlLogin" + i).Parent;
                    var pass = Control<BrandTextBox>(dialog, "ServiceSqlPassword" + i).Parent;
                    var role = Control<Card>(dialog, "ServiceSqlRole" + i);
                    var heading = ((TableLayoutPanel)role.Controls[0]).GetControlFromPosition(0, 0);
                    var sql = Control<SqlChoiceField>(dialog, "ServiceSqlServer" + i);
                    var check = Control<BrandButton>(dialog, "ServiceSqlCheck" + i);
                    Assert(check.Palette.Accent == ThemePalette.Create(dark).Accent, "Connection check inside the card uses the common palette.");
                    Assert(heading is InputCaptionLabel && heading.Left == sql.Left &&
                        check.Top - pass.Bottom >= 24,
                        "Card heading or the gap before the connection button regressed");
                    Assert(pass.Height == login.Height, "Password field is taller than login");
                    Assert(pass.Top - login.Bottom >= 16, "SQL credential fields are too close");
                }
                foreach (var pair in new[] { Tuple.Create("SQL Server:", (Control)server),
                    Tuple.Create("База данных:", (Control)field),
                    Tuple.Create("Логин:", Control<BrandTextBox>(dialog, "ServiceSqlLogin1").Parent),
                    Tuple.Create("Пароль:", Control<BrandTextBox>(dialog, "ServiceSqlPassword1").Parent) })
                {
                    var caption = pair.Item2.Parent.Controls.OfType<InputCaptionLabel>().Single(label => label.Text == pair.Item1);
                    Assert(caption.PointToScreen(Point.Empty).X == pair.Item2.PointToScreen(Point.Empty).X,
                        "SQL caption does not start at the edge of its field: " + pair.Item1);
                }
                if (scale == 1F)
                {
                    server.Text = @"FIXTURE\SQLSERVER";
                    TextBox input = server.Controls.OfType<TextBox>().Single();
                    using (var graphics = input.CreateGraphics())
                        Assert(input.ClientSize.Width >= TextRenderer.MeasureText(graphics, input.Text, input.Font,
                            Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width,
                            "The full SQL instance name fits in the paired editor: " + input.ClientSize.Width);
                }
                viewport.ScrollControlIntoView(field);
                Application.DoEvents();
                Assert(area.Contains(field.RectangleToScreen(field.ClientRectangle)) && field.Width > 60,
                    "Database field cannot be reached at " + scale + " dark=" + dark);
                if (scale == 1F || scale == 2F)
                    Capture(dialog, Path.Combine(previews, "service-sql-" + (dark ? "dark" : "light") +
                        "-" + (int)(scale * 100) + ".png"));
                dialog.Close();
            }
            Console.WriteLine("PASS 1024x768 equal cards, password height, scrolling and footer at 100–250% (" + (dark ? "dark" : "light") + ")");
        }

        private static void Capture(Form dialog, string file)
        {
            using (var image = new Bitmap(dialog.Width, dialog.Height))
            {
                bool captured;
                using (var graphics = Graphics.FromImage(image))
                {
                    var context = graphics.GetHdc();
                    try { captured = PrintWindow(dialog.Handle, context, 2); }
                    finally { graphics.ReleaseHdc(context); }
                }
                if (!captured) dialog.DrawToBitmap(image, new Rectangle(Point.Empty, dialog.Size));
                image.Save(file);
            }
        }

        private static void PreviewPair(string root)
        {
            string executable = Path.Combine(root, "Bars.Access.Service.exe");
            string main = @"Server=SQL-BARS\PROD;Database=BarsMain;User ID=bars_service;Password=fixture";
            string agent = @"Server=SQL-BARS\AGENT;Database=BS2;User ID=bars_agent;Password=fixture";
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            Write(root, @"configs\appsettings.Production.json", json.Serialize(new Dictionary<string, object>
            {
                { "BarsDbConnectionString", main }, { "ConnectionString", agent }, { "EnableAutoCreateDb", true }
            }));
            string singleRoot = Path.Combine(root, "single");
            string singleExe = Path.Combine(singleRoot, "Bars.PaymentProcessing.Service.exe");
            Write(singleRoot, "appsettings.json", json.Serialize(new Dictionary<string, object> { { "BarsDbConnectionString", main } }));
            var folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "previews");
            Directory.CreateDirectory(folder);
            foreach (bool dark in new[] { false, true })
            {
                using (var single = new ServiceSqlDialog(ThemePalette.Create(dark), BrandAssets.LoadIcon(), singleExe,
                    ServiceSqlConfiguration.Open(singleExe), (settings, missing, token) => Task.FromResult(true)))
                {
                    single.Show();
                    Application.DoEvents();
                    WindowPlacement.Center(single, new Rectangle(0, 0, 1280, 900));
                    Application.DoEvents();
                    var card = Control<Card>(single, "ServiceSqlRole0");
                    var footer = Control<Button>(single, "ServiceSqlCheckAll");
                    var message = Control<Label>(single, "ServiceSqlResult");
                    int gap = footer.PointToScreen(Point.Empty).Y - card.RectangleToScreen(card.ClientRectangle).Bottom;
                    Assert(gap >= message.Height && gap <= message.Height + footer.Height / 3 &&
                        !Descendants(single).OfType<Label>().Any(label => label.Text == "appsettings.json"),
                        "Single card has a filename or excessive room above the footer: " + gap + " / " + message.Height);
                    Capture(single, Path.Combine(folder, dark ? "single-dark.png" : "single-light.png"));
                    var viewport = Descendants(single).OfType<FillContentPanel>().Single();
                    var initialCard = card.RectangleToScreen(card.ClientRectangle);
                    var initialFooter = footer.RectangleToScreen(footer.ClientRectangle);
                    bool initialScroll = viewport.VerticalScroll.Visible;
                    Assert(!initialScroll, "A single card needs no scrollbar at normal window size");
                    Control<Button>(single, "ServiceSqlCheck0").PerformClick();
                    Application.DoEvents();
                    Assert(Control<Label>(single, "ServiceSqlResult").Text.Contains("подключение подтверждено") &&
                        initialCard == card.RectangleToScreen(card.ClientRectangle) &&
                        initialFooter == footer.RectangleToScreen(footer.ClientRectangle) &&
                        viewport.VerticalScroll.Visible == initialScroll,
                        "A single connection result changed the card, footer or scrollbar");
                    Capture(single, Path.Combine(folder, dark ? "single-verified-dark.png" : "single-verified-light.png"));
                    single.Close();
                }
                using (var dialog = new ServiceSqlDialog(ThemePalette.Create(dark), BrandAssets.LoadIcon(), executable,
                    ServiceSqlConfiguration.Open(executable)))
                {
                    dialog.Show();
                    Application.DoEvents();
                    WindowPlacement.Center(dialog, new Rectangle(0, 0, 1280, 900));
                    Application.DoEvents();
                    var left = Control<Card>(dialog, "ServiceSqlRole0");
                    var right = Control<Card>(dialog, "ServiceSqlRole1");
                    Assert(left.Top == right.Top && left.Right < right.Left, "Preview cards must be side by side.");
                    Capture(dialog, Path.Combine(folder, dark ? "access-dark.png" : "access-light.png"));
                    dialog.Close();
                }
            }
        }

        private static T Control<T>(Control parent, string name) where T : Control
        {
            return Descendants(parent).OfType<T>().Single(child => child.Name == name);
        }

        private static IEnumerable<Control> Descendants(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        private static void Pump(Func<bool> done)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (done()) return;
                Thread.Sleep(10);
            } while (timer.ElapsedMilliseconds < 5000);
            throw new TimeoutException("SQL dialog did not finish its action.");
        }
    }
}

