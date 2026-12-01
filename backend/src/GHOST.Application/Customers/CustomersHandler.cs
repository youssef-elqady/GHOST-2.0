using System.Text.Json;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Common.Result;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Application.Customers;

public sealed record CustomerDto(Guid Id, string Name, string? Phone);

public interface ICustomerStore
{
    Task<IReadOnlyList<Customer>> ListAsync(string? search, int take, CancellationToken cancellationToken = default);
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

    public async Task<IReadOnlyList<CustomerDto>> ListAsync(string? search, CancellationToken cancellationToken = default)
        => (await _customers.ListAsync(search, 500, cancellationToken)).Select(c => new CustomerDto(c.Id, c.Name, c.Phone)).ToList();

    public async Task<Result<CustomerDto>> CreateAsync(string? name, string? phone, Guid actorUserId, CancellationToken cancellationToken = default)
    {
        if (actorUserId == Guid.Empty)
            return Result<CustomerDto>.Failure("The acting user is required.");
        Customer candidate;
        try { candidate = Customer.Create(name, phone, actorUserId); }
        catch (BusinessRuleValidationException ex) { return Result<CustomerDto>.Failure(ex.Message); }

        if (await _customers.FindByNormalizedNameAsync(candidate.NormalizedName, cancellationToken) is { } existing)
            return Result<CustomerDto>.Success(new CustomerDto(existing.Id, existing.Name, existing.Phone));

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
        return Result<CustomerDto>.Success(new CustomerDto(candidate.Id, candidate.Name, candidate.Phone));
    }
}
