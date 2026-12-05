using CoworkingBooking.Api.Data;
using CoworkingBooking.Api.DTOs;
using CoworkingBooking.Api.Models;
using CoworkingBooking.Api.Services;
using static CoworkingBooking.Tests.TestEnvironment;

namespace CoworkingBooking.Tests;

// Les métriques Prometheus sont globales (statiques) : ces tests ne tournent pas en même temps
// que les autres, sinon une réservation créée par un autre test fausserait les compteurs.
[CollectionDefinition(nameof(BusinessMetricsTests), DisableParallelization = true)]
public class BusinessMetricsCollection;

[Collection(nameof(BusinessMetricsTests))]
public class BusinessMetricsTests : IDisposable
{
    private readonly TestEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private string SpaceName(int id) => _env.Db.Spaces.Find(id)!.Name;

    [Fact]
    public async Task CreatingABooking_CountsItByFormula()
    {
        var openSpace = BusinessMetrics.Reservations.WithLabels("poste_partage", SpaceName(SeedData.OpenSpaceId));
        var cabine = BusinessMetrics.Reservations.WithLabels("cabine", SpaceName(SeedData.PhoneBoxSolo1Id));
        var (openBefore, cabineBefore) = (openSpace.Value, cabine.Value);

        await _env.Bookings.CreateAsync(Request(SeedData.OpenSpaceId, "10:00"));
        await _env.Bookings.CreateAsync(Request(SeedData.PhoneBoxSolo1Id, "10:00", durationHours: 1));

        Assert.Equal(openBefore + 1, openSpace.Value);
        Assert.Equal(cabineBefore + 1, cabine.Value);
    }

    [Fact]
    public async Task SubscriptionRequest_IsCountedAsAFormula()
    {
        var counter = BusinessMetrics.Reservations.WithLabels(BusinessMetrics.FormuleAbonnement, BusinessMetrics.EspaceAbonnement);
        var before = counter.Value;

        await _env.Subscriptions.CreateAsync(new CreateSubscriptionRequest
        {
            FullName = "Client Test", Phone = "0611223344", Email = "c@test.ma", StartDate = Day
        });

        Assert.Equal(before + 1, counter.Value);
    }

    [Fact]
    public async Task NoShows_AreCounted_ByTheBackgroundCheckAndAtCheckIn()
    {
        var counter = BusinessMetrics.NoShows.WithLabels(SpaceName(SeedData.TerrasseId));
        var before = counter.Value;
        _env.AddBooking(SeedData.TerrasseId, "09:00", BookingStatus.Confirmee);
        var late = _env.AddBooking(SeedData.TerrasseId, "09:00", BookingStatus.Confirmee);
        _env.SetNow("09:20");

        await Assert.ThrowsAsync<BusinessException>(() => _env.FrontDesk.CheckInAsync(late.Code));
        await _env.NoShow.MarkNoShowsAsync();

        Assert.Equal(before + 2, counter.Value);
    }

    [Fact]
    public async Task Update_SetsOccupiedPlaces_PerSpace()
    {
        // Open Space à 09:30 : 3 réservations attendues + 1 client arrivé ; une annulée ne compte pas.
        for (var i = 0; i < 3; i++)
            _env.AddBooking(SeedData.OpenSpaceId, "09:00", BookingStatus.Confirmee);
        _env.AddBooking(SeedData.OpenSpaceId, "08:00", BookingStatus.Arrivee);
        _env.AddBooking(SeedData.OpenSpaceId, "09:00", BookingStatus.Annulee);
        _env.AddBooking(SeedData.PhoneBoxSolo1Id, "09:00", BookingStatus.Arrivee, hours: 1);
        _env.SetNow("09:10");

        await _env.Metrics.UpdateAsync();

        var openSpace = SpaceName(SeedData.OpenSpaceId);
        Assert.Equal(4, BusinessMetrics.PlacesOccupees.WithLabels(openSpace).Value);
        Assert.Equal(17, BusinessMetrics.PlacesTotal.WithLabels(openSpace).Value);
        Assert.Equal(1, BusinessMetrics.PlacesOccupees.WithLabels(SpaceName(SeedData.PhoneBoxSolo1Id)).Value);
        Assert.Equal(0, BusinessMetrics.PlacesOccupees.WithLabels(SpaceName(SeedData.PhoneBoxSolo2Id)).Value);
    }

    [Fact]
    public async Task Update_SetsTodaysRevenue_FromCheckOutsAndActivatedSubscriptions()
    {
        AddCheckedOut(At("10:00"), 40m);
        AddCheckedOut(At("11:30"), 25m);
        AddCheckedOut(At("23:30", Day.AddDays(-1)), 50m);   // hier : exclu
        _env.Db.Subscriptions.Add(new Subscription
        {
            FullName = "Abonné", Phone = "0611111111", Email = "a@test.ma", StartDate = Day, EndDate = Day.AddMonths(1),
            Status = SubscriptionStatus.Active, Price = 800m, CreatedAt = At("08:00"), ActivatedAt = At("08:30")
        });
        _env.Db.SaveChanges();
        _env.SetNow("12:00");

        await _env.Metrics.UpdateAsync();

        Assert.Equal(865, BusinessMetrics.ChiffreDuJour.Value);
    }

    private void AddCheckedOut(DateTimeOffset checkOut, decimal amount)
    {
        var booking = _env.AddBooking(SeedData.OpenSpaceId, "08:00", BookingStatus.Terminee);
        booking.CheckOutAt = checkOut;
        booking.AmountDue = amount;
        _env.Db.SaveChanges();
    }
}
