using System.Reflection;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Debts;
using GHOST.Application.Workers;
using GHOST.Tests.Api;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Debts;

/// <summary>
/// Review P0-1. IAtomicUnitOfWork was registered nowhere: Program.cs registered only IUnitOfWork, the handler took the
/// wrapper as an optional parameter defaulting to null, and the container quietly handed it null, so a person payment over
/// two sources still committed half of itself. These tests boot the real API container (Program, controllers, handlers) and
/// check the wiring the app actually runs with - not a handler built by hand.
/// </summary>
public sealed class AtomicUnitOfWorkWiringTests
{
    [Fact]
    public void The_running_api_hands_the_person_payment_handler_the_registered_atomic_wrapper()
    {
        using var factory = new RefundApiFactory();
        using var scope = factory.Services.CreateScope();

        var handler = scope.ServiceProvider.GetRequiredService<PeopleDebtPaymentHandler>();
        var atomic = typeof(PeopleDebtPaymentHandler)
            .GetField("_atomic", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(handler);

        var registered = scope.ServiceProvider.GetRequiredService<IAtomicUnitOfWork>();
        Assert.NotNull(atomic);
        Assert.Same(registered, atomic);
        // The same scoped UnitOfWork and the same DbContext, exposed under both interfaces: the transaction the handler
        // opens is the one that wraps the slices it saves.
        Assert.Same(scope.ServiceProvider.GetRequiredService<IUnitOfWork>(), atomic);
    }

    [Fact]
    public void The_running_api_hands_the_workers_handler_the_attendance_store()
    {
        using var factory = new RefundApiFactory();
        using var scope = factory.Services.CreateScope();

        var handler = scope.ServiceProvider.GetRequiredService<WorkersHandler>();
        var attendance = typeof(WorkersHandler)
            .GetField("_attendance", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(handler);

        Assert.NotNull(attendance);
        Assert.IsAssignableFrom<IAttendanceStore>(attendance);
    }

    [Fact]
    public void No_money_handler_takes_a_collaborator_it_could_silently_do_without()
    {
        // The pattern that hid P0-1: an optional parameter with a null default turns a missing registration into a silent
        // behaviour change instead of a startup failure.
        AssertNoOptional<PeopleDebtPaymentHandler>();
        AssertNoOptional<WorkersHandler>();
    }

    private static void AssertNoOptional<T>()
    {
        var optional = typeof(T).GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Where(p => p.HasDefaultValue)
            .Select(p => $"{typeof(T).Name}.{p.Name}")
            .ToList();
        Assert.Empty(optional);
    }
}
