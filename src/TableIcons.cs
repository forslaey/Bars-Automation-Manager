using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ServiceTool
{
    // Entries follow the row-major order of assets/TableIcons.png.
    internal enum TableIcon
    {
        None = -1,
        Chrome, Notepad, SevenZip, AnyDesk, RuDesktop,
        Bandicam, StartAllBack, WinRAR, Telegram, Win10Tweaker,
        Administrator, CashDesk, DataExchange, Exporter, Lease, Kiosk, Trainers, Video,
        BarsLight, CommandPrompt, VisualCpp, Framework, DotNet, AspNet, SqlServer, DevExpress, Access, Xml, FoxPro,
        Ssms, AdminShield, PasswordLock, Firewall, SmartScreen, FolderPermissions, TouchKiosk, PowerPlan,
        ApplicationWarning, ThisPc, DatabaseBackup,
        Fiddler, FiLinn, MfgTools, Piglet, RTool, Termite, TurboWriter, WinScp
    }

    internal static class TableIcons
    {
        private const int AtlasColumns = 6, AtlasStep = 56, AtlasInset = 4, SourceSize = 48;
        private const int IconInset = 10, IconSize = 18, TextGap = 8;
        private static readonly Lazy<Bitmap> atlas = new Lazy<Bitmap>(LoadAtlas);
        private static readonly Dictionary<string, TableIcon> software =
            new Dictionary<string, TableIcon>(StringComparer.OrdinalIgnoreCase)
            {
                { "chrome", TableIcon.Chrome }, { "notepad", TableIcon.Notepad },
                { "7zip", TableIcon.SevenZip }, { "anydesk", TableIcon.AnyDesk }, { "rudesktop", TableIcon.RuDesktop },
                { "bandicam", TableIcon.Bandicam }, { "startallback", TableIcon.StartAllBack },
                { "winrar", TableIcon.WinRAR }, { "telegram", TableIcon.Telegram },
                { ServiceTool.Win10Tweaker.Id, TableIcon.Win10Tweaker }
            };
        private static readonly Dictionary<string, TableIcon> bars =
            new Dictionary<string, TableIcon>(StringComparer.OrdinalIgnoreCase)
            {
                { "Bars.Administrator", TableIcon.Administrator },
                { "Bars.CashDesk", TableIcon.CashDesk }, { "Bars.CashDesk.CustomerDisplay", TableIcon.CashDesk },
                { "Bars.DataExchange", TableIcon.DataExchange }, { "Bars.Lease.Reservation.Manager", TableIcon.DataExchange },
                { "Bars.Exporter", TableIcon.Exporter }, { "Bars.Lease", TableIcon.Lease },
                { "Bars.Pos.Kiosk", TableIcon.Kiosk }, { "Bars.Trainers", TableIcon.Trainers },
                { "Bars.Trainers.Monitor", TableIcon.Trainers }, { "Bars.Video", TableIcon.Video }
            };

        internal static TableIcon Software(string id)
        {
            TableIcon icon;
            return id != null && software.TryGetValue(id, out icon) ? icon : TableIcon.None;
        }

        internal static TableIcon BarsPackage(string name, bool android)
        {
            TableIcon icon;
            if (android) return TableIcon.BarsLight;
            string product = BarsReleaseCatalog.ProductKey(name);
            return !String.IsNullOrEmpty(product) && bars.TryGetValue(product, out icon) ? icon : TableIcon.BarsLight;
        }

        internal static TableIcon BarsProcess(string name)
        {
            TableIcon icon;
            return name != null && bars.TryGetValue(name, out icon) ? icon : BarsPackage(name + ".exe", false);
        }

        internal static TableIcon SqlPackage(string name)
        {
            if (String.IsNullOrEmpty(name)) return TableIcon.None;
            if (name.IndexOf("SQL Server Management Studio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.StartsWith("SSMS", StringComparison.OrdinalIgnoreCase)) return TableIcon.Ssms;
            return name.IndexOf("SQL Server", StringComparison.OrdinalIgnoreCase) >= 0 ? TableIcon.SqlServer : TableIcon.None;
        }

        internal static TableIcon WindowsSetting(string id)
        {
            switch (id)
            {
                case "admin": return TableIcon.AdminShield;
                case "passwords": return TableIcon.PasswordLock;
                case "firewall": return TableIcon.Firewall;
                case "smartscreen": return TableIcon.SmartScreen;
                case "folders": return TableIcon.FolderPermissions;
                case "kiosk": return TableIcon.TouchKiosk;
                case "power": return TableIcon.PowerPlan;
                case "attachments": return TableIcon.ApplicationWarning;
                case "desktop": return TableIcon.ThisPc;
                case "certificates": return TableIcon.AdminShield;
                default: return TableIcon.None;
            }
        }

        internal static TableIcon ToolPackage(string name)
        {
            if (ToolsDeployment.IsDesktopPackage(name)) return TableIcon.DatabaseBackup;
            switch (ToolsDeployment.ShortcutExecutable(name))
            {
                case "Fiddler.exe": return TableIcon.Fiddler;
                case "cspPanel.exe": return TableIcon.FiLinn;
                case "MfgTool2.exe": return TableIcon.MfgTools;
                case "DK-QStart.exe": return TableIcon.Piglet;
                case "Termite.exe": return TableIcon.Termite;
                case "TurboWriter.exe": return TableIcon.TurboWriter;
                case "WinSCP.exe": return TableIcon.WinScp;
                case "R-Tool.exe": return TableIcon.RTool;
                default: return TableIcon.None;
            }
        }

        internal static TableIcon Library(LibraryPackage package)
        {
            if (package == null) return TableIcon.None;
            if (package.Kind == LibraryKind.Framework) return TableIcon.Framework;
            if (package.Kind == LibraryKind.DotNet)
                return package.RuntimeFamily == "Microsoft.AspNetCore.App" ? TableIcon.AspNet : TableIcon.DotNet;
            if (package.Kind == LibraryKind.VcBundle || package.Kind == LibraryKind.VcLegacy) return TableIcon.VisualCpp;
            if (LibraryDevExpress.IsPackage(package)) return TableIcon.DevExpress;
            if (package.Kind == LibraryKind.Access) return TableIcon.Access;
            if (String.Equals(package.Group, "SQL Server", StringComparison.OrdinalIgnoreCase)) return TableIcon.SqlServer;
            if (package.Name != null && package.Name.StartsWith("MSXML ", StringComparison.OrdinalIgnoreCase)) return TableIcon.Xml;
            if (package.Name != null && package.Name.IndexOf("Visual FoxPro", StringComparison.OrdinalIgnoreCase) >= 0)
                return TableIcon.FoxPro;
            return TableIcon.None;
        }

        internal static void Attach(DataGridView grid, int column, Func<DataGridViewRow, TableIcon> resolve,
            Func<DataGridViewRow, Image> localImage = null)
        {
            grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex != column) return;
                var row = grid.Rows[e.RowIndex];
                if ((localImage == null || localImage(row) == null) && (resolve(row) == TableIcon.None || atlas.Value == null)) return;
                e.CellStyle.Padding = TextPadding(e.CellStyle.Padding, grid.DeviceDpi);
            };
            grid.CellPainting += delegate(object sender, DataGridViewCellPaintingEventArgs e)
            {
                if (e.Handled || e.RowIndex < 0 || e.ColumnIndex != column ||
                    (e.PaintParts & DataGridViewPaintParts.ContentForeground) == 0) return;
                var row = grid.Rows[e.RowIndex];
                Image picture = localImage == null ? null : localImage(row);
                TableIcon icon = picture == null ? resolve(row) : TableIcon.None;
                if (picture == null && (icon == TableIcon.None || atlas.Value == null)) return;
                e.CellStyle.Padding = TextPadding(e.CellStyle.Padding, e.Graphics.DpiX);
                e.Paint(e.ClipBounds, e.PaintParts & ~DataGridViewPaintParts.Focus);
                if (picture == null) Draw(e.Graphics, e.CellBounds, e.ClipBounds, icon);
                else DrawImage(e.Graphics, e.CellBounds, e.ClipBounds, picture, new Rectangle(Point.Empty, picture.Size));
                e.Handled = true;
            };
        }

        internal static Padding TextPadding(Padding original, float dpi)
        {
            return new Padding(Scale(IconInset + IconSize + TextGap, dpi), original.Top, original.Right, original.Bottom);
        }

        internal static void Draw(Graphics graphics, Rectangle cell, Rectangle clip, TableIcon icon)
        {
            if (icon == TableIcon.None || atlas.Value == null) return;
            int slot = (int)icon;
            var source = new Rectangle(slot % AtlasColumns * AtlasStep + AtlasInset,
                slot / AtlasColumns * AtlasStep + AtlasInset, SourceSize, SourceSize);
            DrawImage(graphics, cell, clip, atlas.Value, source);
        }

        private static void DrawImage(Graphics graphics, Rectangle cell, Rectangle clip, Image image, Rectangle source)
        {
            int left = Scale(IconInset, graphics.DpiX);
            int size = Math.Min(Scale(IconSize, graphics.DpiX), Math.Min(cell.Height - 4, cell.Width - left - 2));
            if (size <= 0) return;
            var target = new Rectangle(cell.Left + left, cell.Top + (cell.Height - size) / 2, size, size);
            if (!target.IntersectsWith(clip)) return;
            var state = graphics.Save();
            try
            {
                graphics.SetClip(Rectangle.Intersect(clip, cell), CombineMode.Intersect);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(image, target, source, GraphicsUnit.Pixel);
            }
            finally { graphics.Restore(state); }
        }

        private static int Scale(int value, float dpi) { return (int)Math.Round(value * dpi / 96F); }

        private static Bitmap LoadAtlas()
        {
            using (var stream = typeof(TableIcons).Assembly.GetManifestResourceStream("BARS.TableIcons.png"))
            {
                if (stream == null) return null;
                using (var image = new Bitmap(stream)) return new Bitmap(image);
            }
        }
    }
}

