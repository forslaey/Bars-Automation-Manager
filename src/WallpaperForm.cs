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

        internal static string Preview(Form owner, ThemePalette colors, string[] files, Func<string, Task<string>> applyProfiles)
        {
            var area = Screen.FromControl(owner).WorkingArea;
            FormWindowState originalState = owner.WindowState;
            Type shellType = Type.GetTypeFromProgID("Shell.Application", true);
            object shell = Activator.CreateInstance(shellType);
            bool minimized = false;
            try
            {
                using (var desktop = new DesktopWallpaperSession())
                using (var dialog = new WallpaperPreviewForm(colors, area, files, desktop.Show, desktop.Commit, applyProfiles))
                {
                    shellType.InvokeMember("MinimizeAll", BindingFlags.InvokeMethod, null, shell, null);
                    minimized = true;
                    owner.WindowState = FormWindowState.Minimized;
                    try { dialog.ShowDialog(); }
                    finally
                    {
                        if (!dialog.Saved)
                        {
                            try { desktop.Restore(); }
                            catch { dialog.KeepPreviewFiles(); throw; }
                        }
                    }
                    return dialog.Warning;
                }
            }
            finally
            {
                try
                {
                    if (minimized) shellType.InvokeMember("UndoMinimizeALL", BindingFlags.InvokeMethod, null, shell, null);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(shell);
                    if (!owner.IsDisposed)
                    {
                        owner.WindowState = originalState;
                        if (owner.Visible) owner.Activate();
                    }
                }
            }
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
        private readonly Func<string, Task<string>> applyProfiles;
        private readonly Func<string, string> saveImage;
        private readonly string stage;
        private readonly BrandButton more, confirm;
        private int nextIndex;
        private string current;
        private bool busy, keepFiles;
        internal bool Saved { get; private set; }
        internal string Warning { get; private set; }

        internal WallpaperPreviewForm(ThemePalette colors, Rectangle area, string[] images, Action<string> show, Action<string> commit,
            Func<string, Task<string>> applyProfiles, Func<string, string> saveImage = null, string stagingRoot = null)
        {
            if (images.Length == 0) throw new ArgumentException("Список обоев пуст.");
            this.images = images; this.show = show; this.commit = commit;
            this.saveImage = saveImage ?? WallpaperProfiles.SaveImage;
            this.applyProfiles = applyProfiles;
            stage = Path.Combine(stagingRoot ?? ApplicationStorage.DirectoryPath, "WallpaperPreview-" + Guid.NewGuid().ToString("N"));

            WallpaperForm.ConfigureWindow(this, colors);
            Text = "Просмотр обоев";
            StartPosition = FormStartPosition.Manual;
            Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
            TopMost = true;
            var layout = WallpaperForm.ButtonsLayout();
            more = WallpaperForm.WallpaperButton(colors, "ЕЩЁ", false);
            confirm = WallpaperForm.WallpaperButton(colors, "КРУТО", true);
            more.Enabled = confirm.Enabled = false;
            more.Click += async delegate { await Next(); };
            confirm.Click += async delegate { await Confirm(); };
            layout.Controls.Add(more, 0, 0);
            layout.Controls.Add(confirm, 2, 0);
            Controls.Add(layout);
            Load += delegate
            {
                Bounds = WindowPlacement.Fit(new Rectangle(area.Right - Width - 18, area.Bottom - Height - 18, Width, Height), area);
            };
            Shown += async delegate { await Next(); };
            FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
        }

        private async Task Next()
        {
            if (busy) return;
            SetBusy(true);
            string previous = current;
            try
            {
                string prepared = await Task.Run(() => PrepareNext());
                show(prepared);
                current = prepared;
                if (previous != null) DeletePreview(previous);
            }
            catch (Exception error)
            {
                BrandMessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetBusy(false); }
            if (current == null) Close();
        }

        private string PrepareNext()
        {
            ToolsDeployment.SafePath(stage);
            Directory.CreateDirectory(stage);
            ToolsDeployment.SafePath(stage);
            Exception lastError = null;
            for (int attempt = 0; attempt < images.Length; attempt++)
            {
                string file = images[nextIndex];
                nextIndex = (nextIndex + 1) % images.Length;
                try
                {
                    ToolsDeployment.SafePath(file);
                    using (var image = OpenPreviewImage(file))
                    {
                        string path = Path.Combine(stage, Guid.NewGuid().ToString("N") + ".bmp");
                        image.Save(path, ImageFormat.Bmp);
                        return path;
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
                Saved = true;
                try
                {
                    Warning = await applyProfiles(saved);
                }
                catch (Exception error) { Warning = "Не удалось применить обои для других пользователей Windows. " + error.Message; }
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
