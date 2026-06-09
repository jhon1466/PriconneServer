# PriconneServer

Servidor privado (emulador) **sandbox** de **Princess Connect! Re:Dive** (DMM/JP) escrito en **.NET 10** (ASP.NET Core minimal API), pensado para jugar en local con el cliente real de Windows (IL2CPP + BepInEx).

> ⚠️ **Aviso legal**: proyecto educativo / de ingeniería inversa. No incluye datos del juego ni assets de Cygames; debes obtenerlos de tu propia copia. Úsalo solo con tu cuenta y bajo tu responsabilidad. No afiliado a Cygames.

---

## ¿Qué hace?

- El cliente real de PCR se conecta a **tu servidor local** en vez de al oficial.
- Mantiene una **cuenta persistente** (oro, jewels, stamina, personajes, inventario...) en una base de datos local.
- Implementa **economía y progresión reales** usando los datos maestros del juego: quests, gacha, tienda, presentes, misiones, mejoras de personaje, etc.
- Incluye un **panel web** (`/admin`) para editar tu cuenta.
- Funciona **sin DMM Game Player**.

## Cómo funciona (arquitectura)

```
Cliente PCR (IL2CPP)
  └─ Plugin BepInEx (PriconneClientPlugin)
        ├─ redirige UnityWebRequest.url  →  http://127.0.0.1:5080
        └─ bypassea el cifrado nativo (coneshell): envía/recibe JSON plano
                                  │  (cuerpo = base64(JSON))
                                  ▼
        Servidor .NET (PriconneServer)
          ├─ master.db   (datos del juego, solo lectura)   ← lo generas tú
          ├─ seed/*.json (plantillas de respuesta)          ← las capturas tú
          └─ users.db    (tu cuenta, estado persistente)
```

El protocolo real va cifrado (lib nativa *coneshell*) sobre MessagePack/base64. El plugin **bypassea** el cifrado, así que el servidor solo trabaja con **JSON** — no necesita replicar la criptografía.

---

## Requisitos

- **.NET 10 SDK**
- **Python 3** (para los scripts de `tools/`)
- Cliente de **PCR para Windows (DMM)** con **BepInEx 6 (IL2CPP)** ya instalado
- Tu propio dump de la base de datos del juego (CSV/JSON legibles)

## Compilar

```bash
# Servidor
dotnet build src/PriconneServer/PriconneServer.csproj -c Release

# Plugin del cliente (ajusta GameDir a la carpeta de tu juego)
dotnet build src/PriconneClientPlugin/PriconneClientPlugin.csproj -c Release -p:GameDir="C:\ruta\a\tu\priconner"
```

## Puesta en marcha

1. **Genera `master.db`** desde tu dump legible de la base de datos del juego:
   ```bash
   python tools/build_master_db.py        # lee resources/JP/.../csv -> master.db
   ```
2. **Captura las respuestas (seeds)** de tu cuenta:
   - Pon el plugin en modo oficial (`Enabled = false` en su `.cfg`), juega/navega online.
   - El plugin vuelca `priconne_capture/clean_seeds/*.json`.
   - Cópialos a `src/PriconneServer/seed/`.
3. **Despliega el plugin**: copia `PriconneClientPlugin.dll` a `…/priconner/BepInEx/plugins/` y pon `Enabled = true`.
4. **Arranca el servidor** (escucha en `http://0.0.0.0:5080` por defecto):
   ```bash
   dotnet run --project src/PriconneServer
   ```
5. **Lanza el juego** (directamente el `.exe`, sin DMM). En Windows puedes usar `PriconneLauncher.bat` (ajusta las rutas).

> El primer arranque siembra tu cuenta en `users.db` desde la seed `load/index`.

## Panel de administración

Con el servidor corriendo, abre **http://localhost:5080/admin**: editar nombre, nivel, oro, jewels, stamina, unidad favorita y maximizar inventario. Los cambios persisten.

---

## Funciones (economía/progresión persistente)

- **Quests**: consumo de stamina y recompensas/oro reales (drops de oleadas), progreso y estrellas, *daily reset*.
- **Gacha**: tasas reales (≈2.5% 3★ / 18% 2★ / 79.5% 1★), gasto de jewels, puntos (Pt) e intercambio.
- **Tienda**: compra de items, descuento de moneda, recuerda lo agotado.
- **Presentes**, **misiones** y **misiones diarias**: entregan recompensas y se marcan como reclamadas.
- **Mejora de personajes**: nivel/exp, rank (promotion), equipo (+ enhancement), skills y talentos de Princess Knight — con valores reales de `master.db`.
- **Batallas** (arena, dungeon, mirage, byway…): aplicación de recompensas.
- **Recargar stamina** con jewels, **decks/parties**, **caravan** (posición + monedas, aproximado).

## Limitaciones conocidas

- **Personajes que la cuenta nunca tuvo**: no se pueden añadir. El cliente nativo se cuelga al construir el *home* con unidades que no obtuviste legítimamente (muro del lado del cliente, no del servidor).
- Algunos minijuegos complejos (p. ej. **caravan**) están **aproximados** (faltan datos de la temporada en dumps antiguos).
- No es un clon 1:1 del servidor oficial: es un **sandbox** que persiste tu cuenta y la mayoría de los bucles de juego.

## Estructura

```
src/PriconneServer/        servidor .NET (lógica de endpoints, economía, persistencia)
src/PriconneClientPlugin/  plugin BepInEx (redirect + bypass coneshell + captura)
tools/                     scripts Python (build_master_db, import_seeds, deobfuscate…)
PriconneLauncher.bat       arranca servidor + juego (Windows)
```

## Licencia

Código bajo MIT (ver `LICENSE`). Los datos y assets del juego pertenecen a Cygames y **no** se distribuyen aquí.
