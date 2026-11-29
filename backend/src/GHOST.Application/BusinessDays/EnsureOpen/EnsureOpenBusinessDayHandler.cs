using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.OpenBusinessDay;
using GHOST.Application.Common.Result;
using GHOST.Domain.Enums;

namespace GHOST.Application.BusinessDays.EnsureOpen;

/// <summary>
/// The venue opens every day, so the first shift of the day must not wait for an Admin.
/// Returns the open business day if there is one; otherwise opens one for the given date using the
/// same rules as the Admin action (one open day at a time, one day per date). A stale open day (dated before today) with no open shift is closed first, so every date gets its own business day.
/// A day that still has an open shift (a shift running past midnight) is never closed.
/// </summary>
public sealed class EnsureOpenBusinessDayHandler
{
    private readonly IBusinessDayRepository _repository;
    private readonly OpenBusinessDayHandler _openHandler;
    private readonly IUnitOfWork _unitOfWork;

    public EnsureOpenBusinessDayHandler(
        IBusinessDayRepository repository,
        OpenBusinessDayHandler openHandler,
        IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _openHandler = openHandler;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<Guid>> HandleAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        var open = await _repository.GetOpenWithShiftsAsync(cancellationToken);
        if (open is not null)
        {
            var stale = open.BusinessDate < today;
            var hasOpenShift = open.Shifts.Any(shift => shift.Status == ShiftStatus.Open);
            if (!stale || hasOpenShift)
            {
                return Result<Guid>.Success(open.Id);
            }

            try
            {
                open.Close();
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Another request may have rolled the day over a moment ago: use whatever is open now.
                var current = await _repository.GetOpenAsync(cancellationToken);
                if (current is not null)
                {
                    return Result<Guid>.Success(current.Id);
                }

                throw;
            }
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
