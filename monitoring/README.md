# Monitoring et alertes (semaine 5)

```
pods backend ──/metrics (15 s)──> Prometheus ──règles──> Alertmanager ──> Discord + email
     │                                │
     └─ logs JSON (stdout) ─> Alloy ─> Loki          Grafana (dashboards Application et Infrastructure)
```

| Outil | Rôle | Installé par |
|---|---|---|
| prometheus-net | expose `GET /metrics` dans l'API | NuGet (`Program.cs`) |
| Prometheus | lit `/metrics` toutes les 15 s et garde l'historique 3 jours | `kube-prometheus-stack` |
| ServiceMonitor | dit à Prometheus quels pods lire | chart `coworking` (`servicemonitor.yaml`) |
| Grafana | dashboards | `kube-prometheus-stack` |
| Alertmanager | reçoit les alertes et envoie les notifications | `kube-prometheus-stack` |

## 1. Installer la pile de monitoring (une seule fois)

Le cluster et l'application sont ceux de la semaine 4 (`helm/coworking/README.md`).

```powershell
helm repo add prometheus-community https://prometheus-community.github.io/helm-charts
helm repo update
kubectl create namespace monitoring

# Mot de passe de Grafana : jamais commité.
kubectl create secret generic grafana-admin -n monitoring `
  --from-literal=admin-user=admin --from-literal=admin-password=<mot-de-passe>

helm upgrade --install monitoring prometheus-community/kube-prometheus-stack --version 93.9.0 `
  -n monitoring -f monitoring/kube-prometheus-stack-values.yaml --wait
```

Puis activer le monitoring dans l'application (crée le ServiceMonitor) :

```powershell
helm upgrade --install coworking helm/coworking -n coworking --set monitoring.enabled=true --wait
```

## 2. Ouvrir les interfaces

```powershell
kubectl port-forward -n monitoring svc/monitoring-grafana 3000:80              # http://localhost:3000
kubectl port-forward -n monitoring svc/monitoring-kube-prometheus-prometheus 9090  # http://localhost:9090
```

Dans Prometheus, *Status → Targets* : la cible `serviceMonitor/coworking/backend/0` doit afficher 2 pods **UP**.

## Métriques exposées par l'API

`/metrics` n'est pas accessible depuis l'extérieur : Nginx ne relaie que `/api`. Pour le voir :

```powershell
kubectl port-forward -n coworking svc/backend 8081:8080
curl http://localhost:8081/metrics
```

| Métrique | Type | Signification |
|---|---|---|
| `http_requests_received_total{code, method, controller, action}` | counter | requêtes `/api` reçues |
| `http_request_duration_seconds_bucket{…}` | histogram | durée des requêtes `/api` (sert au p95) |
| `aspnetcore_healthcheck_status{name="postgresql"}` | gauge | 1 si PostgreSQL répond, 0 sinon |
| `process_cpu_seconds_total`, `process_working_set_bytes` | counter, gauge | CPU et mémoire du processus .NET |

Les sondes `/health` et `/ready` (toutes les 5 s) ne sont pas comptées : elles fausseraient le nombre de requêtes et la latence.
