# Déploiement Kubernetes (minikube)

Manifests bruts de l'application, à appliquer avec `kubectl`.

| Fichier | Contenu |
|---|---|
| `namespace.yaml` | namespace `coworking` |
| `postgres.yaml` | PostgreSQL 17 : StatefulSet (1 pod) + volume persistant 1 Gi + Service headless |
| `backend.yaml` | API : Deployment à **2 réplicas** + Service ClusterIP |
| `frontend.yaml` | Nginx + React : Deployment + Service ClusterIP |
| `ingress.yaml` | `http://coworking.local` → frontend (Nginx relaie `/api` au backend) |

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
