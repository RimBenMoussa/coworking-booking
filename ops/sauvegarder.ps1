<#
.SYNOPSIS
  Sauvegarde la base PostgreSQL du cluster dans un fichier local daté.

.DESCRIPTION
  1. pg_dump est lancé DANS le pod postgres-0 (même version que le serveur, pas besoin de l'installer sur le PC).
  2. Le fichier est copié sur le PC, dans le dossier "sauvegardes" (ignoré par git : il contient des données clients).
  Format "custom" (-Fc) : compressé, et pg_restore sait le relire.

.EXAMPLE
  .\ops\sauvegarder.ps1
#>
param(
    [string]$Namespace = "coworking",
    # Chemin relatif obligatoire (voir kubectl cp plus bas).
    [string]$Dossier = "sauvegardes"
)

$ErrorActionPreference = "Stop"
function Test-Etape([string]$Message) { if ($LASTEXITCODE -ne 0) { throw $Message } }

New-Item -ItemType Directory -Force $Dossier | Out-Null
$fichier = "$Dossier/coworking-$(Get-Date -Format 'yyyyMMdd-HHmmss').dump"

# $POSTGRES_USER et $POSTGRES_DB sont lus dans le pod (ils viennent du Secret), pas sur le PC.
kubectl exec -n $Namespace postgres-0 -- sh -c 'pg_dump -U $POSTGRES_USER -d $POSTGRES_DB -Fc -f /tmp/sauvegarde.dump'
Test-Etape "pg_dump a échoué."

# $fichier est un chemin relatif : kubectl cp lirait "C:\..." comme "pod C, chemin \...".
kubectl cp "$Namespace/postgres-0:/tmp/sauvegarde.dump" $fichier
Test-Etape "La copie du fichier vers le PC a échoué."
kubectl exec -n $Namespace postgres-0 -- rm /tmp/sauvegarde.dump

$reservations = kubectl exec -n $Namespace postgres-0 -- sh -c 'psql -U $POSTGRES_USER -d $POSTGRES_DB -t -A -c \"SELECT count(*) FROM bookings\"'
$taille = [math]::Round((Get-Item $fichier).Length / 1KB)
Write-Host "Sauvegarde terminée : $fichier ($taille Ko, $reservations réservations)."
