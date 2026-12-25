using System;using System.Linq;using System.IO;using System.Collections.Generic;
namespace ServiceTool {
 internal static class CleanLibraryCatalogTests {
  static int n;static void Check(bool yes,string message){if(!yes)throw new Exception(message);n++;}
  static int Main(){var baseline=LibraryCatalog.All().Select(p=>p.Copy()).ToList();var root=Path.Combine(Path.GetTempPath(),"bars-clean-catalog-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
   try {
    var paths=new[]{"dotnet-runtime-10.0.9-win-x64.exe","dotnet-runtime-10.0.120-win-x64.exe","dotnet-runtime-10.0.16-win-x64.exe","aspnetcore-runtime-10.0.16-win-x64.exe","dotnet-runtime-10.0.16-win-x86.exe","dotnet-runtime-10.0.17-preview-win-x64.exe"};
    var files=paths.Select(name=>new BundleRemoteFile{Path="/_libraries/Microsoft .NET/.NET 10/"+name}).ToList();
    files.Add(new BundleRemoteFile{Path="/_libraries/Microsoft .NET/.NET 7/dotnet-runtime-7.0.20-win-x64.exe"});
    foreach(var name in new[]{"7z2401-x64.exe","7z2606-x64.exe","npp.8.9.9.Installer.x64.exe","npp.8.10.1.Installer.x64.exe"})
        files.Add(new BundleRemoteFile{Path="/_soft/"+name});
    foreach(string name in new[]{"v1","v2"}) files.Add(new BundleRemoteFile{Path="/_soft/_Bars/"+name+"/7z2401-x64.exe"});
    var selected=BundleCloudSource.CurrentLibraries(files).Select(f=>f.Path).ToArray();
    Check(selected.Length==6 && selected.Any(path=>path.Contains("10.0.120")) && selected.Any(path=>path.Contains("aspnetcore")) &&
        selected.Any(path=>path.Contains("7z2606")) && selected.Any(path=>path.Contains("8.10.1")) && selected.Count(BundleRemoteFile.IsBarsPackage)==2,"Numeric patches, independent families, architecture, approved channels and Bars history");
    var saved = new HashSet<string> { "/_soft/npp.8.9.9.Installer.x64.exe|old" };
    var families = BundleSession.SelectedSoftwareFamilies(saved);
    Check(BundleSession.RestoreSelection(files[2],true,true,saved,families), "Restoring an old queue keeps missing mandatory .NET selected");
    Check(BundleSession.RestoreSelection(files[3],true,false,saved,families), "Restoring an old queue keeps cleanup of verified older patches selected");
    Check(!BundleSession.RestoreSelection(files[2],false,false,saved,families), "Unverified local conflict is preserved");
    Check(BundleSession.RestoreSelection(files.Single(f=>f.Path=="/_soft/npp.8.10.1.Installer.x64.exe"),true,true,saved,families), "Selected application follows the current patch when restoring");
    Check(!BundleSession.RestoreSelection(files.Single(f=>f.Path=="/_soft/7z2606-x64.exe"),true,true,saved,families), "Previously unselected application stays unselected after restore");
    Check(baseline.Count==17&&baseline.Select(p=>p.RelativePath).Distinct().Count()==16,"16 files / 17 component profiles");
    Check(baseline.All(p=>p.Recommended),"Every component in the current kit is mandatory/recommended");
    foreach(var target in baseline.Where(p=>!LibraryPlan.RequiredFirst(p))){var queue=LibraryPlan.Expand(new[]{target});Check(queue.Take(3).Select(p=>p.Kind).SequenceEqual(new[]{LibraryKind.VcLegacy,LibraryKind.VcBundle,LibraryKind.Framework}),"Redistributable and Framework precede "+target.Name);}
    foreach(var required in baseline.Where(LibraryPlan.RequiredFirst)){var result=new LibraryInstallResult{ExitCode=0,State=LibraryState.Installed,Message="Fixture"};foreach(var state in new[]{LibraryState.Missing,LibraryState.Unknown})Check(LibraryPlan.QueueFailure(required,LibraryOperation.Install,result,new LibraryCheck{Package=required,State=state})!=null,"Unconfirmed foundation blocks following installers");Check(LibraryPlan.QueueFailure(required,LibraryOperation.Install,result,new LibraryCheck{Package=required,State=LibraryState.Installed})==null,"Confirmed foundation permits following installers");}
    foreach(var arch in new[]{"x86","x64"}){var smo=baseline.Single(p=>p.Kind==LibraryKind.Msi&&p.Name.Contains("Management Objects")&&p.Architecture==arch);var plan=LibraryPlan.Expand(new[]{smo});Check(plan.Any(p=>p.Kind==LibraryKind.Framework)&&plan.Any(p=>p.Kind==LibraryKind.VcLegacy)&&plan.Any(p=>p.Kind==LibraryKind.VcBundle),"Mandatory foundation");Check(plan.FindIndex(p=>p.Kind==LibraryKind.Msi&&p.Name.Contains("CLR"))<plan.FindIndex(p=>p.Id==smo.Id),"CLR Types precedes matching SMO");}
    var stale=baseline.Select(p=>p.Copy()).ToList();foreach(var p in stale.Where(p=>p.Kind==LibraryKind.DotNet)){p.Version=new Version(new Version(p.Version).Major,0,1).ToString();p.RelativePath="Microsoft .NET\\old-"+p.Id+".exe";}
    stale.AddRange(new[]{"8.2","13.2.7"}.Select(v=>LibraryDevExpress.DescribeArchives("DevExpress "+v+".7z").Single()));
    foreach(int major in new[]{7,9,11}){var p=baseline.First(x=>x.Kind==LibraryKind.DotNet).Copy();p.Version=major+".0.1";p.Id=LibraryDiscovery.Id(p);stale.Add(p);}
    var cache=Path.Combine(root,"old.xml");File.WriteAllText(cache,"<libraries>"+String.Join("",stale.Select(LibraryCatalog.Serialize))+"</libraries>");LibraryCatalog.Load(cache);
    Check(LibraryCatalog.All().Count==17,"Old cache cannot resurrect removed generations");
    Check(LibraryCatalog.All().All(p=>baseline.Any(b=>p.Id==b.Id&&p.RelativePath==b.RelativePath&&p.Sha256==b.Sha256)),"Old cache paths and patch versions migrate to the current kit");
    Check(!LibraryCatalog.CurrentBundlePath("/_libraries/test/4.SQLSysClrTypes.msi")&&!LibraryCatalog.CurrentBundlePath("/_libraries/11DevExpress 2013.2.7.7z"),"Removed files excluded from cloud selection");
    Check(BundleCloudSource.CurrentLibraries(new[]{new BundleRemoteFile{Path="/_libraries/7.DevExpress 22.1.4.7z"},new BundleRemoteFile{Path="/_libraries/13.DevExpress 22.1.4.7z"},new BundleRemoteFile{Path="/_soft/app.exe"}}).Count==2,"Only current library names pass cloud filtering");
    var actual=Environment.GetEnvironmentVariable("BARS_CLEAN_LIBRARY_ROOT");if(!String.IsNullOrEmpty(actual)){var found=LibraryDiscovery.Scan(actual,_=>{});Check(found.Count==17,"Actual cleaned directory matches catalogue count");foreach(var p in found)Check(baseline.Any(b=>b.Id==p.Id&&b.RelativePath==p.RelativePath&&b.Sha256.Equals(p.Sha256,StringComparison.OrdinalIgnoreCase)&&b.Version==p.Version),"Actual metadata/hash matches "+p.RelativePath);}
    Console.WriteLine("PASS "+n+" cleaned catalogue checks");return 0;
   }finally{LibraryCatalog.Replace(baseline);Directory.Delete(root,true);}
  }
 }
}
