using System;
using System.Drawing;
using System.Windows.Forms;
namespace ServiceTool
{
 internal sealed class BundleCloudDialog:ManagerModuleForm
 {
  internal BundleCloud Cloud {get;private set;}
  internal BundleCloudDialog(bool checking):base(checking?"Источник проверки":"Источник загрузки",new Size(420,262))
  {
   MinimumSize=SizeFromClientSize(new Size(420,262));ClientSize=new Size(420,262);FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=MinimizeBox=false;Root.RowStyles[0].Height=60;HideThemeSelector();
   var body=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));body.RowStyles.Add(new RowStyle(SizeType.Absolute,76));body.RowStyles.Add(new RowStyle(SizeType.Absolute,52));body.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
   var choices=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty};choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));choices.RowStyles.Add(new RowStyle(SizeType.Percent,50));choices.RowStyles.Add(new RowStyle(SizeType.Percent,50));
   Func<bool> yandexSelected, googleSelected;
   if (checking)
   {
    var yandex = new BrandCheckBox {Text="Яндекс Диск",Checked=true};
    var google = new BrandCheckBox {Text="Google Диск"};
    AddChoice(choices, yandex, 0);
    AddChoice(choices, google, 1);
    yandexSelected = () => yandex.Checked;
    googleSelected = () => google.Checked;
   }
   else
   {
    var yandex = new BrandRadioButton {Text="Яндекс Диск",Checked=true};
    var google = new BrandRadioButton {Text="Google Диск"};
    AddChoice(choices, yandex, 0);
    AddChoice(choices, google, 1);
    yandexSelected = () => yandex.Checked;
    googleSelected = () => google.Checked;
   }
   body.Controls.Add(choices,0,0);
   body.Controls.Add(Label(checking?"Можно выбрать оба облака. Такая проверка займёт больше времени.":"Выберите одно облако для скачивания.",true),0,1);
   var actions=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0,10,0,0)};actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));var ok=Button("Продолжить",true);var cancel=Button("Отмена",false);cancel.Margin=Padding.Empty;ok.Click+=delegate{if(!yandexSelected()&&!googleSelected())return;Cloud=yandexSelected()?(googleSelected()?BundleCloud.Both:BundleCloud.Yandex):BundleCloud.Google;DialogResult=DialogResult.OK;Close();};cancel.Click+=delegate{DialogResult=DialogResult.Cancel;Close();};actions.Controls.Add(ok,0,0);actions.Controls.Add(cancel,1,0);ModuleNavigation.StandardFooter(actions,ok,cancel);body.Controls.Add(actions,0,2);Root.Controls.Add(body,0,1);SetTheme(Colors.Dark,false);
  }
  private static void AddChoice(TableLayoutPanel layout, Control control, int row)
  {
   control.Dock=DockStyle.Fill;
   control.Margin=Padding.Empty;
   layout.Controls.Add(control,0,row);
  }
 }
 internal sealed class BundleDifferenceItem
 {
  internal bool ShortcutAvailable, Shortcut;internal string Path,State;internal bool Allowed,Selected,Ready,Failed;}
}
