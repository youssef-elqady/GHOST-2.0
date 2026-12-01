using GHOST.Domain.Common;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Domain.Entities;

public sealed class DeviceRate : BaseEntity
{
    public Guid DeviceId { get; private set; }

    public PlayType PlayType { get; private set; }

    public decimal HourlyRate { get; private set; }

    /// <summary>Special hourly rate, chosen only at session start. Null means no special rate for this device and play type.</summary>
    public decimal? SpecialHourlyRate { get; private set; }

    public void SetSpecialHourlyRate(decimal? rate)
    {
        if (rate is { } r && (r < 0 || decimal.Round(r, 2) != r))
            throw new BusinessRuleValidationException("The special rate must be zero or more with at most two decimal places.");
        SpecialHourlyRate = rate;
        MarkAsUpdated();
    }

    private DeviceRate()
    {
    }

    internal DeviceRate(
        Guid deviceId,
        PlayType playType,
        decimal hourlyRate)
    {
        if (deviceId == Guid.Empty)
            throw new BusinessRuleValidationException(
                "Device ID cannot be empty.");

        ValidateRate(hourlyRate);

        DeviceId = deviceId;
        PlayType = playType;
        HourlyRate = hourlyRate;
    }

    internal void UpdateRate(decimal hourlyRate)
    {
        ValidateRate(hourlyRate);

        HourlyRate = hourlyRate;
        MarkAsUpdated();
    }

    private static void ValidateRate(decimal hourlyRate)
    {
        if (hourlyRate <= 0)
            throw new BusinessRuleValidationException(
                "Hourly rate must be greater than zero.");
    }
}