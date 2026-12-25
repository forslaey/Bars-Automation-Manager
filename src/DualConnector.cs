using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class DualConnector
    {
        internal const string Release = "2.1.0.22";
        internal const string Archive = "DUALConnector (Common Connectors Installer) 2.1.0.22 (1.3.22.1).zip";
        internal static readonly string[] Versions = { "2.52", "2.42" };
        const string Product = "{D4FB05C3-830A-4183-8821-DC725B9C8564}";
        internal const string BankGroup = "Драйверы банковских терминалов";
        internal const string Branch = "/_soft/_Drivers/DualConnector";
        internal static string Source(string pax)
        {
            if (pax == "2.52") return "USBDriver_v2.52_20250430.zip";
            if (pax == "2.42") return "USBDriver_v2.42_20230804.zip";
            throw new InvalidDataException("Версия PAX не поддерживается.");
        }
        internal static bool Supported(string path)
        {
            return new[] { Archive, Source("2.52"), Source("2.42"), JavaMsi }.Any(name =>
                String.Equals(path, Branch + "/" + name, StringComparison.OrdinalIgnoreCase));
        }
        internal static string Question(string pax)
        {
            return "Установить DualConnector " + Release + " со службой DC Service, DC Proxy и USB-драйвером PAX " + pax +
                "?\r\n\r\nЕсли Java 11 x64 отсутствует, менеджер установит её из комплекта или скачает у Eclipse Adoptium.\r\n\r\nЗакрой кассовую программу и подключи PAX. Когда менеджер определит терминал, отключи его по подсказке. Драйвер PAX может заменить ранее установленную версию." +
                "\r\n\r\nНажимая «Да», ты принимаешь условия лицензий INPAS и PAX.";
        }
        internal static void CheckFiles(string bank, string pax)
        {
            if (!File.Exists(Path.Combine(bank, Source(pax)))) throw new InvalidDataException("Нет пакета PAX " + pax);
        }
        const string ArchiveHash = "BBE43EF8CF62800052F9409F24307E2F86EFBF43323B3D45AF7F56FF436938DF";
        static string PaxHash(string pax)
        {
            return pax == "2.52" ? "632AB14529F7A7ECC89F3E746BA7CC0E335E0EFE15F6D11E1AD609A83E55A376" :
                "7732E5EDA5F5B53EC85AAB5387A0294EC97FC903D5CCA88C9FDCB2C5FC3DEEBD";
        }

        // Shared only by the two rows in one scan. Never reuse a previous scan's result.
        internal sealed class LocalCheck
        {
            readonly string bank;
            readonly CancellationToken token;
            readonly Lazy<string> common;

            internal LocalCheck(string directory, CancellationToken cancellation)
            {
                bank = directory;
                token = cancellation;
                common = new Lazy<string>(() => {
                    if (!Matches(Archive, ArchiveHash)) return "Повреждён DualConnector";
                    if (File.Exists(Path.Combine(bank, JavaMsi)) && !Matches(JavaMsi, JavaHash))
                        return "Повреждён MSI Java";
                    return null;
                });
            }

            bool Matches(string name, string expected)
            {
                var path = Path.Combine(bank, name);
                ToolsDeployment.SafePath(path);
                return String.Equals(YandexBundleSource.Hash(path, token), expected, StringComparison.OrdinalIgnoreCase);
            }

            internal void Verify(string pax)
            {
                token.ThrowIfCancellationRequested();
                CheckFiles(bank, pax);
                string error = common.Value;
                if (error != null) throw new InvalidDataException(error);
                if (!Matches(Source(pax), PaxHash(pax))) throw new InvalidDataException("Повреждён PAX " + pax);
            }
        }

        static string Hash(string path)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }
        static string CopyChecked(string source, string temp, string expected)
        {
            ToolsDeployment.SafePath(source);
            string copy = Path.Combine(temp, Path.GetFileName(source));
            File.Copy(source, copy);
            if (Hash(copy) != expected) throw new InvalidDataException("Не совпадает SHA-256 файла " + Path.GetFileName(copy));
            return copy;
        }
        static string Q(string value) { return "\"" + value + "\""; }

        static int Run(string file, string args, string directory, CancellationToken token, bool installer)
        {
            token.ThrowIfCancellationRequested();
            var process = Process.Start(new ProcessStartInfo(file, args) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory });
            if (process == null) throw new IOException("Не удалось запустить " + Path.GetFileName(file));
            try
            {
                var timer = Stopwatch.StartNew();
                while (!process.WaitForExit(250))
                {
                    if (timer.Elapsed < TimeSpan.FromMinutes(10) && !token.IsCancellationRequested) continue;
                    var pending = new BarsPackagesForm.InstallerStillRunningException(process, Path.GetFileName(file));
                    process = null;
                    throw pending;
                }
                int code = process.ExitCode;
                if (code != 0 && !(installer && code == 3010))
                    throw new IOException(Path.GetFileName(file) + " завершился с кодом " + code + ". Проверь журнал установки.");
                return code;
            }
            finally { if (process != null) process.Dispose(); }
        }

        static string Prepare(string bank, string pax, string temp, CancellationToken token)
        {
            string extractor = VcArchivePackage.EnsureExtractor(temp);
            string archive = CopyChecked(Path.Combine(bank, Archive), temp, ArchiveHash);
            string driver = CopyChecked(Path.Combine(bank, Source(pax)), temp, PaxHash(pax));
            // Only the pinned Burn bundle has this cabinet offset and a1 = v2. Never launch v1.
            const string setup = "Common Connectors Installer.exe";
            Run(extractor, "e -y " + Q(archive) + " " + Q(setup), temp, token, false);
            using (var input = File.OpenRead(Path.Combine(temp, setup)))
            using (var output = File.Create(Path.Combine(temp, "inner.cab")))
            {
                input.Position = 1047001;
                input.CopyTo(output);
            }
            Run(extractor, "e -y inner.cab a1", temp, token, false);
            string component = Path.Combine(temp, "a1");
            if (Hash(component) != "1770DD60331C405CF93C8D3B5C3AF3D89640BFBF88ACEC901C8CF8059D969458")
                throw new InvalidDataException("Пакет DualConnector 2 не подтверждён.");
            File.Move(component, Path.Combine(temp, "dc.msi"));
            string folder = Path.GetFileNameWithoutExtension(Source(pax));
            Run(extractor, "x -y " + Q(driver) + " " + Q(folder + @"\*"), temp, token, false);
            string path = Path.Combine(temp, folder);
            foreach (string part in new[] { "driver", "USBDriver.exe", "PaxDriverInstall.cfg", @"tools\FixedCOM.exe" })
                if (!File.Exists(Path.Combine(path, part))) throw new InvalidDataException("Неполный комплект PAX " + pax);
            return path;
        }

        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern int MsiOpenDatabase(string name, IntPtr mode, out uint db);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern int MsiDatabaseOpenView(uint db, string query, out uint view);
        [DllImport("msi.dll")] static extern int MsiViewExecute(uint view, uint record);
        [DllImport("msi.dll")] static extern int MsiDatabaseCommit(uint db);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern int MsiDatabaseGenerateTransform(uint db, uint reference, string path, int a, int b);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern int MsiCreateTransformSummaryInfo(uint db, uint reference, string path, int a, int b);
        [DllImport("msi.dll")] static extern int MsiCloseHandle(uint handle);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern int MsiQueryFeatureState(string product, string feature);
        static void Check(int code) { if (code != 0) throw new IOException("Ошибка подготовки тихой установки MSI (" + code + ")."); }

        // Suppress only the vendor's post-install settings window. Leave original MSI intact.
        static void QuietTransform(string temp)
        {
            string source = Path.Combine(temp, "dc.msi"), edited = Path.Combine(temp, "edited.msi"), mst = Path.Combine(temp, "quiet.mst");
            File.Copy(source, edited);
            uint original = 0, db = 0, view = 0;
            try
            {
                Check(MsiOpenDatabase(source, IntPtr.Zero, out original));
                Check(MsiOpenDatabase(edited, new IntPtr(1), out db));
                Check(MsiDatabaseOpenView(db, "UPDATE InstallExecuteSequence SET Condition='0' WHERE Action='StartDCPosGUI'", out view));
                Check(MsiViewExecute(view, 0));
                Check(MsiDatabaseCommit(db));
                Check(MsiDatabaseGenerateTransform(db, original, mst, 0, 0));
                Check(MsiCreateTransformSummaryInfo(db, original, mst, 0, 0));
            }
            finally { if (view != 0) MsiCloseHandle(view); if (db != 0) MsiCloseHandle(db); if (original != 0) MsiCloseHandle(original); }
        }

        internal static string Identify(string device, string title)
        {
            var match = System.Text.RegularExpressions.Regex.Match(device ?? "",
                @"^USB\\(VID_(?:2FB8|1234|0866)&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?)\\",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            string id = match.Groups[1].Value.ToUpperInvariant();
            if ((title ?? "").IndexOf("PAX", StringComparison.OrdinalIgnoreCase) < 0 && !id.StartsWith("VID_2FB8&")) return null;
            if (id.Contains("&MI_") && (title ?? "").IndexOf("COM", StringComparison.OrdinalIgnoreCase) < 0) return null;
            return id;
        }

        static string Terminal()
        {
            string result = null;
            using (var search = new System.Management.ManagementObjectSearcher(
                @"SELECT DeviceID, Name, Present FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\VID_%'"))
            using (var found = search.Get())
            foreach (System.Management.ManagementObject item in found)
            using (item)
            {
                if (Object.Equals(item["Present"], false)) continue;
                string id = Identify(item["DeviceID"] as string, item["Name"] as string);
                if (id == null) continue;
                if (result != null) throw new IOException("Найдено несколько интерфейсов PAX. Оставь один платёжный терминал.");
                result = id;
            }
            return result;
        }

        internal static int FreePort(byte[] reserved, string[] active)
        {
            for (int i = 5; i <= 99; ++i)
            {
                int index = (i - 1) / 8;
                if (reserved == null || index >= reserved.Length) break;
                if ((reserved[index] & (1 << ((i - 1) % 8))) == 0 && !active.Contains("COM" + i, StringComparer.OrdinalIgnoreCase)) return i;
            }
            throw new IOException("Не удалось определить свободный COM-порт для PAX.");
        }

        static int Port()
        {
            // Clean Windows may not create ComDB until the first serial device arrives.
            var ports = System.IO.Ports.SerialPort.GetPortNames();
            object data = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\COM Name Arbiter", "ComDB", null);
            return FreePort(data == null && ports.Length == 0 ? new byte[32] : data as byte[], ports);
        }

        internal const string JavaMsi = "OpenJDK11U-jre_x64_windows_hotspot_11.0.33.1_1.msi";
        const string JavaHash = "E2B1104DDACAAF3482482CA3B7A52729B89CD51D074EB35173DAF8C1133B66C5";
        const string JavaUrl = "https://github.com/adoptium/temurin11-binaries/releases/download/jdk-11.0.33.1%2B1/" + JavaMsi;

        static bool Amd64(string path)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (reader.BaseStream.Length < 64 || reader.ReadUInt16() != 0x5a4d) return false;
                reader.BaseStream.Position = 60;
                int offset = reader.ReadInt32();
                if (offset < 64 || offset > reader.BaseStream.Length - 6) return false;
                reader.BaseStream.Position = offset;
                return reader.ReadUInt32() == 0x4550 && reader.ReadUInt16() == 0x8664;
            }
        }

        internal static bool Java11(string home)
        {
            if (String.IsNullOrWhiteSpace(home) || !Path.IsPathRooted(home) || home.StartsWith(@"\\") || home.Length < 3 || home[1] != ':') return false;
            try
            {
                string java = Path.Combine(home, @"bin\java.exe");
                string jvm = Path.Combine(home, @"bin\server\jvm.dll");
                return File.Exists(java) && File.Exists(jvm) && Amd64(java) && Amd64(jvm) &&
                    FileVersionInfo.GetVersionInfo(java).FileMajorPart == 11 &&
                    FileVersionInfo.GetVersionInfo(jvm).FileMajorPart == 11;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
        }

        static string JavaHome()
        {
            string current = Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.Machine);
            if (Java11(current)) return current;
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            foreach (string branch in new[] { "JRE", "JDK", "Java Runtime Environment", "Java Development Kit" })
            using (var root = machine.OpenSubKey(@"SOFTWARE\JavaSoft\" + branch))
            {
                if (root == null) continue;
                foreach (string version in root.GetSubKeyNames().OrderByDescending(v => v))
                using (var key = root.OpenSubKey(version))
                {
                    string path = key == null ? null : key.GetValue("JavaHome") as string;
                    if (Java11(path)) return path;
                }
            }
            string programs = Environment.GetEnvironmentVariable("ProgramW6432");
            if (!String.IsNullOrEmpty(programs))
                foreach (string vendor in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Amazon Corretto" })
                {
                    string folder = Path.Combine(programs, vendor);
                    if (!Directory.Exists(folder)) continue;
                    foreach (string path in Directory.GetDirectories(folder, "*11*").OrderByDescending(v => v))
                        if (Java11(path)) return path;
                }
            return null;
        }

        static void FetchJava(string destination, CancellationToken token)
        {
            var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(JavaUrl);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.UserAgent = "BarsAutomationManager";
            try
            {
                using (token.Register(request.Abort))
                using (var response = (System.Net.HttpWebResponse)request.GetResponse())
                using (var input = response.GetResponseStream())
                using (var output = File.Create(destination))
                {
                    if (response.ResponseUri.Scheme != "https" || response.StatusCode != System.Net.HttpStatusCode.OK)
                        throw new IOException("Не удалось получить установщик Java 11 x64.");
                    var buffer = new byte[81920];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (output.Length + count > 31543296) throw new InvalidDataException("Проверь размер пакета Java 11 x64.");
                        output.Write(buffer, 0, count);
                    }
                }
            }
            catch (System.Net.WebException ex)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("Не удалось скачать Java 11 x64. Положи " + JavaMsi + " в папку DualConnector.", ex);
            }
        }

        static string EnsureJava(string bank, string temp, Action<string> log, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string home = JavaHome();
            if (home != null)
            {
                log("Java 11 x64 уже установлена. Повторная установка не требуется.");
                return home;
            }
            string source = Path.Combine(bank, JavaMsi);
            string msi = Path.Combine(temp, JavaMsi);
            if (File.Exists(source))
            {
                log("Проверяем локальный установщик Java 11 x64…");
                ToolsDeployment.SafePath(source);
                File.Copy(source, msi);
            }
            else
            {
                log("Скачиваем Java 11 x64 из репозитория Eclipse Adoptium…");
                FetchJava(msi, token);
            }
            token.ThrowIfCancellationRequested();
            if (Hash(msi) != JavaHash) throw new InvalidDataException("Не совпадает SHA-256 пакета Java 11 x64. Установка остановлена.");
            SoftwareTrust.Signature(msi, "Eclipse Foundation");
            log("Устанавливаем Eclipse Temurin Java 11 x64…");
            string features = "FeatureMain,FeatureOracleJavaSoft";
            if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("JAVA_HOME", EnvironmentVariableTarget.Machine)))
                features += ",FeatureJavaHome,FeatureEnvironment";
            int code = Run(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                "/i " + Q(msi) + " /qn /norestart ADDLOCAL=" + features, temp, token, true);
            log("Java 11 x64, код MSI " + code + ".");
            home = JavaHome();
            if (home == null) throw new IOException("Java 11 x64 не подтверждена. Установка DualConnector остановлена.");
            log("Установка Java 11 x64 подтверждена." + (code == 3010 ? " Требуется перезагрузка." : ""));
            return home;
        }

        static void SelectJava(string home)
        {
            // The vendor wrapper defaults to 'auto', which may select an unrelated Java 8.
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var java = machine.OpenSubKey(@"SOFTWARE\Apache Software Foundation\Procrun 2.0\DCService\Parameters\Java", true))
            {
                if (java == null) throw new IOException("Не найдены параметры Java службы DC Service.");
                java.SetValue("Jvm", Path.Combine(home, @"bin\server\jvm.dll"), RegistryValueKind.String);
            }
        }

        static bool Features()
        {
            return MsiQueryFeatureState(Product, "ConnectorServiceFeature") == 3 && MsiQueryFeatureState(Product, "DualConnectorFeature") == 3;
        }
        static void VerifyProxy(string root)
        {
            if (!Features() || !File.Exists(Path.Combine(root, "DualConnector.dll")) ||
                !File.Exists(Path.Combine(root, "DCControl.bat")) || !File.Exists(Path.Combine(root, "DCControl.jar")) ||
                !File.Exists(Path.Combine(root, @"Service\DCService.exe")))
                throw new IOException("Установка DC Service и DC Proxy не подтверждена.");
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var cls = machine.OpenSubKey(@"SOFTWARE\Classes\DualConnector.DCLink\CLSID"))
                if (cls == null || String.IsNullOrEmpty(cls.GetValue(null) as string))
                    throw new IOException("Не подтверждена COM-регистрация DC Proxy (" + view + ").");
        }

        static void VerifyDrivers(string temp, string path, CancellationToken token)
        {
            string[] infs = { "posvcom.inf", "posusb.inf", "paxadb.inf", "paxusbser.inf", "cdc-acm.inf" };
            Run(VcArchivePackage.EnsureExtractor(temp), "e -y -r " + Q(Path.Combine(path, "driver")) + " " + String.Join(" ", infs), temp, token, false);
            string store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.Is64BitProcess ? "System32" : "Sysnative", @"DriverStore\FileRepository");
            foreach (string name in infs)
            {
                string expected = Hash(Path.Combine(temp, name));
                if (!Directory.EnumerateDirectories(store, name + "_*").Select(dir => Path.Combine(dir, name))
                    .Any(file => File.Exists(file) && Hash(file) == expected))
                    throw new IOException("Windows не подтвердила регистрацию " + name + " из выбранного пакета PAX.");
            }
        }

        static void Publish(string source, string destination)
        {
            ToolsDeployment.SafePath(destination);
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.Combine(destination, file.Substring(source.Length + 1));
                ToolsDeployment.SafePath(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (!File.Exists(target)) File.Copy(file, target);
                if (Hash(file) != Hash(target)) throw new IOException("В папке PAX отличается " + Path.GetFileName(target) + ". Файл сохранён без изменений.");
            }
        }

        static void EnsureService(string name)
        {
            using (var svc = new ServiceController(name))
            {
                if (svc.Status == ServiceControllerStatus.Stopped) svc.Start();
                svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }

        static int Configure(string path, bool fresh, ref int port)
        {
            ToolsDeployment.SafePath(path);
            var xml = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit })) xml.Load(reader);
            var root = xml.DocumentElement;
            int server;
            if (root == null || root.Name != "ROOT" || root["SERVERPORT"] == null ||
                !Int32.TryParse(root["SERVERPORT"].InnerText, out server) || server < 1 || server > 65535 ||
                root["CONNECTION_TYPE"] == null || root["CONNECTION_TYPE"].InnerText != "COM" ||
                root["CONNECTION_PORT"] == null) throw new IOException("Нестандартный Connector.xml. Настройки не изменены.");
            if (fresh)
            {
                root["CONNECTION_PORT"].InnerText = "COM" + port;
                if (root["AUTO_SEARCH"] == null) root.AppendChild(xml.CreateElement("AUTO_SEARCH"));
                root["AUTO_SEARCH"].InnerText = "ON";
                string tmp = path + "." + Guid.NewGuid().ToString("N");
                xml.Save(tmp);
                File.Replace(tmp, path, tmp + ".bak");
            }
            else
            {
                string current = root["CONNECTION_PORT"].InnerText;
                if (!current.StartsWith("COM") || !Int32.TryParse(current.Substring(3), out port) || port < 1 || port > 256)
                    throw new IOException("Проверь порт в Connector.xml.");
            }
            return server;
        }

        static void Cleanup(string temp, Action<string> log)
        {
            try { Directory.Delete(temp, true); }
            catch (Exception e) { log("Не удалось убрать временные файлы " + temp + ". " + e.Message); }
        }

        internal static string Install(string bank, string pax, Action<string> log, CancellationToken token)
        {
            if (!Environment.Is64BitOperatingSystem) throw new IOException("Этот профиль установки проверен только на Windows x64.");
            CheckFiles(bank, pax);
            token.ThrowIfCancellationRequested();
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"INPAS\DualConnector");
            string config = Path.Combine(root, @"Service\config\Connector.xml");
            ToolsDeployment.SafePath(root);
            bool fresh = !Features();
            string svcKey = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\";
            if (fresh && (Directory.Exists(root) || Registry.GetValue(svcKey + "DCService", "ImagePath", null) != null))
                throw new IOException("Обнаружена другая или неполная установка INPAS. Файлы не изменены.");
            if (!fresh) VerifyProxy(root);
            int port = fresh ? Port() : 0;
            int server = fresh ? 9015 : Configure(config, false, ref port);
            string id = Terminal();
#if BARS_TEST
            if (Environment.GetEnvironmentVariable("BARS_DC_GUEST") == "fixture" && AppDomain.CurrentDomain.BaseDirectory == @"C:\DCLab\")
                id = "VID_1234&PID_0101";
#endif
            if (id == null && Registry.GetValue(svcKey + "PAXFixedCOMService", "ImagePath", null) != null)
                throw new IOException("Сохранена прежняя привязка FixedCOM. Подключи терминал PAX перед повторной установкой.");
            if (id != null)
            {
                log("Обнаружен PAX. Отключи терминал от USB для установки драйвера.");
                var wait = Stopwatch.StartNew();
                while (Terminal() != null)
                {
                    if (wait.Elapsed.TotalSeconds > 90) throw new IOException("Терминал остался подключён. Установка не начата.");
                    token.ThrowIfCancellationRequested();
                    Thread.Sleep(1000);
                }
            }
            if (fresh && Listening(9015)) throw new IOException("Порт 9015 занят. Установка не начата.");
            string temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "BarsDC-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            bool pending = false;
            try
            {
                log("Проверяем SHA-256 и распаковываем DualConnector 2 и PAX " + pax + "…");
                string path = Prepare(bank, pax, temp, token);
                string home = EnsureJava(bank, temp, log, token);
                if (fresh)
                {
                    QuietTransform(temp);
                    log("Устанавливаем DC Service и DC Proxy…");
                    int code = Run(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                        "/i " + Q(Path.Combine(temp, "dc.msi")) + " /qn /norestart TRANSFORMS=" + Q(Path.Combine(temp, "quiet.mst")) +
                        " ADDLOCAL=ConnectorServiceFeature,DualConnectorFeature APPLICATIONFOLDER=" + Q(root), temp, token, true);
                    log("DualConnector " + Release + ", код MSI " + code + ".");
                }
                VerifyProxy(root);
                if (fresh) SelectJava(home);
                log("DC Proxy зарегистрирован. Настраиваем подключение…");
                if (fresh) server = Configure(config, true, ref port);
                log((fresh ? "Включён автопоиск USB. " : "Исходный Connector.xml сохранён. ") + "Порт COM" + port + ".");
                Publish(path, Path.Combine(root, @"Drivers\PAX", Path.GetFileName(path)));
                log("Устанавливаем и проверяем PAX " + pax + "…");
                int status = Run(Path.Combine(path, "USBDriver.exe"), "/install" + (id == null ? "" : " /fixedcom " + Q(id + "=" + port)), path, token, true);
                log("PAX " + pax + ", код установщика " + status + ".");
                VerifyDrivers(temp, path, token);
                if (id != null) EnsureService("PAXFixedCOMService");
                log(id != null ? "Служба FixedCOM запущена для COM" + port + "." : "PAX не обнаружен. Для привязки FixedCOM повтори установку с подключённым терминалом.");
                EnsureService("DCService");
                for (int i = 0; i < 60 && !Listening(server); i++) { token.ThrowIfCancellationRequested(); Thread.Sleep(500); }
                if (!Listening(server)) throw new IOException("DC Service не открыла порт " + server + ". Проверь Java и журнал службы.");
                log("DC Service запущена. Порт " + server + " открыт. После установки INPAS рекомендуется перезагрузка.");
                return id == null ? "Терминал не найден. Драйверы установлены без FixedCOM." :
                    "Подключи PAX и проверь связь в DC Control.";
            }
            catch (BarsPackagesForm.InstallerStillRunningException e)
            {
                pending = true;
                e.Completion.ContinueWith(done => Cleanup(temp, delegate { }));
                throw;
            }
            finally { if (!pending) Cleanup(temp, log); }
        }

        static bool Listening(int port)
        {
            return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
        }
    }
}

