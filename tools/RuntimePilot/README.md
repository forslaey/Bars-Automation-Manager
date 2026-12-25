# Изолированная проверка чтения комплекта

Пилот сравнивает .NET Framework 4.8 и .NET 10 на одном исходнике планировщика из src/ZipCheckBatch.cs. Он не входит в менеджер. Оба варианта собираются одним SDK. Пилот проверяет отмену и порядок смешанной очереди, затем читает файлы двумя потоками и вычисляет SHA-256. Распаковку ZIP, время запуска окон, облако и выполнение установщиков этот замер не охватывает.

Запускать из корня проекта в PowerShell на компьютере с SDK 10 и установленными эталонными сборками Framework. Выбирать неизменяемую на время теста локальную папку без ссылок. Файлы TXT исключены. Каталог результатов должен находиться за пределами комплекта.

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) ('bars-runtime-' + [guid]::NewGuid())
$project = '.\tools\RuntimePilot\RuntimePilot.csproj'
$refs = & .\tools\Prepare-References.ps1
$kit = 'C:\Менеджер автоматизации Барс'
dotnet build $project -c Release --artifacts-path "$out\artifacts48" -p:PilotFramework=true "-p:FrameworkPathOverride=$refs" -o "$out\fx"
if ($LASTEXITCODE) { throw 'Ошибка сборки Framework' }
dotnet build $project -c Release --artifacts-path "$out\artifacts10" -o "$out\net"
if ($LASTEXITCODE) { throw 'Ошибка сборки .NET 10' }
foreach ($round in 0..5) {
    $order = if ($round % 2) { 'fx', 'net' } else { 'net', 'fx' }
    foreach ($runtime in $order) {
        if ($runtime -eq 'fx') { & "$out\fx\RuntimePilot.exe" $kit }
        else { dotnet "$out\net\RuntimePilot.dll" $kit }
        if ($LASTEXITCODE) { throw "Ошибка прогона $runtime" }
    }
}
```

В строке результата идут версия CLR, количество файлов, время в миллисекундах и общая контрольная сумма. При несовпадении числа файлов или суммы сравнивать скорость нельзя. Первую пару считать прогревом. Для пяти следующих проходов использовать медиану по каждой платформе. Сравнение на одном диске не предсказывает результат для других накопителей.
