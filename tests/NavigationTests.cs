using System;
using System.Windows.Forms;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace ServiceTool
{
    internal static class NavigationTests
    {
        private static System.Collections.Generic.IEnumerable<Control> Children(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Children(child)) yield return descendant;
            }
        }

        private static Button ButtonWithText(Form owner, string text)
        { return Children(owner).OfType<Button>().Single(button => button.Text == text); }

        private static Card CardFor(Button button)
        {
            for (Control parent = button.Parent; parent != null; parent = parent.Parent)
                if (parent is Card) return (Card)parent;
            throw new InvalidOperationException("Launcher button has no card.");
        }

        private static bool CardAccentVisible(Card card, bool dark)
        {
            Color accent = ThemePalette.Create(dark).SeaWave;
            using (var image = new Bitmap(card.Width, card.Height))
            {
                card.DrawToBitmap(image, card.ClientRectangle);
                for (int y = 0; y < Math.Min(6, card.Height); y++)
                    if (image.GetPixel(card.Width / 2, y).ToArgb() == accent.ToArgb()) return true;
            }
            return false;
        }

        private static void VerifyCardAccentAfterModuleClose()
        {
            var hub = new ManagerHub();
            using (var context = new ManagerApplicationContext(() => hub))
            {
                var move = typeof(Control).GetMethod("OnMouseMove", BindingFlags.Instance | BindingFlags.NonPublic);
                var dialogKey = typeof(ManagerHub).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic);
                var pointer = new object[] { new MouseEventArgs(MouseButtons.None, 0, 25, 16, 0) };
                var library = ButtonWithText(hub, "Менеджер библиотек");
                var bars = ButtonWithText(hub, "Программы и приложения");
                Card libraryCard = CardFor(library), barsCard = CardFor(bars);
                foreach (bool dark in new[] { false, true })
                {
                    hub.SetTheme(dark, false);
                    hub.ActiveControl = library;
                    move.Invoke(library, pointer);
                    if (!CardAccentVisible(libraryCard, dark)) throw new InvalidOperationException("Library hover did not paint immediately.");
                    using (var preview = new Bitmap(hub.Width, hub.Height))
                    {
                        hub.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
                        preview.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "card-frame-dark.png" : "card-frame-light.png"));
                    }

                    var module = new LibraryManagerForm(true);
                    context.OpenModule(typeof(LibraryManagerForm), () => module);
                    Application.DoEvents();
                    if (CardAccentVisible(libraryCard, dark)) throw new InvalidOperationException("The inactive launcher kept the hover.");
                    module.Close();
                    Application.DoEvents();
                    if (context.CurrentWindow != hub) context.ShowHub();
                    Application.DoEvents();
                    hub.SetTheme(dark, false);
                    if (CardAccentVisible(libraryCard, dark)) throw new InvalidOperationException("Returning to the launcher restored a stale border.");
                    move.Invoke(bars, pointer);
                    if (CardAccentVisible(libraryCard, dark) || !CardAccentVisible(barsCard, dark))
                        throw new InvalidOperationException("One mouse move must transfer the highlight immediately.");
                    move.Invoke(library, pointer);
                    if (!CardAccentVisible(libraryCard, dark) || CardAccentVisible(barsCard, dark))
                        throw new InvalidOperationException("Only a single card may be accented.");

                    hub.ActiveControl = library;
                    if (!(bool)dialogKey.Invoke(hub, new object[] { Keys.Tab }) || hub.ActiveControl == library ||
                        !(hub.ActiveControl is BrandButton) || !CardAccentVisible(CardFor((Button)hub.ActiveControl), dark) ||
                        CardAccentVisible(libraryCard, dark))
                        throw new InvalidOperationException("Tab must transfer the highlight to the focused card.");
                }
                hub.Close();
            }
        }

        private static void VerifyWholeCardCanOpen()
        {
            using (var hub = new ManagerHub())
            using (var host = new Form { ClientSize = new Size(420, 230) })
            {
                int opens = 0;
                const BindingFlags handlers = BindingFlags.Instance | BindingFlags.NonPublic;
                var factory = typeof(ManagerHub).GetMethod("ModuleCard", handlers);
                var card = (Card)factory.Invoke(hub, new object[] { "Заголовок", "Описание", "Открыть", new EventHandler((s, e) => opens++) });
                host.Controls.Add(card);
                host.Show();
                Application.DoEvents();

                var down = typeof(Control).GetMethod("OnMouseDown", handlers);
                var move = typeof(Control).GetMethod("OnMouseMove", handlers);
                var up = typeof(Control).GetMethod("OnMouseUp", handlers);
                var click = new object[] { new MouseEventArgs(MouseButtons.Left, 1, 8, 8, 0) };
                var hitTargets = new Control[] { card, card.Controls[0] }.Concat(Children(card).OfType<Label>()).ToArray();
                foreach (var target in hitTargets)
                {
                    int count = opens;
                    down.Invoke(target, click);
                    up.Invoke(target, click);
                    if (opens != count + 1) throw new InvalidOperationException("Click or tap on the card body must open it once.");
                }

                int before = opens;
                down.Invoke(card, click);
                move.Invoke(card, new object[] { new MouseEventArgs(MouseButtons.Left, 0, 90, 8, 0) });
                up.Invoke(card, click);
                var right = new object[] { new MouseEventArgs(MouseButtons.Right, 1, 8, 8, 0) };
                down.Invoke(card, right);
                up.Invoke(card, right);
                if (opens != before) throw new InvalidOperationException("Dragging or using the right button must not open the card.");

                Children(card).OfType<BrandButton>().Single().PerformClick();
                if (opens != before + 1) throw new InvalidOperationException("The existing button activation must still work once.");
                host.Close();
            }
        }

        private sealed class ActionKeyWindow : BrandWindow { }

        private static bool FiltersKey(Control control, Keys key, int messageId = 0x0100)
        {
            Message message = Message.Create(control.Handle, messageId, (IntPtr)key, IntPtr.Zero);
            return Application.FilterMessage(ref message);
        }

        private static void VerifyKeyboardDoesNotTriggerActions()
        {
            using (var window = new ActionKeyWindow())
            using (var hub = new ManagerHub())
            using (var native = new Form())
            using (var popup = new ToolStripDropDown())
            {
                var button = new Button();
                var check = new CheckBox();
                var list = new ListBox();
                var field = new TextBox();
                var path = new TextBox { ReadOnly = true };
                var editor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
                var picker = new BrandComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Palette = ThemePalette.Create(false) };
                popup.Tag = picker;
                var popupList = new ListBox();
                popup.Items.Add(new ToolStripControlHost(popupList));
                window.Controls.AddRange(new Control[] { button, check, list, field, path, editor, picker });
                window.AcceptButton = button;
                var hubButton = ButtonWithText(hub, "Менеджер библиотек");
                window.Show();
                using (new WindowActionKeyFilter())
                {
                    popup.Show(picker, Point.Empty);
                    foreach (var target in new Control[] { window, hubButton, button, check, list, path, picker, popupList })
                    {
                        foreach (Keys key in new[] { Keys.Enter, Keys.Space })
                            if (FiltersKey(target, key) || FiltersKey(target, key, 0x0101))
                                throw new InvalidOperationException("Fresh Enter/Space and key release must reach controls; carried repeat is checked separately.");
                        foreach (Keys key in new[] { Keys.Escape, Keys.Up, Keys.Down, Keys.Tab, Keys.V })
                            if (FiltersKey(target, key))
                                throw new InvalidOperationException("Escape, navigation and existing shortcuts must remain available.");
                    }
                    popup.Close();
                    foreach (var target in new Control[] { field, editor, native })
                        foreach (Keys key in new[] { Keys.Enter, Keys.Space })
                            if (FiltersKey(target, key) || FiltersKey(target, key, 0x0101))
                                throw new InvalidOperationException("Editable fields and external dialogs must retain their normal keys.");
                }
                if (FiltersKey(button, Keys.Space))
                    throw new InvalidOperationException("Removing the keyboard filter must restore normal key routing.");
            }
        }

        private sealed class ActiveModule : Form, IModuleOperation
        {
            internal bool Running = true;
            internal int CloseRequests;
            public string ActiveOperation { get { return Running ? "Тестовая операция" : null; } }
            protected override void OnFormClosing(FormClosingEventArgs e)
            {
                base.OnFormClosing(e);
                CloseRequests++;
                if (Running) e.Cancel = true;
            }
        }

        private static void VerifyBusyExit()
        {
            var hub = new ManagerHub();
            var operation = new ActiveModule();
            int prompts = 0;
            using (var context = new ManagerApplicationContext(() => hub, () => hub, (owner, message) =>
            {
                if (!message.Contains("Тестовая операция")) throw new InvalidOperationException("Active operation omitted.");
                return ++prompts == 1 ? DialogResult.No : DialogResult.Yes;
            }))
            {
                context.OpenModule(typeof(ActiveModule), () => operation);
                ButtonWithText(hub, "Закрыть программу").PerformClick();
                Application.DoEvents();
                if (prompts != 1 || operation.CloseRequests != 0 || hub.IsDisposed)
                    throw new InvalidOperationException("Declining exit must leave the operation intact.");
                ButtonWithText(hub, "Закрыть программу").PerformClick();
                Application.DoEvents();
                if (prompts != 2 || operation.CloseRequests != 1 || hub.IsDisposed)
                    throw new InvalidOperationException("Confirmed exit must wait for the operation.");
                operation.Running = false;
                operation.Close();
                Application.DoEvents();
                if (!hub.IsDisposed || context.CurrentWindow != null)
                    throw new InvalidOperationException("Exit must complete after the last operation closes.");
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr handle);

        private static void VerifyNativeDialog(ManagerHub hub, Form owner, Form other, CommonDialog picker)
        {
            bool checkedWindows = false;
            Exception failure = null;
            using (picker)
            using (var clock = new Timer { Interval = 300 })
            {
                clock.Tick += delegate
                {
                    clock.Stop();
                    try
                    {
                        checkedWindows = true;
                        if (!IsWindowEnabled(hub.Handle) || !IsWindowEnabled(other.Handle) || IsWindowEnabled(owner.Handle))
                            throw new InvalidOperationException("Native file picker must lock only its owner.");
                        hub.Activate();
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { ScopedDialogs.DismissForExit(() => {}); }
                };
                clock.Start();
                if (ScopedDialogs.Show(owner, picker) != DialogResult.Cancel || !checkedWindows)
                    throw new InvalidOperationException("Native file picker did not cancel cleanly.");
            }
            if (failure != null) throw failure;
            if (!IsWindowEnabled(owner.Handle)) throw new InvalidOperationException("Native dialog did not unlock its owner.");
        }

        private static void VerifyOwnedWindows()
        {
            var hub = new ManagerHub();
            using (var context = new ManagerApplicationContext(() => hub, () => hub,
                (owner, message) => { throw new InvalidOperationException("Idle dialog exit asked for confirmation."); }))
            {
                var libraries = new LibraryManagerForm(true);
                var services = new MainForm(null, true);
                context.OpenModule(typeof(LibraryManagerForm), () => libraries);
                var footerNames = new[] { "Журнал", "Компоненты", "Перезагрузка", "В меню", "Закрыть" };
                var footer = footerNames.Select(name => ButtonWithText(libraries, name)).ToArray();
                foreach (var state in new[] { FormWindowState.Normal, FormWindowState.Maximized })
                {
                    libraries.WindowState = state;
                    Application.DoEvents();
                    int gap = footer[1].Left - footer[0].Right;
                    if (gap <= 0 || footer.Any(button => button.Size != footer[0].Size) ||
                        footer.Skip(1).Where((button, index) => button.Left - footer[index].Right != gap).Any())
                        throw new InvalidOperationException("Library footer buttons have unequal dimensions or gaps.");
                }
                ButtonWithText(libraries, "Обновления .NET").PerformClick();
                Application.DoEvents();
                var updates = libraries.OwnedForms.OfType<DotNetUpdatesForm>().Single();
                if (!hub.Enabled || libraries.Enabled || !updates.Enabled || updates.Modal)
                    throw new InvalidOperationException(".NET updates must only lock their owner.");
                context.OpenModule(typeof(MainForm), () => services);
                if (!services.Enabled || !services.Visible) throw new InvalidOperationException("Cannot open another module during .NET updates.");
                ButtonWithText(updates, "Назад").PerformClick();
                Application.DoEvents();
                if (!libraries.Enabled) throw new InvalidOperationException("Returning from .NET did not unlock libraries.");
                var fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var installing = typeof(LibraryManagerForm).GetField("installing", fields);
                var pending = typeof(LibraryManagerForm).GetField("pendingDotNetSource", fields);
                installing.SetValue(libraries, true);
                try
                {
                    var openUpdates = ButtonWithText(libraries, "Обновления .NET");
                    openUpdates.PerformClick();
                    Application.DoEvents();
                    var parallelUpdates = libraries.OwnedForms.OfType<DotNetUpdatesForm>().Single();
                    if (!libraries.Enabled || !parallelUpdates.Enabled || parallelUpdates.Modal)
                        throw new InvalidOperationException("Checking .NET while installing must keep both windows active.");
                    openUpdates.PerformClick();
                    Application.DoEvents();
                    if (libraries.OwnedForms.OfType<DotNetUpdatesForm>().Single() != parallelUpdates)
                        throw new InvalidOperationException("Opening .NET twice must reuse the active window.");
                    string bundle = AppDomain.CurrentDomain.BaseDirectory;
                    var planning = new System.Threading.Tasks.TaskCompletionSource<bool>();
                    var planField = typeof(LibraryManagerForm).GetField("libraryPlanReady", fields);
                    var awaitPlan = typeof(LibraryManagerForm).GetMethod("WaitForLibraryPlan", fields);
                    planField.SetValue(libraries, planning);
                    var publication = System.Threading.Tasks.Task.Run(() => awaitPlan.Invoke(libraries,
                        new object[] { System.Threading.CancellationToken.None }));
                    bool premature;
                    try { premature = publication.Wait(100); }
                    finally { planning.TrySetResult(true); planField.SetValue(libraries, null); }
                    if (premature || !publication.Wait(3000))
                        throw new InvalidOperationException("Verified downloads must wait only until the current plan is fixed.");
                    pending.SetValue(libraries, bundle);
                    libraries.RefreshPendingDotNetAsync().GetAwaiter().GetResult();
                    if (!Object.Equals(pending.GetValue(libraries), bundle))
                        throw new InvalidOperationException("Downloaded installers must wait until the queue releases the catalogue.");
                    parallelUpdates.Close();
                    Application.DoEvents();
                }
                finally { installing.SetValue(libraries, false); }
                libraries.RefreshPendingDotNetAsync().GetAwaiter().GetResult();
                if (pending.GetValue(libraries) != null)
                    throw new InvalidOperationException("The download refresh was not released after installation finished.");

                using (var logs = new LogArchiveDialog(ThemePalette.Create(false), "Служба BARS",
                    new System.Collections.Generic.List<LogDateFolder>(), DateTime.Today))
                {
                    var result = ModuleNavigation.ShowOwnedAsync(services, logs);
                    if (!hub.Enabled || services.Enabled || !logs.Enabled) throw new InvalidOperationException("Log dialog must only lock its owner.");
                    ButtonWithText(logs, "Отмена").PerformClick();
                    Application.DoEvents();
                    if (!result.IsCompleted || result.Result != DialogResult.Cancel || !services.Enabled)
                        throw new InvalidOperationException("Log cancellation was not returned to its owner.");
                }

                ButtonWithText(libraries, "Компоненты").PerformClick();
                Application.DoEvents();
                var features = libraries.OwnedForms.OfType<WindowsFeaturesForm>().Single();
                if (!hub.Enabled || libraries.Enabled || !features.Enabled || features.Modal)
                    throw new InvalidOperationException("Windows components must only lock their owner.");
                ButtonWithText(features, "Назад").PerformClick();
                Application.DoEvents();
                if (!libraries.Enabled) throw new InvalidOperationException("Returning from components did not unlock libraries.");
                VerifyNativeDialog(hub, services, libraries, new OpenFileDialog { Title = "BARS audit: open" });
                VerifyNativeDialog(hub, services, libraries, new SaveFileDialog { Title = "BARS audit: save" });
                VerifyNativeDialog(hub, services, libraries, new FolderBrowserDialog { Description = "BARS audit: folder" });
                using (var remote = new SoftwareRemoteDialog(ThemePalette.Create(false), hub.Icon, "rudesktop"))
                {
                    var completion = ModuleNavigation.ShowOwnedAsync(libraries, remote);
                    var area = Screen.FromControl(libraries).WorkingArea;
                    var origin = libraries.Bounds;
                    var centered = new System.Drawing.Rectangle(origin.Left + (origin.Width - remote.Width) / 2,
                        origin.Top + (origin.Height - remote.Height) / 2, remote.Width, remote.Height);
                    if (remote.Bounds != WindowPlacement.Fit(centered, area))
                        throw new InvalidOperationException("Remote access dialog is not centered over its owner.");
                    remote.Close();
                    Application.DoEvents();
                    if (!completion.IsCompleted) throw new InvalidOperationException("Remote dialog did not close.");
                }
                Children(hub).OfType<Button>().Single(button => button.AccessibleName == "О программе").PerformClick();
                Application.DoEvents();
                var about = hub.OwnedForms.OfType<AboutDialog>().Single();
                if (hub.Enabled || !services.Enabled || !libraries.Enabled || !about.Enabled)
                    throw new InvalidOperationException("About must lock only the launcher.");
                ButtonWithText(services, "Закрыть").PerformClick();
                if (!services.IsDisposed || about.IsDisposed) throw new InvalidOperationException("About prevented closing another module.");
                Children(about).OfType<Button>().Single(button => button.AccessibleName == "Закрыть окно о программе").PerformClick();
                Application.DoEvents();
                if (!hub.Enabled) throw new InvalidOperationException("About did not unlock the launcher.");
                ButtonWithText(libraries, "Компоненты").PerformClick();
                ButtonWithText(hub, "Закрыть программу").PerformClick();
                Application.DoEvents();
                var closing = System.Diagnostics.Stopwatch.StartNew();
                while ((!hub.IsDisposed || !services.IsDisposed || !libraries.IsDisposed) && closing.ElapsedMilliseconds < 5000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(10);
                }
                if (!hub.IsDisposed || !services.IsDisposed || !libraries.IsDisposed)
                    throw new InvalidOperationException("Global exit did not close an open child window and its owner.");
            }
        }

        [STAThread]
        public static int Main()
        {
            // DoEvents can detach WinForms' automatic context between separate windows.
            // Keep async button handlers on the fixture's STA for the entire run.
            var previousContext = System.Threading.SynchronizationContext.Current;
            bool autoInstall = WindowsFormsSynchronizationContext.AutoInstall;
            WindowsFormsSynchronizationContext.AutoInstall = false;
            using (var callbacks = new WindowsFormsSynchronizationContext())
            try
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(callbacks);
                var hub = new ManagerHub();
                using (var context = new ManagerApplicationContext(() => hub, () => hub, (owner, message) => { throw new InvalidOperationException("Idle exit asked for confirmation."); }))
                {
                    var services = new MainForm(null, true);
                    var libraries = new LibraryManagerForm(true);
                    context.OpenModule(typeof(MainForm), () => services);
                    context.OpenModule(typeof(LibraryManagerForm), () => libraries);
                    Application.DoEvents();
                    if (!hub.Visible || !hub.Enabled || !services.Visible || !libraries.Visible)
                        throw new InvalidOperationException("Launcher and both modeless modules remain available.");
                    if (!ModuleNavigation.ReturnToHub() || context.CurrentWindow != hub)
                        throw new InvalidOperationException("Return focuses the existing launcher.");
                    context.OpenModule(typeof(MainForm), () => { throw new InvalidOperationException("Duplicate module created."); });
                    if (context.CurrentWindow != services)
                        throw new InvalidOperationException("Existing module was not activated.");
                    ButtonWithText(services, "Закрыть").PerformClick();
                    if (!services.IsDisposed || libraries.IsDisposed || hub.IsDisposed)
                        throw new InvalidOperationException("Closing a module must leave other windows open.");
                    ButtonWithText(hub, "Закрыть программу").PerformClick();
                    Application.DoEvents();
                    if (!hub.IsDisposed || !libraries.IsDisposed)
                        throw new InvalidOperationException("Idle exit must close all windows.");
                    if (context.CurrentWindow != null)
                        throw new InvalidOperationException("Closing the last window did not end the session.");
                }
                VerifyWholeCardCanOpen();
                VerifyKeyboardDoesNotTriggerActions();
                VerifyCardAccentAfterModuleClose();
                VerifyBusyExit();
                VerifyOwnedWindows();
                Console.WriteLine("PASS: modeless navigation and both idle and active exit paths.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
                WindowsFormsSynchronizationContext.AutoInstall = autoInstall;
            }
        }
    }
}
