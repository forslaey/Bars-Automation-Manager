using System;
using System.Collections.Generic;
using System.Linq;
namespace ServiceTool
{
    internal enum SystemSettingMatch { Unknown, NotApplied, Applied }

    internal static class SystemSettingsPresentation
    {
        internal const string AllMintsifryCertificates = "Все сертификаты установлены";
        private static string Get(IDictionary<string,string> values,string key){string value;return values.TryGetValue(key,out value)?value:"";}
        internal static string Enabled(string value)
        {return value.Equals("True",StringComparison.OrdinalIgnoreCase)||value=="1"?"включено":value.Equals("False",StringComparison.OrdinalIgnoreCase)||value=="0"?"отключено":"не удалось проверить";}
        internal static SystemSettingMatch Match(string group, IDictionary<string,string> values)
        {
            if (group != "smartscreen" && values.ContainsKey(group + ".Error")) return SystemSettingMatch.Unknown;
            switch (group)
            {
                case "admin": return AdminMatch(values);
                case "passwords": return PasswordMatch(values);
                case "firewall":
                    var profiles = FirewallProfiles.Select(profile => MatchFlag(Get(values, "firewall." + profile), false)).ToArray();
                    if (profiles.Contains(SystemSettingMatch.NotApplied)) return SystemSettingMatch.NotApplied;
                    return profiles.Contains(SystemSettingMatch.Unknown) ? SystemSettingMatch.Unknown : SystemSettingMatch.Applied;
                case "smartscreen":
                    var screen = SmartScreenMatch(values);
                    var warning = Match("attachments", values);
                    if (screen == SystemSettingMatch.NotApplied || warning == SystemSettingMatch.NotApplied)
                        return SystemSettingMatch.NotApplied;
                    return screen == warning ? screen : SystemSettingMatch.Unknown;
                case "folders":
                    if (FolderAccessConfirmed(values)) return SystemSettingMatch.Applied;
                    int restricted;
                    return Int32.TryParse(Get(values, "folders.Restricted"), out restricted) && restricted > 0
                        ? SystemSettingMatch.NotApplied : SystemSettingMatch.Unknown;
                case "kiosk":
                    return Get(values, "kiosk.Support") == "Supported"
                        ? MatchFlag(Get(values, "kiosk.Configured"), true) : SystemSettingMatch.Unknown;
                case "power": return MatchFlag(Get(values, "power.Maximum"), true);
                case "attachments":
                    return Get(values, "attachments.Conflict").Length > 0 ? SystemSettingMatch.NotApplied :
                        MatchFlag(Get(values, "attachments.LowRisk"), true);
                case "desktop": return MatchFlag(Get(values, "desktop.Visible"), true);
                case "certificates":
                    int present;
                    if (!TryCertificateCount(values, out present)) return SystemSettingMatch.Unknown;
                    return present == MintsifryCertificates.Count ? SystemSettingMatch.Applied : SystemSettingMatch.NotApplied;
                default: return SystemSettingMatch.Unknown;
            }
        }

        private static SystemSettingMatch SmartScreenMatch(IDictionary<string, string> values)
        {
            if (values.ContainsKey("smartscreen.Error")) return SystemSettingMatch.Unknown;
            switch (Get(values, "smartscreen.Mode"))
            {
                case "Отключён":
                case "Отключён политикой": return SystemSettingMatch.Applied;
                case "Включён":
                case "Включён политикой": return SystemSettingMatch.NotApplied;
                default: return SystemSettingMatch.Unknown;
            }
        }

        private static SystemSettingMatch AdminMatch(IDictionary<string, string> values)
        {
            var uac = MatchFlag(Get(values, "admin.EnableLUA"), false);
            if (uac != SystemSettingMatch.Applied) return uac;
            return PolicyMatch(InitialSystemSettings.AdminPolicies, values, "admin");
        }

        private static SystemSettingMatch MatchFlag(string value, bool expected)
        {
            switch (Enabled(value))
            {
                case "включено": return expected ? SystemSettingMatch.Applied : SystemSettingMatch.NotApplied;
                case "отключено": return expected ? SystemSettingMatch.NotApplied : SystemSettingMatch.Applied;
                default: return SystemSettingMatch.Unknown;
            }
        }

        private static SystemSettingMatch PasswordMatch(IDictionary<string,string> values)
        {
            return PolicyMatch(InitialSystemSettings.PasswordPolicies, values, "passwords");
        }

        private static SystemSettingMatch PolicyMatch(IEnumerable<InitialSystemSettings.Policy> policies,
            IDictionary<string, string> values, string group)
        {
            bool missing = false;
            foreach (var policy in policies)
            {
                string value = Get(values, group + "." + policy.Name);
                if (policy.Modern && value == "Недоступно в этой Windows") continue;
                if (value.Length == 0) { missing = true; continue; }
                if (policy.Name == "MaximumPasswordAge" && value == "-1") value = "0";
                if (value != InitialSystemSettings.Value(policy.Bars)) return SystemSettingMatch.NotApplied;
            }
            return missing ? SystemSettingMatch.Unknown : SystemSettingMatch.Applied;
        }

        private static bool TryCertificateCount(IDictionary<string, string> values, out int present)
        {
            return Int32.TryParse(Get(values, "certificates.Present"), out present) &&
                present >= 0 && present <= MintsifryCertificates.Count;
        }

        internal static string Status(string group, IDictionary<string, string> values, bool adminRestartPending = false)
        {
            if (group == "certificates")
            {
                int present;
                bool failed = values.ContainsKey("certificates.Error");
                if (!TryCertificateCount(values, out present)) return failed ? "Проверка не выполнена" : "Не проверено";
                if (failed) return "Подтверждено " + present + " из " + MintsifryCertificates.Count;
                if (present == MintsifryCertificates.Count) return AllMintsifryCertificates;
                return present == 0 ? "Сертификаты не установлены" : "Установлено " + present + " из " + MintsifryCertificates.Count;
            }
            if (group == "smartscreen")
            {
                var screen = SmartScreenMatch(values);
                var warning = Match("attachments", values);
                return "SmartScreen: " + (screen == SystemSettingMatch.Unknown ? "не проверен" : screen == SystemSettingMatch.Applied ? "выключен" : "включён") +
                    "\nПредупреждение: " + (warning == SystemSettingMatch.Unknown ? "не проверено" : warning == SystemSettingMatch.Applied ? "снято" : "действует");
            }
            if (values.ContainsKey(group + ".Error")) return "Проверка не выполнена";
            if (group == "admin")
            {
                string uac = Enabled(Get(values, "admin.EnableLUA"));
                if (uac == "не удалось проверить") return "Не удалось проверить UAC";
                var match = AdminMatch(values);
                if (adminRestartPending && match != SystemSettingMatch.Unknown)
                    return match == SystemSettingMatch.Applied ? "Записано. Нужна перезагрузка." :
                        uac == "включено" ? "UAC включён. Нужна перезагрузка." : "Часть настроек записана. Нужна перезагрузка.";
                if (uac == "включено") return "Ты просто ЧЕРНЬ";
                return match == SystemSettingMatch.Applied ? "Ты СУПЕРАДМИН" :
                    match == SystemSettingMatch.NotApplied ? "Ты просто ЧЕРНЬ" :
                    "UAC отключён. Часть правил не проверена";
            }
            if(group=="kiosk")
            {
                string support=Get(values,"kiosk.Support"),state=Get(values,"kiosk.Configured");
                if (support == "Unavailable") return "Недоступно в этой Windows";
                if (state == "0") return "Режим КСО не применён";
                if (state != "1") return "Не удалось проверить ограничения КСО";
                return support == "Supported" ? "Ограничения КСО заданы" : "Ограничения записаны. Действие не подтверждено";
            }
            if (group == "power")
            {
                string name = Get(values, "power.Scheme");
                return name.Length == 0 ? "Не удалось проверить схему" : name;
            }
            if (group == "desktop")
                return Get(values, "desktop.Visible") == "1" ? "Значок отображается" :
                    Get(values, "desktop.Visible") == "0" ? "Значок скрыт" : "Не удалось проверить";
            if (group == "attachments")
            {
                string conflict = Get(values, "attachments.Conflict");
                string state = Get(values, "attachments.LowRisk");
                return conflict.Length != 0 ? "Действует список " + conflict + " риска"
                    : state == "1" ? "Исключение для программ задано"
                    : state == "0" ? "Стандартное поведение" : "Не удалось проверить";
            }
            if (group == "firewall")
            {
                var profiles = FirewallProfiles.Select(profile => MatchFlag(Get(values, "firewall." + profile), false)).ToArray();
                int unknown = profiles.Count(state => state == SystemSettingMatch.Unknown);
                int off = profiles.Count(state => state == SystemSettingMatch.Applied);
                if (unknown == profiles.Length) return "Не удалось проверить профили";
                if (unknown != 0) return "Проверено " + (profiles.Length - unknown) + " из " + profiles.Length + ". Отключено: " + off;
                if (off == 0) return "Все профили включены";
                if (off == profiles.Length) return "Все профили отключены";
                return "Отключено " + off + " из " + profiles.Length + " профилей";
            }
            if(group=="passwords")
            {
                var match = PasswordMatch(values);
                return match == SystemSettingMatch.Unknown ? "Часть требований не проверена" :
                    match == SystemSettingMatch.NotApplied ? "Требования к паролям отличаются" : "Ограничения для локальных паролей сняты";
            }
            if(group=="folders")
            {
                int count,limited;
                if(!Int32.TryParse(Get(values,"folders.Count"),out count))return "Не удалось проверить права";
                if(count==0)return Get(values,"folders.Errors")!="0"?"Не удалось проверить все диски":
                    Get(values,"folders.Skipped")!="0"?"Проверка этих папок недоступна":"Папки DataKrat и Bars не найдены";
                bool known=Int32.TryParse(Get(values,"folders.Restricted"),out limited);
                return FolderAccessConfirmed(values)?"Полный доступ подтверждён":
                    known&&limited>0?"Есть ограничения доступа":"Права проверены не полностью";
            }
            return "Не проверено";
        }
        private static readonly string[] FirewallProfiles = { "Domain", "Private", "Public" };
        internal static string FirewallDetails(IDictionary<string, string> values)
        {
            return "Доменный: " + Enabled(Get(values, "firewall.Domain")) +
                "\nЧастный: " + Enabled(Get(values, "firewall.Private")) +
                "\nОбщедоступный: " + Enabled(Get(values, "firewall.Public"));
        }
        internal static bool FirewallMatches(IDictionary<string,string> values, bool enabled)
        {
            if (values.ContainsKey("firewall.Error")) return false;
            string expected = enabled ? "включено" : "отключено";
            return FirewallProfiles.All(profile => Enabled(Get(values, "firewall." + profile)) == expected);
        }

        internal static IEnumerable<string> Unconfirmed(string group, bool defaults,
            IDictionary<string,string> applied, IDictionary<string,string> current)
        {
            if (group != "smartscreen" && current.ContainsKey(group + ".Error")) yield break;
            switch (group)
            {
                case "power":
                    if (Get(applied, "Active").Length == 0 || Get(applied, "Active") != Get(current, "power.Active") ||
                        (defaults ? Get(current, "power.Backup") != "0" : Get(current, "power.Maximum") != "1"))
                        yield return "Схема питания: повторная проверка не подтвердила выбранную схему.";
                    break;
                case "firewall":
                    bool firewallConfirmed = defaults
                        ? Get(current, "firewall.Backup") == "0" && FirewallProfiles.All(profile =>
                            (Enabled(Get(applied, profile)) == "включено" || Enabled(Get(applied, profile)) == "отключено") &&
                            Enabled(Get(applied, profile)) == Enabled(Get(current, "firewall." + profile)))
                        : FirewallMatches(current, false);
                    if (!firewallConfirmed)
                        yield return "Брандмауэр: " + (defaults ? "возврат прежних настроек не подтверждён." : "ожидалось отключение всех профилей.") +
                            " " + FirewallDetails(current).Replace("\n", ", ") + ". Проверь политики организации.";
                    break;
                case "admin":
                case "passwords":
                    bool admin = group == "admin";
                    foreach (var policy in admin ? InitialSystemSettings.AdminPolicies : InitialSystemSettings.PasswordPolicies)
                    {
                        string expected = admin ? InitialSystemSettings.Value(defaults ? policy.Default : policy.Bars) : Get(applied, policy.Name);
                        string actual = Get(current, group + "." + policy.Name);
                        if (policy.Modern && actual == "Недоступно в этой Windows" && Get(applied, policy.Name) == actual) continue;
                        if (policy.Name == "MaximumPasswordAge")
                        {
                            if (expected == "-1") expected = "0";
                            if (actual == "-1") actual = "0";
                        }
                        if (expected.Length == 0 || actual != expected)
                            yield return policy.Title + ": ожидалось «" + (expected.Length == 0 ? "неизвестно" : expected) +
                                "», проверка показала «" + (actual.Length == 0 ? "не удалось прочитать" : actual) + "».";
                    }
                    break;
                case "smartscreen":
                    if (current.ContainsKey("smartscreen.Error") ||
                        (defaults ? Get(current, "smartscreen.Backup") != "0"
                            : Get(current, "smartscreen.Local") != "Off" || Get(current, "smartscreen.Policy") != "0"))
                        yield return "Изменение SmartScreen не подтверждено.";
                    if (current.ContainsKey("attachments.Error") ||
                        (defaults ? Get(current, "attachments.Backup") != "0" : Match("attachments", current) != SystemSettingMatch.Applied))
                        yield return "Изменение предупреждения при открытии программ не подтверждено.";
                    break;
                case "folders":
                    if(defaults)
                    {
                        int count;
                        if(!Int32.TryParse(Get(applied,"Restored"),out count) || count<=0 || Get(current,"folders.Backup")!="0")
                            yield return "Восстановление исходных разрешений не подтверждено.";
                    }
                    else if (!FolderAccessConfirmed(current) || Get(current,"folders.Backup")=="0")
                        yield return "Полный доступ подтверждён не для всех объектов. Проверь счётчики и пути в журнале.";
                    break;
                case "kiosk":
                    string configured = Get(current, "kiosk.Configured");
                    string backup = Get(current, "kiosk.Backup");
                    string support = Get(current, "kiosk.Support");
                    if (defaults ? (configured != "0" && configured != "1") || configured != Get(applied, "kiosk.Configured") ||
                        backup != "0" || Get(current, "kiosk.BackupState") != "Нет" :
                        configured != "1" || backup != "1" || (support != "Supported" && support != "Unconfirmed"))
                        yield return "Режим КСО: повторная проверка не подтвердила сохранение нужных параметров.";
                    break;
            }
        }

        internal static bool FolderAccessConfirmed(IDictionary<string,string> values)
        {
            int roots, checkedCount;
            return Int32.TryParse(Get(values, "folders.Count"), out roots) && roots > 0 &&
                Int32.TryParse(Get(values, "folders.Checked"), out checkedCount) && checkedCount >= roots &&
                Get(values, "folders.Restricted") == "0" && Get(values, "folders.Errors") == "0" &&
                Get(values, "folders.Skipped") == "0";
        }
        internal static string JournalError(string group, string text)
        {
            if ((group == "passwords" || group == "power" || group == "admin") && !String.IsNullOrWhiteSpace(text))
                return text.Trim();
            return Error(text);
        }

        internal static string Error(string text)
        {
            text=text??"";
            if(text.StartsWith("Режим КСО",StringComparison.Ordinal) || text.StartsWith("Действующая политика брандмауэра",StringComparison.Ordinal))return text;
            if(text.IndexOf("недоступ",StringComparison.OrdinalIgnoreCase)>=0||text.IndexOf("not recognized",StringComparison.OrdinalIgnoreCase)>=0)return "Эта функция недоступна в текущей конфигурации Windows.";
            if(text.IndexOf("denied",StringComparison.OrdinalIgnoreCase)>=0||text.IndexOf("доступ",StringComparison.OrdinalIgnoreCase)>=0)return "Windows не предоставила доступ к настройке. Проверь права администратора и ограничения организации.";
            if(text.IndexOf("Defender",StringComparison.OrdinalIgnoreCase)>=0)return "Защитник Windows не подтвердил изменение. Возможны ограничения политики или защита от изменений.";
            if(text.IndexOf("отмен",StringComparison.OrdinalIgnoreCase)>=0)return "Действие отменено.";
            return "Windows не подтвердила результат. Повтори проверку; настройки могли быть ограничены политиками системы.";
        }
        internal static IEnumerable<string> Details(string group,IDictionary<string,string> values)
        {
            if (group == "firewall" && !values.ContainsKey("firewall.Error"))
                yield return FirewallDetails(values).Replace("\n", "; ");
            if ((group == "power" || group == "attachments") && Get(values, group + ".Backup") == "1")
                yield return "Сохранена копия прежней настройки.";
            if (group == "smartscreen")
            {
                string mode = Get(values, "smartscreen.Mode");
                if (mode.Length > 0) yield return "SmartScreen: " + mode;
                yield return "Предупреждение при открытии программ: " + Status("attachments", values);
                string error;
                if (values.TryGetValue("attachments.Error", out error)) yield return "Предупреждение при открытии программ: " + error;
                if (Get(values, "smartscreen.Backup") == "1" || Get(values, "attachments.Backup") == "1")
                    yield return "Сохранены прежние настройки для отката.";
            }
            if (group == "certificates")
                foreach (var item in values.Where(pair => pair.Key.StartsWith("certificates.Detail", StringComparison.OrdinalIgnoreCase)).OrderBy(pair => pair.Key))
                    yield return item.Value;
            if(group=="kiosk")
            {
                yield return "Настройки КСО применяются ко всему компьютеру, независимо от учётной записи.";
                string backup=Get(values,"kiosk.BackupState");if(backup.Length>0)yield return "Копия прежних настроек: "+backup.ToLowerInvariant()+".";
                if(Get(values,"kiosk.Support")=="Unconfirmed")yield return "Редакция Windows не входит в документированный список поддержки этих политик. Запись в реестр не подтверждает блокировку жестов.";
                yield return "Политики организации могут изменить эти параметры. Баннеры уведомлений и сочетания клавиш этим режимом не отключаются.";
            }
            if(group=="passwords"&&!values.ContainsKey("passwords.Error"))foreach(var p in InitialSystemSettings.PasswordPolicies)
            {
                string v=Get(values,"passwords."+p.Name);if(v=="-1"&&p.Name=="MaximumPasswordAge")v="0";
                if(p.Name=="PasswordComplexity"||p.Name=="ClearTextPassword"||p.Name=="RelaxMinimumPasswordLengthLimits")v=Enabled(v);
                yield return p.Title+": "+(v.Length>0?v:"не удалось проверить");
            }
            if(group=="folders")
            {
                foreach(var item in values.Where(p=>p.Key.StartsWith("folders.Root.",StringComparison.Ordinal)))yield return "Проверена папка: "+item.Value;
                foreach(var item in values.Where(p=>p.Key.StartsWith("folders.Issue.",StringComparison.Ordinal)))yield return item.Value;
                if(values.ContainsKey("folders.Checked"))yield return "Проверено объектов: "+Get(values,"folders.Checked")+"; с ограничениями: "+Get(values,"folders.Restricted")+"; не удалось проверить: "+Get(values,"folders.Errors")+"; пропущено ссылок и неподдерживаемых папок: "+Get(values,"folders.Skipped");
            }
        }
    }
}
