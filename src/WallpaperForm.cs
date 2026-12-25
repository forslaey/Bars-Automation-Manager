using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class WallpaperForm : BrandWindow
    {
        internal const string Computer = "КОМПЬЮТЕР";
        internal const string Kiosk = "КСО";
        internal string Category { get; private set; }

        internal WallpaperForm(ThemePalette colors)
        {
            ConfigureWindow(this, colors);
            var layout = ButtonsLayout();
            AddCategory(layout, colors, Computer, 0);
            AddCategory(layout, colors, Kiosk, 1);
            Controls.Add(layout);
        }

        private void AddCategory(TableLayoutPanel layout, ThemePalette colors, string category, int column)
        {
            var button = WallpaperButton(colors, category, column == 1);
            button.Click += delegate { Category = category; DialogResult = DialogResult.OK; };
            layout.Controls.Add(button, column * 2, 0);
        }

        internal static string[] Images(string root, string category)
        {
            if (root == null) throw new DirectoryNotFoundException("Папка _wallpers не найдена в комплекте Барс.");
            if (category != Computer && category != Kiosk) throw new ArgumentException("Неизвестная категория обоев.");
            ToolsDeployment.SafePath(root);
            string folder = Path.Combine(root, category);
            if (category == Computer && !Directory.Exists(folder)) folder = Path.Combine(root, "КАССА");
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Папка обоев не найдена. " + folder);
            ToolsDeployment.SafePath(folder);
            string[] extensions = { ".png", ".jpg", ".jpeg", ".bmp" };
            var files = Directory.GetFiles(folder)
                .Where(file => extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) &&
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) throw new IOException("В папке нет изображений PNG, JPG или BMP. " + folder);
            return files;
        }

        internal static string Preview(Form owner, ThemePalette colors, string[] files)
        {
            var area = Screen.FromControl(owner).WorkingArea;
            Type shellType = Type.GetTypeFromProgID("Shell.Application", true);
            object shell = Activator.CreateInstance(shellType);
            try
            {
                using (var desktop = new DesktopWallpaperSession())
                using (var dialog = new WallpaperPreviewForm(colors, area, files, desktop.Show, desktop.Commit))
                {
                    ShowDesktopPreview(owner, dialog,
                        () => shellType.InvokeMember("MinimizeAll", BindingFlags.InvokeMethod, null, shell, null),
                        () => shellType.InvokeMember("UndoMinimizeALL", BindingFlags.InvokeMethod, null, shell, null),
                        () =>
                        {
                            if (dialog.Saved) return;
                            try { desktop.Restore(); }
                            catch { dialog.KeepPreviewFiles(); throw; }
                        });
                    return dialog.SavedPath;
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        internal static void ShowDesktopPreview(Form owner, Form dialog, Action minimize, Action restoreWindows, Action restoreWallpaper)
        {
            // Hide the manager's windows before asking Explorer to minimize other apps.
            // That keeps our windows out of Explorer's minimize/restore sequence.
            var hidden = Application.OpenForms.Cast<Form>()
                .Where(form => form != owner && form != dialog && form.Visible && !form.IsDisposed &&
                    form.WindowState != FormWindowState.Minimized).ToArray();
            bool ownerWasVisible = owner.Visible;
            bool shellMinimized = false, restored = false;
            Exception restoreError = null;
            Action restore = delegate
            {
                if (restored) return;
                restored = true;
                try { restoreWallpaper(); }
                catch (Exception error) { restoreError = error; }
                try { if (shellMinimized) restoreWindows(); }
                catch (Exception error) { if (restoreError == null) restoreError = error; }
                finally
                {
                    foreach (var form in hidden)
                        if (!form.IsDisposed && !form.Disposing && !form.Visible) form.Show();
                    if (ownerWasVisible && !owner.IsDisposed && !owner.Disposing && !owner.Visible) owner.Show();
                }
            };
            FormClosingEventHandler closing = (sender, args) =>
            {
                if (!args.Cancel) restore();
            };
            dialog.FormClosing += closing;
            try
            {
                foreach (var form in hidden) form.Hide();
                if (ownerWasVisible) owner.Hide();
                minimize();
                shellMinimized = true;
                dialog.ShowDialog(owner);
            }
            finally
            {
                dialog.FormClosing -= closing;
                restore();
            }
            if (restoreError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreError).Throw();
        }

        internal static void ConfigureWindow(Form form, ThemePalette colors)
        {
            form.Text = "Применить обои";
            form.Icon = BrandAssets.LoadIcon();
            form.Font = new Font("Segoe UI", 10F);
            NativeWindowTheme.Bind(form, () => colors.Dark);
            form.StartPosition = FormStartPosition.CenterParent;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = form.ShowInTaskbar = false;
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.ClientSize = new Size(430, 82);
            form.BackColor = colors.Canvas;
            form.ForeColor = colors.Text;
        }

        internal static TableLayoutPanel ButtonsLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 3, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ModuleNavigation.ActionGap));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return layout;
        }

        internal static BrandButton WallpaperButton(ThemePalette colors, string text, bool primary)
        {
            return new BrandButton { Text = text, Palette = colors, Primary = primary, Dock = DockStyle.Fill,
                Margin = Padding.Empty };
        }
    }

    internal sealed class WallpaperPreviewForm : BrandWindow
    {
        private readonly string[] images;
        private readonly Action<string> show;
        private readonly Action<string> commit;
        private readonly Func<string, string> saveImage;
        private readonly string stage;
        private readonly BrandButton previous, more, confirm;
        private readonly TableLayoutPanel actions;
        private readonly System.Collections.Generic.List<int> history = new System.Collections.Generic.List<int>();
        private readonly System.Collections.Generic.LinkedList<Tuple<int, string>> preparedImages =
            new System.Collections.Generic.LinkedList<Tuple<int, string>>();
        private const int CachedPreviewCount = 3;
        private int historyIndex = -1;
        private int nextIndex;
        private string current;
        private bool busy, keepFiles;
        internal bool Saved { get { return SavedPath != null; } }
        internal string SavedPath { get; private set; }

        internal WallpaperPreviewForm(ThemePalette colors, Rectangle area, string[] images, Action<string> show, Action<string> commit,
            Func<string, string> saveImage = null, string stagingRoot = null)
        {
            if (images.Length == 0) throw new ArgumentException("Список обоев пуст.");
            this.images = images; this.show = show; this.commit = commit;
            this.saveImage = saveImage ?? WallpaperProfiles.SaveImage;
            stage = Path.Combine(stagingRoot ?? ApplicationStorage.DirectoryPath, "WallpaperPreview-" + Guid.NewGuid().ToString("N"));

            WallpaperForm.ConfigureWindow(this, colors);
            Text = "Просмотр обоев";
            StartPosition = FormStartPosition.Manual;
            Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
            TopMost = true;
            actions = WallpaperForm.ButtonsLayout();
            previous = WallpaperForm.WallpaperButton(colors, "НАЗАД", false);
            more = WallpaperForm.WallpaperButton(colors, "ДАЛЬШЕ", false);
            confirm = WallpaperForm.WallpaperButton(colors, "ОСТАВЛЯЙ", true);
            previous.Enabled = more.Enabled = confirm.Enabled = false;
            previous.Click += async delegate { await Navigate(-1); };
            more.Click += async delegate { await Navigate(1); };
            confirm.Click += async delegate { await Confirm(); };
            actions.Controls.Add(more, 0, 0);
            actions.Controls.Add(confirm, 2, 0);
            AddPreviousButton();
            Controls.Add(actions);
            Load += delegate
            {
                Bounds = WindowPlacement.Fit(new Rectangle(area.Right - Width - 18, area.Bottom - Height - 18, Width, Height), area);
            };
            Shown += async delegate { await Navigate(1); };
            FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
        }

        private async Task Navigate(int direction)
        {
            if (busy || (direction < 0 && historyIndex <= 0)) return;
            SetBusy(true);
            int target = historyIndex + direction;
            try
            {
                bool newImage = target == history.Count;
                int index = newImage ? nextIndex : history[target];
                var prepared = preparedImages.FirstOrDefault(image => image.Item1 == index);
                if (prepared == null)
                    using (PerformanceTrace.Begin("wallpaper.preview.prepare"))
                        prepared = await Task.Run(() => PreparePreview(index, newImage));
                bool cached = preparedImages.Contains(prepared);
                try
                {
                    using (PerformanceTrace.Begin("wallpaper.preview.apply"))
                        show(prepared.Item2);
                }
                catch { if (!cached) DeletePreview(prepared.Item2); throw; }
                current = prepared.Item2;
                if (cached) preparedImages.Remove(prepared);
                preparedImages.AddFirst(prepared);
                if (preparedImages.Count > CachedPreviewCount)
                {
                    DeletePreview(preparedImages.Last.Value.Item2);
                    preparedImages.RemoveLast();
                }
                if (newImage)
                {
                    history.Add(prepared.Item1);
                    nextIndex = (prepared.Item1 + 1) % images.Length;
                }
                historyIndex = target;
            }
            catch (Exception error)
            {
                BrandMessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
            if (current == null) Close();
        }

        private void AddPreviousButton()
        {
            actions.SuspendLayout();
            actions.ColumnCount = 5;
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, actions.ColumnStyles[1].Width));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            actions.SetColumn(confirm, 4);
            actions.SetColumn(more, 2);
            actions.Controls.Add(previous, 0, 0);
            previous.TabIndex = 0;
            more.TabIndex = 1;
            confirm.TabIndex = 2;
            actions.ResumeLayout();
        }

        private Tuple<int, string> PreparePreview(int index, bool skipInvalid)
        {
            ToolsDeployment.SafePath(stage);
            Directory.CreateDirectory(stage);
            ToolsDeployment.SafePath(stage);
            Exception lastError = null;
            for (int attempt = 0; attempt < (skipInvalid ? images.Length : 1); attempt++)
            {
                int candidate = (index + attempt) % images.Length;
                var cached = preparedImages.FirstOrDefault(image => image.Item1 == candidate);
                if (cached != null) return cached;
                string file = images[candidate];
                try
                {
                    ToolsDeployment.SafePath(file);
                    using (var image = OpenPreviewImage(file))
                    {
                        string path = Path.Combine(stage, Guid.NewGuid().ToString("N") + ".bmp");
                        image.Save(path, ImageFormat.Bmp);
                        return Tuple.Create(candidate, path);
                    }
                }
                catch (Exception error)
                {
                    if (!(error is ArgumentException || error is IOException || error is ExternalException || error is UnauthorizedAccessException)) throw;
                    lastError = error;
                }
            }
            throw new IOException("Не удалось открыть изображения из выбранной папки.", lastError);
        }

        private static Image OpenPreviewImage(string path)
        {
            try { return Image.FromFile(path); }
            catch (OutOfMemoryException error)
            {
                // GDI+ reports unsupported or corrupt image data using this exception.
                throw new IOException("Не удалось прочитать изображение. " + path, error);
            }
        }

        private async Task Confirm()
        {
            if (busy || current == null) return;
            SetBusy(true);
            try
            {
                string saved = await Task.Run(() => saveImage(current));
                commit(saved);
                SavedPath = saved;
            }
            catch (Exception error)
            {
                BrandMessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
            if (Saved) Close();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            previous.Enabled = !value && historyIndex > 0;
            more.Enabled = !value && images.Length > 1;
            confirm.Enabled = !value && current != null;
        }

        internal void KeepPreviewFiles() { keepFiles = true; }

        private static void DeletePreview(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !keepFiles)
                PackageZipExtraction.CleanupFolder(stage, "Не удалось удалить временные обои. ", null);
            base.Dispose(disposing);
        }
    }
}
