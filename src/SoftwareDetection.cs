using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Security;
using System.Xml;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class SoftwareDetection
    {
        internal static bool Matches(string id, string display)
        {
            if(id=="bandicam" || id=="winrar")return display.Equals(SoftwareCatalog.Find(id).Name,StringComparison.OrdinalIgnoreCase) ||
                display.StartsWith(SoftwareCatalog.Find(id).Name+" ",StringComparison.OrdinalIgnoreCase);
            if(id=="telegram")return display.Equals("Telegram Desktop",StringComparison.OrdinalIgnoreCase);
            if(id=="startallback")return display.Equals("StartAllBack",StringComparison.OrdinalIgnoreCase);
            return id=="chrome" ? display.Equals("Google Chrome",StringComparison.OrdinalIgnoreCase) : id=="notepad" ? display.StartsWith("Notepad++",StringComparison.OrdinalIgnoreCase) : id=="7zip" ? Regex.IsMatch(display,@"^7-Zip(?:\s|$)",RegexOptions.IgnoreCase) :
                id=="anydesk" ? display.Equals("AnyDesk",StringComparison.OrdinalIgnoreCase) : display.StartsWith("RuDesktop",StringComparison.OrdinalIgnoreCase);
        }
        private static string IconPath(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string text=value.Trim(); if (text.StartsWith("\"")) { int end=text.IndexOf('"',1); return end>1 ? text.Substring(1,end-1) : null; }
            return Regex.Replace(text,@",\s*-?\d+\s*$","");
        }
        internal static string NormalizePath(string value)
        {
            if(String.IsNullOrWhiteSpace(value))return null;
            try { string path=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));return Path.IsPathRooted(path) ? Path.GetFullPath(path) : null; }
            catch(ArgumentException){return null;}catch(NotSupportedException){return null;}catch(PathTooLongException){return null;}
        }
        internal static string NormalizeVersion(string id,string value)
        {
            if(id=="anydesk"){var match=Regex.Match(value??"",@"^(?:ad\s+)?(\d+(?:\.\d+){1,3})$",RegexOptions.IgnoreCase);return match.Success?match.Groups[1].Value:"";}return (value??"").Trim();
        }
        private static RegistryKey ReadKey(RegistryKey root,string name,ref bool partial)
        {try{return root.OpenSubKey(name);}catch(UnauthorizedAccessException){partial=true;return null;}catch(SecurityException){partial=true;return null;}}
        internal static SoftwareCheck Check(string id, bool allowAnyDesk32, bool machineOnly = false, bool currentUserOnly = false)
        {
            return CheckAll(new[] { id }, allowAnyDesk32, null, machineOnly, currentUserOnly)[0];
        }

        internal static SoftwareCheck[] CheckAll(string[] ids, bool allowAnyDesk32, Func<bool> cancelled = null,
            bool machineOnly = false, bool currentUserOnly = false)
        {
            var probes = ids.Where(id => id != Win10Tweaker.Id).Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, id => new InstalledProbe(SoftwareCatalog.Find(id)), StringComparer.Ordinal);
            bool partial = false;
            if (probes.Count != 0)
                foreach (RegistryHive hive in machineOnly ? new[] { RegistryHive.LocalMachine } :
                    currentUserOnly ? new[] { RegistryHive.CurrentUser } : new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (RegistryView view in LibraryDetection.Views())
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var root = ReadKey(baseKey, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", ref partial))
                {
                    if (root == null) continue;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        if (cancelled != null && cancelled()) throw new OperationCanceledException();
                        using (var key = ReadKey(root, name, ref partial))
                        {
                            if (key == null) continue;
                            string display = Convert.ToString(key.GetValue("DisplayName"));
                            foreach (var probe in probes.Values)
                                if (Matches(probe.Id, display)) probe.Read(key, display, allowAnyDesk32);
                        }
                    }
                }
            if (cancelled != null && cancelled()) throw new OperationCanceledException();
            return ids.Select(id => id == Win10Tweaker.Id ? Win10Tweaker.Detect() : probes[id].Result(partial)).ToArray();
        }

        private sealed class InstalledProbe
        {
            private readonly SoftwareDefinition app;
            private readonly List<SoftwareCheck> valid = new List<SoftwareCheck>();
            private bool registered;
            internal string Id { get { return app.Id; } }

            internal InstalledProbe(SoftwareDefinition app) { this.app = app; }

            internal void Read(RegistryKey key, string display, bool allowAnyDesk32)
            {
                registered = true;
                string id = Id;
                string version=NormalizeVersion(id,Convert.ToString(key.GetValue("DisplayVersion"))), location=Convert.ToString(key.GetValue("InstallLocation"));
                var candidates=new List<string>();
                location=NormalizePath(location); if (location!=null) candidates.Add(Path.GetFileName(location).Equals(app.Exe,StringComparison.OrdinalIgnoreCase) ? location : Path.Combine(location,app.Exe));
                string icon=NormalizePath(IconPath(Convert.ToString(key.GetValue("DisplayIcon")))); if (icon!=null && Path.GetFileName(icon).Equals(app.Exe,StringComparison.OrdinalIgnoreCase)) candidates.Add(icon);
                string uninstall=Convert.ToString(key.GetValue("UninstallString"));
                string uninstaller=uninstall.StartsWith("\"") ? uninstall.Split('"').ElementAtOrDefault(1) : Regex.Match(uninstall,@"^(.+?\.exe)(?:\s|$)",RegexOptions.IgnoreCase).Groups[1].Value;
                uninstaller=NormalizePath(uninstaller);
                if (!String.IsNullOrWhiteSpace(uninstaller)) candidates.Add(Path.Combine(Path.GetDirectoryName(uninstaller),app.Exe));
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),app.Folder,app.Exe));
                if (id=="anydesk") candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),app.Folder,app.Exe));
                foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Path.IsPathRooted(candidate) || !File.Exists(candidate)) continue;
                    try
                    {
                        ToolsDeployment.SafePath(candidate); string arch=SoftwareCatalog.Architecture(candidate);
                        if (arch!="x64" && !(arch=="x86" && (app.IsServicePackage && id!="telegram" || allowAnyDesk32 && id=="anydesk"))) continue;
                        var meta=FileVersionInfo.GetVersionInfo(candidate); string expected=app.Name;
                        if (id!="startallback" && (meta.ProductName ?? "").IndexOf(expected,StringComparison.OrdinalIgnoreCase)<0) continue;
                        Version parsed; if (!Version.TryParse(version,out parsed)) continue;
                        string fileVersion=String.Format("{0}.{1}.{2}.{3}",meta.FileMajorPart,meta.FileMinorPart,meta.FileBuildPart,meta.FilePrivatePart);
                        // RuDesktop's FileVersion includes a literal @BUILD/private build
                        // number. ProductVersion is its MSI/ARP version domain.
                        string comparable=id=="rudesktop" ? meta.ProductVersion : fileVersion;
                        Version comparableVersion;
                        if(!Version.TryParse(comparable,out comparableVersion) ||
                            (app.IsServicePackage ? !VersionMatchesRegistration(comparableVersion,parsed) : SoftwareCatalog.Compare(comparable,version)!=0))continue;
                        valid.Add(new SoftwareCheck { Id=id,Version=version,VersionLabel=DisplayVersion(id,display,parsed),
                            Executable=candidate,State=LibraryState.Installed,Detail="Регистрация и EXE подтверждены, разрядность "+arch });
                    }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }

            internal SoftwareCheck Result(bool partial)
            {
                if (valid.Count > 0) return valid.Aggregate((a, b) => SoftwareCatalog.Compare(a.Version, b.Version) >= 0 ? a : b);
                return new SoftwareCheck
                {
                    Id = Id, Version = "", Executable = "", State = registered || partial ? LibraryState.Unknown : LibraryState.Missing,
                    Detail = !registered && partial ? "Часть реестра недоступна; нужна проверка с правами администратора" :
                        registered ? "Регистрация есть; версия, файл или нужная разрядность не подтверждены" : "Не установлено"
                };
            }
        }

        internal static string Query(string mode)
        {
            if(mode!="x64-only" && mode!="allow-anydesk32" && mode!="service-local")throw new InvalidDataException("Неверный режим проверки");
            var doc=new XmlDocument();var root=doc.CreateElement("programs");doc.AppendChild(root);
            var ids = (mode == "service-local" ? SoftwareCatalog.ServiceApps : SoftwareCatalog.Apps).Select(app => app.Id).ToArray();
            foreach (var check in CheckAll(ids, mode == "allow-anydesk32", () => LibraryCancellation.Requested)) {var node=doc.CreateElement("app");node.SetAttribute("id",check.Id);node.SetAttribute("version",check.Version);node.SetAttribute("versionLabel",check.VersionLabel??"");node.SetAttribute("exe",check.Executable);node.SetAttribute("state",check.State.ToString());node.SetAttribute("detail",check.Detail);root.AppendChild(node);}return doc.OuterXml;
        }
        internal static SoftwareCheck[] ParseQuery(string xml)
        { return ParseQuery(xml,false); }
        internal static SoftwareCheck[] ParseQuery(string xml,bool serviceOnly)
        {
            var doc=new XmlDocument{XmlResolver=null};using(var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=12000}))doc.Load(reader);
            if(doc.DocumentElement==null||doc.DocumentElement.Name!="programs")throw new InvalidDataException("Неверный ответ проверки");
            var result=new List<SoftwareCheck>();foreach(XmlElement node in doc.DocumentElement.ChildNodes){string id=node.GetAttribute("id");SoftwareCatalog.Find(id);LibraryState state;if(!Enum.TryParse<LibraryState>(node.GetAttribute("state"),out state)||!Enum.IsDefined(typeof(LibraryState),state))throw new InvalidDataException("Неверное состояние");result.Add(new SoftwareCheck{Id=id,Version=node.GetAttribute("version"),VersionLabel=node.GetAttribute("versionLabel"),Executable=node.GetAttribute("exe"),State=state,Detail=node.GetAttribute("detail")});}
            var apps=serviceOnly ? SoftwareCatalog.ServiceApps : SoftwareCatalog.Apps;
            if(result.Count!=apps.Length||!new HashSet<string>(result.Select(v=>v.Id)).SetEquals(apps.Select(a=>a.Id)))throw new InvalidDataException("Неполный ответ проверки");return result.ToArray();
        }
        private static bool VersionMatchesRegistration(Version file,Version registered)
        {
            return file.Major==registered.Major && file.Minor==registered.Minor &&
                (registered.Build<0 || file.Build==registered.Build) &&
                (registered.Revision<0 || file.Revision==registered.Revision);
        }
        internal static string DisplayVersion(string id,string display,Version version)
        {
            if(id=="bandicam" && version.Revision>=0)
                return version.ToString(3)+" (сборка "+version.Revision+")";
            if(id=="winrar")
            {
                var beta=Regex.Match(display,@"(?:^|\s)(?:beta|бета)[\s-]*(\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                if(beta.Success)return version.ToString(2)+" beta "+beta.Groups[1].Value;
            }
            return null;
        }
        internal static bool ShouldInstall(SoftwareCheck installed, SoftwarePackage package)
        {
            if (installed.State==LibraryState.Unknown) throw new InvalidOperationException("Перед установкой нужна проверка: "+installed.Detail);
            return installed.State!=LibraryState.Installed || ShouldReplaceInstalled(installed.Version,package);
        }

        internal static bool ShouldReplaceInstalled(string installedVersion, SoftwarePackage package)
        {
            if(package.Version=="0.0")return package.Id=="startallback";
            return SoftwareCatalog.Compare(package.Version,installedVersion)>0;
        }
    }
}
