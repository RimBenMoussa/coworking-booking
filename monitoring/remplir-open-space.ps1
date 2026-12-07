<#
.SYNOPSIS
  Démo de l'alerte OpenSpaceFull : remplit l'Open Space, puis le libère.

.DESCRIPTION
  Sans option : réserve des places "maintenant" dans l'Open Space jusqu'à ce que l'API réponde 409 (complet).
  On voit alors dans Grafana l'occupation monter à 100 % et les réponses 409, puis l'alerte OpenSpaceFull
  passer en Pending puis en Firing dans Prometheus (après 1 minute) et arriver dans Alertmanager.
  Les codes des réservations créées sont gardés dans un fichier temporaire.

  Avec -Vider : annule ces réservations (annulation gratuite avec le code et le téléphone).
  À lancer après la démo, sinon l'Open Space reste complet pendant 6 heures.

.EXAMPLE
  .\monitoring\remplir-open-space.ps1
  .\monitoring\remplir-open-space.ps1 -Vider
#>
param(
    [string]$BaseUrl = "http://localhost:8088",
    [switch]$Vider
)

$ErrorActionPreference = "Stop"
$fichier = Join-Path $env:TEMP "coworking-demo-open-space.json"

function Invoke-Api([string]$Method, [string]$Path, $Body) {
    try {
        Invoke-RestMethod -Method $Method -Uri "$BaseUrl$Path" -Body ($Body | ConvertTo-Json) `
            -ContentType "application/json; charset=utf-8" -TimeoutSec 30
    } catch {
        $status = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
        [pscustomobject]@{ Error = $status }
    }
}

if ($Vider) {
    if (-not (Test-Path $fichier)) { Write-Host "Rien à annuler : $fichier n'existe pas."; return }
    $reservations = Get-Content $fichier -Raw | ConvertFrom-Json
    foreach ($r in $reservations) {
        $res = Invoke-Api POST "/api/bookings/$($r.code)/cancel" @{ phone = $r.phone }
        if ($res.Error) { Write-Host "$($r.code) : erreur $($res.Error)" } else { Write-Host "$($r.code) : annulée" }
    }
    Remove-Item $fichier
    Write-Host "Open Space libéré."
    return
}

# Heure de Fès donnée par le serveur (seule référence pour l'heure).
$spaces = Invoke-RestMethod -Uri "$BaseUrl/api/spaces" -TimeoutSec 30
$openSpace = $spaces.spaces | Where-Object { $_.name -eq "Open Space" }
$date = $spaces.localNow.Substring(0, 10)
$time = $spaces.localNow.Substring(11, 5)
Write-Host "Remplissage de l'Open Space ($($openSpace.capacity) places), arrivée le $date à $time"

$creees = New-Object System.Collections.ArrayList
for ($i = 1; $i -le $openSpace.capacity + 3; $i++) {
    $phone = "06" + (Get-Random -Minimum 10000000 -Maximum 99999999)
    $res = Invoke-Api POST "/api/bookings" @{
        spaceId = $openSpace.id; fullName = "Client demo $i"; phone = $phone; date = $date; time = $time
    }
    if ($res.code) {
        [void]$creees.Add(@{ code = $res.code; phone = $phone })
        Write-Host ("{0,2}. réservation acceptée : {1}" -f $i, $res.code)
    } elseif ($res.Error -eq 409) {
        Write-Host ("{0,2}. refusée : Open Space complet (409)" -f $i)
        break
    } else {
        Write-Host ("{0,2}. erreur {1}" -f $i, $res.Error)
    }
}

$creees | ConvertTo-Json | Set-Content $fichier -Encoding UTF8
Write-Host "$($creees.Count) réservations créées. Après la démo : .\monitoring\remplir-open-space.ps1 -Vider"
