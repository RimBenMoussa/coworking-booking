# Test de charge k6 : « lundi matin »

Scénario : lundi à 9 h, 50 clients ouvrent le site en même temps et veulent tous un poste dans l'Open Space, qui n'a que 17 places.

| Question | Comment le test y répond |
|---|---|
| L'API reste-t-elle rapide ? | seuil k6 : p95 des requêtes inférieur à 1 s |
| Y a-t-il des erreurs ? | seuil k6 : moins de 1 % de requêtes en échec (un 409 « complet » n'est pas un échec) |
| Peut-on vendre une 18ᵉ place ? | seuil k6 : `reservations_acceptees` ne dépasse jamais 17 |
| Le cluster s'adapte-t-il ? | le HPA passe de 2 pods backend à plus, visible dans Grafana |

Le script est [lundi-matin.js](lundi-matin.js) : 1 min de montée jusqu'à 50 clients, 3 min de ruée, 1 min de descente. Chaque client consulte `GET /api/spaces`, tente `POST /api/bookings` sur l'Open Space, attend 1 s et recommence.

## Lancer le test

Prérequis : l'application déployée dans minikube avec le monitoring (voir `helm/coworking/README.md` et `monitoring/README.md`).

```powershell
winget install GrafanaLabs.k6

# Terminal 1 : accès à l'application (inutile si "minikube tunnel" tourne et que coworking.local répond)
kubectl port-forward -n coworking svc/frontend 8088:8080

# Terminal 2 : Grafana, dashboard "Coworking – Infrastructure", rafraîchi toutes les 10 s
kubectl port-forward -n monitoring svc/monitoring-grafana 3000:80

# Terminal 3 : suivre le HPA en direct
kubectl get hpa backend -n coworking -w

# Terminal 4 : le test (5 min)
k6 run -e BASE_URL=http://localhost:8088 tests/charge/lundi-matin.js

# PC peu puissant (2 cœurs) : 20 clients et 2 min de ruée
k6 run -e BASE_URL=http://localhost:8088 -e CLIENTS=20 -e RUEE=2m tests/charge/lundi-matin.js
```

k6 tourne sur le même PC que le cluster : il lui prend du CPU. Fermer les autres applications avant le test.

## Quoi regarder

| Où | Ce qu'on doit voir |
|---|---|
| Résumé k6 | les trois seuils en vert, `reservations_acceptees` = 17 |
| `kubectl get hpa -w` | la colonne `TARGETS` dépasse 70 %, puis `REPLICAS` monte de 2 vers 5 |
| Grafana, Infrastructure | « Réplicas du HPA » monte ; « CPU utilisé / demandé » dépasse la ligne des 70 % puis redescend quand les nouveaux pods prennent leur part |
| Grafana, Application | requêtes/s par code (beaucoup de 409, 17 fois 201), latence p95 sous 1 s, Open Space à 100 % |
| Discord | l'alerte `OpenSpaceFull` (info) après environ 1 min 30 |

Après le test, le HPA attend 5 minutes de calme avant de retirer des pods (comportement par défaut de Kubernetes, pour éviter le yo-yo).

## Nettoyer après le test

Les 17 réservations occupent l'Open Space pendant 15 min : sans check-in, elles passent ensuite en « non présentée » toutes seules.
Pour rejouer le test tout de suite, on les annule en base :

```powershell
kubectl exec -n coworking postgres-0 -- psql -U coworking -d coworking -c "UPDATE bookings SET status = 'Annulee' WHERE full_name LIKE 'Charge k6%' AND status = 'Confirmee';"
```
