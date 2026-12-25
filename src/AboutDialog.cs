using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace ServiceTool
{
    internal sealed class AboutDialog : BrandWindow
    {
        internal const int TechnologyTopGap = 32;
        private readonly Font bodyFont = new Font("Segoe UI", 10F);
        private readonly Font titleFont = new Font("Segoe UI", 20F, FontStyle.Bold);
        private readonly Font greetingFont = new Font("Segoe UI Semibold", 11.5F);
        private readonly Font productTitleFont = new Font("Segoe UI", 16F, FontStyle.Bold);
        private readonly Font subtitleFont = new Font("Segoe UI", 11F);
        private readonly Font detailFont = new Font("Segoe UI", 9.5F);
        private readonly Font versionFont = new Font("Segoe UI", 14.25F, FontStyle.Bold);
        private readonly Icon ownedIcon;
        private readonly Bitmap portrait;

        public AboutDialog(ThemePalette palette, Icon applicationIcon, string moduleName = null, string moduleDescription = null,
            int? technologyTopGap = null)
        {
            SuspendLayout();
            ThemePalette colors = palette ?? ThemePalette.Create(true);
            bool isProduct = moduleName == null && moduleDescription == null;
            if (isProduct) portrait = LoadPortrait();
            NativeWindowTheme.Bind(this,()=>colors.Dark);
            if(applicationIcon==null)Icon=BrandAssets.LoadIcon();
            Text = "О программе";
            Font = bodyFont;
            BackColor = colors.Canvas;
            ForeColor = colors.Text;
            ClientSize = isProduct ? new Size(770, 531) : new Size(900, 370);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            if (applicationIcon != null)
            {
                ownedIcon = (Icon)applicationIcon.Clone();
                Icon = ownedIcon;
            }

            int textRow = isProduct ? 2 : 0;
            TableLayoutPanel content = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = portrait == null ? 1 : 2,
                RowCount = 6,
                Padding = isProduct ? new Padding(28, 0, 28, 17) : new Padding(24, 20, 24, 18),
                BackColor = colors.Canvas,
                Margin = Padding.Empty
            };
            int textColumn = 0;
            Label productTitle = null;
            JustifiedText productGreeting = null;
            if (isProduct)
            {
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 104F));
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 16F));
            }
            if (portrait != null)
            {
                content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240F));
                var photo = new PictureBox
                {
                    Image = portrait,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, 0, 20, 0),
                    AccessibleName = "Портрет Полины"
                };
                content.Controls.Add(photo, 0, 1);
                content.SetRowSpan(photo, 4);
                textColumn = 1;
            }
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            if (!isProduct)
            {
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 32F));
                content.Controls.Add(MakeLabel(moduleName ?? "Менеджер автоматизации Барс", titleFont, colors.Text), 0, 0);
                content.Controls.Add(MakeLabel("Автоматизированная установка, обслуживание и настройка программного обеспечения",
                    subtitleFont, colors.Muted), 0, 1);
            }
            else
            {
                productTitle = MakeLabel("МЕНЕДЖЕР АВТОМАТИЗАЦИИ БАРС", productTitleFont, colors.Text);
                content.Controls.Add(productTitle, textColumn, textRow);
                content.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
                var technologies = CreateTechnologyRow(colors, technologyTopGap ?? TechnologyTopGap);
                content.Controls.Add(technologies, 0, 0);
                content.SetColumnSpan(technologies, content.ColumnCount);
            }
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 104F));

            Version version = typeof(AboutDialog).Assembly.GetName().Version;
            if (isProduct)
            {
                var versionLink = new LauncherTitleButton
                {
                    Text = "Версия " + version.ToString(3), Font = versionFont, BackColor = colors.Canvas,
                    RestingInk = colors.Text, SideLines = true,
                    AccessibleDescription = "Показать изменения установленной версии",
                    Dock = DockStyle.Fill, Margin = Padding.Empty
                };
                versionLink.Click += delegate { ManagerUpdates.ShowInstalledReleaseNotes(this, colors, version); };
                content.Controls.Add(versionLink, textColumn, textRow + 1);
            }
            else
            {
                var versionLink = new LinkLabel
                {
                    Text = "Версия " + version.ToString(3), Font = detailFont, Dock = DockStyle.Fill,
                    Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleCenter, BackColor = colors.Canvas,
                    LinkColor = colors.Good, ActiveLinkColor = colors.Text, VisitedLinkColor = colors.Good
                };
                versionLink.LinkClicked += (sender, args) => ManagerUpdates.ShowInstalledReleaseNotes(this, colors, version);
                content.Controls.Add(versionLink, 0, 2);
            }
            const string greeting = "Привет, меня зовут Полина, я написала программу для всех коллег из компании ДатаКрат по Указу одного из ваших. Присылайте предложения для добавления новых функций и обязательно сообщайте об ошибках, сами знаете кому. Тогда программа будет полезной.";
            if (isProduct)
            {
                productGreeting = Prose(greeting, greetingFont, colors.Text);
                productGreeting.Margin = new Padding(0, 12, 0, 0);
                content.Controls.Add(productGreeting, textColumn, textRow + 2);
            }
            else content.Controls.Add(MakeLabel(moduleDescription ?? (moduleName == null ? greeting :
                "Проверка и установка компонентов BARS"), bodyFont, colors.Text), 0, 3);
            TableLayoutPanel actions = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = colors.Canvas,
                Margin = Padding.Empty
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156F));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            Label joke = MakeLabel("Создано с использованием вражеской нейросети, код написан на Rust, C#, PowerShell.\r\nООО НПФ \"ДатаКрат-Е\", г. Екатеринбург, 2026-2027.", detailFont, colors.Muted);
            joke.TextAlign = ContentAlignment.MiddleLeft;

            BrandButton close = new BrandButton
            {
                Text = "Ясненько всё",
                Palette = colors,
                Primary = !isProduct,
                Size = new Size(156, 40),
                Anchor = AnchorStyles.Right,
                Margin = Padding.Empty,
                Font = bodyFont,
                DialogResult = DialogResult.OK,
                AccessibleName = "Закрыть окно о программе"
            };
            actions.Controls.Add(close, 1, 0);
            const string websiteLabel = "datakrat.ru";
            var website = new LinkLabel { Text = websiteLabel, Font = detailFont,
                LinkColor = colors.Good, ActiveLinkColor = colors.Text,
                VisitedLinkColor = colors.Good, TextAlign = ContentAlignment.MiddleLeft,
                AccessibleName = "Сайт ДатаКрат", AutoSize = false, Dock = DockStyle.Fill,
                Margin = Padding.Empty, BackColor = colors.Canvas, LinkArea = new LinkArea(0, websiteLabel.Length) };
            website.LinkClicked += delegate { System.Diagnostics.Process.Start(BrandAssets.WebsiteStartInfo()); };
            actions.Controls.Add(website, 0, 0);
            TableLayoutPanel productLinks = null;
            BrandButton check = null;
            if (isProduct)
            {
                var workstation = new LinkLabel { Text = "Настройки объекта", AccessibleName = "Настройки объекта",
                    Font = detailFont, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    LinkColor = colors.Good, ActiveLinkColor = colors.Text, VisitedLinkColor = colors.Good,
                    BackColor = colors.Canvas, Margin = Padding.Empty };
                workstation.LinkClicked += delegate
                {
                    using (var settings = new WorkstationPasswordDialog(colors)) ScopedDialogs.Show(this, settings);
                };
                var links = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Margin = Padding.Empty };
                links.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                links.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                links.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                actions.Controls.Remove(website);
                links.Controls.Add(website, 0, 0);
                links.Controls.Add(workstation, 0, 1);
                actions.Controls.Add(links, 0, 0);
                check = new BrandButton { Text = "Проверить обновления", AccessibleName = "Проверить обновления",
                    Palette = colors, Font = bodyFont, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    Height = ModuleNavigation.FooterButtonHeight, Margin = new Padding(0, 0, ModuleNavigation.ActionGap, 0) };
                check.Click += delegate { ManagerUpdates.Check(this, true); };
                actions.ColumnCount = 3;
                actions.ColumnStyles.Insert(1, new ColumnStyle(SizeType.Absolute, 230F));
                actions.SetColumn(close, 2);
                actions.Controls.Add(check, 1, 0);
                close.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                productLinks = links;
            }
            else ModuleNavigation.StandardFooter(actions, close);
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2,
                ColumnCount = 1, Margin = Padding.Empty, BackColor = colors.Canvas };
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
            bottom.Controls.Add(joke, 0, 0);
            bottom.Controls.Add(actions, 0, 1);
            content.Controls.Add(bottom, 0, content.RowCount - 1);
            content.SetColumnSpan(bottom, content.ColumnCount);
            if (isProduct)
                AddProductLayout(content, bottom, actions, productLinks, check, close, productTitle, productGreeting, joke);
            else Controls.Add(content);
            AcceptButton = close;
            CancelButton = close;
            if (isProduct) ActiveControl = close;
            ResumeLayout(true);
        }

        private void AddProductLayout(TableLayoutPanel content, TableLayoutPanel credits, TableLayoutPanel actions,
            TableLayoutPanel links, BrandButton check, BrandButton close, Label title, JustifiedText greeting, Label legal)
        {
            credits.Controls.Remove(actions);
            actions.Controls.Remove(links);
            credits.Controls.Add(links, 0, 1);
            content.Padding = new Padding(28, 0, 28, 0);
            actions.Padding = new Padding(28, ModuleNavigation.ActionGap, 28, 17);
            ModuleNavigation.RightAlignedFooterWithWideFirst(actions, 56, check, close);
            var scroll = new FillContentPanel(content) { BackColor = BackColor };
            Controls.Add(TableWorkspace.PinActions(scroll, actions, 67));
            content.RowStyles[4].SizeType = SizeType.Absolute;
            bool fitPending = false;
            Action fit = delegate
            {
                if (fitPending || !IsHandleCreated || IsDisposed) return;
                fitPending = true;
                BeginInvoke((MethodInvoker)delegate
                {
                    fitPending = false;
                    if (IsDisposed || scroll.ClientSize.Width <= content.Padding.Horizontal) return;
                    using (var graphics = CreateGraphics())
                    {
                        float scale = graphics.DpiX / 96f;
                        int fullWidth = scroll.ClientSize.Width - content.Padding.Horizontal;
                        int photoWidth = portrait == null ? 0 : Math.Min((int)Math.Round(240 * scale), fullWidth / 3);
                        if (portrait != null && content.ColumnStyles[0].Width != photoWidth)
                            content.ColumnStyles[0].Width = photoWidth;
                        int textWidth = Math.Max(1, fullWidth - photoWidth);
                        int titleHeight = Math.Max((int)Math.Round(44 * scale), WrappedHeight(graphics, title, textWidth));
                        int legalHeight = WrappedHeight(graphics, legal, fullWidth);
                        int lastHeight = Math.Max((int)Math.Round(104 * scale), legalHeight + (int)Math.Round(44 * scale));
                        if (content.RowStyles[2].Height != titleHeight) content.RowStyles[2].Height = titleHeight;
                        if (content.RowStyles[5].Height != lastHeight) content.RowStyles[5].Height = lastHeight;
                        int greetingHeight = greeting.LayoutText(graphics, textWidth, false) + greeting.Margin.Vertical;
                        if (portrait != null)
                        {
                            int pictureWidth = Math.Max(0, photoWidth - (int)Math.Round(20 * scale));
                            int pictureHeight = Math.Min((int)Math.Round(290 * scale),
                                (int)Math.Ceiling(pictureWidth * (double)portrait.Height / portrait.Width));
                            int photoRows = (int)Math.Ceiling(content.RowStyles[1].Height + titleHeight + content.RowStyles[3].Height);
                            greetingHeight = Math.Max(greetingHeight, pictureHeight - photoRows);
                        }
                        if (content.RowStyles[4].Height != greetingHeight) content.RowStyles[4].Height = greetingHeight;
                        int minimum = (int)Math.Ceiling(content.RowStyles.Cast<RowStyle>()
                            .Sum(row => row.Height));
                        if (content.MinimumSize.Height != minimum) content.MinimumSize = new Size(0, minimum);
                    }
                });
            };
            scroll.ClientSizeChanged += delegate { fit(); };
            Shown += delegate { fit(); };
        }

        private static int WrappedHeight(Graphics graphics, Label label, int width)
        {
            return TextRenderer.MeasureText(graphics, label.Text, label.Font, new Size(width, Int32.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + label.Margin.Vertical;
        }

        private static Control CreateTechnologyRow(ThemePalette colors, int topGap)
        {
            string theme = colors.Dark ? "dark" : "light";
            string[] assets = { "rust-" + theme, "CSharp-Microsoft", "powershell", "bat", "openai-" + theme };
            string[] labels = { "Rust", "C#", "PowerShell", "Batch", "OpenAI" };
            int[] heights = { 51, 47, 52, 36, 49 };
            var row = new Panel
            {
                Name = "AboutTechnologies", Dock = DockStyle.Fill, Margin = Padding.Empty,
                BackColor = colors.Canvas
            };
            var credits = new DisabledHoverToolTip();
            row.Disposed += delegate { credits.Dispose(); };
            for (int i = 0; i < assets.Length; i++)
            {
                var image = BrandAssets.LoadLogoResource("BARS.About." + assets[i] + ".png");
                int width = image == null ? heights[i] : (int)Math.Ceiling(heights[i] * (double)image.Width / image.Height);
                var logo = new PictureBox
                {
                    Image = image, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(width, heights[i]),
                    Margin = Padding.Empty, Anchor = AnchorStyles.Top | AnchorStyles.Left, AccessibleName = labels[i]
                };
                logo.Disposed += delegate { if (image != null) image.Dispose(); };
                credits.SetToolTip(logo, i == 0 ? "Rust Foundation, CC BY 4.0" : labels[i]);
                row.Controls.Add(logo);
            }
            row.Layout += delegate
            {
                var logos = row.Controls;
                int totalWidth = 0;
                foreach (Control logo in logos) totalWidth += logo.Width;
                int available = row.ClientSize.Width - totalWidth;
                if (available < 0) return;
                int consumed = 0;
                int largestHeight = 0;
                foreach (Control logo in logos) largestHeight = Math.Max(largestHeight, logo.Height);
                for (int i = 0; i < logos.Count; i++)
                {
                    var logo = logos[i];
                    logo.Location = new Point(i == 1 ? logo.Left : consumed + (int)Math.Round(i * available / 4.0),
                        (int)Math.Round(topGap * largestHeight / 52.0 + (largestHeight - logo.Height) / 2.0));
                    consumed += logo.Width;
                }
                var rust = logos[0];
                var sharp = logos[1];
                var powershell = logos[2];
                sharp.Left = (int)Math.Round((rust.Left + rust.Width / 2.0 + powershell.Left + powershell.Width / 2.0 - sharp.Width) / 2.0);
            };
            return row;
        }

        private static Bitmap LoadPortrait()
        {
            using (var stream = typeof(AboutDialog).Assembly.GetManifestResourceStream("BARS.PolinaPortrait.jpg"))
            {
                if (stream == null) return null;
                using (var image = Image.FromStream(stream))
                {
                    const int width = 430, radius = 74;
                    int trimTop = (int)Math.Round(image.Height * .022);
                    int trimBottom = (int)Math.Round(image.Height * .116);
                    int cropHeight = image.Height - trimTop - trimBottom;
                    int height = (int)Math.Round(width * (double)cropHeight / image.Width);
                    var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var edges = new ImageAttributes())
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        edges.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(image, new Rectangle(0, 0, width, height),
                            0, trimTop, image.Width, cropHeight, GraphicsUnit.Pixel, edges);
                    }

                    for (int y = 0; y < height; y++)
                    {
                        int vertical = Math.Min(y, height - 1 - y);
                        double feather = y < height / 2 ? 34 : 60;
                        for (int x = 0; x < width; x++)
                        {
                            int side = Math.Min(x, width - 1 - x);
                            double opacity = PortraitFade(side / 47.0) * PortraitFade(vertical / feather);
                            if (side < radius && vertical < radius)
                            {
                                int cornerX = radius - side, cornerY = radius - vertical;
                                double distance = radius - Math.Sqrt(cornerX * cornerX + cornerY * cornerY);
                                double cornerFeather = (cornerX * 47 + cornerY * feather) / (cornerX + cornerY);
                                opacity = PortraitFade(distance / cornerFeather);
                            }
                            if (opacity >= 1) continue;
                            Color pixel = bitmap.GetPixel(x, y);
                            bitmap.SetPixel(x, y, Color.FromArgb((int)Math.Round(pixel.A * opacity), pixel));
                        }
                    }
                    return bitmap;
                }
            }
        }

        private static double PortraitFade(double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return amount * amount * (3 - 2 * amount);
        }

        private static JustifiedText Prose(string text, Font font, Color ink)
        {
            return new JustifiedText { Text = text, Font = font, ForeColor = ink, AccessibleName = text,
                Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static Label MakeLabel(string text, Font font, Color color)
        {
            return new HoverFreeLabel
            {
                Text = text,
                Font = font,
                ForeColor = color,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter,
                UseMnemonic = false
            };
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            bodyFont.Dispose();
            titleFont.Dispose();
            productTitleFont.Dispose();
            greetingFont.Dispose();
            subtitleFont.Dispose();
            detailFont.Dispose();
            versionFont.Dispose();
            if (portrait != null) portrait.Dispose();
            if (ownedIcon != null) ownedIcon.Dispose();
        }
    }
}
