# Déploiement Kubernetes (minikube)

Manifests bruts de l'application, à appliquer avec `kubectl`.

| Fichier | Contenu |
|---|---|
| `namespace.yaml` | namespace `coworking` |
| `postgres.yaml` | PostgreSQL 17 : StatefulSet (1 pod) + volume persistant 1 Gi + Service headless |
| `backend.yaml` | API : Deployment à **2 réplicas** + Service ClusterIP |
| `frontend.yaml` | Nginx + React : Deployment + Service ClusterIP |
| `ingress.yaml` | `http://coworking.local` → frontend (Nginx relaie `/api` au backend) |
| `configmap.yaml` | configuration non secrète (`backend-config`, `frontend-config`) |
| `hpa.yaml` | HorizontalPodAutoscaler : 2 à 5 pods backend selon le CPU |

Le Secret `coworking-secrets` (mots de passe, clé JWT) n'est **pas** dans le dépôt : il est créé à la main (étape 3).

## Configuration, sondes et ressources

| | ConfigMap | Secret |
|---|---|---|
| Contenu | `ASPNETCORE_ENVIRONMENT`, `Frontend__Url`, `Database__MigrateOnStartup`, `Swagger__Enabled`, `BACKEND_URL` | `POSTGRES_*`, `JWT_KEY`, `ADMIN_EMAIL`, `ADMIN_PASSWORD` |
| Stockage | texte clair, commité | base64 dans etcd, jamais commité |

Un Secret n'est qu'encodé en base64, pas chiffré : sa protection vient des droits d'accès (RBAC) au namespace.

| Sonde | Backend | Effet en cas d'échec |
|---|---|---|
| startup | `GET /health`, jusqu'à 2 min | laisse le temps aux migrations ; ensuite, liveness prend le relais |
| liveness | `GET /health` (le processus répond) | le conteneur est **redémarré** |
| readiness | `GET /ready` (PostgreSQL joignable) | le pod est **retiré du Service**, sans redémarrage |

Ressources (requests → limits) : backend 100m/160Mi → 500m/384Mi, frontend 20m/32Mi → 200m/64Mi, PostgreSQL 100m/256Mi → 1 CPU/512Mi.

Le HPA vise 70 % du CPU demandé, avec 2 réplicas au minimum et 5 au maximum. Les 2 réplicas qui démarrent ensemble sur une base vide ne se gênent pas : EF Core verrouille la table des migrations, et la création du compte gestionnaire tolère qu'un autre réplica l'ait faite en premier.

```
navigateur ─> Ingress (coworking.local) ─> Service frontend ─> pod Nginx ─┬─> fichiers React
                                                                         └─> /api ─> Service backend ─> 2 pods API ─> postgres-0 (PVC)
```

## 1. Démarrer le cluster (une seule fois)

```powershell
winget install Kubernetes.minikube Helm.Helm
minikube start --driver=docker --cpus=2 --memory=3500m --addons=ingress,metrics-server
```

## 2. Images

Les Deployments utilisent les images publiées par la CI sur GHCR
(`ghcr.io/rimbenmoussa/coworking-booking-{backend,frontend}`).
Pour tester une version locale sans passer par GHCR, on construit l'image directement dans minikube :

```powershell
minikube image build -t ghcr.io/rimbenmoussa/coworking-booking-backend:latest backend
minikube image build -t ghcr.io/rimbenmoussa/coworking-booking-frontend:latest frontend
```

## 3. Secret (jamais commité)

Les mots de passe ne sont pas dans les manifests : on crée le Secret à la main.

```powershell
kubectl apply -f k8s/namespace.yaml
kubectl create secret generic coworking-secrets -n coworking `
  --from-literal=POSTGRES_USER=coworking `
  --from-literal=POSTGRES_DB=coworking `
  --from-literal=POSTGRES_PASSWORD=<mot-de-passe> `
  --from-literal=JWT_KEY=<32-caracteres-minimum> `
  --from-literal=ADMIN_EMAIL=gestionnaire@coworking.local `
  --from-literal=ADMIN_PASSWORD=<mot-de-passe-gestionnaire>
```

## 4. Déployer

```powershell
kubectl apply -f k8s/
kubectl get pods -n coworking -w      # attendre 4 pods Running : postgres-0, 2 backend, 1 frontend
```

## 5. Ouvrir l'application

Avec le driver Docker sous Windows, l'Ingress n'est joignable qu'à travers un tunnel :

1. Ajouter `127.0.0.1 coworking.local` dans `C:\Windows\System32\drivers\etc\hosts` (en administrateur).
2. Lancer `minikube tunnel` dans un terminal et le laisser ouvert.
3. Ouvrir http://coworking.local.

## Démonstration : un pod supprimé redémarre seul

```powershell
kubectl get pods -n coworking
kubectl delete pod -n coworking <nom-d-un-pod-backend>
kubectl get pods -n coworking -w     # un nouveau pod backend apparaît aussitôt
```

Pendant ce temps, l'application reste disponible : le Service envoie les requêtes au second réplica.
