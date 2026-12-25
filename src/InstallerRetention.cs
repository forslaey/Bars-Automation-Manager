using System;using System.IO;using System.Linq;using System.Collections.Generic;
namespace ServiceTool {
 internal static class InstallerRetention {
  internal sealed class Pending {public string File,Hash,Id,Version;}
  static readonly object Gate=new object();
  static string Store {get{return ApplicationStorage.FilePath("dotnet-installer-cleanup.json");}}
  static List<Pending> Read(){if(!File.Exists(Store))return new List<Pending>();return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<List<Pending>>(File.ReadAllText(Store))??new List<Pending>();}
  static void Save(List<Pending> pending){if(pending.Count==0){if(File.Exists(Store))File.Delete(Store);return;}Directory.CreateDirectory(Path.GetDirectoryName(Store));string temp=Store+"."+Guid.NewGuid().ToString("N");try{File.WriteAllText(temp,new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(pending));if(File.Exists(Store))File.Replace(temp,Store,null);else File.Move(temp,Store);}finally{if(File.Exists(temp))File.Delete(temp);}}
  internal static bool PublishDotNet(LibraryPackage package,string destination,bool preserve,Action<string> report=null)
  {
   var entry=new Pending {File=Path.GetFullPath(destination),Hash=SoftwareCatalog.Hash(destination),Id=LibraryDiscovery.Id(package),Version=package.Version};
   lock(Gate)
   {
    bool done=!preserve && CleanupDotNet(entry,report ?? (_=>{}));
    if(done && !File.Exists(Store)) return true;
    var pending=Read();
    pending.RemoveAll(record=>String.Equals(record.File,entry.File,StringComparison.OrdinalIgnoreCase));
    if(!done) pending.Add(entry);
    Save(pending);
    return done;
   }
  }
  internal static void DrainDotNet(Action<string> log){lock(Gate){var pending=Read();pending.RemoveAll(p=>CleanupDotNet(p,log));Save(pending);}}
  internal static bool CleanupDotNet(Pending entry,Action<string> log){
   if(!File.Exists(entry.File))return true;
   bool done=true;
   try{ToolsDeployment.SafePath(entry.File);if(!String.Equals(SoftwareCatalog.Hash(entry.File),entry.Hash,StringComparison.OrdinalIgnoreCase)){log("Новый установщик изменился: прежние файлы сохранены");return false;}
    foreach(string file in Directory.GetFiles(Path.GetDirectoryName(entry.File),"*.exe")){
     if(String.Equals(file,entry.File,StringComparison.OrdinalIgnoreCase)||!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file),@"^(?:dotnet|aspnetcore)-runtime-\d+\.\d+\.\d+.*-win-(?:x86|x64)\.exe$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))continue;
     try{ToolsDeployment.SafePath(file);var old=LibraryDiscovery.Describe(file,"Microsoft .NET\\"+Path.GetFileName(file));if(old==null){done=false;log("Не удалось прочитать прежний установщик: "+file);continue;}if(old.Kind!=LibraryKind.DotNet||LibraryDiscovery.Id(old)!=entry.Id||LibraryVersions.Compare(old.Version,entry.Version)>=0)continue;old.Sha256=SoftwareCatalog.Hash(file);using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){if(LibraryCancellation.Hash(input,null)!=old.Sha256)throw new IOException("Файл изменился после проверки");}File.Delete(file);log("Прежний установщик удалён: "+file);}
     catch(IOException e){done=false;log("Прежний установщик пока не удалён: "+file+". "+e.Message);}catch(UnauthorizedAccessException e){done=false;log("Прежний установщик пока не удалён: "+file+". "+e.Message);}catch(InvalidDataException){ }
    }return done;
   }catch(IOException e){log("Очистка установщиков отложена: "+e.Message);return false;}catch(UnauthorizedAccessException e){log("Очистка установщиков отложена: "+e.Message);return false;}
  }
  internal static void CleanupServiceSoftware(SoftwarePackage current,string folder,Action<string> log){
   foreach(string path in Directory.GetFiles(folder)){
    if(String.Equals(Path.GetFullPath(path),Path.GetFullPath(current.File),StringComparison.OrdinalIgnoreCase))continue;
    var definition=SoftwareCatalog.FindServicePackage(Path.GetFileName(path));if(definition==null||definition.Id!=current.Id)continue;
    try{var old=SoftwareCatalog.Describe(current.Id,path,"Локальный комплект");if(old.Architecture!=current.Architecture||SoftwareCatalog.Compare(old.Version,current.Version)>=0)continue;ToolsDeployment.SafePath(path);if(SoftwareCatalog.Hash(path)!=old.Sha256)continue;File.Delete(path);log("Прежний установщик удалён: "+path);}
    catch(IOException e){log("Прежний установщик пока не удалён: "+e.Message);}catch(UnauthorizedAccessException e){log("Прежний установщик пока не удалён: "+e.Message);}catch(InvalidDataException){ }
   }
  }
 }
}
