using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ServiceTool
{
    internal static class SberbankRegistration
    {
        internal const string Action = "sberbank-register";
        internal static readonly string[] Names = { "sbrf.dll", "sbrfcom.dll" };

        internal static bool Is64Bit(Stream input)
        {
            using (var reader = new BinaryReader(input, System.Text.Encoding.UTF8, true))
            {
                if (input.Length < 64 || input.Length > 32 * 1024 * 1024) throw new InvalidDataException("Некорректный размер DLL.");
                input.Position = 0;
                if (reader.ReadUInt16() != 0x5a4d) throw new InvalidDataException("Файл не является библиотекой Windows.");
                input.Position = 60;
                int offset = reader.ReadInt32();
                if (offset < 64 || offset > input.Length - 24) throw new InvalidDataException("Повреждён заголовок DLL.");
                input.Position = offset;
                if (reader.ReadUInt32() != 0x4550) throw new InvalidDataException("Повреждён заголовок DLL.");
                ushort machine = reader.ReadUInt16();
                input.Position = offset + 22;
                if ((reader.ReadUInt16() & 0x2000) == 0) throw new InvalidDataException("Выбранный файл не является DLL.");
                if (machine == 0x14c) return false;
                if (machine == 0x8664) return true;
                throw new InvalidDataException("Неподдерживаемая разрядность DLL.");
            }
        }

        internal static string Registrar(bool x64)
        {
            if (x64 && !Environment.Is64BitOperatingSystem) throw new InvalidOperationException("Для DLL x64 нужна 64-разрядная Windows.");
            string directory = Environment.Is64BitOperatingSystem && !x64 ? "SysWOW64" :
                Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32";
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), directory, "regsvr32.exe");
        }

        internal static int RegisteredClasses(string file, bool x64)
        {
            int count = 0;
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, x64 ? RegistryView.Registry64 : RegistryView.Registry32))
            using (var classes = root.OpenSubKey(@"SOFTWARE\Classes\CLSID"))
            {
                if (classes == null) return 0;
                foreach (string id in classes.GetSubKeyNames())
                {
                    LibraryCancellation.Check();
                    try
                    {
                    using (var key = classes.OpenSubKey(id + @"\InprocServer32"))
                    {
                        if (key == null) continue;
                        string value = key.GetValue(null) as string;
                        if (value != null && String.Equals(value.Trim('"'), file, StringComparison.OrdinalIgnoreCase)) count++;
                    }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                }
            }
            return count;
        }

        internal static LibraryInstallResult Run(string folder, Action<string> progress)
        {
            if (!ServiceProbeForm.IsAdministrator()) throw new UnauthorizedAccessException("Для регистрации нужны повышенные права.");
            folder = Path.GetFullPath(folder);
            var files = new List<FileStream>();
            var architectures = new List<bool>();
            try
            {
                // Validate and hold both original files before changing registration.
                foreach (string name in Names)
                {
                    string path = Path.Combine(folder, name);
                    if (!File.Exists(path)) throw new FileNotFoundException("В выбранной папке отсутствует " + name + ". Выбери папку программы Сбербанка.", path);
                    var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    files.Add(input);
                    bool x64 = Is64Bit(input);
                    Registrar(x64);
                    architectures.Add(x64);
                }
                for (int i = 0; i < files.Count; i++)
                {
                    LibraryCancellation.Check();
                    string file = files[i].Name;
                    progress("Регистрируем " + file + (architectures[i] ? " (x64)." : " (x86)."));
                    var start = new ProcessStartInfo(Registrar(architectures[i]), "/s " + LibraryPlan.Quote(file))
                    { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = folder };
                    using (var process = Process.Start(start))
                    {
                        var time = Stopwatch.StartNew();
                        try
                        {
                            while (!process.WaitForExit(100))
                            {
                                LibraryCancellation.Check();
                                if (time.ElapsedMilliseconds > 60000) throw new TimeoutException("Регистрация " + Names[i] + " не завершилась за 60 секунд; результат может быть частичным.");
                            }
                            if (process.ExitCode != 0) throw new InvalidOperationException(Names[i] + ": regsvr32 завершился с кодом " + process.ExitCode + ". Проверь комплект и его зависимости; предыдущие DLL могли зарегистрироваться.");
                        }
                        finally { if (!process.HasExited) { process.Kill(); process.WaitForExit(2000); } }
                    }
                    int count = RegisteredClasses(file, architectures[i]);
                    if (count == 0) throw new InvalidOperationException(Names[i] + ": regsvr32 завершился успешно, но COM-регистрация на выбранный файл не подтверждена.");
                    progress(Names[i] + ": регистрация подтверждена. Классов: " + count + ".");
                }
                return new LibraryInstallResult { ExitCode = 0, State = LibraryState.Installed,
                    Message = "Библиотеки Сбербанка зарегистрированы. Папка: " + folder + "." };
            }
            finally { foreach (var file in files) file.Dispose(); }
        }
    }
}
