// Test de charge k6 : "lundi matin, 9 h".
// 50 clients ouvrent le site en même temps et veulent tous un poste dans l'Open Space (17 places).
//
// Ce qu'on veut prouver :
//   1. l'API reste rapide sous la charge (p95 < 1 s) et ne renvoie aucune erreur 5xx ;
//   2. il n'y a JAMAIS plus de 17 réservations acceptées (pas de surréservation) ;
//   3. le HPA ajoute des pods backend (à observer dans Grafana, dashboard Infrastructure).
//
// Lancer :  k6 run tests/charge/lundi-matin.js
//           k6 run -e BASE_URL=http://localhost:8088 tests/charge/lundi-matin.js
//           k6 run -e CLIENTS=20 -e RUEE=1m ...   (PC peu puissant : moins de clients, ruée plus courte)
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://coworking.local';
const CLIENTS = Number(__ENV.CLIENTS || 50);
const RUEE = __ENV.RUEE || '3m';
const OPEN_SPACE_ID = 1;

// Compteurs affichés dans le résumé final.
const acceptees = new Counter('reservations_acceptees');
const completes = new Counter('reservations_refusees_complet');

export const options = {
  // Nombre de clients simultanés au fil du temps.
  stages: [
    { duration: '1m', target: CLIENTS },  // les clients arrivent
    { duration: RUEE, target: CLIENTS },  // la ruée : le HPA a le temps de réagir
    { duration: '1m', target: 0 },        // retour au calme
  ],
  // Si un seuil n'est pas respecté, k6 se termine en échec (code de sortie 99).
  thresholds: {
    http_req_duration: ['p(95)<1000'],      // même seuil que l'alerte HighLatency
    http_req_failed: ['rate<0.01'],         // moins de 1 % d'erreurs
    reservations_acceptees: ['count<=17'],  // jamais plus que les 17 places
  },
};

// Un 409 "espace complet" est une réponse normale : on ne le compte pas comme une erreur.
http.setResponseCallback(http.expectedStatuses(200, 201, 409));

// Exécutée en boucle par chaque client.
export default function () {
  // 1. Le client consulte les espaces. La réponse donne aussi l'heure du serveur (localNow).
  const spaces = http.get(`${BASE_URL}/api/spaces`);
  check(spaces, { 'GET /api/spaces : 200': (r) => r.status === 200 });
  if (spaces.status !== 200) {
    sleep(1);
    return;
  }
  const localNow = spaces.json('localNow');   // ex. "2026-11-30T09:02:11+01:00"

  // 2. Il tente de réserver un poste dans l'Open Space, pour maintenant.
  const body = JSON.stringify({
    spaceId: OPEN_SPACE_ID,
    fullName: `Charge k6 client ${__VU}`,
    phone: '06' + String(Math.floor(Math.random() * 1e8)).padStart(8, '0'),
    date: localNow.substring(0, 10),
    time: localNow.substring(11, 16),
  });
  const booking = http.post(`${BASE_URL}/api/bookings`, body, {
    headers: { 'Content-Type': 'application/json' },
  });
  check(booking, { 'POST /api/bookings : 201 ou 409': (r) => r.status === 201 || r.status === 409 });
  if (booking.status === 201) acceptees.add(1);
  if (booking.status === 409) completes.add(1);

  // 3. Il attend un peu avant de réessayer, comme quelqu'un qui recharge la page.
  sleep(1);
}
