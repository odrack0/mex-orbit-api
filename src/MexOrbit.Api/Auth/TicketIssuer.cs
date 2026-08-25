// Game tickets: JWT compacto firmado con Ed25519 (la api firma, el game server
// solo verifica con la publica). Claims del diseno de auth: sub, aud, exp, jti, pv.
// Las claves viven en Auth:KeysDir (dev); la publica se comparte con el game server.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace MexOrbit.Api.Auth;

public sealed class TicketIssuer
{
    private readonly Ed25519PrivateKeyParameters _priv;
    private readonly Ed25519PublicKeyParameters _pub;
    private readonly string _kid;
    private readonly int _ttlSeconds;

    public TicketIssuer(string keysDir, int ttlSeconds)
    {
        _ttlSeconds = ttlSeconds;
        Directory.CreateDirectory(keysDir);
        var privPath = Path.Combine(keysDir, "ed25519.key");
        var pubPath = Path.Combine(keysDir, "ed25519.pub");
        if (!File.Exists(privPath))
        {
            // primera corrida: se genera el par y se publica la clave de verificacion
            var seed = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(privPath, seed);
            var p = new Ed25519PrivateKeyParameters(seed, 0);
            File.WriteAllBytes(pubPath, p.GeneratePublicKey().GetEncoded());
        }
        _priv = new Ed25519PrivateKeyParameters(File.ReadAllBytes(privPath), 0);
        _pub = _priv.GeneratePublicKey();
        // kid = primeros 8 bytes de la publica en hex: suficiente para rotacion
        _kid = Convert.ToHexString(_pub.GetEncoded().AsSpan(0, 8)).ToLowerInvariant();
    }

    public byte[] PublicKey => _pub.GetEncoded();

    public string Issue(long accountId, int protocolVersion)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(new { alg = "EdDSA", typ = "JWT", kid = _kid });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = accountId.ToString(),
            aud = "game",
            exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + _ttlSeconds,
            jti = Guid.NewGuid().ToString("N"),
            pv = protocolVersion,
        });
        var signingInput = Encoding.ASCII.GetBytes(B64Url(header) + "." + B64Url(payload));
        var signer = new Ed25519Signer();
        signer.Init(true, _priv);
        signer.BlockUpdate(signingInput, 0, signingInput.Length);
        var sig = signer.GenerateSignature();
        return Encoding.ASCII.GetString(signingInput) + "." + B64Url(sig);
    }

    /// <summary>Verificacion local (comando de diagnostico); el game server tendra la suya.</summary>
    public (bool Ok, string Detail) Verify(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length != 3) return (false, "formato invalido");
        var signingInput = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        var signer = new Ed25519Signer();
        signer.Init(false, _pub);
        signer.BlockUpdate(signingInput, 0, signingInput.Length);
        if (!signer.VerifySignature(FromB64Url(parts[2]))) return (false, "firma invalida");
        var payload = JsonDocument.Parse(FromB64Url(parts[1])).RootElement;
        var exp = payload.GetProperty("exp").GetInt64();
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return (false, "expirado");
        return (true, payload.GetRawText());
    }

    private static string B64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64Url(string s)
    {
        var padded = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }
}
