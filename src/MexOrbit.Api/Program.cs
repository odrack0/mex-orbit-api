// mex-orbit-api — la api de plataforma, minima del vertical slice (E2/I2).
// Endpoints: /v1/health, /v1/auth/login, /v1/auth/game-ticket, /v1/auth/register.
// Comandos: `dotnet run -- seed` (cuentas de dev) · `dotnet run -- verify-ticket <jwt>`.
// Diseno rector: docs/auth-v1.md. Sin backdoors: dev y produccion usan la misma ruta.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using MexOrbit.Api.Auth;
using MexOrbit.Api.Seed;
using MySqlConnector;

var builder = WebApplication.CreateBuilder(args);
var conn = builder.Configuration.GetConnectionString("Default")
           ?? throw new InvalidOperationException("falta ConnectionStrings:Default");
var ticketTtl = builder.Configuration.GetValue("Auth:TicketTtlSeconds", 60);
var sessionTtlDays = builder.Configuration.GetValue("Auth:SessionTtlDays", 7);
var gameHost = builder.Configuration.GetValue("Auth:GameHost", "wss://127.0.0.1:5200")!;
var keysDir = Path.Combine(AppContext.BaseDirectory, builder.Configuration.GetValue("Auth:KeysDir", "keys")!);

var issuer = new TicketIssuer(keysDir, ticketTtl);

// ---- comandos de consola ----
if (args.Length > 0 && args[0] == "seed")
{
    await Seeder.RunAsync(conn, Environment.GetEnvironmentVariable("MEXORBIT_DEV_PASSWORD") ?? "dev1234");
    return;
}
if (args.Length > 1 && args[0] == "verify-ticket")
{
    var (ok, detail) = issuer.Verify(args[1]);
    Console.WriteLine(ok ? $"VALIDO  {detail}" : $"INVALIDO  {detail}");
    Environment.Exit(ok ? 0 : 1);
}

builder.Services.AddSingleton(issuer);
var app = builder.Build();

// rate limit de login: ventana simple por cuenta+ip en memoria (el diseno completo
// llega con lockout progresivo; esto cubre el slice sin dejar la puerta abierta)
var intentos = new ConcurrentDictionary<string, (int Count, DateTimeOffset Window)>();
bool RateLimited(string clave)
{
    var ahora = DateTimeOffset.UtcNow;
    var (count, window) = intentos.GetOrAdd(clave, _ => (0, ahora));
    if (ahora - window > TimeSpan.FromMinutes(1)) { intentos[clave] = (1, ahora); return false; }
    intentos[clave] = (count + 1, window);
    return count + 1 > 5;
}

static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

async Task Audit(MySqlConnection db, long? accountId, string username, string? ip, string result) =>
    await db.ExecuteAsync(
        @"INSERT INTO login_audit (account_id, username_attempt, ip, result) VALUES (@accountId, @username, @ip, @result)",
        new { accountId, username, ip, result });

app.MapGet("/v1/health", async () =>
{
    await using var db = new MySqlConnection(conn);
    var version = await db.ExecuteScalarAsync<string>("SELECT version FROM schema_migration ORDER BY version DESC LIMIT 1");
    return Results.Ok(new { status = "ok", schema = version });
});

app.MapPost("/v1/auth/login", async (LoginRequest req, HttpContext http) =>
{
    var ip = http.Connection.RemoteIpAddress?.ToString();
    await using var db = new MySqlConnection(conn);

    if (RateLimited($"{req.Username}|{ip}"))
    {
        await Audit(db, null, req.Username, ip, "RATE_LIMITED");
        return Results.StatusCode(429);
    }

    var cuenta = await db.QuerySingleOrDefaultAsync<(long Id, string Hash, string Status, string PilotName)?>(
        "SELECT id, password_hash, status, pilot_name FROM account WHERE username = @u", new { u = req.Username });

    // respuesta identica para "no existe" y "password mal": no se enumeran cuentas
    if (cuenta is null || !PasswordHasher.Verify(req.Password, cuenta.Value.Hash))
    {
        await Audit(db, cuenta?.Id, req.Username, ip, "BAD_CREDENTIALS");
        return Results.Unauthorized();
    }
    if (cuenta.Value.Status != "ACTIVE")
    {
        await Audit(db, cuenta.Value.Id, req.Username, ip, cuenta.Value.Status == "BANNED" ? "BANNED" : "LOCKED");
        return Results.StatusCode(403);
    }

    // session token: opaco de 256 bits; en BD solo su hash
    var sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    await db.ExecuteAsync(
        @"INSERT INTO api_session (account_id, token_hash, expires_at, ip)
          VALUES (@id, @hash, DATE_ADD(UTC_TIMESTAMP(), INTERVAL @dias DAY), @ip)",
        new { id = cuenta.Value.Id, hash = Sha256Hex(sessionToken), dias = sessionTtlDays, ip });
    await Audit(db, cuenta.Value.Id, req.Username, ip, "OK");

    return Results.Ok(new
    {
        account_id = cuenta.Value.Id,
        pilot_name = cuenta.Value.PilotName,
        session_token = sessionToken,
        game_ticket = issuer.Issue(cuenta.Value.Id, protocolVersion: 1),
        game_host = gameHost,
    });
});

// ticket fresco con session token vigente (el jugador tardo mas de 60 s en conectar)
app.MapPost("/v1/auth/game-ticket", async (HttpContext http) =>
{
    var auth = http.Request.Headers.Authorization.ToString();
    if (!auth.StartsWith("Bearer ")) return Results.Unauthorized();
    await using var db = new MySqlConnection(conn);
    var accountId = await db.ExecuteScalarAsync<long?>(
        @"SELECT account_id FROM api_session
          WHERE token_hash = @hash AND revoked_at IS NULL AND expires_at > UTC_TIMESTAMP()",
        new { hash = Sha256Hex(auth["Bearer ".Length..]) });
    if (accountId is null) return Results.Unauthorized();
    await db.ExecuteAsync("UPDATE api_session SET last_seen_at = UTC_TIMESTAMP() WHERE token_hash = @hash",
        new { hash = Sha256Hex(auth["Bearer ".Length..]) });
    return Results.Ok(new { game_ticket = issuer.Issue(accountId.Value, 1), game_host = gameHost });
});

// registro publico: solo si el dial registration_open esta encendido (beta cerrada = 0)
app.MapPost("/v1/auth/register", async (RegisterRequest req) =>
{
    await using var db = new MySqlConnection(conn);
    var abierto = await db.ExecuteScalarAsync<string?>(
        "SELECT value FROM server_setting WHERE setting_key = 'registration_open'");
    if (abierto != "1") return Results.StatusCode(403);
    if (req.Username.Length is < 3 or > 32 || req.Password.Length < 8 || req.PilotName.Length is < 3 or > 32)
        return Results.BadRequest(new { error = "datos invalidos" });
    try
    {
        // La cuenta y su equipo inicial van en UNA transaccion. Antes esto
        // insertaba solo la fila de `account`, y una cuenta sin nave entra al
        // juego y rebota con "cuenta sin nave" — invisible en dev, porque las
        // cuentas de dev nacen por el sembrador, que si la crea. Con registro
        // abierto cada tester se llevaba ese rebote.
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        var id = await db.ExecuteScalarAsync<long>(
            @"INSERT INTO account (username, email, password_hash, pilot_name, faction_id, status)
              VALUES (@u, @e, @h, @p, 1, 'ACTIVE'); SELECT LAST_INSERT_ID();",
            new { u = req.Username, e = req.Email, h = PasswordHasher.Hash(req.Password), p = req.PilotName }, tx);
        await Seeder.DotarPilotoAsync(db, id, tx);
        await tx.CommitAsync();
        return Results.Ok(new { account_id = id });
    }
    catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
    {
        return Results.Conflict(new { error = "usuario o nombre de piloto ya existe" });
    }
});

app.Run();

record LoginRequest(string Username, string Password);
record RegisterRequest(string Username, string Email, string Password, string PilotName);
