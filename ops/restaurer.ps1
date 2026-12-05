<#
.SYNOPSIS
  Restaure la base PostgreSQL du cluster à partir d'un fichier créé par sauvegarder.ps1.

.DESCRIPTION
  ATTENTION : tout ce qui a été écrit en base après la sauvegarde est perdu.
  1. Arrêt du backend : personne ne doit écrire pendant la restauration.
  2. Copie du fichier dans le pod postgres-0, puis pg_restore --clean (supprime les tables et les recrée).
  3. Redémarrage du backend (2 pods ; le HPA reprend ensuite la main).

.EXAMPLE
  .\ops\restaurer.ps1 -Fichier sauvegardes/coworking-20261130-101500.dump
#>
param(
    [Parameter(Mandatory = $true)][string]$Fichier,
    [string]$Namespace = "coworking"
)

$ErrorActionPreference = "Stop"
function Test-Etape([string]$Message) { if ($LASTEXITCODE -ne 0) { throw $Message } }
if (-not (Test-Path $Fichier)) { throw "Fichier introuvable : $Fichier" }
# Chemin relatif : kubectl cp lirait "C:\..." comme "pod C, chemin \...".
$Fichier = Resolve-Path -Relative $Fichier

Write-Host "1/3 Arrêt du backend..."
kubectl scale deployment/backend -n $Namespace --replicas=0
Test-Etape "Impossible d'arrêter le backend."
kubectl wait --for=delete pod -l app=backend -n $Namespace --timeout=90s

$restaurationOk = $false
try {
    Write-Host "2/3 Restauration de $Fichier..."
    kubectl cp $Fichier "$Namespace/postgres-0:/tmp/restauration.dump"
    Test-Etape "La copie du fichier vers le pod a échoué."
    # --clean --if-exists : supprime les objets existants avant de les recréer.
    # --single-transaction : tout ou rien, la base n'est jamais laissée à moitié restaurée.
    kubectl exec -n $Namespace postgres-0 -- sh -c 'pg_restore -U $POSTGRES_USER -d $POSTGRES_DB --clean --if-exists --no-owner --single-transaction /tmp/restauration.dump'
    $restaurationOk = ($LASTEXITCODE -eq 0)
    kubectl exec -n $Namespace postgres-0 -- rm /tmp/restauration.dump
}
finally {
    # Même si la restauration échoue, on ne laisse pas l'application arrêtée.
    Write-Host "3/3 Redémarrage du backend..."
    kubectl scale deployment/backend -n $Namespace --replicas=2
    kubectl rollout status deployment/backend -n $Namespace --timeout=180s
}

if (-not $restaurationOk) { throw "pg_restore a échoué : la base n'a pas été modifiée (transaction annulée)." }
$reservations = kubectl exec -n $Namespace postgres-0 -- sh -c 'psql -U $POSTGRES_USER -d $POSTGRES_DB -t -A -c \"SELECT count(*) FROM bookings\"'
Write-Host "Restauration terminée : $reservations réservations en base."
