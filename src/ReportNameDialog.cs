using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
namespace ServiceTool
{
    internal sealed class ReportNameDialog : BrandWindow
    {
        private readonly BrandTextBox name;
        internal string FileName { get { return name.Text.Trim() + ".txt"; } }
        internal ReportNameDialog(ThemePalette colors)
        {
            Text = "Название отчёта";
            Icon = BrandAssets.LoadIcon();
            Font = new Font("Segoe UI", 10);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(552, 228);
            Padding = new Padding(8);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            BackColor = colors.Canvas;
            NativeWindowTheme.Bind(this, () => colors.Dark);
            var frame = Card.CreateDialogFrame(colors);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
            layout.Controls.Add(new InputCaptionLabel { Text="Название компьютера или объекта:", Dock=DockStyle.Fill, ForeColor=colors.Text },0,0);
            name = new BrandTextBox { Dock=DockStyle.Fill, Palette=colors, BackColor=colors.SurfaceAlt, ForeColor=colors.Text, MaxLength=120, AccessibleName="Название компьютера или объекта" };
            layout.Controls.Add(new PathFieldFrame(name) { Dock=DockStyle.Fill, Margin=Padding.Empty },0,1);
            var okay = new BrandButton { Text="Продолжить",Primary=true,Palette=colors,Dock=DockStyle.Fill };
            var cancel = new BrandButton { Text="Отмена",Palette=colors,DialogResult=DialogResult.Cancel,Dock=DockStyle.Fill };
            okay.Enabled=false;
            name.TextChanged += delegate { okay.Enabled=!String.IsNullOrWhiteSpace(name.Text) &&
                name.Text.IndexOfAny(Path.GetInvalidFileNameChars())<0 && name.Text.Trim().Length<=120; };
            okay.Click += delegate { DialogResult=DialogResult.OK; };
            var buttons=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            okay.Margin=new Padding(0,0,6,0);cancel.Margin=new Padding(6,0,0,0);
            buttons.Controls.Add(okay,0,0);buttons.Controls.Add(cancel,1,0);
            layout.Controls.Add(buttons,0,3);
            frame.Controls.Add(layout);Controls.Add(frame);
            AcceptButton=okay;CancelButton=cancel;
            Shown+=delegate{name.Focus();};
        }
    }
}
