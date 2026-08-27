// Semillas de desarrollo: las cuentas (usuario + TestBot) con su Phoenix equipada,
// estado en el mapa 1-1 y cartera inicial. Idempotente: correrlo dos veces no duplica.
// Una sesion por cuenta: por eso TestBot existe separada desde el dia uno.
using Dapper;
using MexOrbit.Api.Auth;
using MySqlConnector;

namespace MexOrbit.Api.Seed;

public static class Seeder
{
    public static async Task RunAsync(string connectionString, string defaultPassword)
    {
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync();
        await SeedAccountAsync(db, "odrack", "odrack0@hotmail.com", "ODRACK", defaultPassword);
        await SeedAccountAsync(db, "testbot", "testbot@dev.local", "TestBot", defaultPassword);
        Console.WriteLine("Semillas listas: odrack y testbot (password de dev: " + defaultPassword + ")");
    }

    /// <summary>Todo lo que necesita una cuenta RECIEN CREADA para poder jugar:
    /// nave, estado en el mapa, cartera y equipo.
    ///
    /// Es publico y esta aqui porque hay DOS puertas de entrada —las semillas de
    /// desarrollo y el registro publico— y solo esto estaba en una. El registro
    /// insertaba la fila de `account` y nada mas, asi que una cuenta nueva
    /// entraba al juego y rebotaba con "cuenta sin nave". En dev no se veia
    /// nunca: las dos cuentas de dev nacen por aqui.</summary>
    public static async Task DotarPilotoAsync(MySqlConnection db, long accountId, MySqlTransaction tx)
    {
        // nave inicial: Phoenix activa
        await db.ExecuteAsync(
            @"INSERT INTO player_ship (account_id, ship_catalog_id, is_active)
              SELECT @accountId, id, 1 FROM ship_catalog WHERE code = 'phoenix';",
            new { accountId }, tx);

        // estado en vivo: en la base del mapa 1-1, con el HP base de la Phoenix
        await db.ExecuteAsync(
            @"INSERT INTO player_ship_state (account_id, map_id, pos_x, pos_y, current_hp, current_shield, is_destroyed)
              SELECT @accountId, m.id, s.pos_x, s.pos_y, c.base_hp, 0, 0
              FROM map m
              JOIN map_station s ON s.map_id = m.id
              JOIN ship_catalog c ON c.code = 'phoenix'
              WHERE m.code = '1-1';",
            new { accountId }, tx);

        // cartera inicial: solo credits de arranque (numero provisional de dev)
        await db.ExecuteAsync(
            @"INSERT INTO player_resource_balance (account_id, server_item_id, amount)
              SELECT @accountId, id, 10000 FROM server_item WHERE item_key = 'credits';",
            new { accountId }, tx);

        // equipo: un ION-1 y un NAN-1, instanciados y equipados en config 1
        foreach (var (itemKey, slotKind) in new[] { ("ion_1", "LASER"), ("nan_1", "GENERATOR") })
        {
            var itemId = await db.ExecuteScalarAsync<long>(
                @"INSERT INTO player_item (account_id, server_item_id, origin)
                  SELECT @accountId, id, 'SEED' FROM server_item WHERE item_key = @itemKey;
                  SELECT LAST_INSERT_ID();",
                new { accountId, itemKey }, tx);
            await db.ExecuteAsync(
                @"INSERT INTO player_equipment_slot (account_id, ship_config, slot_kind, sort_order, player_item_id)
                  VALUES (@accountId, 1, @slotKind, 0, @itemId);",
                new { accountId, slotKind, itemId }, tx);
        }

    }


    private static async Task SeedAccountAsync(MySqlConnection db, string username, string email,
        string pilotName, string password)
    {
        var existing = await db.QuerySingleOrDefaultAsync<long?>(
            "SELECT id FROM account WHERE username = @username", new { username });
        if (existing is not null)
        {
            Console.WriteLine($"  {username}: ya existe (id {existing}), sin cambios");
            return;
        }

        await using var tx = await db.BeginTransactionAsync();
        var accountId = await db.ExecuteScalarAsync<long>(
            @"INSERT INTO account (username, email, password_hash, pilot_name, faction_id, status)
              VALUES (@username, @email, @hash, @pilotName, 1, 'ACTIVE');
              SELECT LAST_INSERT_ID();",
            new { username, email, hash = PasswordHasher.Hash(password), pilotName }, tx);

        await DotarPilotoAsync(db, accountId, tx);

        await tx.CommitAsync();
        Console.WriteLine($"  {username}: creada (id {accountId}) con Phoenix equipada en 1-1");
    }
}
