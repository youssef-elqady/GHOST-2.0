using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// CI-ONLY seeding tool for the browser end-to-end job. It creates the Admin and Staff test users that the UI tests log in with.
// It refuses to run unless the target is a throwaway database named GHOST_E2E_<digits> on the runner loopback.
// It never prompts, never runs migrations, and the password comes from the environment of the CI container run only.

var connectionString = Environment.GetEnvironmentVariable("GHOST_CONNECTION_STRING");
var password = Environment.GetEnvironmentVariable("E2E_PASSWORD");
if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("GHOST_CONNECTION_STRING and E2E_PASSWORD are required. Nothing was changed.");
    return 2;
}

var builder = new SqlConnectionStringBuilder(connectionString);
var server = builder.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase);
var onLoopback = server.StartsWith("127.0.0.1", StringComparison.Ordinal) || server.StartsWith("localhost", StringComparison.OrdinalIgnoreCase);
var nameOk = System.Text.RegularExpressions.Regex.IsMatch(builder.InitialCatalog, @"^GHOST_E2E_[0-9]+(_[0-9]+)?$");
if (!onLoopback || !nameOk)
{
    Console.Error.WriteLine("Refused: this tool only seeds a loopback database named GHOST_E2E_<digits>. Nothing was changed.");
    return 2;
}

var services = new ServiceCollection();
services.AddLogging();
services.AddDbContext<GHOSTDbContext>(o => o.UseSqlServer(connectionString));
services.AddGhostIdentity();

await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

foreach (var role in new[] { "Admin", "Staff" })
{
    if (await roles.FindByNameAsync(role) is null)
        Check(await roles.CreateAsync(new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = role }), "role " + role);
}

await CreateAsync("e2e_admin", "E2E Admin", "Admin", password!);
await CreateAsync("e2e_staff", "E2E Staff", "Staff", password!);

// The audit job walks a month of trading with a second cashier. That cashier is created without the forced first-login
// password change, because the audit measures the system rather than the first-login flow; a spec that had to change a
// password before every scenario would blur what it is testing. Only the audit workflow sets this flag.
if (Environment.GetEnvironmentVariable("GHOST_SEED_AUDIT_USERS") == "1")
{
    await CreateAsync("audit_cashier2", "موظف وردية ثانية", "Staff", "Audit!Cashier2026");
    Console.WriteLine("Seeded audit_cashier2 in " + builder.InitialCatalog);
}

Console.WriteLine("Seeded e2e_admin and e2e_staff in " + builder.InitialCatalog);
return 0;

async Task CreateAsync(string userName, string fullName, string role, string userPassword)
{
    if (await users.FindByNameAsync(userName) is not null)
        return;
    var user = new ApplicationUser { UserName = userName, FullName = fullName, IsActive = true, MustChangePassword = false };
    Check(await users.CreateAsync(user, userPassword), "user " + userName);
    Check(await users.AddToRoleAsync(user, role), "role of " + userName);
}

static void Check(IdentityResult result, string what)
{
    if (!result.Succeeded)
        throw new InvalidOperationException("Seeding failed for " + what + ": " + string.Join(",", result.Errors.Select(e => e.Code)));
}
