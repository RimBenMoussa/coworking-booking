using CoworkingBooking.Api.Data;
using CoworkingBooking.Api.Models;
using Microsoft.EntityFrameworkCore;
using Prometheus;

namespace CoworkingBooking.Api.Services;

// Métriques métier exposées sur /metrics, à côté des métriques HTTP de prometheus-net.
//
// Deux sortes de métriques, à cause des 2 réplicas (ou plus) de l'API :
//  - les compteurs (Counter) comptent les événements traités PAR CE POD.
//    Dans Prometheus, on additionne les pods : sum(increase(coworking_reservations_total[1h])).
//  - les jauges (Gauge) décrivent l'état actuel ; elles sont relues en base à chaque lecture de /metrics
//    (BusinessMetricsService), donc tous les pods donnent la même valeur : on prend max() dans Prometheus.
public static class BusinessMetrics
{
    public static readonly Counter Reservations = Metrics.CreateCounter(
        "coworking_reservations_total",
        "Réservations et demandes d'abonnement créées, par formule et par espace.",
        new CounterConfiguration { LabelNames = ["formule", "espace"] });

    public static readonly Counter NoShows = Metrics.CreateCounter(
        "coworking_no_shows_total",
        "Réservations passées en NonPresente (place libérée 15 min après l'heure prévue).",
        new CounterConfiguration { LabelNames = ["espace"] });

    public static readonly Gauge PlacesOccupees = Metrics.CreateGauge(
        "coworking_places_occupees",
        "Places occupées en ce moment : clients arrivés + réservations attendues (cabines et salles : 0 ou 1).",
        new GaugeConfiguration { LabelNames = ["espace"] });

    public static readonly Gauge PlacesTotal = Metrics.CreateGauge(
        "coworking_places_total",
        "Nombre de places de l'espace (cabines et salles : 1).",
        new GaugeConfiguration { LabelNames = ["espace"] });

    public static readonly Gauge ChiffreDuJour = Metrics.CreateGauge(
        "coworking_chiffre_du_jour_dh",
        "Montant encaissé aujourd'hui (heure de Fès), en DH : check-outs + abonnements activés.");

    public const string FormuleAbonnement = "abonnement";
    public const string EspaceAbonnement = "Abonnement mensuel";

    public static string Formule(SpaceType type) => type switch
    {
        SpaceType.PostePartage => "poste_partage",
        SpaceType.Cabine => "cabine",
        _ => "salle"
    };

    public static void CountReservation(Space space) =>
        Reservations.WithLabels(Formule(space.Type), space.Name).Inc();

    public static void CountSubscriptionRequest() =>
        Reservations.WithLabels(FormuleAbonnement, EspaceAbonnement).Inc();

    public static void CountNoShow(Booking booking) =>
        NoShows.WithLabels(booking.Space?.Name ?? "inconnu").Inc();
}

// Recalcule les jauges depuis la base. Appelé juste avant chaque lecture de /metrics (voir Register).
public class BusinessMetricsService(AppDbContext db, FrontDeskService frontDesk, TimeProvider clock)
{
    public async Task UpdateAsync(CancellationToken cancellationToken = default)
    {
        foreach (var space in await frontDesk.OccupancyAsync())
        {
            BusinessMetrics.PlacesTotal.WithLabels(space.SpaceName).Set(space.Units);
            BusinessMetrics.PlacesOccupees.WithLabels(space.SpaceName)
                .Set(Math.Min(space.Units, space.Present + space.Expected));

            // Crée les compteurs à 0 pour chaque espace : sans cela, une série n'apparaît
            // qu'au premier événement et Prometheus ne voit pas ce premier "+1" dans increase().
            BusinessMetrics.Reservations.WithLabels(BusinessMetrics.Formule(space.Type), space.SpaceName);
            BusinessMetrics.NoShows.WithLabels(space.SpaceName);
        }
        BusinessMetrics.Reservations.WithLabels(BusinessMetrics.FormuleAbonnement, BusinessMetrics.EspaceAbonnement);

        var (start, end) = LocalTime.DayBounds(LocalTime.Today(clock));
        var checkOuts = await db.Bookings
            .Where(b => b.Status == BookingStatus.Terminee && b.CheckOutAt >= start && b.CheckOutAt < end)
            .SumAsync(b => b.AmountDue ?? 0, cancellationToken);
        var subscriptions = await db.Subscriptions
            .Where(s => s.ActivatedAt >= start && s.ActivatedAt < end)
            .SumAsync(s => s.Price, cancellationToken);
        BusinessMetrics.ChiffreDuJour.Set((double)(checkOuts + subscriptions));
    }

    // Branche le recalcul sur la lecture de /metrics (toutes les 15 s par pod : quelques requêtes SQL légères).
    public static void Register(IServiceProvider services)
    {
        var logger = services.GetRequiredService<ILogger<BusinessMetricsService>>();
        Metrics.DefaultRegistry.AddBeforeCollectCallback(async cancellationToken =>
        {
            try
            {
                using var scope = services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<BusinessMetricsService>().UpdateAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Base indisponible : /metrics doit quand même répondre (sinon Prometheus croirait l'API
                // tombée). Les jauges gardent leur dernière valeur ; l'alerte "base indisponible" prend le relais.
                logger.LogWarning(ex, "Métriques métier non mises à jour (base indisponible ?)");
            }
        });
    }
}
