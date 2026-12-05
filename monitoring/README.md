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

## Métriques métier (`Services/BusinessMetrics.cs`)

| Métrique | Type | Signification |
|---|---|---|
| `coworking_reservations_total{formule, espace}` | counter | réservations créées ; `formule` = `poste_partage`, `cabine`, `salle` ou `abonnement` (demande d'abonnement) |
| `coworking_no_shows_total{espace}` | counter | réservations passées en NonPresente (place libérée après 15 min) |
| `coworking_places_occupees{espace}` | gauge | places occupées maintenant : clients arrivés + réservations attendues (cabine/salle : 0 ou 1) |
| `coworking_places_total{espace}` | gauge | places de l'espace (17 pour l'Open Space, 8 pour la Terrasse, 1 pour une cabine ou une salle) |
| `coworking_chiffre_du_jour_dh` | gauge | montant encaissé aujourd'hui (heure de Fès) : check-outs + abonnements activés |

L'API tourne en 2 réplicas ou plus, d'où deux façons de lire ces métriques :

- **compteurs** : chaque pod compte les événements qu'il a traités. On additionne les pods :
  `sum by (formule) (increase(coworking_reservations_total[1h]))`.
- **jauges** : recalculées depuis PostgreSQL à chaque lecture de `/metrics`, donc identiques sur tous les pods. On prend le maximum :
  `max by (espace) (coworking_places_occupees) / max by (espace) (coworking_places_total)`.

Si la base ne répond pas, `/metrics` répond quand même (les jauges gardent leur dernière valeur) : sinon Prometheus croirait l'API tombée.

## Dashboards Grafana (`helm/coworking/dashboards/`)

Chargés automatiquement : le chart crée une ConfigMap `coworking-dashboards` avec le label `grafana_dashboard=1`, que le sidecar de Grafana surveille. Dans Grafana : *Dashboards → Coworking – Application / Infrastructure*.

| Dashboard | Panneaux |
|---|---|
| **Coworking – Application** | pods API en service, état de PostgreSQL, chiffre du jour, réservations et no-shows sur 24 h ; requêtes/s par code HTTP ; latence p95/p50 (seuil 1 s) ; taux de 5xx (seuil 5 %) ; taux d'occupation Open Space et Terrasse ; places occupées par espace ; réservations par formule ; no-shows par espace |
| **Coworking – Infrastructure** | pods Running / en échec, réplicas du HPA, redémarrages ; CPU et mémoire par pod ; CPU utilisé / demandé (seuil HPA 70 %) ; pods par état |

Les métriques d'infrastructure viennent de kube-prometheus-stack : `container_*` (kubelet/cAdvisor) et `kube_*` (kube-state-metrics).

Modifier un dashboard : l'éditer dans Grafana, *Export → Export as JSON*, remplacer le fichier dans `helm/coworking/dashboards/`, puis `helm upgrade`.

## Alertes (`helm/coworking/templates/prometheusrule.yaml`)

Seuils réglables dans `values.yaml` (`monitoring.alerts`). État des alertes : Prometheus, onglet *Alerts* (inactive → pending → firing).

| Alerte | Condition | Pendant | Gravité |
|---|---|---|---|
| `BackendDown` | aucun pod backend lisible par Prometheus | 1 min | critical |
| `DatabaseDown` | check `/ready` à 0 ou pod `postgres-0` pas prêt | 1 min | critical |
| `HighErrorRate` | plus de 5 % de réponses 5xx sur 5 min | 2 min | warning |
| `HighLatency` | p95 des requêtes `/api` au-dessus de 1 s | 2 min | warning |
| `OpenSpaceFull` | 17 places sur 17 occupées ou réservées | 1 min | info |
| `NoShowSpike` | 5 no-shows ou plus sur la dernière heure | immédiat | warning |

`for` évite de réveiller quelqu'un pour un incident de quelques secondes (un pod qui redémarre, par exemple).

## Notifications : Discord et email (`helm/coworking/templates/alertmanagerconfig.yaml`)

| Alertes | Destination |
|---|---|
| toutes | salon Discord de l'équipe (récepteur Discord natif d'Alertmanager) |
| `critical` (`BackendDown`, `DatabaseDown`) | Discord **et** email |

Chaque notification part à l'ouverture (« 🔴 ALERTE ») et à la résolution (« ✅ RÉSOLU »), avec un rappel toutes les 4 h si le problème dure.

1. **Webhook Discord** : dans le salon, *Modifier le salon → Intégrations → Webhooks → Nouveau webhook → Copier l'URL*.
2. **Mot de passe SMTP** (Gmail) : activer la validation en deux étapes, puis *Compte Google → Sécurité → Mots de passe des applications*.
3. Créer le Secret (jamais commité), puis activer l'email au déploiement :

```powershell
kubectl create secret generic alertmanager-notifications -n coworking `
  --from-literal=discord-webhook-url=<url-du-webhook> `
  --from-literal=smtp-password=<mot-de-passe-d-application>

helm upgrade --install coworking helm/coworking -n coworking --set monitoring.enabled=true `
  --set monitoring.notifications.email.enabled=true `
  --set monitoring.notifications.email.to=<destinataire> `
  --set monitoring.notifications.email.from=<compte-gmail> `
  --set monitoring.notifications.email.username=<compte-gmail> --wait
```

Vérifier la configuration reçue par Alertmanager : `kubectl port-forward -n monitoring svc/monitoring-kube-prometheus-alertmanager 9093`, puis http://localhost:9093/#/status.

## Logs centralisés : Serilog → Alloy → Loki

- **Serilog** (`Program.cs`) écrit chaque événement en une ligne JSON sur la sortie standard du conteneur, avec ses propriétés (`Code`, `Space`, `Amount`...). En `dotnet run`, il garde un format texte lisible.
- **Alloy** lit les logs des pods du namespace `coworking` (comme `kubectl logs`) et les envoie à Loki, avec les étiquettes `namespace`, `pod`, `container`, `app`.
- **Loki** les garde 3 jours. Grafana les affiche : panneau « Logs de l'API » du dashboard Application, ou *Explore → Loki*.

```powershell
helm repo add grafana https://grafana.github.io/helm-charts
helm upgrade --install loki grafana/loki --version 7.7.0 -n monitoring -f monitoring/loki-values.yaml --wait
helm upgrade --install alloy grafana/alloy --version 1.16.0 -n monitoring -f monitoring/alloy-values.yaml --wait
```

Requêtes LogQL utiles (Grafana → Explore → Loki) :

```
{namespace="coworking", app="backend"}                              # tous les logs de l'API
{app="backend"} | json | Code="CW-7K3P9"                            # tout ce qui concerne une réservation
{app="backend"} |= "non présentée"                                  # les no-shows
{app="backend"} | json | _l="Error"                                 # les erreurs (@l devient _l)
sum by (pod) (count_over_time({app="backend"} | json | _l="Error" [5m]))  # erreurs par pod
```
