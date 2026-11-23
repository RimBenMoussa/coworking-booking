# Semaine 5 : monitoring et alertes

Objectif : voir la santé de l'application en temps réel et être prévenu dès qu'un problème survient.
Le détail de l'installation et des métriques est dans [monitoring/README.md](../monitoring/README.md).

```
                 ┌──────────────── namespace coworking ────────────────┐
navigateur ─────>│ frontend ──/api──> backend (2-5 pods) ──> postgres-0 │
                 │                      │ /metrics    │ logs JSON          │
                 └──────────────────────┼─────────────┼────────────────────┘
                                        v             v
   ┌──────────── namespace monitoring ──────────────────────────────────────┐
   │ Prometheus ──règles──> Alertmanager ──> Discord (toutes)               │
   │     │                                └─> email (critical)            │
   │     └──────> Grafana <────── Loki <── Alloy                            │
   └────────────────────────────────────────────────────────────────────────┘
```

## Ce qui a été livré

| Tâche (tracker) | Livrable | Branche |
|---|---|---|
| `/metrics` + kube-prometheus-stack + ServiceMonitor | `prometheus-net` dans `Program.cs`, `helm/coworking/templates/servicemonitor.yaml`, `monitoring/kube-prometheus-stack-values.yaml` | `monitoring/metrics` |
| Métriques métier | `Services/BusinessMetrics.cs` + 5 tests (`BusinessMetricsTests.cs`) | `monitoring/metriques-metier` |
| Dashboards Grafana | `helm/coworking/dashboards/application.json`, `infrastructure.json` | `monitoring/dashboards` |
| Alertes Alertmanager | `helm/coworking/templates/prometheusrule.yaml` (6 alertes) | `monitoring/alertes` |
| Notifications + logs | `alertmanagerconfig.yaml` (Discord + email), Serilog JSON, `monitoring/loki-values.yaml`, `monitoring/alloy-values.yaml` | `monitoring/notifications-logs` |
| Tester chaque alerte | procédure ci-dessous + `monitoring/simuler-activite.ps1` | `monitoring/notifications-logs` |

## Choix techniques

- **prometheus-net** plutôt qu'OpenTelemetry : un seul paquet, une ligne par métrique. Les métriques HTTP ne comptent que `/api`. Sans ce filtre, les sondes Kubernetes, appelées toutes les 5 s, fausseraient les requêtes par seconde et le p95.
- **Compteurs et jauges.** Avec plusieurs pods, chacun ne voit que ses propres requêtes :
  - les événements (réservations, no-shows) sont des compteurs par pod, additionnés par `sum()` ;
  - les états (places occupées, chiffre du jour) sont relus en base à chaque lecture de `/metrics`, puis lus avec `max()`.
- **kube-prometheus-stack allégé** pour tenir dans minikube :
  - pas de node-exporter, de règles par défaut ni de dashboards par défaut ;
  - Prometheus garde les données 3 jours ;
  - nos ServiceMonitor et PrometheusRule sont dans le chart de l'application et s'activent avec `monitoring.enabled=true`.
- **Alertmanager** utilise son récepteur Discord natif, donc pas besoin d'un relais Slack-compatible. L'URL du webhook et le mot de passe SMTP restent dans un Secret créé à la main.
- **Logs : Serilog JSON, puis Alloy, puis Loki.**
  - L'API écrit sur la sortie standard, comme le recommande Kubernetes, et ne connaît pas Loki.
  - Alloy lit les logs via l'API Kubernetes, sans monter les disques du nœud.
  - Promtail, l'ancien collecteur de Loki, est en fin de vie et remplacé par Alloy.

## Tester chaque alerte en provoquant la panne

Préparation : ouvrir Prometheus (*Alerts*), Grafana (dashboard Application) et le salon Discord.

```powershell
kubectl port-forward -n monitoring svc/monitoring-kube-prometheus-prometheus 9090
kubectl port-forward -n monitoring svc/monitoring-grafana 3000:80
```

| Alerte | Provoquer la panne | Délai avant Discord | Rétablir |
|---|---|---|---|
| `BackendDown` | `kubectl scale deploy/backend -n coworking --replicas=0` | ~1 min 30 | `kubectl scale deploy/backend -n coworking --replicas=2` |
| `DatabaseDown` | `kubectl scale statefulset/postgres -n coworking --replicas=0` | ~1 min 30 | `kubectl scale statefulset/postgres -n coworking --replicas=1` |
| `HighErrorRate` | base arrêtée (ligne précédente) + trafic envoyé **directement à un pod** (voir 1) | ~3 min | relancer la base |
| `HighLatency` | verrou sur la table `spaces` pendant qu'on envoie du trafic (voir 2) | ~3 min | arrêter la boucle |
| `OpenSpaceFull` | 17 réservations sur l'Open Space à l'heure actuelle (voir 3) | ~1 min 30 | annuler les réservations, ou attendre la fin de la fenêtre de 6 h |
| `NoShowSpike` | 5 réservations sans check-in, arrivée il y a 5 min (voir 4) | ~11 min | se résout seule au bout d'1 h |

Remarques :
- Pendant `BackendDown`, le HPA ne relance pas de pods : à 0 réplica, il se met en pause.
- Les alertes `critical` (`BackendDown`, `DatabaseDown`) arrivent aussi par email.

**1. Erreurs 5xx.** Quand la base est arrêtée, les pods backend ne sont plus « ready » : le Service ne leur envoie plus rien, donc l'API ne voit pas les requêtes. On contourne le Service avec un port-forward direct :

```powershell
kubectl port-forward -n coworking deploy/backend 8081:8080
1..400 | ForEach-Object { try { Invoke-WebRequest http://localhost:8081/api/spaces -UseBasicParsing | Out-Null } catch {}; Start-Sleep -Milliseconds 500 }
```

**2. Latence.** On verrouille la table `spaces` 20 s, 8 fois de suite. Les requêtes attendent le verrou, sans erreur :

```powershell
# Terminal 1 : trafic
1..400 | ForEach-Object { Invoke-WebRequest http://coworking.local/api/spaces -UseBasicParsing | Out-Null; Start-Sleep -Milliseconds 500 }
# Terminal 2 : verrou
1..8 | ForEach-Object { kubectl exec -n coworking postgres-0 -- psql -U coworking -d coworking -c "BEGIN; LOCK TABLE spaces IN ACCESS EXCLUSIVE MODE; SELECT pg_sleep(20); COMMIT;" }
```

**3. Open Space complet.** On fait 17 réservations à l'heure actuelle du serveur :

```powershell
$null = (Invoke-WebRequest http://coworking.local/api/spaces -UseBasicParsing).Content -match '"localNow":"(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})'
$date, $time = $Matches[1], $Matches[2]      # heure locale du serveur
1..17 | ForEach-Object {
  $body = @{ spaceId = 1; fullName = "Client test $_"; phone = "0612345" + "{0:D3}" -f $_; date = $date; time = $time } | ConvertTo-Json
  Invoke-RestMethod -Method Post http://coworking.local/api/bookings -Body $body -ContentType application/json | Select-Object code
}
```

**4. Pic de no-shows.** Même boucle, sur la Terrasse (`spaceId = 2`), 5 fois, avec une heure d'arrivée 5 min avant l'heure actuelle (l'API accepte jusqu'à 5 min dans le passé). Après 10 à 11 min, `NoShowBackgroundService` les passe en NonPresente.

### Résultats des tests

À remplir pendant les essais : heure de la panne, heure de la notification Discord, capture dans `docs/captures/`.

| Alerte | Panne provoquée à | Notification reçue à | Résolu reçu à | Capture |
|---|---|---|---|---|
| BackendDown | | | | |
| DatabaseDown | | | | |
| HighErrorRate | | | | |
| HighLatency | | | | |
| OpenSpaceFull | | | | |
| NoShowSpike | | | | |

## Démo pour le prof

1. Ouvrir Grafana, dashboard *Coworking – Application*, rafraîchi toutes les 10 s.
2. Lancer `.\monitoring\simuler-activite.ps1 -AdminPassword '<mot-de-passe-gestionnaire>'`. Les requêtes/s, l'occupation de l'Open Space, les réservations par formule et le chiffre du jour montent en direct ; les logs métier défilent en bas.
3. Arrêter le backend : `kubectl scale deploy/backend -n coworking --replicas=0`. Le panneau « Pods API en service » passe au rouge, puis `BackendDown` arrive sur Discord (et par email) après environ 1 min 30.
4. Le relancer (`--replicas=2`) : le message « ✅ RÉSOLU » arrive sur Discord.

## Limites et suites

- minikube doit avoir au moins 3,5 Go. Sur un PC de 8 Go, il faut fermer les autres applications et les autres conteneurs Docker, et ne pas lancer de build en même temps.
- Une seule instance de Prometheus et de Loki, avec des données sur un disque local : ce n'est pas de la haute disponibilité, ce qui convient pour un projet.
- Les deux réplicas exécutent `NoShowBackgroundService`. Si deux pods traitent la même réservation à la même seconde, le no-show peut être compté deux fois (cas rare). Une élection de leader corrigerait ce point.
- Semaine 6 : tests de charge (k6), avec le HPA et la latence p95 observés sur le dashboard.
