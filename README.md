# mex-orbit-api

La API de plataforma para jugadores: todo lo que ocurre **fuera del tiempo real** del juego.

> **MexOrbit** es nombre temporal del proyecto. Documentación en español; **código en inglés, comentarios en español**.

## Qué es

- **Cuentas y autenticación**: registro, login, sesiones/tokens (el game server valida contra esto, jamás maneja credenciales).
- Los **sistemas asíncronos** del diseño: candidatos — el Mercado de órdenes (opera offline por diseño), el almacén/hangar, el Starbond y la Star License, el perfil del piloto, misiones fuera de sesión. *(Frontera exacta con el game server: por definir en el documento del pilar.)*
- La API que consume el cliente para todo lo que no es volar.

## Qué NO es

- No simula nada: cero gameplay en tiempo real (eso es `mex-orbit-game-server`).
- No es superficie de administración (eso es `mex-orbit-api-admin`).
- No es el heredero del CMS: nace limpia.

## Stack

- .NET (por confirmar), API REST/JSON.
- Comparte esquema/BD con el game server o tiene el suyo: **por definir** (decisión del pilar 03-base-de-datos).

## Relación con otros repos

| Repo | Relación |
|---|---|
| `mex-orbit-client` | Su consumidor principal (login, mercado, perfil, misiones) |
| `mex-orbit-game-server` | Contrato de sesión (el server valida los tokens emitidos aquí) y frontera de persistencia por definir |
| `mex-orbit-api-admin` | Hermana de administración — superficies separadas por seguridad |

## Referencia rectora

Los **Guidelines generales del juego** (`mex-orbit-docs`) — en particular: §2 (Starbond/License), §17 (Mercado de órdenes), §19 (misiones), §20 (perfil del piloto).

## Estado

Repo recién creado. Primer paso: definir la frontera api ↔ game-server en el documento de pilares.

## Despliegue

La API vive en producción en `/opt/astrion/api`, servida **en el mismo origen que el juego** bajo
`https://astrion.turname.mx/api/`. El subdominio `astrion-api.turname.mx` existe para herramientas,
pero el juego no lo usa: esta API **no tiene CORS configurado**, así que un navegador que cargue el
juego en un dominio y llame a otro se lo bloquea. Mismo origen lo resuelve sin escribir código.

```bash
ssh root@74.208.108.67 'bash -s' < deploy/deploy.sh
```

El guion trae el repo a `main`, publica, reinicia el servicio y **no da por bueno el despliegue
hasta que `/v1/health` responde**. Si el servicio no levanta, imprime el `journalctl` en vez de
terminar en silencio.

### Lo que NO está en el repo

| Qué | Dónde | Por qué ahí |
|---|---|---|
| Cadena de conexión, `GameHost` | `/opt/astrion/api/appsettings.Production.json` | lleva credenciales |
| Par de claves Ed25519 | `/var/lib/astrion/keys` | **fuera** de la carpeta de publicación |

Las claves están fuera a propósito y no por orden. `dotnet publish` reescribe su carpeta de salida;
si el par viviera ahí, un redespliegue lo borraría, la API generaría uno nuevo al arrancar y **todos
los tickets emitidos dejarían de verificar** — sin error, sin log, solo jugadores que no entran. El
game server verifica con la pública de ese mismo directorio.

`deploy/appsettings.Production.json.example` documenta las dos trampas del fichero: `KeysDir`
absoluta, y `GameHost` como **URL completa con `/ws`** y con el puerto de nginx (443), no el interno.
El cliente usa ese valor tal cual, sin componer nada.

### El registro público daba cuentas sin nave

Vale la pena dejarlo escrito porque la forma del fallo se va a repetir. `/v1/auth/register`
insertaba la fila de `account` y nada más. Una cuenta así hace login, abre el socket y **rebota con
"cuenta sin nave"**: el juego no arranca.

En desarrollo no se ve nunca. Las dos cuentas de dev nacen por `Seeder`, que sí crea nave, estado en
el mapa, cartera y equipo — o sea que la puerta por la que entran los testers era justo la única que
nadie había cruzado. El equipo inicial vive ahora en `Seeder.DotarPilotoAsync` y lo llaman **las dos
puertas**, en una sola transacción: una cuenta a medias es peor que ninguna, porque el usuario ya no
puede registrarse con ese nombre y tampoco puede jugar.

### Registro abierto

Lo controla `server_setting.registration_open` (`1` = abierto), no un despliegue. Cerrarlo es un
`UPDATE`, sin reiniciar nada. Hoy está **abierto**: cualquiera que dé con el dominio entra.
