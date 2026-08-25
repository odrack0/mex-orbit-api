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
