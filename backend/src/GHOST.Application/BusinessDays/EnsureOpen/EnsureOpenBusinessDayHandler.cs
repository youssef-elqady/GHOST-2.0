using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.OpenBusinessDay;
using GHOST.Application.Common.Result;

namespace GHOST.Application.BusinessDays.EnsureOpen;

/// <summary>
/// The venue opens every day, so the first shift of the day must not wait for an Admin.
/// Returns the open business day if there is one; otherwise opens one for the given date using the
/// same rules as the Admin action (one open day at a time, one day per date). It never closes or changes a day.
/// </summary>
public sealed class EnsureOpenBusinessDayHandler
{
    private readonly IBusinessDayRepository _repository;
    private readonly OpenBusinessDayHandler _openHandler;

    public EnsureOpenBusinessDayHandler(IBusinessDayRepository repository, OpenBusinessDayHandler openHandler)
    {
        _repository = repository;
        _openHandler = openHandler;
    }

    public async Task<Result<Guid>> HandleAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        var open = await _repository.GetOpenAsync(cancellationToken);
        if (open is not null)
        {
            return Result<Guid>.Success(open.Id);
        }

        var opened = await _openHandler.HandleAsync(new OpenBusinessDayCommand(today), cancellationToken);
        if (opened.IsSuccess)
        {
            return opened;
        }

        // Another request may have opened it a moment ago.
        var again = await _repository.GetOpenAsync(cancellationToken);
        return again is not null ? Result<Guid>.Success(again.Id) : opened;
    }
}
