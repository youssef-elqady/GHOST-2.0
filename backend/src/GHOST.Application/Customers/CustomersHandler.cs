using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Customers;

public sealed record CustomerDto(Guid Id, string Name, string? Phone, bool IsActive = true);

public interface ICustomerStore
{
    Task<IReadOnlyList<Customer>> ListAsync(string? search, int take, bool includeInactive, CancellationToken cancellationToken = default);
    Task<Customer?> FindByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default);
    Task<Customer?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task AddAsync(Customer customer, CancellationToken cancellationToken = default);
}

/// <summary>
/// The list of people who owe or get a special price. Staff and admin can read it and add a person once.
/// The same name (ignoring spacing and Arabic letter variants) returns the person that already exists instead of a duplicate.
/// </summary>
public sealed class CustomersHandler
{
    private readonly ICustomerStore _customers;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;

    public CustomersHandler(ICustomerStore customers, IUnitOfWork unitOfWork, IAuditTrail audit)
    {
        _customers = customers;
        _unitOfWork = unitOfWork;
        _audit = audit;
    }

    public async Task<IReadOnlyList<CustomerDto>> ListAsync(string? search, bool includeInactive, CancellationToken cancellationToken = default)
        => (await _customers.ListAsync(search, 500, includeInactive, cancellationToken)).Select(c => new CustomerDto(c.Id, c.Name, c.Phone, c.IsActive)).ToList();

    public async Task<Result<CustomerDto>> UpdateAsync(Guid id, string? name, string? phone, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<CustomerDto>.Failure("The acting user is required.");
        var customer = await _customers.GetAsync(id, cancellationToken);
        if (customer is null)
            return Result<CustomerDto>.Failure("Customer was not found.");
        try
        {
            customer.Update(name, phone);
            _audit.Record(actorUserId, "Customer.Updated", "Customer", customer.Id.ToString(), JsonSerializer.Serialize(new { customer.Name, customer.Phone }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<CustomerDto>.Success(new CustomerDto(customer.Id, customer.Name, customer.Phone, customer.IsActive));
        }
        catch (BusinessRuleValidationException ex) { return Result<CustomerDto>.Failure(ex.Message); }
        catch (PersistenceConflictException ex) { return Result<CustomerDto>.Failure(ex.Message); }
    }

    public async Task<Result<CustomerDto>> SetActiveAsync(Guid id, bool active, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<CustomerDto>.Failure("The acting user is required.");
        var customer = await _customers.GetAsync(id, cancellationToken);
        if (customer is null)
            return Result<CustomerDto>.Failure("Customer was not found.");
        try
        {
            if (active) customer.Reactivate(); else customer.Deactivate();
            _audit.Record(actorUserId, active ? "Customer.Reactivated" : "Customer.Deactivated", "Customer", customer.Id.ToString(), JsonSerializer.Serialize(new { customer.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<CustomerDto>.Success(new CustomerDto(customer.Id, customer.Name, customer.Phone, customer.IsActive));
        }
        catch (PersistenceConflictException ex) { return Result<CustomerDto>.Failure(ex.Message); }
    }

    public async Task<Result<CustomerDto>> CreateAsync(string? name, string? phone, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<CustomerDto>.Failure("The acting user is required.");
        Customer candidate;
        try { candidate = Customer.Create(name, phone, actorUserId); }
        catch (BusinessRuleValidationException ex) { return Result<CustomerDto>.Failure(ex.Message); }

        if (await _customers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } existing)
            return Result<CustomerDto>.Success(new CustomerDto(existing.Id, existing.Name, existing.Phone, existing.IsActive));

        try
        {
            await _customers.AddAsync(candidate, cancellationToken);
            _audit.Record(actorUserId, "Customer.Created", "Customer", candidate.Id.ToString(), JsonSerializer.Serialize(new { candidate.Name }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            // Two people added the same name at the same moment: the unique index let one through. Return that one.
            if (await _customers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } winner)
                return Result<CustomerDto>.Success(new CustomerDto(winner.Id, winner.Name, winner.Phone));
            return Result<CustomerDto>.Failure("The customer could not be saved. Try again.");
        }
        return Result<CustomerDto>.Success(new CustomerDto(candidate.Id, candidate.Name, candidate.Phone, candidate.IsActive));
    }
}
