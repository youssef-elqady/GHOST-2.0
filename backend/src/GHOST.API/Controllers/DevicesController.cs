using GHOST.API.Contracts;
using GHOST.API.Security;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Application.Abstractions.Persistence;
using Microsoft.AspNetCore.Authorization;
using GHOST.Application.Devices.CreateDevice;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GHOST.API.Controllers;

[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/devices")]
public sealed class DevicesController : ControllerBase
{
    private readonly IDeviceRepository _deviceRepository;
    private readonly CreateDeviceHandler _createDeviceHandler;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditTrail _audit;
    private readonly ICurrentUser _currentUser;

    public DevicesController(
        IDeviceRepository deviceRepository,
        CreateDeviceHandler createDeviceHandler,
        IUnitOfWork unitOfWork,
        IAuditTrail audit,
        ICurrentUser currentUser)
    {
        _audit = audit;
        _currentUser = currentUser;
        _deviceRepository = deviceRepository;
        _createDeviceHandler = createDeviceHandler;
        _unitOfWork = unitOfWork;
    }

    public sealed record DeviceRateRequest(PlayType PlayType, decimal HourlyRate);

    // A device cannot be created without a name and a category: a missing one used to arrive as an empty string and the
    // domain refused it with a message about a blank field rather than telling the caller what the body left out.
    public sealed record CreateDeviceRequest(
        string? Name,
        string? Category,
        IReadOnlyCollection<DeviceRateRequest>? Rates);

    public sealed record UpdateDeviceRatesRequest(
        IReadOnlyCollection<DeviceRateRequest> Rates);

    public sealed record RenameDeviceRequest(string? Name);

    [HttpGet]
    public async Task<IActionResult> GetAll(
        CancellationToken cancellationToken)
    {
        var devices = await _deviceRepository.GetAllAsync(cancellationToken);
        return Ok(devices.Select(ToResponse));
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPost]
    public async Task<IActionResult> Create(
        [FromBody] CreateDeviceRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name)) return RequestField.Missing("name");
        if (string.IsNullOrWhiteSpace(request.Category)) return RequestField.Missing("category");
        var rates = request.Rates?
            .Select(rate => new DeviceRateInput(rate.PlayType, rate.HourlyRate))
            .ToArray() ?? Array.Empty<DeviceRateInput>();

        var result = await _createDeviceHandler.HandleAsync(
            new CreateDeviceCommand(request.Name, request.Category, rates),
            cancellationToken);

        if (!result.IsSuccess)
            return BadRequest(new { error = result.Error });

        if (_currentUser.UserId is { } actor)
        {
            _audit.Record(actor, "Device.Created", "Device", result.Value.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new { request.Name, request.Category, rates = rates.Select(r => new { playType = r.PlayType.ToString(), hourlyRate = r.HourlyRate }) }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return StatusCode(StatusCodes.Status201Created, new { deviceId = result.Value });
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPost("seed-defaults")]
    public async Task<IActionResult> SeedDefaultDevices(
        CancellationToken cancellationToken)
    {
        var defaults = new (string Name, string Category)[]
        {
            ("PS2", "عادي"),
            ("PS3", "عادي"),
            ("PS4", "عادي"),
            ("PS5", "عادي"),
            ("PS6", "عادي"),
            ("VIP 1", "VIP"),
            ("VIP 2", "VIP"),
            ("VIP 3", "VIP"),
            ("Room 1", "Room"),
            ("Room 2", "Room")
        };

        var existingNames = (await _deviceRepository.GetAllAsync(cancellationToken))
            .Select(device => device.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var (name, category) in defaults)
        {
            if (existingNames.Contains(name))
                continue;

            await _deviceRepository.AddAsync(new Device(name, category), cancellationToken);
            existingNames.Add(name);
            added++;
        }

        if (added > 0)
            await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Ok(new
        {
            added,
            message = added == 0
                ? "Default devices already exist."
                : $"Added {added} default devices. Configure their prices in the admin dashboard."
        });
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPut("{id:guid}/rates")]
    public async Task<IActionResult> UpdateRates(
        Guid id,
        [FromBody] UpdateDeviceRatesRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Rates is null || request.Rates.Count == 0)
            return BadRequest(new { error = "Enter at least one hourly rate." });

        if (request.Rates.Any(rate => !Enum.IsDefined(rate.PlayType)) ||
            request.Rates.GroupBy(rate => rate.PlayType).Any(group => group.Count() > 1))
            return BadRequest(new { error = "Play types must be valid and unique." });

        var device = await _deviceRepository.GetByIdAsync(id, cancellationToken);
        if (device is null)
            return NotFound(new { error = "Device not found." });

        try
        {
            var oldRates = device.Rates.ToDictionary(r => r.PlayType, r => r.HourlyRate);
            foreach (var rate in request.Rates)
                device.SetRate(rate.PlayType, rate.HourlyRate);

            if (_currentUser.UserId is { } actor)
                _audit.Record(actor, "Device.RatesChanged", "Device", device.Id.ToString(),
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        device.Name,
                        changes = request.Rates.Select(r => new { playType = r.PlayType.ToString(), from = oldRates.TryGetValue(r.PlayType, out var o) ? o : (decimal?)null, to = r.HourlyRate })
                    }));

            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Ok(ToResponse(device));
        }
        catch (BusinessRuleValidationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPut("{id:guid}/name")]
    public async Task<IActionResult> Rename(
        Guid id,
        [FromBody] RenameDeviceRequest? request,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty) return RequestField.Missing("id");
        if (request is null || string.IsNullOrWhiteSpace(request.Name)) return RequestField.Missing("name");
        var device = await _deviceRepository.GetByIdAsync(id, cancellationToken);
        if (device is null)
            return NotFound(new { error = "Device was not found." });

        var oldName = device.Name;
        try
        {
            device.EnsureNoOpenSession(await _deviceRepository.HasOpenSessionAsync(id, cancellationToken));
            device.Rename(request.Name ?? string.Empty);
        }
        catch (BusinessRuleValidationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }

        var others = (await _deviceRepository.GetAllAsync(cancellationToken))
            .Select(other => (other.Id, other.Name))
            .ToList();
        if (GHOST.Application.Devices.DeviceNameRules.IsTaken(device.Name, others, device.Id))
            return BadRequest(new { error = "Another device already has this name. Choose a different name." });

        if (string.Equals(oldName, device.Name, StringComparison.Ordinal))
            return Ok(ToResponse(device));

        if (_currentUser.UserId is { } actor)
            _audit.Record(actor, "Device.Renamed", "Device", device.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new { from = oldName, to = device.Name }));

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { error = "This device was changed by someone else. Reload the page and try again." });
        }

        return Ok(ToResponse(device));
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken cancellationToken)
    {
        var device = await _deviceRepository.GetByIdAsync(id, cancellationToken);
        if (device is null)
            return NotFound(new { error = "Device was not found." });

        try
        {
            device.Deactivate();
        }
        catch (BusinessRuleValidationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }

        if (_currentUser.UserId is { } actor)
            _audit.Record(actor, "Device.Deactivated", "Device", device.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new { device.Name }));

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(device));
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpPost("{id:guid}/activate")]
    public async Task<IActionResult> Activate(Guid id, CancellationToken cancellationToken)
    {
        var device = await _deviceRepository.GetByIdAsync(id, cancellationToken);
        if (device is null)
            return NotFound(new { error = "Device was not found." });

        device.Reactivate();

        if (_currentUser.UserId is { } actor)
            _audit.Record(actor, "Device.Reactivated", "Device", device.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new { device.Name }));

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(device));
    }

    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var device = await _deviceRepository.GetByIdAsync(id, cancellationToken);
        if (device is null)
            return NotFound(new { error = "Device was not found." });

        // Nothing is ever deleted: the device is deactivated and its history stays.
        try
        {
            device.EnsureNoOpenSession(await _deviceRepository.HasOpenSessionAsync(id, cancellationToken));
            device.Deactivate();
        }
        catch (BusinessRuleValidationException exception)
        {
            return BadRequest(new { error = exception.Message });
        }

        if (_currentUser.UserId is { } actor)
            _audit.Record(actor, "Device.Deactivated", "Device", device.Id.ToString(),
                System.Text.Json.JsonSerializer.Serialize(new { device.Name, device.Category }));
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { error = "This device was changed by someone else. Reload the page and try again." });
        }

        return NoContent();
    }

    private static object ToResponse(Device device) => new
    {
        device.Id,
        device.Name,
        device.Category,
        Status = device.Status.ToString(),
        device.IsActive,
        Rates = device.Rates.Select(rate => new
        {
            rate.Id,
            PlayType = rate.PlayType.ToString(),
            rate.HourlyRate
        })
    };
}
