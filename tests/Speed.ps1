param([switch]$Single)
$ErrorActionPreference = 'Stop'
function Get-EngineState {
    return [bool](Get-Process -Name winws2,winws -ErrorAction SilentlyContinue)
}
function Measure-Stage {
    $active = Get-EngineState
    Write-Host "winws = $active"
    foreach ($url in @(
        'https://pkgs.tailscale.com/stable/tailscale-setup-latest-amd64.msi',
        'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip'
    )) {
        $rates = foreach ($i in 1..3) {
            $result = curl.exe -fsSL --max-time 25 --range 0-16777215 --max-filesize 16777216 -o NUL -w '%{http_code} %{size_download} %{speed_download} %{time_starttransfer} %{time_total}' $url
            $code,$size,$speed,$first,$total = $result -split ' '
            if ($LASTEXITCODE -eq 0 -and $code -eq '206' -and $size -eq '16777216') {
                [math]::Round([double]$speed * 8 / 1e6, 1)
            } else { Write-Warning "$url HTTP $code" }
            if ((Get-EngineState) -ne $active) { throw 'Режим изменился во время замера. Повторите тест.' }
        }
        $rates = @($rates | Sort-Object)
        $median = if ($rates.Count -eq 3) { $rates[1] } else { 'нет данных' }
        Write-Host "$(([uri]$url).Host)  $rates  Мбит/с, медиана $median"
    }
}
if (!$Single) {
    Read-Host 'Отключите VPN и обход, нажмите Enter. Тест использует до 288 МиБ' | Out-Null
    if (Get-EngineState) { throw 'winws уже активен' }
}
Measure-Stage
if (!$Single) {
    Read-Host 'Включите только обход Lumen и нажмите Enter' | Out-Null
    if (!(Get-EngineState)) { throw 'winws не запущен' }
    Measure-Stage
    Read-Host 'Выберите «Выход» в трее Lumen, дождитесь закрытия и нажмите Enter' | Out-Null
    Get-Process -Name Lumen,winws,winws2 -ErrorAction SilentlyContinue | Format-Table Name,Id
    Measure-Stage
    Read-Host 'Enter для завершения' | Out-Null
}
