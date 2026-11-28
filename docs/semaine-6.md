# Semaine 6 : fiabilisation (test de charge, rollback, sauvegarde)

Objectif : prouver que la chaîne tient la charge, qu'on sait revenir en arrière après une mauvaise version, et qu'on ne perd pas les données en cas d'accident.

Tous les essais ont été faits le 28/11/2026 dans minikube, sur le PC de l'équipe : **Intel i3-7020U (2 cœurs, 4 threads), 8 Go de RAM**, dont 3,5 Go pour minikube. Ce point compte pour lire les résultats.

## Ce qui a été livré

| Tâche (tracker) | Livrable | Branche |
|---|---|---|
| Test de charge k6 + autoscaling | `tests/charge/lundi-matin.js`, `tests/charge/README.md` | `infra/test-charge` |
| Correctifs trouvés en déployant | `frontend.yaml` (uid numérique), `postgres.yaml` (délai des sondes) | `infra/test-charge` |
| Rollback Helm | procédure dans `helm/coworking/README.md` | `infra/rollback-sauvegarde` |
| Sauvegarde et restauration PostgreSQL | `ops/sauvegarder.ps1`, `ops/restaurer.ps1` | `infra/rollback-sauvegarde` |

## 1. Test de charge « lundi matin »

Scénario : des clients ouvrent le site en même temps et veulent tous un poste dans l'Open Space (17 places). Chaque client consulte les espaces, tente une réservation, attend 1 s et recommence.

```powershell
k6 run -e BASE_URL=http://localhost:8088 -e CLIENTS=20 -e RUEE=2m tests/charge/lundi-matin.js
```

### Résultats (20 clients, 4 min, HPA 2 à 3 pods)

| Mesure | Résultat | Seuil | |
|---|---|---|---|
| Requêtes | 3 590 (15 par seconde) | | |
| Erreurs (5xx, coupures) | **0 %** | < 1 % | ✅ |
| Réservations acceptées | **17** sur 1 795 tentatives | ≤ 17 | ✅ |
| Réservations refusées « complet » (409) | 1 778 | | normal |
| Latence médiane | 49 ms | | |
| Latence p95 | **1,59 s** | < 1 s | ❌ |
| Latence maximale | 50 s | | |

CPU moyen des pods backend relevé par le HPA, toutes les 15 s :

```
avant le test     23 %   3 pods
montée            133 %  3 pods
ruée              150 % → 167 %  3 pods (plafond atteint)
descente          116 %
```

### Ce qu'on en conclut

- **La règle métier tient sous la concurrence.** 20 clients tentent la même place à la même seconde, et il n'y a jamais une 18ᵉ réservation. C'est le rôle de `pg_advisory_xact_lock(spaceId)` : les créations sur un même espace passent l'une après l'autre.
- **Aucune erreur** : tous les refus sont des 409 « complet », la réponse prévue.
- **Le HPA voit la charge.** Le CPU dépasse vite les 70 % de la demande. Le HPA était déjà passé de 2 à 3 pods avant le test, puis il est resté au plafond de 3 que nous avions fixé pour ce PC.
- **Le p95 est raté, et la cause est la machine, pas l'application.** Tout tourne sur 4 threads : Kubernetes, Prometheus, PostgreSQL, 3 pods .NET et k6 lui-même. Pendant la ruée, même les sondes `/health` dépassaient leur délai.
  - **Ajouter des pods sur un seul nœud n'ajoute pas de CPU.** En production, le HPA s'utilise avec plusieurs nœuds et un autoscaler de cluster, qui ajoute des machines.
- La latence maximale de 50 s vient probablement du `kubectl port-forward`, que nous n'avons pas mesuré séparément : c'est un tunnel unique, qui peut saturer avant l'application. Un vrai test passerait par l'Ingress, depuis une autre machine.

### Problèmes rencontrés pendant le déploiement

Le chart n'avait jamais été déployé de bout en bout sur ce PC. Le test de charge a fait apparaître 3 problèmes, corrigés dans le commit `fix:` :

| Problème | Cause | Correction |
|---|---|---|
| Le pod frontend refuse de démarrer (`CreateContainerConfigError`) | `runAsNonRoot` exige un **numéro** d'utilisateur, or l'image déclare `USER nginx` (un nom) | `runAsUser: 101` |
| PostgreSQL redémarré en boucle sous la charge | `pg_isready` dépassait le délai de 1 s par défaut de la sonde | `timeoutSeconds: 5` |
| `minikube image build backend` ne trouve pas le Dockerfile | comportement de minikube 1.39 sous Windows | `-f Dockerfile ./backend` dans le README |

## 2. Rollback Helm d'une mauvaise version

Procédure détaillée dans [helm/coworking/README.md](../helm/coworking/README.md#revenir-en-arrière-rollback). La mauvaise version est un tag d'image qui n'existe pas (`v-cassee`), comme une faute de frappe dans le pipeline.

| Heure | Action | Observation |
|---|---|---|
| 19:52:11 | `helm upgrade` en version saine | révision 6, `deployed` |
| 19:52:42 | `helm upgrade --set image.tag=v-cassee --wait --timeout 2m` | nouveaux pods en `ImagePullBackOff` ; les anciens pods `s6` restent `Running` |
| 19:54:51 | fin du délai | `UPGRADE FAILED`, révision 7 `failed` |
| 19:54:59 | `helm rollback coworking 6 --wait` | révision 8 « Rollback to 6 », `deployed` |
| 19:55:06 | | rollback terminé en **7 s**, pods `v-cassee` supprimés |

Une sonde appelait `GET /api/spaces` chaque seconde pendant tout l'essai : **226 réponses correctes, 0 erreur HTTP**, et 2 réponses de plus de 5 s pendant le démarrage des nouveaux pods, à cause de la charge du nœud.

**Pourquoi les clients ne voient rien :** avec `maxUnavailable: 0`, Kubernetes n'arrête un ancien pod qu'une fois le nouveau prêt. Le nouveau ne l'est jamais, donc les anciens continuent de servir. Le rollback sert à remettre la release dans un état propre, pas à rétablir le service, qui n'a jamais été coupé.

**Leçon :** au cours des essais, nous avons modifié le HPA à la main avec `kubectl patch`. Le `helm upgrade` suivant a été refusé (« conflict with kubectl-patch »), car Helm 4 protège les champs modifiés par un autre outil. Toute modification passe par `values.yaml` ou `--set`.

## 3. Sauvegarde et restauration PostgreSQL

```powershell
.\ops\sauvegarder.ps1                                    # -> sauvegardes/coworking-AAAAMMJJ-HHMMSS.dump
.\ops\restaurer.ps1 -Fichier sauvegardes/coworking-....dump
```

- **Sauvegarde :** `pg_dump -Fc` (format compressé) est lancé **dans** le pod `postgres-0`, puis le fichier est copié sur le PC. On n'a pas besoin d'installer PostgreSQL sous Windows, et la version de `pg_dump` est celle du serveur. Le dossier `sauvegardes/` est ignoré par git, car il contient des noms et des téléphones de clients.
- **Restauration :**
  - le backend est arrêté pour que personne n'écrive pendant l'opération ;
  - `pg_restore --clean --single-transaction` remplace la base en tout ou rien ;
  - le backend est relancé (dans un `finally` : même si la restauration échoue, l'application ne reste pas arrêtée).

### Essai : suppression accidentelle de toutes les réservations

| Étape | Résultat |
|---|---|
| 4 réservations créées sur la Terrasse (dont `CW-QKY3R`) | 5 réservations en base |
| `.\ops\sauvegarder.ps1` | fichier de 16 Ko, 5 réservations |
| Accident : `DELETE FROM bookings` | `DELETE 5` ; `GET /api/bookings/CW-QKY3R` → **404** |
| `.\ops\restaurer.ps1 -Fichier ...` | terminé en **44 s** (dont environ 30 s de redémarrage du backend), 5 réservations en base |
| `GET /api/bookings/CW-QKY3R` | **Confirmee, Terrasse panoramique** : la réservation est revenue |

Pendant la restauration, l'application est indisponible environ 45 s. C'est voulu : mieux vaut une courte coupure annoncée qu'une base modifiée pendant qu'on la remplace.

Les essais ont aussi révélé deux bugs dans nos propres scripts, corrigés depuis :
- `kubectl cp` lit `C:\...` comme « pod `C`, chemin `\...` » : il faut un chemin relatif ;
- sous PowerShell 5.1, les guillemets doubles d'une commande `psql -c "..."` passée à `sh -c` sont supprimés : il faut les échapper en `\"`.

**Limite :** la sauvegarde est manuelle et le fichier reste sur le PC. En production, on la lancerait chaque nuit avec un CronJob Kubernetes et on enverrait le fichier vers un stockage externe (S3, par exemple), sinon la panne du disque emporterait la base et ses sauvegardes.

## Limites et suites

- Refaire le test de charge sur une machine plus puissante, ou au moins avec les autres applications fermées, pour vérifier le seuil p95 avec 50 clients et le HPA à 5 pods (valeurs par défaut du chart).
- Pendant les essais, Grafana redémarrait en boucle par manque de CPU : nous l'avons arrêté et avons suivi le HPA avec `kubectl get hpa`. Pour la démo, prévoir le PC le moins chargé possible.
- Sauvegarde automatique (CronJob) et copie hors du cluster : non faites, voir ci-dessus.
