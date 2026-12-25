using System;
using System.Data.SqlClient;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

namespace ServiceTool
{
    internal static class BarsSqlConfigurationTests
    {
        private const string Original = "Data Source=old;Initial Catalog=old;Integrated Security=True;Connect Timeout=15;Max Pool Size=100";
        private static readonly string[] Empty = new string[0];

        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
        }

        private static void Install(string folder, string executable)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, executable + ".exe"), new byte[0]);
        }

        private static string Fixture(string folder, string file, string root, string connection = Original)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, file);
            File.WriteAllText(path, "<" + root + "><ConnectionString>" + connection +
                "</ConnectionString><OtherSetting>проверка</OtherSetting></" + root + ">");
            return path;
        }

        private static SqlConnectionStringBuilder Save(BarsSqlConfiguration configuration)
        {
            var entry = configuration.Entries[0];
            var settings = entry.Read();
            settings.DataSource = @"PAVEL\SQLSERVER";
            settings.InitialCatalog = "KogalymArena";
            settings.UserID = "fixture";
            settings.Password = "a;b\"&<";
            configuration.Save(entry, settings);

            var xml = new XmlDocument();
            xml.Load(configuration.Path);
            string connection = xml.DocumentElement.SelectSingleNode("ConnectionString").InnerText;
            Check(xml.DocumentElement.SelectSingleNode("OtherSetting").InnerText == "проверка", "Other XML settings preserved");
            var saved = new SqlConnectionStringBuilder(connection);
            Check(saved.DataSource == @"PAVEL\SQLSERVER" && saved.InitialCatalog == "KogalymArena", "Server and database");
            Check(saved.UserID == "fixture" && saved.Password == "a;b\"&<", "SQL and XML quoting");
            Check(connection.IndexOf("Integrated Security=False", StringComparison.OrdinalIgnoreCase) >= 0, "Explicit SQL authentication");
            Check(connection.IndexOf("Connect Timeout=3", StringComparison.OrdinalIgnoreCase) >= 0, "Explicit timeout");
            return saved;
        }

        private static ServiceGrid PickerGrid(BundleChoiceDialog picker)
        {
            var layout = picker.Controls.OfType<TableLayoutPanel>().Single();
            return layout.GetControlFromPosition(0, 1).Controls.OfType<ServiceGrid>().Single();
        }

        private static void CheckPicker(string[] paths)
        {
            foreach (bool dark in new[] { false, true })
            {
                var theme = ThemePalette.Create(dark);
                using (var picker = new BundleChoiceDialog(theme, null, paths))
                {
                    var grid = PickerGrid(picker);
                    Check(grid.ColumnCount == 1 && grid.Rows.Count == 2, "SQL picker shows both complete paths");
                    Check(grid.BackgroundColor == theme.Surface, "SQL picker follows the active theme");
                    picker.Show();
                    Application.DoEvents();
                    grid.CurrentCell = grid.Rows[1].Cells[0];
                    picker.AcceptButton.PerformClick();
                    Check(picker.DialogResult == DialogResult.OK && picker.SelectedRoot == paths[1], "SQL picker returns the selected path");
                }
                using (var picker = new BundleChoiceDialog(theme, null, new[] { new BundleCandidate { Root = paths[0] } }))
                    Check(PickerGrid(picker).ColumnCount == 2, "Bundle picker keeps its existing columns");
            }
        }

        private static void WaitFor(Func<bool> condition, string label)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && timer.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(5); }
            Check(condition(), label);
        }

        private static TableLayoutPanel Workspace(BarsSqlDialog dialog)
        {
            var frame = dialog.Controls.OfType<TableLayoutPanel>().Single();
            return frame.GetControlFromPosition(0, 0).Controls.OfType<TableLayoutPanel>().Single();
        }

        private static Button FooterButton(BarsSqlDialog dialog, string caption)
        {
            var frame = dialog.Controls.OfType<TableLayoutPanel>().Single();
            return frame.GetControlFromPosition(0, 1).Controls[0].Controls.OfType<Button>().Single(b => b.Text == caption);
        }

        private static void CheckSaveDialog(BarsSqlConfiguration configuration, bool dark)
        {
            using (var owner = new Form())
            {
                owner.Show();
                var connect = new TaskCompletionSource<string[]>();
                using (var dialog = new BarsSqlDialog(ThemePalette.Create(dark), null, configuration, (_, __, ___) => connect.Task))
                {
                    var layout = Workspace(dialog);
                    var status = layout.GetControlFromPosition(0, 6).Controls.OfType<JournalTextBox>().Single();
                    var result = ModuleNavigation.ShowOwnedAsync(owner, dialog, false);
                    var save = FooterButton(dialog, "Сохранить");
                    using (var locked = new FileStream(configuration.Path, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        save.PerformClick();
                        Check(!result.IsCompleted, "Dialog stays open while SQL is being checked");
                        connect.SetResult(Empty);
                        WaitFor(() => status.Text.Contains("занят другой программой"), "Writing error is shown in the open dialog");
                        Check(!result.IsCompleted && save.Enabled, "A failed write keeps the dialog open and enables retry");
                    }
                    connect = new TaskCompletionSource<string[]>();
                    save.PerformClick();
                    connect.SetResult(Empty);
                    WaitFor(() => result.IsCompleted, "Successful asynchronous save closes the modeless dialog");
                    Check(result.Result == DialogResult.OK, "A successful save returns OK to the owner");
                }
            }
        }

        private static void CheckPrefilledAddress(string local, Func<string, string, BarsSqlConfiguration[]> find)
        {
            const string address = @".\SQLSERVER-ADDRESS-LONG-ENOUGH-THAT-ONLY-THE-FIRST-PART-FITS";
            string folder = Path.Combine(local, "AddressFixture");
            Install(folder, "Bars.Lease");
            Fixture(folder, "SkiLeaseLocal.config", "LocalConfig",
                "Data Source=" + address + ";Initial Catalog=test;User ID=fixture");
            var configuration = find("Bars.Lease", folder).Single();
            foreach (bool dark in new[] { false, true })
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(dark), null, configuration))
            {
                dialog.Show();
                dialog.ClientSize = new System.Drawing.Size(515, 568);
                Application.DoEvents();
                var layout = Workspace(dialog);
                var field = layout.GetControlFromPosition(1, 0).Controls.OfType<SqlChoiceField>().Single();
                var editor = field.Controls.OfType<BrandTextBox>().Single();
                editor.Focus();
                Application.DoEvents();
                Check(editor.Text == address && editor.SelectionLength == 0 && editor.SelectionStart == 0 &&
                    editor.GetCharIndexFromPosition(new System.Drawing.Point(1, 4)) <= 1,
                    "Opening an existing config displays the beginning of a long server address");
                var order = new[] { layout.GetControlFromPosition(1, 0), layout.GetControlFromPosition(1, 1),
                    layout.GetControlFromPosition(1, 2), layout.GetControlFromPosition(0, 3), layout.GetControlFromPosition(1, 4) };
                Check(order.Zip(order.Skip(1), (first, second) => first.Bottom <= second.Top && first.TabIndex < second.TabIndex).All(valid => valid),
                    "Server, login, password, checkbox, and database remain in visual and keyboard order");
            }
            File.Delete(Path.Combine(folder, "Bars.Lease.exe"));
        }

        private sealed class ServicesFixture : BarsPackagesForm
        {
            internal ServicesFixture(string folder) : base(true, folder) { }
        }

        private static void CheckDiscoveryDialog(BarsSqlConfiguration configuration, bool services)
        {
            Console.WriteLine("Checking live SQL discovery UI (services: " + services + ")");
            const string discovered = @"fixture-network\INSTANCE";
            var searchResult = new TaskCompletionSource<bool>();
            Action<string> updates = null;
            CancellationToken searchToken = CancellationToken.None;
            string connectionAddress = null;
            string initial = configuration.Entries[0].Read().DataSource;
            var targets = new[] { BarsSqlConfiguration.Target.ConnectionTest("Discovery fixture") };
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(!services), null, targets, configuration,
                connect: (settings, list, token) =>
                {
                    if (list) connectionAddress = settings.DataSource;
                    return Task.FromResult(new[] { "fixture-db" });
                }, services: services, search: (known, progress, token) =>
                {
                    Check(known.Contains(initial), "The existing config supplies a directed address");
                    updates = progress;
                    searchToken = token;
                    return searchResult.Task;
                }))
            {
                dialog.Show();
                Application.DoEvents();
                var layout = Workspace(dialog);
                var row = layout.GetControlFromPosition(1, 0);
                var field = row.Controls.OfType<SqlChoiceField>().Single();
                var choice = field.Controls.OfType<BrandComboBox>().Single();
                var search = row.Controls.OfType<BrandButton>().Single();
                var databases = layout.GetControlFromPosition(1, 4).Controls.OfType<BrandButton>().Single();
                var status = layout.GetControlFromPosition(0, 6).Controls.OfType<JournalTextBox>().Single();
                layout.GetControlFromPosition(1, 1).Controls.OfType<BrandTextBox>().Single().Text = "fixture";
                Check(field.Text == initial && choice.Items.Contains(initial), "The configured server is available before the network search");
                search.PerformClick();
                Check(updates != null && !search.Enabled && field.Enabled && databases.Enabled,
                    "Network discovery only disables its own button");
                field.Text = "manually-entered";
                choice.DroppedDown = true;
                const System.Reflection.BindingFlags nonPublic = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var popup = (ToolStripDropDown)typeof(BrandComboBox).GetField("managedPopup", nonPublic).GetValue(choice);
                Check(popup != null && popup.Visible, "The server dropdown remains usable while discovery is pending (" +
                    (popup == null ? "no popup" : "popup hidden") + ", " + choice.Items.Count + " items, " + choice.Bounds + ")");
                var grid = ((ToolStripControlHost)popup.Items[0]).Control.Controls.OfType<ServiceGrid>().Single();
                updates(discovered);
                updates(discovered.ToUpperInvariant());
                WaitFor(() => grid.Rows.Cast<DataGridViewRow>().Any(item => Equals(item.Cells[0].Value, discovered)),
                    "A late result appears immediately in the open dropdown");
                Check(field.Text == "manually-entered" && choice.Items.Cast<string>().Count(name => name.Equals(discovered, StringComparison.OrdinalIgnoreCase)) == 1,
                    "Live entries do not overwrite typing or duplicate addresses");
                grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(item => Equals(item.Cells[0].Value, discovered)).Cells[0];
                typeof(Control).GetMethod("OnKeyDown", nonPublic).Invoke(grid, new object[] { new KeyEventArgs(Keys.Enter) });
                Check(field.Text == discovered, "A newly appended row is selectable without reopening the popup");
                databases.PerformClick();
                Check(connectionAddress == discovered && status.Text.Contains("Выбери базу данных") && !searchResult.Task.IsCompleted,
                    "Listing databases succeeds while discovery is still running");
                if (services)
                {
                    dialog.Close();
                    Check(searchToken.IsCancellationRequested, "Closing the SQL dialog cancels discovery");
                    updates("late-after-close");
                    searchResult.SetResult(true);
                    Application.DoEvents();
                }
                else
                {
                    searchResult.SetResult(true);
                    WaitFor(() => search.Enabled, "The search button is restored when discovery finishes");
                    Check(status.Text.Contains("Выбери базу данных"), "Discovery does not replace an independent database result");
                }
            }
        }

        private static void CheckServicesSql(string root)
        {
            string folder = Path.Combine(root, "Services");
            Directory.CreateDirectory(folder);
            string[] archives = { "Bars.Sample.Agent.zip", "Bars.Sample.Service.zip" };
            foreach (string archive in archives)
                using (var stream = File.Create(Path.Combine(folder, archive)))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                using (var payload = new StreamWriter(zip.CreateEntry("fixture.txt").Open()))
                    payload.Write("fixture");
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var module = typeof(BarsPackagesForm);
            foreach (bool dark in new[] { false, true })
            using (var form = new ServicesFixture(folder))
            {
                module.GetField("bundleRoot", flags).SetValue(form, folder);
                form.SetTheme(dark, false);
                form.Show();
                var grid = (ServiceGrid)module.GetField("grid", flags).GetValue(form);
                var button = (BrandButton)module.GetField("sql", flags).GetValue(form);
                var source = (BrandComboBox)module.GetField("sourcePicker", flags).GetValue(form);
                var toggle = module.GetMethod("Toggle", flags);
                WaitFor(() => grid.Rows.Count > 0, "Services catalog is loaded");
                using (var dc = button.CreateGraphics())
                    Check(button.MeasureCaptionHeight(dc) <= button.Height &&
                        button.Left - source.Right >= ModuleNavigation.ActionGap,
                        "SQL caption fits without overlapping the package source in both themes");
                Check(!button.Enabled && button.Text == "Подключение к базе данных" && button.Palette.Dark == dark &&
                    Math.Abs(source.PointToScreen(System.Drawing.Point.Empty).Y + source.Height / 2 -
                        button.PointToScreen(System.Drawing.Point.Empty).Y - button.Height / 2) <= 1 &&
                    button.Height >= source.Height, "A group cannot open SQL and the standard button is centered on the source field");
                if (!grid.Rows.Cast<DataGridViewRow>().Any(row => Equals(row.Cells[1].Value, "Services")))
                    toggle.Invoke(form, new object[] { 0, 1 });
                if (!grid.Rows.Cast<DataGridViewRow>().Any(row => Equals(row.Cells[1].Value, archives[0])))
                    toggle.Invoke(form, new object[] { 1, 1 });
                foreach (string archive in archives)
                {
                    var row = grid.Rows.Cast<DataGridViewRow>().Single(item => Equals(item.Cells[1].Value, archive));
                    toggle.Invoke(form, new object[] { row.Index, 1 });
                }
                Check(!button.Enabled, "Checked packages do not replace an explicit selected service");
                var selected = grid.Rows.Cast<DataGridViewRow>().Single(row => Equals(row.Cells[1].Value, archives[0]));
                grid.CurrentCell = selected.Cells[1];
                Check(button.Enabled, "Selecting a concrete service enables SQL");
                grid.ClearSelection();
                Check(!button.Enabled, "Clearing selection disables SQL");
                selected.Selected = true;
                string unexpected = null;
                using (var watchdog = new System.Windows.Forms.Timer { Interval = 100 })
                {
                    watchdog.Tick += delegate
                    {
                        var message = Application.OpenForms.OfType<BrandMessageDialog>().FirstOrDefault();
                        if (message == null) return;
                        var outer = (TableLayoutPanel)message.Controls[0];
                        var pane = (TableLayoutPanel)outer.GetControlFromPosition(0, 0);
                        unexpected = pane.GetControlFromPosition(1, 0).Controls.OfType<JournalTextBox>().Single().Text;
                        message.Close();
                    };
                    watchdog.Start();
                    button.PerformClick();
                    WaitFor(() => unexpected != null || form.OwnedForms.OfType<BarsSqlDialog>().Any(), "Selecting service packages opens the shared SQL dialog");
                    Check(unexpected == null, "Opening service SQL must not show an error: " + unexpected);
                }
                var dialog = form.OwnedForms.OfType<BarsSqlDialog>().Single();
                var layout = Workspace(dialog);
                var packages = layout.GetControlFromPosition(0, 5).Controls.OfType<ServiceGrid>().Single();
                Check(packages.Columns[0].HeaderText == "Служба или агент" &&
                    packages.Rows.Cast<DataGridViewRow>().Select(row => (string)row.Cells[0].Value).SequenceEqual(new[] { archives[0] }) &&
                    packages.Rows.Cast<DataGridViewRow>().All(row => Equals(row.Cells[1].Value, "Нет профиля SQL")),
                    "Services dialog uses the focused archive without assigning a config location");
                Check(!FooterButton(dialog, "Сохранить").Enabled && FooterButton(dialog, "Проверить вход").Enabled &&
                    dialog.BackColor == ThemePalette.Create(dark).Canvas, "Services dialog keeps shared connection testing active while saving is unavailable");
                FooterButton(dialog, "Закрыть").PerformClick();
                WaitFor(() => button.Enabled && form.OwnedForms.Length == 0, "Closing the dialog restores module actions");
            }

            bool connected = false;
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(false), null,
                archives.Select(BarsSqlConfiguration.Target.ConnectionTest), services: true,
                connect: (settings, list, token) =>
                {
                    connected = settings.DataSource == "fixture-server" && settings.InitialCatalog == "fixture-db" && !list;
                    return Task.FromResult(Empty);
                }))
            {
                dialog.Show();
                var layout = Workspace(dialog);
                layout.GetControlFromPosition(1, 0).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-server";
                layout.GetControlFromPosition(1, 4).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-db";
                layout.GetControlFromPosition(1, 1).Controls.OfType<BrandTextBox>().Single().Text = "fixture";
                FooterButton(dialog, "Проверить вход").PerformClick();
                Check(connected, "Services can test the same SQL connection with no writable profiles");
            }
            Check(Directory.GetFiles(folder).Length == archives.Length, "Preview never creates SQL configurations for service packages");
        }

        private static void CheckConnectionStatusColors(BarsSqlConfiguration configuration)
        {
            foreach (bool dark in new[] { false, true })
            foreach (bool services in new[] { false, true })
            {
                var colors = ThemePalette.Create(dark);
                var target = services ? BarsSqlConfiguration.Target.ConnectionTest("Служба") :
                    new BarsSqlConfiguration.Target("Программа", configuration.Path, () => configuration);
                var connection = new TaskCompletionSource<string[]>();
                using (var dialog = new BarsSqlDialog(colors, null, new[] { target }, services ? null : configuration,
                    (settings, list, token) => connection.Task, services))
                {
                    dialog.Show();
                    var layout = Workspace(dialog);
                    layout.GetControlFromPosition(1, 0).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-server";
                    layout.GetControlFromPosition(1, 4).Controls.OfType<SqlChoiceField>().Single().Text = "fixture-db";
                    layout.GetControlFromPosition(1, 1).Controls.OfType<BrandTextBox>().Single().Text = "fixture";
                    var check = FooterButton(dialog, "Проверить вход");
                    var status = layout.GetControlFromPosition(0, 6).Controls.OfType<JournalTextBox>().Single();
                    check.PerformClick();
                    Check(status.ForeColor.ToArgb() == colors.Text.ToArgb() && status.Text.Contains("Проверяем подключение"),
                        "A pending connection has neutral ink.");
                    connection.SetResult(Empty);
                    WaitFor(() => check.Enabled, "The connection check finishes.");
                    Check(status.ForeColor.ToArgb() == colors.Good.ToArgb() && status.Text.Contains("подтверждено"),
                        "Successful confirmation is green in both SQL dialogs and themes.");
                    connection = new TaskCompletionSource<string[]>();
                    check.PerformClick();
                    Check(status.ForeColor.ToArgb() == colors.Text.ToArgb(), "A retry clears the previous result color.");
                    connection.SetException(new InvalidOperationException("Проверка отклонена."));
                    WaitFor(() => check.Enabled, "The failed connection check finishes.");
                    Check(status.ForeColor.ToArgb() == colors.Danger.ToArgb() && status.Text.Contains("Проверка отклонена"),
                        "Failed confirmation is red in both SQL dialogs and themes.");
                }
            }
        }

        private static void CheckQueueLayout(string root)
        {
            var targets = Enumerable.Range(1, 19).Select(i =>
                new BarsSqlConfiguration.Target("Bars.Lease.Reservation.Manager " + i, Path.Combine(root, "Config" + i + ".xml"), null)).ToArray();
            foreach (bool dark in new[] { false, true })
            foreach (int percent in new[] { 100, 150, 200 })
            using (var dialog = new BarsSqlDialog(ThemePalette.Create(dark), null, targets))
            {
                dialog.Show();
                var layout = Workspace(dialog);
                var viewport = (FillContentPanel)layout.Parent;
                float scale = percent / 100F;
                if (percent > 100) dialog.Scale(new System.Drawing.SizeF(scale, scale));
                dialog.ClientSize = new System.Drawing.Size(percent == 150 ? 720 : percent == 200 ? 1200 : 760,
                    percent == 150 ? 920 : percent == 200 ? 690 : 535);
                Application.DoEvents();
                var grid = layout.GetControlFromPosition(0, 5).Controls.OfType<ServiceGrid>().Single();
                var scroll = grid.Parent.Controls.OfType<LibraryGridScrollBar>().Single();
                WaitFor(() => grid.DisplayedRowCount(false) > 0 && scroll.Visible, "Queue keeps a scrollable viewport");
                Check(grid.Rows.Count == 19 && grid.Columns[0].HeaderText == "Программа" && grid.Columns[1].HeaderText == "Состояние" &&
                    Equals(grid.Rows[18].Cells[0].Value, targets[18].Program), "Every target has an identifiable queue row");
                Check(grid.GridColor == ThemePalette.Create(dark).Border &&
                    grid.ColumnHeadersDefaultCellStyle.SelectionBackColor == grid.ColumnHeadersDefaultCellStyle.BackColor,
                    "Queue displays theme borders without the system header highlight");
                var serverButton = layout.GetControlFromPosition(1, 0).Controls.OfType<BrandButton>().Single();
                var basesButton = layout.GetControlFromPosition(1, 4).Controls.OfType<BrandButton>().Single();
                Check(serverButton.Palette.Accent == ThemePalette.Create(dark).Accent && basesButton.Palette.Accent == serverButton.Palette.Accent, "Editor actions use the common palette");
                Check(serverButton.Height == basesButton.Height && serverButton.Height >= serverButton.Font.Height &&
                    basesButton.Parent.ClientRectangle.Contains(basesButton.Bounds) &&
                    TextRenderer.MeasureText(serverButton.Text, serverButton.Font).Width + 16 <= serverButton.Width &&
                    TextRenderer.MeasureText(basesButton.Text, basesButton.Font).Width + 16 <= basesButton.Width,
                    "Server and database buttons show each full caption on one line");

                foreach (string caption in new[] { "Проверить вход", "Сохранить", "Закрыть" })
                {
                    var button = FooterButton(dialog, caption);
                    Check(((BrandButton)button).Palette.Accent == ThemePalette.Create(dark).Accent, "Editor footer uses the app palette: " + caption);
                    var bounds = dialog.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                    Check(button.Visible && dialog.ClientRectangle.Contains(bounds), "Footer button is pinned inside the visible dialog");
                }
                viewport.ScrollControlIntoView(grid);
                var onWheel = typeof(Control).GetMethod("OnMouseWheel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                onWheel.Invoke(grid, new object[] { new HandledMouseEventArgs(MouseButtons.None, 0, 10, grid.ColumnHeadersHeight + 10, -120) });
                WaitFor(() => grid.FirstDisplayedScrollingRowIndex > 0, "Wheel scrolls the program list");
                grid.FirstDisplayedScrollingRowIndex = 0;
                int start = grid.ColumnHeadersHeight + 4 * grid.Rows[0].Height;
                grid.TouchPan(new System.Drawing.Point(20, start), true, false);
                grid.TouchPan(new System.Drawing.Point(20, grid.ColumnHeadersHeight), false, true);
                WaitFor(() => grid.FirstDisplayedScrollingRowIndex > 0, "Touch pan scrolls the program list");
            }
        }

        private static void CheckBatchSql(string root, string standardRoot, string shared)
        {
            string batchFolder = Path.Combine(root, "Batch");
            string lease = Path.Combine(batchFolder, "Lease");
            string cashier = Path.Combine(batchFolder, "CashDesk");
            string mobile = Path.Combine(batchFolder, "Mobile");
            const string prior = "Data Source=old;Initial Catalog=test;Integrated Security=False;User ID=manual";
            Fixture(lease, "SkiLeaseLocal.config", "LocalConfig", prior);
            Fixture(cashier, "local.config", "LocalConfig", prior);
            var targets = new[]
            {
                BarsSqlConfiguration.ForInstalledPackage("Bars.Lease_v2.12.2.168.exe", lease, standardRoot, shared),
                BarsSqlConfiguration.ForInstalledPackage("Bars.CashDesk_v2.12.2.168.exe", cashier, standardRoot, shared),
                BarsSqlConfiguration.ForInstalledPackage("Bars.Mobile.Reports_v2.12.1.168.exe", mobile, standardRoot, shared)
            };
            Check(targets[2].Path == Path.Combine(shared, "SkiMobileUploadClientConfig.xml"), "Batch honors the Mobile Reports shared path");
            int offers = 0;
            using (var form = new BarsProgramsForm())
            {
                form.ShowBatchSqlSettings(targets, dialog =>
                {
                    offers++;
                    return Task.FromResult(DialogResult.Cancel);
                }).GetAwaiter().GetResult();
            }
            Check(offers == 1, "The post-install flow opens one dialog for all completed packages");

            const string testPassword = "fixture-standard";
            {
                using (var owner = new Form())
                {
                    owner.Show();
                    int checks = 0;
                    using (var dialog = new BarsSqlDialog(ThemePalette.Create(true), null, targets, connect: (settings, list, token) =>
                    {
                        checks++;
                        return Task.FromResult(Empty);
                    }, initialPassword: () => testPassword))
                    {
                        var layout = Workspace(dialog);
                        var standard = (BrandCheckBox)layout.GetControlFromPosition(0, 3);
                        var server = layout.GetControlFromPosition(1, 0).Controls.OfType<SqlChoiceField>().Single();
                        var database = layout.GetControlFromPosition(1, 4).Controls.OfType<SqlChoiceField>().Single();
                        var user = layout.GetControlFromPosition(1, 1).Controls.OfType<BrandTextBox>().Single();
                        var password = layout.GetControlFromPosition(1, 2).Controls.OfType<BrandTextBox>().Single();
                        var status = layout.GetControlFromPosition(0, 6).Controls.OfType<JournalTextBox>().Single();
                        var save = FooterButton(dialog, "Сохранить");
                        var result = ModuleNavigation.ShowOwnedAsync(owner, dialog, false);
                        server.Text = "batch-server";
                        database.Text = "batch-db";
                        user.Text = "custom";
                        password.Text = "custom-password";
                        var programs = layout.GetControlFromPosition(0, 5).Controls.OfType<ServiceGrid>().Single();
                        int before = programs.Height;
                        standard.Checked = true;
                        Application.DoEvents();
                        Check(user.Text == "sa" && password.Text == testPassword && !user.Visible && !password.Visible &&
                            !layout.GetControlFromPosition(0, 1).Visible && !layout.GetControlFromPosition(0, 2).Visible,
                            "The checkbox hides both credential rows and provides the standard credentials");
                        WaitFor(() => programs.Height > before, "Collapsing the credential rows gives their space to the list");
                        standard.Checked = false;
                        Check(user.Text == "custom" && password.Text == "custom-password" && user.Visible && password.Visible && user.Enabled && password.Enabled,
                            "Unchecking restores editable custom credentials");
                        standard.Checked = true;

                        using (var locked = new FileStream(targets[1].Path, FileMode.Open, FileAccess.Read, FileShare.None))
                        {
                            save.PerformClick();
                            WaitFor(() => save.Enabled && status.Text.Contains("Сохранено: 2 из 3."), "Batch completes available files and keeps the dialog open");
                            Check(!result.IsCompleted && status.Text.Contains("Bars.CashDesk") && status.Text.Contains(targets[1].Path) &&
                                status.Text.Contains("занят другой программой"), "Failure specifies both the program and exact file");
                            Check(!standard.Enabled && !server.Enabled, "Batch settings stay fixed after a partial save");
                            Check(Equals(programs.CurrentRow.Cells[0].Value, "Барс Кассир") &&
                                Equals(programs.CurrentRow.Cells[1].Value, "Не сохранено") &&
                                Equals(programs.Rows[0].Cells[1].Value, "Сохранено"), "The batch list selects the failed program and shows results per row");
                            programs.CurrentCell = programs.Rows[0].Cells[0];
                            Check(status.Text.Contains(targets[0].Path) && !status.Text.Contains("занят другой программой"),
                                "Selecting a different program shows only that program's details");
                        }
                        save.PerformClick();
                        WaitFor(() => result.IsCompleted, "Batch closes after a successful retry");
                        Check(result.Result == DialogResult.OK && checks == 1, "The same SQL settings are validated once for the queue");
                    }
                }
            }

            Check(Directory.GetFiles(lease, "*.bak").Length == 1 && Directory.GetFiles(cashier, "*.bak").Length == 1,
                "Retry updates only the pending config and backs up each previous file once");
            foreach (var target in targets)
            {
                var xml = new XmlDocument();
                xml.Load(target.Path);
                var saved = new SqlConnectionStringBuilder(xml.DocumentElement.SelectSingleNode("ConnectionString").InnerText);
                Check(saved.DataSource == "batch-server" && saved.InitialCatalog == "batch-db" && saved.UserID == "sa",
                    target.Program + " received the common SQL settings");
                if (target.Program == "Bars.CashDesk") Check(saved.MaxPoolSize == 2000, "Batch preserves the CashDesk pool rule");
            }
        }

        [STAThread]
        private static int Main()
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            int result = 1;
            using (var context = new ApplicationContext())
            {
                EventHandler run = null;
                run = delegate
                {
                    Application.Idle -= run;
                    try { result = RunChecks(); }
                    finally { context.ExitThread(); }
                };
                Application.Idle += run;
                Application.Run(context);
            }
            return result;
        }

        private static int RunChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "bars-sql-" + Guid.NewGuid().ToString("N"));
            try
            {
                string standard = Path.Combine(root, "Program Files (x86)", "DataKrat");
                string shared = Path.Combine(root, "ProgramData", "ДатаКрат", "Барс");
                string local = Path.Combine(root, "Bars");
                Func<string, string, BarsSqlConfiguration[]> find = (package, deployed) =>
                    BarsSqlConfiguration.FindForPackage(package + "_v2.12.1.168.exe", deployed, standard, shared, Empty, new[] { local });

                string standardAdmin = Path.Combine(standard, "Administrator");
                string localAdmin = Path.Combine(local, "Administrator");
                Install(standardAdmin, "Bars.Administrator");
                Install(localAdmin, "Bars.Administrator");
                var sharedAdmin = Fixture(shared, "SkiLocal.config", "LocalConfig");
                var localAdminConfig = Fixture(localAdmin, "SkiLocal.config", "LocalConfig");
                var wrongAdmin = Fixture(standardAdmin, "SkiLocal.config", "LocalConfig");
                var adminCandidates = find("Bars.Administrator", null);
                Check(adminCandidates.Select(candidate => candidate.Path).OrderBy(path => path).SequenceEqual(
                    new[] { sharedAdmin, localAdminConfig }.OrderBy(path => path)), "Both installed Administrator configurations are offered");
                CheckPicker(new[] { sharedAdmin, localAdminConfig });
                Check(Save(adminCandidates.Single(candidate => candidate.Path == sharedAdmin)).MaxPoolSize == 100, "Administrator keeps its pool size");
                Check(File.ReadAllText(wrongAdmin).Contains(Original) && File.ReadAllText(localAdminConfig).Contains(Original),
                    "Saving one Administrator configuration leaves the other copies intact");
                Check(find("Bars.Administrator", localAdmin).Single().Path == localAdminConfig, "Known deployment disambiguates");

                string cashier = Path.Combine(root, "DataKrat-Custom", "CashDesk");
                Install(cashier, "Bars.CashDesk");
                var cashierConfig = Fixture(cashier, "local.config", "LocalConfig");
                var extraLease = Fixture(cashier, "SkiLeaseLocal.config", "LocalConfig");
                var customCashier = BarsSqlConfiguration.FindForPackage("Bars.CashDesk.exe", null, standard, shared, new[] { cashier }, Empty).Single();
                Check(customCashier.Path == cashierConfig && Save(customCashier).MaxPoolSize == 2000, "CashDesk selects local.config and gets pool size 2000");
                Check(File.ReadAllText(extraLease).Contains(Original), "CashDesk leaves SkiLeaseLocal.config intact");

                string leaseFolder = Path.Combine(local, "FreshLease");
                string leaseConfig = Path.Combine(leaseFolder, "SkiLeaseLocal.config");
                Install(leaseFolder, "Bars.Lease");
                var freshLease = find("Bars.Lease", leaseFolder).Single();
                Check(freshLease.IsNew && freshLease.Path == leaseConfig && !File.Exists(leaseConfig) &&
                    String.IsNullOrEmpty(freshLease.Entries[0].Read().DataSource), "A fresh Lease can be configured before its first start");
                var settings = new SqlConnectionStringBuilder { DataSource = "test-server", InitialCatalog = "test-base", UserID = "fixture" };
                freshLease.Save(freshLease.Entries[0], settings);
                var leaseXml = new XmlDocument();
                leaseXml.Load(leaseConfig);
                Check(leaseXml.DocumentElement.Name == "LocalConfig" &&
                    new SqlConnectionStringBuilder(leaseXml.DocumentElement.SelectSingleNode("ConnectionString").InnerText).DataSource == "test-server" &&
                    leaseXml.DocumentElement.SelectNodes("*").Count == 1,
                    "Initial save creates only the connection field in the confirmed Lease XML format");
                foreach (bool dark in new[] { false, true }) CheckSaveDialog(find("Bars.Lease", leaseFolder).Single(), dark);
                Check(!find("Bars.Lease", leaseFolder).Single().IsNew, "A reopened dialog reads the saved file");

                string freshShared = Path.Combine(root, "NotCreatedYet");
                string mobileFolder = Path.Combine(local, "FreshMobile");
                Install(mobileFolder, "Bars.Mobile.Reports.Client");
                var freshMobile = BarsSqlConfiguration.FindForPackage("Bars.Mobile.Reports.exe", mobileFolder, standard, freshShared, Empty, Empty).Single();
                Check(freshMobile.IsNew && !Directory.Exists(freshShared), "Finding a missing shared config has no filesystem effects");
                Directory.CreateDirectory(freshShared);
                string newerFile = Fixture(freshShared, Path.GetFileName(freshMobile.Path), "SkiMobileUploadClientConfig",
                    "Data Source=newer;Max Pool Size=44");
                var newerBytes = File.ReadAllBytes(newerFile);
                freshMobile.Save(freshMobile.Entries[0], settings);
                var currentMobile = BarsSqlConfiguration.FindForPackage("Bars.Mobile.Reports.exe", mobileFolder, standard, freshShared, Empty, Empty).Single();
                Check(currentMobile.Entries[0].Read().DataSource == "test-server" && currentMobile.Entries[0].Read().MaxPoolSize == 44,
                    "An appeared file preserves the latest unrelated SQL options");
                var mobileXml = new XmlDocument();
                mobileXml.Load(currentMobile.Path);
                Check(mobileXml.DocumentElement.SelectSingleNode("OtherSetting") != null, "An appeared file preserves other XML fields");
                Check(File.ReadAllBytes(Directory.GetFiles(freshShared, "*.bak").Single()).SequenceEqual(newerBytes),
                    "The replacement produces a byte-for-byte backup");

                string invalidXml = "<SkiMobileUploadClientConfig><unclosed>";
                File.WriteAllText(currentMobile.Path, invalidXml);
                currentMobile.Save(currentMobile.Entries[0], settings);
                Check(Directory.GetFiles(freshShared, "*.bak").Any(backup => File.ReadAllText(backup) == invalidXml),
                    "A malformed file is backed up before replacing it with defaults");
                mobileXml.Load(currentMobile.Path);
                Check(mobileXml.DocumentElement.SelectNodes("*").Count == 1, "An invalid file is replaced with a minimal valid SQL configuration");

                File.Delete(currentMobile.Path);
                currentMobile.Save(currentMobile.Entries[0], settings);
                Check(File.Exists(currentMobile.Path), "A file removed while the dialog is open can be recreated");

                File.Delete(Path.Combine(leaseFolder, "Bars.Lease.exe"));
                File.Delete(Path.Combine(mobileFolder, "Bars.Mobile.Reports.Client.exe"));
                foreach (var profile in new[]
                {
                    new[] { "AgreementManager", "SkiAgreementManager.config", "LocalConfig" },
                    new[] { "Cashdesk.CustomerDisplay", "CashDesk.CustomerDisplay.config", "CustomerLocalConfig" },
                    new[] { "DashBoard", "SkiDashBoardConfig.xml", "SkiDashBoardConfig" },
                    new[] { "Exporter", "iExporterLocal.config", "ExporterLocalConfig" },
                    new[] { "Insurance.Export", "Bars.Insurance.Export.config", "LocalConfig" },
                    new[] { "Lease", "SkiLeaseLocal.config", "LocalConfig" },
                    new[] { "Lease.Reservation.Manager", "LeaseManagerConfig.config", "LocalConfig" },
                    new[] { "Mobile.Reports", "SkiMobileUploadClientConfig.xml", "SkiMobileUploadClientConfig" },
                    new[] { "PassMonitor", "MonitorLocal.config", "LocalConfig" },
                    new[] { "PlaceRetail.SchemeLoader", "SchemeLoader.config", "LocalConfig" },
                    new[] { "PoolExportMaster", "PoolExportLocal.config", "LocalConfig" },
                    new[] { "Reporter", "ReporterLocal.config", "ReporterLocalConfig" },
                    new[] { "Reporter.Counter", "Counter.config", "LocConfig" },
                    new[] { "Trainers", "SenseiLocal.config", "SenseiLocalConfig" },
                    new[] { "Trainers.Monitor", "TrainersConfig.xml", "LocalTrainersConfig" },
                    new[] { "Video", "VideoService.config", "VideoConfig" },
                    new[] { "ZoneMonitor", "ZoneMonitor.config", "LocalConfig" }
                })
                {
                    bool mobile = profile[0] == "Mobile.Reports";
                    bool dashboard = profile[0] == "DashBoard";
                    bool zone = profile[0] == "ZoneMonitor";
                    string product = "Bars." + profile[0];
                    Check(BarsSqlConfiguration.OfferAfterInstall(product + "_v2.12.1.168.exe"), "Eligible package offers SQL after installation");
                    string folder = Path.Combine(dashboard || zone ? standard : local, profile[0]);
                    Install(folder, product + (mobile ? ".Client" : ""));
                    var expected = Fixture(mobile || zone ? shared : folder, profile[1], profile[2], dashboard ? "" : Original);
                    var decoy = Fixture(folder, product + ".exe.config", "LocalConfig");
                    var actual = find(product, null).Single();
                    Check(actual.Path == expected, product + " selects its exact configuration file");
                    if (dashboard) Check(String.IsNullOrEmpty(actual.Entries[0].Read().DataSource), "Empty DashBoard connection is editable");
                    Save(actual);
                    Check(File.ReadAllText(decoy).Contains(Original), product + " leaves the adjacent decoy untouched");
                    File.Delete(expected);
                    var fresh = find(product, null).Single();
                    Check(fresh.IsNew && fresh.Entries[0].Read().DataSource.Length == 0, product + " has a blank SQL field in its native template");
                    fresh.Save(fresh.Entries[0], settings);
                    var xml = new XmlDocument();
                    xml.Load(expected);
                    Check(xml.DocumentElement.Name == profile[2] && xml.DocumentElement.SelectNodes("*").Count == 1,
                        product + " writes only the SQL node in the correct document root");
                }

                foreach (string excluded in new[] { "Pos.Kiosk.StyleEditor", "DataExchange", "DataExchange.Pool", "Pos.Kiosk", "Application.Service" })
                {
                    string product = "Bars." + excluded;
                    Check(!BarsSqlConfiguration.OfferAfterInstall(product + "_v2.12.1.168.exe"), "Excluded package does not offer SQL after installation");
                    string folder = Path.Combine(local, excluded);
                    Install(folder, product);
                    Fixture(folder, product + ".exe.config", "LocalConfig");
                    try
                    {
                        find(product, folder);
                        throw new Exception(product + " was allowed to configure SQL");
                    }
                    catch (InvalidOperationException error)
                    {
                        Check(error.Message.Contains("недоступна"), product + " remains outside SQL configuration");
                    }
                }

                string generic = Path.Combine(local, "NewProgram");
                Install(generic, "Bars.NewProgram");
                var genericFile = Fixture(generic, "Bars.NewProgram.exe.config", "LocalConfig");
                Check(find("Bars.NewProgram", null).Single().Path == genericFile, "Generic discovery remains available for other programs");
                string configPath = Path.Combine(local, "SkiLocal.config");
                Check(BarsSqlDialog.SaveFailureMessage(new UnauthorizedAccessException(), configPath).Contains("отказала в записи"),
                    "An access error describes the failed write after a successful SQL connection");
                Check(BarsSqlDialog.SaveFailureMessage(new IOException("locked", unchecked((int)0x80070020)), configPath).Contains("занят другой программой"),
                    "A sharing violation identifies the blocked file");
                Check(BarsSqlDialog.SaveFailureMessage(new BarsSqlConfiguration.ConfigChangedException(), configPath).Contains("«Сохранить» ещё раз"),
                    "A repeatedly changing file can be retried in the same dialog");
                CheckBatchSql(root, standard, Path.Combine(root, "BatchShared"));
                CheckQueueLayout(root);
                CheckServicesSql(root);
                CheckPrefilledAddress(local, find);
                var discoveryFixture = find("Bars.NewProgram", null).Single();
                CheckConnectionStatusColors(discoveryFixture);
                CheckDiscoveryDialog(discoveryFixture, false);
                CheckDiscoveryDialog(discoveryFixture, true);
                Console.WriteLine("PASS: SQL storage, one batch dialog, hidden credentials, scrollable lists, 100–200% layout, address positioning and targeted retry.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
