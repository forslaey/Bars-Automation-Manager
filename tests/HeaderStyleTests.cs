using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class HeaderStyleTests
    {
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr handle,int attribute,out int value,int size);
        private static int count, captions;
        private static IEnumerable<Control> Children(Control parent)
        { foreach(Control child in parent.Controls) { yield return child; foreach(var item in Children(child))yield return item; } }
        private static void Check(bool ok,string message) { if(!ok)throw new Exception(message);count++; }
        private static void Caption(Form form,bool dark)
        {
            int value;int result=DwmGetWindowAttribute(form.Handle,20,out value,sizeof(int));
            if(result<0)result=DwmGetWindowAttribute(form.Handle,19,out value,sizeof(int));
            if(result>=0){Check(value==(dark?1:0),"Native caption: "+form.GetType().Name+" dark="+dark);captions++;}
        }

        private static void CheckToggleSize(Form form)
        {
            Size expected;
            using (var graphics = form.CreateGraphics()) expected = ThemeToggleButton.StandardSize(graphics.DpiY / 96F);
            foreach (var toggle in Children(form).OfType<ThemeToggleButton>().Where(control => control.Visible))
                Check(toggle.Size == expected, "Common theme switch size in " + form.GetType().Name +
                    ": " + toggle.Size + " expected " + expected);
        }

        private static void CheckCompactTools(Form form, bool dark)
        {
            float scale;
            using (var graphics = form.CreateGraphics()) scale = graphics.DpiY / 96F;
            form.ClientSize = new Size((int)Math.Round(950 * scale), (int)Math.Round(680 * scale));
            Application.DoEvents();
            var theme = Children(form).OfType<ThemeToggleButton>().Single();
            var choose = Children(form).OfType<Button>().Single(button => button.Text == "Выбрать папку");
            int gap = choose.PointToScreen(Point.Empty).Y - theme.PointToScreen(new Point(0, theme.Height)).Y;
            CheckToggleSize(form);
            Check(gap >= Math.Round(10 * scale), "Tools header leaves a visible gap above folder selection: " + gap);
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dark ? "tools-header-dark.png" : "tools-header-light.png"));
            }
        }
        [STAThread] private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                foreach(bool dark in new[]{false,true})
                {
                    Rectangle? expected=null;
                    string[] names={"Менеджер служб","Менеджер системных библиотек Windows","Программы для рабочего места пользователя","Первичные системные настройки"};
                    Form[] modules={new MainForm(null,true),new LibraryManagerForm(true),new SoftwareManagerForm(true),new InitialSystemSettingsForm(true),new ManagerHub(),new ToolsDeploymentForm(true),new WindowsFeaturesForm(true,true),new UserGuideForm()};
                    for(int i=0;i<modules.Length;i++)using(var form=modules[i])
                    {
                        var module=form as ManagerModuleForm;var services=form as MainForm;
                        if(module!=null)module.SetTheme(dark,false);if(services!=null)services.SetTheme(dark,false);
                        form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.ShowInTaskbar=false;
                        // Compare equal usable widths above every module's minimum;
                        // portrait/minimum-width behavior is covered separately.
                        form.Show();form.ClientSize=new Size(2400,1800);Application.DoEvents();form.PerformLayout();Application.DoEvents();Caption(form,dark);
                        CheckToggleSize(form);
                        var root=Children(form).OfType<TableLayoutPanel>().First();
                        var logo=Children(form).OfType<PictureBox>().First();
                        int logoTop = root.PointToClient(logo.PointToScreen(Point.Empty)).Y;
                        int minimumLogoTop = form is ManagerHub ? root.Padding.Top : 20;
                        if (logo.Visible)
                            Check(logoTop >= minimumLogoTop, "Visible logo top inset in " + form.GetType().Name + ": " + logoTop);
                        else
                            Check(!(form is ManagerHub) && form.ClientSize.Height * 96F / form.DeviceDpi < 770 &&
                                Children(form).OfType<ThemeToggleButton>().Any(toggle => toggle.Visible),
                                "Only a compact module can hide its logo, with the theme switch available: " + form.GetType().Name);
                        if(i<4)
                        {
                            var title=Children(form).OfType<Label>().Single(l=>l.Text==names[i]);
                            var bounds=new Rectangle(root.PointToClient(title.PointToScreen(Point.Empty)),title.Size);
                            if(i<2) { if(expected==null)expected=bounds;else Check(bounds.X==expected.Value.X,"Card heading uses same content inset: "+form.GetType().Name); } else Check(bounds.X==root.Padding.Left,"Flat heading starts at outer working edge: "+form.GetType().Name);
                            Check(title.Font.SizeInPoints==15&&title.Font.Bold,"Common heading font");
                        }
                        if(form is SoftwareManagerForm)
                        {
                            var grid=Children(form).OfType<ServiceGrid>().Single();
                            Check(!(grid.Parent is Card)&&grid.Parent.Padding==Padding.Empty,"Software table has no surrounding card");
                        }
                        if(module!=null){module.SetTheme(!dark,false);Caption(form,!dark);module.SetTheme(dark,false);Caption(form,dark);}
                        if(services!=null){services.SetTheme(!dark,false);Caption(form,!dark);services.SetTheme(dark,false);Caption(form,dark);}
                        Padding beforeRecreate=root.Padding;
                        typeof(Control).GetMethod("RecreateHandle",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(form,null);
                        Application.DoEvents();Check(root.Padding==beforeRecreate,"Recreated handle must not rescale header twice: "+form.GetType().Name);
                        Caption(form,dark);
                        if (form is ToolsDeploymentForm) CheckCompactTools(form, dark);
                    }
                    var colors=ThemePalette.Create(dark);
                    Form[] dialogs={new AboutDialog(colors,null),new LibraryActionDialog(colors,null,new LibraryCheck[0]),new ServiceAccountDialog(colors,ServiceInstallProfile.Default(@"C:\fixture\HttpService.exe"),false),new LogArchiveDialog(colors,"BARS",new List<LogDateFolder>(),DateTime.Today),new SoftwareRemoteDialog(colors,null,"anydesk"),new TenantHostsDialog(colors,null)};
                    foreach(var form in dialogs)using(form){form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-20000,-20000);form.ShowInTaskbar=false;form.Show();Application.DoEvents();Caption(form,dark);CheckToggleSize(form);}
                }
                Console.WriteLine("HeaderStyleTests: "+count+" passed; "+captions+" supported native caption checks. No system changes.");return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
