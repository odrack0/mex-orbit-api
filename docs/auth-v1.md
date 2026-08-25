# Diseño de auth v1 — la api emite, el game server valida

**Estado: borrador para revisión** (E1, 2026-08-25). Pilar relacionado: [04-api](https://github.com/odrack0/mex-orbit-docs/blob/main/04-pilares/04-api.md).

## Principios

1. **Separación de poderes**: la api es la única que ve credenciales y emite identidad; el game server solo **valida tickets** y administra sesiones de juego. El game server jamás toca contraseñas.
2. **Nada de confianza en el cliente**: todo lo que el cliente presenta (ticket, reconnect token) está firmado o es aleatorio-opaco; nada se acepta por dicho.
3. **Sesión única por cuenta** — la lección de las sesiones zombi y de la colisión de cuentas del prototipo, resuelta por diseño.

## Flujo de login

```
Cliente                      api (HTTPS)                  game server (wss)
  │  POST /auth/login           │                              │
  │  {username, password}       │                              │
  ├────────────────────────────►│                              │
  │                             │ 1. Argon2id verify           │
  │                             │ 2. emite session_token (API) │
  │                             │ 3. emite game_ticket         │
  │◄────────────────────────────┤                              │
  │  {session_token,            │                              │
  │   game_ticket, game_host}   │                              │
  │                                                            │
  │  wss:// connect + LoginRequest { game_ticket }             │
  ├───────────────────────────────────────────────────────────►│
  │                             │      4. verifica firma,      │
  │                             │         expiración, nonce    │
  │                             │      5. cierra sesión previa │
  │                             │         si existe (kick)     │
  │                             │      6. carga cuenta/nave    │
  │◄───────────────────────────────────────────────────────────┤
  │  LoginOk { reconnect_token, estado inicial }               │
```

## El game ticket

- **Formato**: JWT compacto firmado con **Ed25519** (la api firma con su clave privada; el game server verifica con la pública). Sin secretos compartidos: la api puede rotar claves publicando la nueva con `kid`, sin redeploy del game server.
- **Claims**: `sub` (account_id) · `aud: "game"` · `exp` (**60 segundos** — el ticket solo sirve para cruzar la puerta) · `jti` (nonce único) · `pv` (versión de protocolo que el cliente negoció con la api).
- **Un solo uso**: el game server guarda los `jti` vistos hasta su expiración; un ticket repetido se rechaza y se audita.
- Si el ticket expira antes de conectar (lag del jugador), el cliente pide otro a la api con su `session_token` (`POST /auth/game-ticket`). Barato y sin fricción.

## El session token (REST)

Para las llamadas HTTP del cliente fuera del juego en vivo (almacén, mercado en E3+, perfil):

- Token opaco aleatorio de 256 bits; en BD solo su **hash** (SHA-256). Expiración deslizante de 7 días, revocable.
- Header `Authorization: Bearer …`. La api lo valida contra BD en cada request (una BD, sin caché de identidad en v1 — optimizar después si duele).

## Sesión única y reconexión

- Al aceptar un login, el game server registra la **sesión de juego** (memoria + tabla `game_sessions`). Si la cuenta ya tiene una viva: **gana la nueva conexión** — la vieja recibe `SessionReplaced` y se cierra limpia. (Política elegida: el jugador legítimo con el password siempre puede entrar; un cuelgue previo nunca lo deja fuera.)
- **Reconnect token**: al entrar, el game server entrega un token opaco de sesión. Si el socket cae, el server mantiene la nave en el mundo **60 segundos de gracia**; el cliente que vuelve con el token retoma la sesión sin pasar por la api. Pasada la gracia, la sesión se descarga (persistencia de estado) y el token muere.
- **Heartbeat**: PING del server cada 10 s; 3 sin respuesta → socket muerto → gracia de reconexión. Ninguna sesión puede quedar zombi: o hay socket vivo, o hay temporizador corriendo.

## Contraseñas y anti-abuso

- **Argon2id** (parámetros: 64 MB, t=3, p=1 — revisar en E6 con hardware real), sal única por usuario. Nada de MD5/SHA legados; no hay usuarios que migrar.
- Rate limit en `/auth/login`: por IP y por cuenta (ventanas cortas + lockout progresivo: 5 fallos → 1 min, duplicando). Respuesta idéntica para "usuario no existe" y "password mal" (no enumerar cuentas).
- **Auditoría**: tabla `login_audit` (cuenta, IP, resultado, timestamp) — la materia prima de la consola de moderación.
- Registro de cuentas en v1: por la api (`POST /auth/register`) detrás de un flag de configuración — beta cerrada = flag apagado y cuentas creadas por consola.

## Datos que este diseño exige a la BD

| Tabla | Escribe | Contenido |
|---|---|---|
| `account` | api | id, username (único, case-insensitive), email, password_hash, pilot_name, status |
| `api_session` | api | account_id, token_hash, expires_at, revoked_at, last_seen_at |
| `game_session` | game server | account_id, connected_at, last_seen_at, reconnect_token_hash, closed_at, close_reason — con unicidad de sesión viva por cuenta garantizada por índice |
| `login_audit` | api | account_id?, username_attempt, ip, result, created_at |

(El detalle de columnas vive en `mex-orbit-data-base/docs/esquema-v1.md`.)

## Desarrollo y pruebas

- Cuenta **TestBot** dedicada para e2e (nunca la cuenta del usuario: una sesión por cuenta significa que el bot te expulsa).
- `dev_login.cfg` sigue fuera del repo (ya en .gitignore del cliente).
- La api en dev emite tickets con la misma ruta de código que producción — sin backdoors de login; lo que cambia es configuración (claves de dev).

## Fuera de v1

2FA/TOTP · OAuth de terceros · verificación de email (el campo existe; el flujo, en E6 si la beta lo pide) · multi-servidor de juego (el ticket ya lleva `aud`; escalar a N servers es agregar `game_host` dinámico en la respuesta de login).
