using System;
using System.Drawing;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class WorkstationPasswordDialog : BrandWindow
    {
        internal WorkstationPasswordDialog(ThemePalette palette, bool requireAccess = false, string storage = null,
            WorkstationAuthorization control = null, RSA verifier = null)
        {
            Text = "Первичная настройка объекта";
            ClientSize = new Size(552, 254);
            Padding = new Padding(8);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            Font = new Font("Segoe UI", 10);
            Icon = BrandAssets.LoadIcon();
            BackColor = palette.Canvas;
            ForeColor = palette.Text;
            NativeWindowTheme.Bind(this, () => palette.Dark);

            var frame = Card.CreateDialogFrame(palette);
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 8) };
            foreach (int height in new[] { 58, 24, 47, 38, 41 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var intro = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Margin = new Padding(0, 0, 0, 8) };
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            intro.RowStyles.Add(new RowStyle(SizeType.Percent, 53F));
            intro.RowStyles.Add(new RowStyle(SizeType.Percent, 47F));
            intro.Controls.Add(Label("Введи сверхсекретный пароль нашей шараги.", palette.SeaWave), 0, 0);
            intro.Controls.Add(Label("Менеджер проверит его по контрольному файлу комплекта.", palette.Text), 0, 1);
            layout.Controls.Add(intro, 0, 0);
            layout.Controls.Add(new InputCaptionLabel { Text = "Пароль:", ForeColor = palette.Text, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(0, 0, 0, 3) }, 0, 1);
            var password = new BrandTextBox
            {
                AccessibleName = "Пароль", Palette = palette, BackColor = palette.SurfaceAlt, ForeColor = palette.Text,
                UseSystemPasswordChar = true, MaxLength = 128, Dock = DockStyle.Fill, Margin = Padding.Empty
            };
            var passwordFrame = new PathFieldFrame(password) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 6) };
            layout.Controls.Add(passwordFrame, 0, 2);
            var status = Label("", palette.Muted);
            layout.Controls.Add(status, 0, 3);
            var choose = Button("Выбрать папку", palette);
            var save = Button("Сохранить", palette, primary: true);
            var close = Button("Закрыть", palette);
            close.DialogResult = DialogResult.Cancel;
            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            ModuleNavigation.StandardFooter(actions, save, choose, close);
            layout.Controls.Add(actions, 0, 4);
            frame.Controls.Add(layout);
            Controls.Add(frame);

            control = control ?? WorkstationAuthorization.Find(WorkstationMasterPassword.SavedControlPath(storage));
            bool busy = false, saved = WorkstationMasterPassword.Read(storage, verifier) != null;
            Action showControlStatus = delegate
            {
                status.ForeColor = control == null ? palette.Danger : palette.Muted;
                status.Text = control == null ? "Выбери папку комплекта с подписанным _barsmanager\\service.dtk." :
                    saved ? "Пароль сохранён для этой учётной записи." : "Подпись контрольного файла подтверждена.";
            };
            showControlStatus();
            Action update = delegate
            {
                save.Text = requireAccess && saved ? "Открыть менеджер" : "Сохранить";
                save.Enabled = !busy && control != null && (requireAccess && saved || WorkstationMasterPassword.IsValid(password.Text));
                password.Enabled = !busy && control != null && !(requireAccess && saved);
                close.Enabled = choose.Enabled = !busy;
            };
            password.TextChanged += delegate { update(); };
            choose.Click += delegate
            {
                using (var picker = new BrandPathDialog("Выбери папку комплекта", BundleFolders.DefaultRoot, null, null, null,
                    true, false, false))
                {
                    picker.SetTheme(palette.Dark, false);
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        control = WorkstationAuthorization.Load(WorkstationAuthorization.FileIn(picker.SelectedPath), verifier);
                        saved = false;
                        password.Clear();
                        showControlStatus();
                    }
                    catch (Exception error)
                    {
                        if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidDataException ||
                            error is SecurityException || error is CryptographicException || error is ArgumentException)) throw;
                        control = null;
                        saved = false;
                        status.ForeColor = palette.Danger;
                        status.Text = error is FileNotFoundException || error is DirectoryNotFoundException
                            ? "В выбранной папке нет _barsmanager\\service.dtk."
                            : "Не удалось подтвердить подпись контрольного файла.";
                    }
                }
                update();
                if (password.Enabled) password.Focus();
            };
            save.Click += async delegate
            {
                if (!save.Enabled) return;
                if (requireAccess && saved)
                {
                    if (WorkstationMasterPassword.Read(storage, verifier) != null) { DialogResult = DialogResult.OK; Close(); }
                    else { saved = false; showControlStatus(); update(); }
                    return;
                }
                string entered = password.Text;
                busy = true;
                status.ForeColor = palette.Muted;
                status.Text = "Проверяем пароль…";
                update();
                try
                {
                    if (!await Task.Run(() => WorkstationMasterPassword.Save(entered, control, storage, verifier)))
                    {
                        status.ForeColor = palette.Danger;
                        status.Text = "Пароль не подходит. Проверь ввод.";
                        return;
                    }
                    saved = true;
                    password.Clear();
                    status.ForeColor = palette.Good;
                    status.Text = "Пароль сохранён.";
                }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException || error is SecurityException ||
                        error is InvalidDataException || error is CryptographicException || error is ArgumentException)) throw;
                    status.ForeColor = palette.Danger;
                    status.Text = "Не удалось сохранить пароль в Windows.";
                }
                finally { busy = false; update(); if (password.Enabled) password.Focus(); }
            };
            FormClosing += (sender, args) => { if (busy) args.Cancel = true; };
            AcceptButton = save;
            CancelButton = close;
            update();
            Action fitHeight = delegate
            {
                int bottom = PointToClient(actions.PointToScreen(new Point(0, actions.Height))).Y;
                int height = bottom + layout.Padding.Bottom + frame.Padding.Bottom + Padding.Bottom;
                if (ClientSize.Height != height) ClientSize = new Size(ClientSize.Width, height);
                WindowPlacement.Constrain(this);
                actions.PerformLayout();
            };
            Shown += delegate { fitHeight(); if (password.Enabled) password.Focus(); };
            DpiChanged += delegate { if (IsHandleCreated) BeginInvoke(fitHeight); };
        }

        private static Label Label(string value, Color color)
        {
            return new FlushLabel { Text = value, ForeColor = color, Dock = DockStyle.Fill, Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, WrapLines = true, InkLeft = graphics => 0 };
        }

        private static BrandButton Button(string value, ThemePalette palette, bool primary = false)
        {
            var button = new BrandButton { Text = value, Palette = palette, Primary = primary,
                Margin = Padding.Empty };
            return button;
        }
    }
}
