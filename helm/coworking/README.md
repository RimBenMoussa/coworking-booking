# Chart Helm `coworking`

Déploie toute l'application dans un cluster Kubernetes : PostgreSQL, l'API (2 à 5 réplicas) et le frontend, derrière un Ingress.

```
navigateur ─> Ingress (coworking.local) ─> Service frontend ─> pod Nginx ─┬─> fichiers React
                                                                         └─> /api ─> Service backend ─> pods API (HPA 2-5) ─> postgres-0 (PVC)
```

| Template | Ressources |
|---|---|
| `postgres.yaml` | StatefulSet `postgres` (1 pod) + volume persistant 1 Gi + Service headless |
| `backend.yaml` | Deployment `backend` + Service ClusterIP ; sondes `/health` et `/ready` ; requests/limits |
| `frontend.yaml` | Deployment `frontend` (Nginx) + Service ClusterIP |
| `configmap.yaml` | `backend-config`, `frontend-config` (configuration non secrète) |
| `hpa.yaml` | HorizontalPodAutoscaler du backend (70 % CPU, 2 à 5 pods) |
| `ingress.yaml` | `http://coworking.local` → frontend |

Toutes les valeurs modifiables sont dans [values.yaml](values.yaml).

## 1. Préparer le cluster (une seule fois)

```powershell
winget install Kubernetes.minikube Helm.Helm
minikube start --driver=docker --cpus=2 --memory=3500m --addons=ingress,metrics-server
kubectl create namespace coworking
```

### Le Secret (jamais commité)

Les mots de passe et la clé JWT ne passent ni par le dépôt ni par la CI : on crée le Secret à la main, une fois.

```powershell
kubectl create secret generic coworking-secrets -n coworking `
  --from-literal=POSTGRES_USER=coworking `
  --from-literal=POSTGRES_DB=coworking `
  --from-literal=POSTGRES_PASSWORD=<mot-de-passe> `
  --from-literal=JWT_KEY=<32-caracteres-minimum> `
  --from-literal=ADMIN_EMAIL=gestionnaire@coworking.local `
  --from-literal=ADMIN_PASSWORD=<mot-de-passe-gestionnaire>
```

Un Secret est seulement encodé en base64, pas chiffré : sa protection vient des droits d'accès au namespace.

### Les images

Par défaut, le chart utilise les images publiées par la CI : `ghcr.io/rimbenmoussa/coworking-booking-{backend,frontend}:<tag>`.
Le dépôt est public : rendre les deux paquets GHCR publics (GitHub → Packages → paquet → Package settings → Change visibility) suffit pour que le cluster les télécharge.
Sinon, créer un Secret `docker-registry` nommé `ghcr` et ajouter `--set image.pullSecrets[0].name=ghcr`.

Pour tester une version locale sans GHCR, construire l'image directement dans minikube :

```powershell
# "-f Dockerfile" est nécessaire : sans lui, minikube 1.39 ne trouve pas le Dockerfile sous Windows.
minikube image build -t ghcr.io/rimbenmoussa/coworking-booking-backend:dev -f Dockerfile ./backend
minikube image build -t ghcr.io/rimbenmoussa/coworking-booking-frontend:dev -f Dockerfile ./frontend
# puis installer avec --set image.tag=dev
```

## 2. Installer ou mettre à jour

```powershell
helm upgrade --install coworking helm/coworking -n coworking --set image.tag=<sha-du-commit> --wait
kubectl get pods -n coworking
```

`upgrade --install` installe la première fois, puis met à jour : c'est la commande lancée par le pipeline de CD.

Ne jamais modifier à la main (`kubectl patch`, `kubectl edit`) une ressource créée par le chart : Helm 4 refuse ensuite la mise à jour (« conflict with kubectl-patch »). On change `values.yaml` ou on passe `--set`. Pour reprendre la main après une modification manuelle : ajouter `--force-conflicts` une fois.

## Revenir en arrière (rollback)

Chaque `helm upgrade` crée une révision numérotée ; Helm garde la configuration complète de chacune.

```powershell
# 1. Une mauvaise version est déployée (ici un tag d'image qui n'existe pas)
helm upgrade coworking helm/coworking -n coworking --reuse-values --set image.tag=v-cassee --wait --timeout 2m
#    -> "UPGRADE FAILED ... context deadline exceeded" ; les nouveaux pods restent en ImagePullBackOff

# 2. Constater : la révision est marquée "failed"
helm history coworking -n coworking
kubectl get pods -n coworking

# 3. Revenir à la dernière révision saine (numéro lu dans l'historique)
helm rollback coworking <revision> -n coworking --wait
```

Le rollback ne réécrit pas l'historique : il crée une **nouvelle** révision (« Rollback to 6 »), ce qui garde la trace de l'incident.

Pendant tout l'incident, les clients ne voient rien : avec `maxUnavailable: 0`, Kubernetes n'arrête un ancien pod que lorsqu'un nouveau est prêt. Le nouveau ne l'est jamais, donc les anciens continuent de servir. Résultats mesurés : voir `docs/semaine-6.md`.

## 3. Ouvrir l'application

Avec le driver Docker sous Windows, l'Ingress n'est joignable qu'à travers un tunnel :

1. Ajouter `127.0.0.1 coworking.local` dans `C:\Windows\System32\drivers\etc\hosts` (en administrateur).
2. Lancer `minikube tunnel` dans un terminal et le laisser ouvert.
3. Ouvrir http://coworking.local.

## Sondes, ressources, autoscaling

| Sonde (backend) | Vérifie | Effet en cas d'échec |
|---|---|---|
| startup | `GET /health`, jusqu'à 2 min | laisse le temps aux migrations ; ensuite, liveness prend le relais |
| liveness | `GET /health` : le processus répond | le conteneur est **redémarré** |
| readiness | `GET /ready` : PostgreSQL est joignable | le pod est **retiré du Service**, sans redémarrage |

Liveness ne teste pas la base exprès : si PostgreSQL tombe, redémarrer les API en boucle n'arrangerait rien.

| | requests | limits |
|---|---|---|
| backend | 100m CPU, 160 Mi | 500m CPU, 384 Mi |
| frontend | 20m CPU, 32 Mi | 200m CPU, 64 Mi |
| PostgreSQL | 100m CPU, 256 Mi | 1 CPU, 512 Mi |

Le HPA ajoute des pods backend quand leur CPU moyen dépasse 70 % de `requests.cpu`, avec 2 pods au minimum et 5 au maximum. Quand le HPA est activé, le Deployment ne fixe pas `replicas` : sinon chaque `helm upgrade` ramènerait le backend à 2 pods.

Les réplicas qui démarrent ensemble sur une base vide ne se gênent pas : EF Core verrouille la table des migrations, et la création du compte gestionnaire tolère qu'un autre réplica l'ait faite en premier.

## Démonstration

```powershell
kubectl get pods -n coworking
kubectl delete pod -n coworking <nom-d-un-pod-backend>
kubectl get pods -n coworking -w     # un nouveau pod backend apparaît aussitôt
```

Pendant ce temps, l'application reste disponible : le Service envoie les requêtes à l'autre réplica.
