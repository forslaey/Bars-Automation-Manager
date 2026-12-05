using System;

namespace ServiceTool
{
    internal static class EthernetPowerSettings
    {
        internal static string Run(bool restore, Action<string> progress)
        {
            return WindowsComponents.Run(Script(restore), progress ?? delegate { },
                false, "Проверяем настройки проводного Ethernet…").Message.Trim();
        }

        internal static string Script(bool restore)
        {
            return (restore ? "$restore=$true;" : "$restore=$false;") + @"
$backupKey = 'HKLM:\SOFTWARE\BARS\Manager\PowerScheme'
$backupName = 'EthernetBackup'
$saved = @{}
$properties = @('SelectiveSuspend', 'DeviceSleepOnDisconnect')
if (Test-Path -LiteralPath $backupKey) { $registry = Get-Item -LiteralPath $backupKey }
if ($registry -and $registry.GetValueNames() -contains $backupName) {
    $json = [string]$registry.GetValue($backupName)
    $rows = ConvertFrom-Json -InputObject $json
    foreach ($row in $rows) {
        if (!$row -or !$row.Id -or !$row.Values -or $row.Pending -isnot [bool]) {
            throw 'Не удалось прочитать резервную копию настроек Ethernet.'
        }
        $saved[([guid]$row.Id).ToString()] = $row
    }
}

function Save-Backup {
    if (!$saved.Count) {
        Remove-ItemProperty -LiteralPath $backupKey -Name $backupName -ErrorAction Stop
        return
    }
    $json = ConvertTo-Json -InputObject @($saved.Values) -Depth 5 -Compress
    New-ItemProperty -LiteralPath $backupKey -Name $backupName -Value $json -PropertyType String -Force | Out-Null
}

if ($restore -and !$saved.Count) { return }
if (!(Get-Command Get-NetAdapter -ErrorAction SilentlyContinue)) {
    if ($saved.Count) { throw 'Модуль управления сетевыми адаптерами Windows недоступен. Копия настроек Ethernet сохранена.' }
    'Управление энергосбережением Ethernet недоступно в этой Windows.'
    return
}

function Get-Ethernet {
    foreach ($adapter in @(Get-NetAdapter -Physical)) {
        $wired = $adapter.NdisPhysicalMedium -eq 14 -or
            ($adapter.NdisPhysicalMedium -eq 0 -and $adapter.NdisMedium -eq 0 -and $adapter.InterfaceType -eq 6)
        if ($adapter.HardwareInterface -and $wired -and $adapter.InterfaceGuid) { $adapter }
    }
}

function Test-Unsupported($failure) {
    $exception = $failure.Exception
    while ($exception) {
        if ($exception -is [System.NotSupportedException] -or $exception.NativeErrorCode -eq 'NotSupported' -or
            $exception.HResult -in @(0x8004100C, 0x80070032)) { return $true }
        $exception = $exception.InnerException
    }
    return $false
}

function Read-Settings($adapter) {
    $alias = [System.Management.Automation.WildcardPattern]::Escape($adapter.Name)
    $pm = $null
    try { $pm = Get-NetAdapterPowerManagement -Name $alias -ErrorAction Stop }
    catch {
        if (!(Test-Unsupported $_) -and $_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound_Name*,Get-NetAdapterPowerManagement') { throw }
    }
    $advanced = @()
    try { $advanced = @(Get-NetAdapterAdvancedProperty -Name $alias -AllProperties -ErrorAction Stop) }
    catch {
        if (!(Test-Unsupported $_) -and $_.FullyQualifiedErrorId -notlike 'CmdletizationQuery_NotFound_Name*,Get-NetAdapterAdvancedProperty') { throw }
    }
    $eee = @($advanced | Where-Object RegistryKeyword -eq '*EEE')
    $selective = @($advanced | Where-Object RegistryKeyword -eq '*SelectiveSuspend')
    if ($eee.Count -gt 1 -or $selective.Count -gt 1) { throw 'Драйвер вернул повторяющийся параметр энергосбережения.' }
    $values = @{}
    foreach ($property in $properties) {
        $value = [string]$pm.$property
        if ($value -in @('Enabled', 'Disabled')) { $values[$property] = $value }
    }
    if ($eee.Count -eq 1) {
        $raw = @($eee[0].RegistryValue)
        if ($raw.Count -eq 1 -and [string]$raw[0] -in @('0','1')) { $values.Eee = [string]$raw[0] }
    }
    $selectiveControl = $null
    if ($selective.Count -eq 1) {
        $raw = @($selective[0].RegistryValue)
        if ($raw.Count -eq 1 -and [string]$raw[0] -in @('0','1')) {
            $configured = if ([string]$raw[0] -eq '0') { 'Disabled' } else { 'Enabled' }
            $values.DriverSelectiveSuspend = $configured
            $selectiveControl = $selective[0]
            if (!$values.ContainsKey('SelectiveSuspend')) { $values.SelectiveSuspend = $configured }
        }
    }
    @{ Values = $values; Power = $pm; Eee = ($eee | Select-Object -First 1); Selective = $selectiveControl; HasSelectiveKeyword = ($selective.Count -ne 0) }
}

function Confirm-Settings($id, $desired, $allowSelectiveRetry, $optionalSelective) {
    for ($attempt = 0; $attempt -lt 12; $attempt++) {
        if ($attempt) { Start-Sleep -Milliseconds 500 }
        try {
            $device = Get-Ethernet | Where-Object { ([guid]$_.InterfaceGuid).ToString() -eq $id } | Select-Object -First 1
            if (!$device) { throw 'Адаптер ещё не появился после перезапуска.' }
            $verified = Read-Settings $device
            $issues = @(foreach ($name in $desired.Keys) {
                $actual = $verified.Values[$name]
                if ($actual -ne $desired[$name]) {
                    if ($null -eq $actual) { $actual = 'драйвер не вернул значение' }
                    $label = if ($name -eq 'DriverSelectiveSuspend') { '*SelectiveSuspend' } else { $name }
                    $label + ' (ожидалось ' + $desired[$name] + ', получено ' + $actual + ')'
                }
            })
            if (!$issues.Count) { return }
            $reason = $issues -join ', '
        } catch {
            $verified = $null
            $reason = $_.Exception.Message
        }
    }
    $model = (@($device.InterfaceDescription, $device.DriverVersionString) | Where-Object { $_ }) -join ', '
    $driverInfo = if ($model) { ' Драйвер: ' + $model + '.' }
    $details = $driverInfo
    $effective = [string]$verified.Power.SelectiveSuspend
    if ($verified -and $desired.ContainsKey('SelectiveSuspend')) {
        $raw = $verified.Values.DriverSelectiveSuspend
        if (!$raw) { $raw = 'недоступен' }
        $details += ' Параметр драйвера *SelectiveSuspend: ' + $raw + '.'
    }
    if ($allowSelectiveRetry -and $desired.ContainsKey('SelectiveSuspend') -and
        $effective -in @('Enabled', 'Disabled') -and $effective -ne $desired.SelectiveSuspend) {
        try {
            if ($desired.SelectiveSuspend -eq 'Disabled') {
                Disable-NetAdapterPowerManagement -InputObject $verified.Power -SelectiveSuspend -Confirm:$false -ErrorAction Stop | Out-Null
            } else {
                Enable-NetAdapterPowerManagement -InputObject $verified.Power -SelectiveSuspend -Confirm:$false -ErrorAction Stop | Out-Null
            }
        } catch {
            if (!$optionalSelective -or !(Test-Unsupported $_)) {
                throw ('Windows отклонила повторную настройку SelectiveSuspend. ' + $_.Exception.Message + ' ' + $reason + '.' + $details)
            }
        }
        try { Confirm-Settings $id $desired $false $optionalSelective }
        catch { throw ('После повторной настройки SelectiveSuspend: ' + $_.Exception.Message) }
        return
    }
    if ($optionalSelective -and !$allowSelectiveRetry -and $verified -and !$verified.HasSelectiveKeyword -and
        $issues.Count -eq 1 -and $desired.SelectiveSuspend -eq 'Disabled' -and $effective -eq 'Enabled') {
        return ('Ethernet «' + $device.Name + '». Драйвер не предоставляет отдельный параметр *SelectiveSuspend. ' +
            'После попытки отключения Windows сообщает Enabled. Выборочная приостановка осталась включена.' + $driverInfo)
    }
    throw ('После перезапуска адаптера не удалось подтвердить настройки: ' + $reason + '.' + $details)
}

$adapters = @{}
foreach ($adapter in @(Get-Ethernet)) { $adapters[([guid]$adapter.InterfaceGuid).ToString()] = $adapter }
if ($restore) { $ids = @($saved.Keys) }
else { $ids = @(@($adapters.Keys) + @($saved.Keys | Where-Object { $saved[$_].Pending }) | Select-Object -Unique) }
$errors = @()
$supported = 0
$unavailable = @()
$limitations = @()
foreach ($id in $ids) {
    $adapter = $adapters[$id]
    if (!$adapter -or $adapter.Status -eq 'Disabled') {
        if ($restore -or ($saved[$id] -and $saved[$id].Pending)) {
            $errors += ('Подключи или включи адаптер «' + $saved[$id].Name + '», затем повтори операцию.')
        }
        continue
    }
    $state = $saved[$id]
    try { $current = Read-Settings $adapter }
    catch {
        if (!$restore -and !$state -and $adapter.Status -eq 'Disconnected') {
            $unavailable += $adapter.Name
        } else {
            $errors += ('Ethernet «' + $adapter.Name + '»: ' + $_.Exception.Message)
        }
        continue
    }
    try {
        $desired = @{}
        if ($restore) {
            foreach ($setting in @($properties + 'Eee' + 'DriverSelectiveSuspend')) {
                $original = $state.Values.PSObject.Properties[$setting]
                if ($original) { $desired[$setting] = [string]$original.Value }
            }
        } else {
            if ($current.Values.Count) { $supported++ }
            else { $limitations += ('Ethernet «' + $adapter.Name + '». Драйвер не предоставил управляемых параметров энергосбережения.') }
            $settings = @($current.Values.Keys)
            if ($state -and $state.Pending) { $settings += @($state.Values.PSObject.Properties.Name) }
            foreach ($setting in $settings) {
                $desired[$setting] = if ($setting -eq 'Eee') { '0' } else { 'Disabled' }
            }
        }
        $optionalSelective = !$restore -and !$current.HasSelectiveKeyword -and !$desired.ContainsKey('DriverSelectiveSuspend')
        $writes = @{}
        foreach ($setting in $desired.Keys) {
            if (!$current.Values.ContainsKey($setting)) {
                if ($state -and $state.Pending) { continue }
                throw ('Драйвер больше не предоставляет параметр ' + $setting + '.')
            }
            if ($current.Values[$setting] -ne $desired[$setting]) { $writes[$setting] = $desired[$setting] }
        }

        $keywordTarget = $null
        $powerArgs = @{}
        $restartRequired = $state -and $state.Pending
        if ($writes.Count) {
            if (!$state) {
                $state = [pscustomobject]@{ Id = $id; Name = [string]$adapter.Name; Values = [pscustomobject]@{}; Pending = $false }
                $saved[$id] = $state
            }
            if (!$restore) {
                $capture = @($writes.Keys)
                if ($current.Selective -and ($writes.ContainsKey('SelectiveSuspend') -or $writes.ContainsKey('DriverSelectiveSuspend'))) {
                    if (!$state.Values.PSObject.Properties['SelectiveSuspend']) {
                        $capture = @($capture + 'SelectiveSuspend' + 'DriverSelectiveSuspend')
                    } elseif (!$state.Values.PSObject.Properties['DriverSelectiveSuspend']) {
                        # Older backups contain only the effective state from before the first write.
                        $capture = @($capture | Where-Object { $_ -ne 'DriverSelectiveSuspend' })
                    }
                }
                foreach ($setting in $capture) {
                    if (!$state.Values.PSObject.Properties[$setting]) {
                        Add-Member -InputObject $state.Values -NotePropertyName $setting -NotePropertyValue $current.Values[$setting]
                    }
                }
            }
            $state.Pending = $true
            Save-Backup
            $keywordTarget = $writes.DriverSelectiveSuspend
            if ($current.Selective -and !$desired.ContainsKey('DriverSelectiveSuspend') -and
                $current.Values.DriverSelectiveSuspend -eq $current.Values.SelectiveSuspend) {
                $keywordTarget = $writes.SelectiveSuspend
            }
            if ($keywordTarget) {
                $raw = if ($keywordTarget -eq 'Disabled') { '0' } else { '1' }
                Set-NetAdapterAdvancedProperty -InputObject $current.Selective -RegistryValue $raw -NoRestart -Confirm:$false
            }
            foreach ($property in $properties) {
                if (!$writes.ContainsKey($property)) { continue }
                if ($property -eq 'SelectiveSuspend' -and $keywordTarget -eq $writes[$property]) { continue }
                $powerArgs[$property] = $writes[$property]
            }
            if ($optionalSelective -and $powerArgs.ContainsKey('SelectiveSuspend')) {
                $powerArgs.Remove('SelectiveSuspend')
                try {
                    Set-NetAdapterPowerManagement -InputObject $current.Power -SelectiveSuspend Disabled -NoRestart -Confirm:$false -ErrorAction Stop
                    $restartRequired = $true
                } catch { if (!(Test-Unsupported $_)) { throw } }
            }
            if ($powerArgs.Count) {
                Set-NetAdapterPowerManagement -InputObject $current.Power @powerArgs -NoRestart -Confirm:$false
            }
            if ($writes.ContainsKey('Eee')) {
                Set-NetAdapterAdvancedProperty -InputObject $current.Eee -RegistryValue $writes.Eee -NoRestart -Confirm:$false
            }
        }
        if ($state -and $state.Pending) {
            if ($restartRequired -or $keywordTarget -or $powerArgs.Count -or $writes.ContainsKey('Eee')) {
                Restart-NetAdapter -InputObject $adapter -Confirm:$false
            }
            $note = Confirm-Settings $id $desired ($null -ne $state.Values.PSObject.Properties['SelectiveSuspend']) $optionalSelective
            if ($note) { $limitations += $note }
        }
        if ($restore) {
            $saved.Remove($id)
            Save-Backup
        } elseif ($state -and $state.Pending) {
            $state.Pending = $false
            Save-Backup
        }
    } catch {
        $errors += ('Ethernet «' + $adapter.Name + '»: ' + $_.Exception.Message)
    }
}
if ($errors.Count) { throw ((@($errors) + @($limitations)) -join ' ') }
if ($restore) { 'Прежние параметры Ethernet восстановлены.' }
elseif ($limitations.Count) { $limitations -join ' ' }
elseif ($supported) { 'Энергосбережение Ethernet отключено для поддерживаемых параметров. Адаптеров проверено: ' + $supported + '.' }
elseif (!$unavailable.Count) { 'Проводные адаптеры с поддерживаемыми настройками энергосбережения не найдены.' }
if ($unavailable.Count) {
    'Ethernet: драйвер не ответил для отключённых от сети адаптеров (' + ($unavailable -join ', ') +
        '). Подключи кабель и примени схему ещё раз.'
}
";
        }
    }
}
