using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class FooterLiveTests
    {
        private static System.Collections.Generic.IEnumerable<Control> Walk(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var descendant in Walk(child)) yield return descendant;
            }
        }

        private static void CheckDialogOrder()
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            foreach (bool dark in new[] { false, true })
            {
                var colors = ThemePalette.Create(dark);
                var profile = ServiceInstallProfile.Default(Path.Combine(root, "fixture.exe"));
                var rows = new[] { new BundleDifferenceItem { Path = "Fixture.zip", Allowed = true, Selected = true } };
                CheckPair(new BrandPathDialog("Выбери службу Барса", root, null, "EXE|*.exe", null, false, false, false),
                    "Открыть", "Отмена", dark, true, "service-exe-picker");
                CheckPair(new BrandPathDialog("Сохранение файла", root, null, "ZIP|*.zip", "zip", false, true, true),
                    "Сохранить", "Отмена", dark, true);
                CheckPair(new BrandPathDialog("Выбор папки", root, null, null, null, true, false, true),
                    "Выбрать папку", "Отмена", dark, true);
                CheckPair(new NewFolderNameDialog(colors, null, root), "Создать", "Отмена", dark, true);
                CheckPair(new BundleChoiceDialog(colors, null, new[] { root }), "Выбрать", "Отмена", dark, true);
                CheckPair(new ServiceAccountDialog(colors, profile, true), "Установить", "Отмена", dark, true);
                CheckPair(new ServiceAccountDialog(colors, profile, false), "Сохранить", "Отмена", dark, true);
                CheckPair(new BundleDifferencesForm(rows, true), "Применить", "Отмена", dark, true);
                CheckPair(new BundleCloudDialog(false), "Продолжить", "Отмена", dark, false);
                CheckPair(new TimeZoneDialog(colors), "Применить", "Отмена", dark, true);
                CheckPair(new LogArchiveDialog(colors, "Тест", new System.Collections.Generic.List<LogDateFolder>(), DateTime.Today),
                    "Выбрать путь…", "Отмена", dark, true);
                CheckPair(new BrandMessageDialog("Подтвердить действие?", "Проверка", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button1, colors), "Да", "Нет", dark, true);
                CheckLocalSourceWhileLocked(dark, root);
            }
            Console.WriteLine("PASS: confirmation, exit order, Tab, Enter and Esc in 12 dialogs, both themes.");
        }

        private sealed class ServiceCatalogFixture : BarsPackagesForm
        {
            internal ServiceCatalogFixture(string folder) : base(true, folder) { }
        }

        private static void CheckLocalSourceWhileLocked(bool dark, string root)
        {
            using (var catalog = new ServiceCatalogFixture(root))
            {
                catalog.SetTheme(dark, false);
                catalog.Show();
                Application.DoEvents();
                var path = Walk(catalog).OfType<Label>().Single(label =>
                    label.Text.StartsWith(PackageSourceLabels.LocalBundle + ":", StringComparison.Ordinal));
                catalog.Enabled = false;
                try
                {
                    Application.DoEvents();
                    using (var bitmap = new Bitmap(path.Width, path.Height))
                    {
                        path.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        var ink = ThemePalette.Create(dark).Muted;
                        bool found = false;
                        for (int x = 0; x < bitmap.Width && !found; x++)
                        for (int y = 0; y < bitmap.Height && !found; y++)
                        {
                            var pixel = bitmap.GetPixel(x, y);
                            found = Math.Abs(pixel.R - ink.R) + Math.Abs(pixel.G - ink.G) + Math.Abs(pixel.B - ink.B) < 32;
                        }
                        if (!found) throw new Exception("Local bundle path lost its theme color while the owner was disabled");
                    }
                }
                finally { catalog.Enabled = true; catalog.Close(); }
            }
        }

        private static void CheckPair(Form form, string affirmative, string negative, bool dark, bool shortcuts,
            string screenshot = null)
        {
            using (form)
            {
                var module = form as ManagerModuleForm;
                if (module != null) module.SetTheme(dark, false);
                form.Show();
                Application.DoEvents();
                var actions = Walk(form).OfType<Button>().ToArray();
                var yes = actions.Single(button => button.Text == affirmative);
                var no = actions.Single(button => button.Text == negative);
                if (shortcuts && (form.AcceptButton != yes || form.CancelButton != no))
                    throw new Exception(form.GetType().Name + ": Enter or Esc changed");
                foreach (float scale in new[] { 1F, 1.25F })
                {
                    if (scale != 1F) form.Scale(new SizeF(scale, scale));
                    Application.DoEvents();
                    if (yes.PointToScreen(Point.Empty).X >= no.PointToScreen(Point.Empty).X || yes.TabIndex >= no.TabIndex)
                        throw new Exception(form.GetType().Name + ": order should be " + affirmative + " / " + negative);
                    if (scale == 1F && screenshot != null)
                    {
                        using (var bitmap = new Bitmap(form.Width, form.Height))
                        {
                            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, screenshot + "-" + dark + ".png"));
                        }
                    }
                }
                form.Close();
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                CheckDialogOrder();
                int checkedButtons = 0;
                foreach (bool dark in new[] { false, true })
                foreach (Func<Form> open in new Func<Form>[]
                {
                    () => new LibraryManagerForm(true),
                    () => new SoftwareManagerForm(true),
                    () => new InitialSystemSettingsForm(true),
                    () => new ToolsDeploymentForm(true),
                    () => new BundleDownloadForm(),
                    () => new BarsProgramsForm(),
                    () => new MainForm(null, true),
                })
                using (var form = open())
                {
                    var module = form as ManagerModuleForm;
                    if (module != null) module.SetTheme(dark, false);
                    var services = form as MainForm;
                    if (services != null) services.SetTheme(dark, false);
                    form.Show();
                    Application.DoEvents();
                    using (var graphics = form.CreateGraphics())
                    {
                        int gap = ModuleNavigation.ScaleGap(graphics.DpiX / 96F);
                        foreach (var group in Walk(form).OfType<Button>().Where(b => b.Visible &&
                            b.Parent.GetType().Name == "FooterPanel").GroupBy(b => b.Parent))
                        {
                            var buttons = group.OrderBy(button => button.Left).ToArray();
                            var area = group.Key.DisplayRectangle;
                            string name = form.GetType().Name;
                            if (buttons.Max(b => b.Width) - buttons.Min(b => b.Width) > 1)
                                throw new Exception(name + ": button widths differ by more than a rounding pixel");
                            if (buttons.Last().Right != area.Right)
                                throw new Exception(name + ": footer does not end at the right edge");
                            for (int i = 0; i < buttons.Length; i++)
                            {
                                if (!area.Contains(buttons[i].Bounds) || buttons[i].Top != buttons[0].Top)
                                    throw new Exception(name + ": a button is outside the aligned footer row");
                                if (i > 0 && buttons[i].Left - buttons[i - 1].Right != gap)
                                    throw new Exception(name + ": footer button gap is not " + gap);
                                if (i > 0 && buttons[i - 1].TabIndex >= buttons[i].TabIndex)
                                    throw new Exception(name + ": Tab order differs from the visual order");
                                if (i > 0 && ((BrandButton)buttons[i - 1]).IsExitAction && !((BrandButton)buttons[i]).IsExitAction)
                                    throw new Exception(name + ": confirmation appears after an exit action");
                                checkedButtons++;
                            }
                        }
                    }
                }
                Console.WriteLine("PASS: " + checkedButtons + " footer bounds, spacing and alignment checks in both themes.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}