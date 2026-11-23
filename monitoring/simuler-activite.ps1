<#
.SYNOPSIS
  Simule l'activité du coworking pour la démo du dashboard Grafana.

.DESCRIPTION
  Pendant -Minutes minutes, en boucle :
    - un client consulte les espaces (GET /api/spaces) ;
    - un client réserve "maintenant" un poste (Open Space, Terrasse) ou une phone box ;
    - l'accueil fait le check-in d'environ 2 réservations sur 3 (les autres deviendront des no-shows après 15 min) ;
    - de temps en temps, un client arrivé repart (check-out payé en espèces).
  Les réservations refusées (espace complet : 409) sont normales et comptées à part.

.EXAMPLE
  .\monitoring\simuler-activite.ps1 -AdminPassword '<mot-de-passe-gestionnaire>'
  .\monitoring\simuler-activite.ps1 -AdminPassword '...' -Minutes 10 -BaseUrl http://localhost:8088
#>
param(
    [string]$BaseUrl = "http://coworking.local",
    [int]$Minutes = 5,
    [string]$AdminEmail = "gestionnaire@coworking.local",
    [Parameter(Mandatory = $true)][string]$AdminPassword
)

$ErrorActionPreference = "Stop"

function Invoke-Api([string]$Method, [string]$Path, $Body = $null, [string]$Token = $null) {
    $headers = @{}
    if ($Token) { $headers["Authorization"] = "Bearer $Token" }
    $json = if ($null -ne $Body) { $Body | ConvertTo-Json } else { $null }
    try {
        Invoke-RestMethod -Method $Method -Uri "$BaseUrl$Path" -Headers $headers -Body $json `
            -ContentType "application/json; charset=utf-8" -TimeoutSec 30
    } catch {
        $status = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
        [pscustomobject]@{ Error = $status }
    }
}

# Heure locale de Fès donnée par le serveur (seule référence pour l'heure, voir CLAUDE.md).
function Get-ServerNow {
    $content = (Invoke-WebRequest -Uri "$BaseUrl/api/spaces" -UseBasicParsing -TimeoutSec 30).Content
    if ($content -notmatch '"localNow":"(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})') { throw "localNow introuvable dans /api/spaces" }
    @{ Date = $Matches[1]; Time = $Matches[2] }
}

$token = (Invoke-Api POST "/api/auth/login" @{ email = $AdminEmail; password = $AdminPassword }).token
if (-not $token) { throw "Connexion gestionnaire impossible : vérifier -AdminEmail et -AdminPassword." }

# Espaces tirés au sort : les postes partagés reviennent plus souvent que les cabines.
$spaces = @(1, 1, 1, 1, 1, 2, 2, 3, 4)   # 1 Open Space, 2 Terrasse, 3-4 Phone box Solo
$arrived = New-Object System.Collections.ArrayList
$stats = @{ reservations = 0; complet = 0; checkIn = 0; checkOut = 0; erreurs = 0 }
$end = (Get-Date).AddMinutes($Minutes)

Write-Host "Simulation pendant $Minutes min sur $BaseUrl (Ctrl+C pour arrêter)..."
while ((Get-Date) -lt $end) {
    $now = Get-ServerNow
    $spaceId = $spaces | Get-Random
    $booking = @{
        spaceId  = $spaceId
        fullName = "Client demo $(Get-Random -Maximum 1000)"   # sans accent : PowerShell 5.1 encode mal le corps
        phone    = "06" + (Get-Random -Minimum 10000000 -Maximum 99999999)
        date     = $now.Date
        time     = $now.Time
    }
    if ($spaceId -ge 3) { $booking.durationHours = 1 }

    $created = Invoke-Api POST "/api/bookings" $booking
    if ($created.code) {
        $stats.reservations++
        # 2 réservations sur 3 : le client arrive.
        if ((Get-Random -Maximum 3) -lt 2) {
            $checkIn = Invoke-Api POST "/api/admin/bookings/$($created.code)/check-in" $null $token
            if ($checkIn.code) { $stats.checkIn++; [void]$arrived.Add($created.code) }
        }
    } elseif ($created.Error -eq 409) {
        $stats.complet++
    } else {
        $stats.erreurs++
    }

    # 1 fois sur 4 : un client arrivé repart et paie.
    if ($arrived.Count -gt 0 -and (Get-Random -Maximum 4) -eq 0) {
        $code = $arrived | Get-Random
        $out = Invoke-Api POST "/api/admin/bookings/$code/check-out" @{ paymentMethod = "Especes" } $token
        if ($out.booking) { $stats.checkOut++ }
        $arrived.Remove($code)
    }

    Write-Host ("{0}  réservations {1}  complet {2}  check-in {3}  check-out {4}  erreurs {5}" -f `
        (Get-Date -Format HH:mm:ss), $stats.reservations, $stats.complet, $stats.checkIn, $stats.checkOut, $stats.erreurs)
    Start-Sleep -Milliseconds (Get-Random -Minimum 1000 -Maximum 3000)
}
Write-Host "Terminé."
