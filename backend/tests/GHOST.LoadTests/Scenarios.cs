using NBomber.Contracts;
using NBomber.CSharp;

namespace GHOST.LoadTests;

/// <summary>
/// The load scenarios. Each one is one or two real calls on the real API, with the same headers and token the screens use.
/// A refusal the venue's rules produce (insufficient stock, a device already busy) is reported as a failure with its own
/// status code so the report can separate "the rules worked" from "the server broke".
/// </summary>
public static class Scenarios
{
    private static long _checkoutSequence;
    private static long _deviceSequence;

    public static ScenarioProps[] Build(LoadSettings settings, LoadEnvironment env, GhostApi api, RunState state)
    {
        return new[]
        {
            CatalogRead(settings, env, api),
            SalesListRead(settings, env, api),
            DashboardRead(settings, env, api),
            SaleQuote(settings, env, api),
            SaleCheckout(settings, env, api, state),
            SessionCycle(settings, env, api)
        };
    }

    private static LoadSimulation[] Simulations(LoadSettings settings, int copies) => new[]
    {
        Simulation.RampingConstant(Math.Max(1, copies / 2), settings.RampUp),
        Simulation.KeepConstant(copies, settings.Hold)
    };

    private static ScenarioProps CatalogRead(LoadSettings settings, LoadEnvironment env, GhostApi api) =>
        Scenario.Create("catalog-read", async _ =>
        {
            var token = await env.Staff.GetAsync(CancellationToken.None);
            var result = await api.GetAsync("/api/products?includeIngredients=true", token);
            return ToResponse(result);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, settings.Copies));

    private static ScenarioProps SalesListRead(LoadSettings settings, LoadEnvironment env, GhostApi api) =>
        Scenario.Create("sales-list-read", async _ =>
        {
            var token = await env.Admin.GetAsync(CancellationToken.None);
            var result = await api.GetAsync("/api/sales?page=1&pageSize=50", token);
            return ToResponse(result);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, Math.Max(1, settings.Copies / 2)));

    private static ScenarioProps DashboardRead(LoadSettings settings, LoadEnvironment env, GhostApi api) =>
        Scenario.Create("report-dashboard", async _ =>
        {
            var token = await env.Admin.GetAsync(CancellationToken.None);
            var result = await api.GetAsync("/api/reports/dashboard", token);
            return ToResponse(result);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, Math.Max(1, settings.Copies / 2)));

    private static ScenarioProps SaleQuote(LoadSettings settings, LoadEnvironment env, GhostApi api) =>
        Scenario.Create("sale-quote", async _ =>
        {
            var token = await env.Admin.GetAsync(CancellationToken.None);
            var product = env.LoadProducts[Random.Shared.Next(env.LoadProducts.Count)];
            var result = await api.PostAsync("/api/sales/quote", new
            {
                shiftId = env.ShiftId,
                items = new[] { new { productId = product.Id, quantity = 1m } }
            }, token);
            return ToResponse(result);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, settings.Copies));

    private static ScenarioProps SaleCheckout(LoadSettings settings, LoadEnvironment env, GhostApi api, RunState state) =>
        Scenario.Create("sale-checkout", async _ =>
        {
            var index = Interlocked.Increment(ref _checkoutSequence);
            var product = env.LoadProducts[(int)(index % env.LoadProducts.Count)];
            var key = $"load-{settings.RunId}-{index}";

            state.Attempt();
            var token = await env.Admin.GetAsync(CancellationToken.None);
            var result = await api.PostAsync("/api/sales/checkout", new
            {
                shiftId = env.ShiftId,
                items = new[] { new { productId = product.Id, quantity = 1m } },
                idempotencyKey = key
            }, token);

            if (result.Status == 201)
            {
                // The oracle keeps its own price (read from the catalogue after pricing), never the invoice total the
                // API just answered, so a wrong total cannot agree with itself.
                state.RecordCreated(product, 1m, product.SalePrice);
            }
            else if (result.Status is >= 500 or 0)
            {
                state.RecordServerError();
            }
            else
            {
                state.RecordRefused(result.Error);
            }

            return ToResponse(result);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, settings.Copies));

    private static ScenarioProps SessionCycle(LoadSettings settings, LoadEnvironment env, GhostApi api) =>
        Scenario.Create("session-cycle", async context =>
        {
            var slot = (int)(Interlocked.Increment(ref _deviceSequence) % env.Devices.Count);
            var device = env.Devices[slot];
            Guid? sessionId = null;

            var start = await Step.Run("session-start", context, async () =>
            {
                var token = await env.Admin.GetAsync(CancellationToken.None);
                var result = await api.PostAsync("/api/sessions", new
                {
                    shiftId = env.ShiftId,
                    deviceId = device.Id,
                    playType = 1
                }, token);

                if (result.IsSuccess) sessionId = result.Guid("sessionId");
                return ToResponse(result);
            });

            if (start.IsError || sessionId is null)
                return start.IsError ? start : Response.Fail(statusCode: "409", message: "the session started without an id");

            var end = await Step.Run("session-end", context, async () =>
            {
                var token = await env.Admin.GetAsync(CancellationToken.None);
                var result = await api.PostAsync($"/api/sessions/{sessionId}/complete", new { endShiftId = env.ShiftId }, token);
                return ToResponse(result);
            });

            return end;
        })
        .WithoutWarmUp()
        .WithLoadSimulations(Simulations(settings, Math.Min(settings.Copies, Math.Max(1, env.Devices.Count))));

    /// <summary>
    /// The database phase: one plain indexed read straight on SQL Server, no API in the path. Its throughput is the
    /// ceiling the API's own read scenarios are compared against, which is what separates database pressure from
    /// business-logic pressure.
    /// </summary>
    public static ScenarioProps DatabaseRead(LoadSettings settings, LoadEnvironment env, string connectionString) =>
        Scenario.Create("db-read", async _ =>
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
            try
            {
                await connection.OpenAsync(CancellationToken.None);
                await using var command = new Microsoft.Data.SqlClient.SqlCommand(
                    "SELECT COUNT(*) FROM dbo.Sales WITH (NOLOCK) WHERE ShiftId = @shift", connection);
                command.Parameters.AddWithValue("@shift", env.ShiftId);
                await command.ExecuteScalarAsync(CancellationToken.None);
                return Response.Ok(statusCode: "200", sizeBytes: 8);
            }
            catch (Exception exception)
            {
                return Response.Fail(statusCode: "0", message: exception.GetType().Name + ": " + exception.Message);
            }
        })
        .WithoutWarmUp()
        .WithLoadSimulations(
            Simulation.RampingConstant(Math.Max(1, settings.Copies / 2), TimeSpan.FromSeconds(15)),
            Simulation.KeepConstant(settings.Copies, TimeSpan.FromSeconds(45)));

    private static Response<object> ToResponse(ApiResult result)
    {
        if (result.IsSuccess)
            return Response.Ok<object>(statusCode: result.Status.ToString(), sizeBytes: (int)Math.Min(result.SizeBytes, int.MaxValue));

        var status = result.Status == 0 ? "timeout" : result.Status.ToString();
        return Response.Fail<object>(statusCode: status, message: result.Error ?? "no message");
    }
}
