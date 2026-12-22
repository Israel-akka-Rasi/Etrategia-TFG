# Arena de enfrentamientos (fase A)

## Qué cambia

Cada partida puede tener de 2 a 4 bandos, y cada uno lo controla un agente de aprendizaje o la IA programada. La configuración se pasa al arrancar el juego. Sin configuración, todo funciona **exactamente igual que en v9**: el mismo mapa, las mismas observaciones, la misma recompensa y los mismos scripts de entrenamiento.

| Script | Cambio |
|---|---|
| `Partida/ConfigArena.cs` (nuevo) | Lee `-bandos agente,ia,...`, `-etiquetas`, `-salidaArena` y `-recompensaEmpate` de la línea de comandos |
| `Partida/ConfiguracionArena.cs` (nuevo) | Lo mismo, desde el Inspector, para probar en el editor |
| `Nucleo/ColorEquipo.cs` (nuevo) | Tiñe unidades, castillos y edificios con el color de su bando (azul, rojo, verde, amarillo) |
| `Partida/AreaPartida.cs` | Crea un agente por cada bando "agente" clonando el objeto `EntornoRL` del prefab, con su equipo y su Team Id |
| `Partida/GestorPartida.cs` | Eliminación de bandos, el último en pie gana; cierra los episodios de todos los agentes a la vez; escribe una línea `ARENA` por partida y, si se pide, una fila en el CSV |
| `Entrenamiento/EntornoRL.cs` | El enemigo es el castillo rival más cercano que sigue vivo (22 observaciones, sin cambios); el daño se mide sobre todos los rivales; la ruina elimina al bando; el empate puede valer 0 |
| `Entrenamiento/AgenteRTS.cs` | El fin de partida lo coordina el gestor (`CerrarPartida` / `EmpezarPartida`) |
| `Mapa/GeneradorTablero.cs` | Una base por bando: prefab azul si la controla un agente y rojo (con IA) si la controla la IA |
| `Nucleo/BaseMilitar.cs`, `SpawnUtils.cs`, `EdificioReclutamiento.cs` | Cada unidad nace con el equipo de su castillo |
| `Nucleo/Combate.cs` | Ignora los castillos de los bandos eliminados |
| `IA/IAEnemiga.cs` | `Detener()`, para cuando su bando queda eliminado |
| `arena/*.py` (nuevo) | Árbitro del torneo, jugadores (PPO .onnx, DQN .pt, aleatorio) y tablas |

## Instalación

1. **Guarda el estado actual en Git.** Haz un commit de todo y crea la rama `torneo`.
2. **Copia los archivos:** la carpeta `Assets/Scripts` sobre la tuya (acepta reemplazar) y la carpeta `arena` en la raíz del proyecto (junto a `DQN_rts.py`).
3. **Abre Unity** y espera a que compile. Si sale algún error en rojo, copia el mensaje completo.
4. **Instala onnxruntime** en el entorno virtual, para que Python pueda ejecutar los modelos de PPO:
   ```
   .\venv-mlagents\Scripts\activate
   pip install onnxruntime
   ```

## Pruebas en el editor (en este orden)

1. **Regresión.** Sin añadir nada, pon el modelo de PPO v9 en el agente, como en la demo, y dale a Play. Debe jugar y ganar como siempre.
2. **Agente contra agente.** Añade el componente `ConfiguracionArena` a cualquier objeto de la escena (por ejemplo, el del `GameManager`) con *Bandos* `agente,agente`.
   - En la consola debe aparecer `AreaPartida: 2 agente(s) preparados`.
   - Dos castillos con aventureros, uno de ellos teñido de rojo.
   - Con el modelo en *Inference Only*, juega PPO contra PPO. En *Default*, sin Python, los dos eligen al azar entre las acciones válidas.
   - Al acabar cada partida aparece una línea `ARENA | partida ... | ganador ...`.
3. **Todos contra todos.** Pon *Bandos* `agente,ia,ia`: tres castillos. Cuando cae uno debe salir `ARENA eliminado equipo ...`, sus unidades desaparecen y la partida sigue entre los otros dos.
4. **Quita `ConfiguracionArena`** (o desmarca *Aplicar En Editor*) antes de compilar el ejecutable.

## El árbitro (versión definitiva)

Para probarlo rápido, con 4 partidas por enfrentamiento, en la carpeta `arena_prueba`:
```
python arena/arena.py --formato 1v1 --prueba --workers 1
```

Para el torneo, en la carpeta `arena_resultados`:
```
python arena/arena.py --formato 1v1 --workers 2
python arena/arena.py --formato 1vN --protagonistas PPO_s2,nDQN_s1 --workers 2
python arena/arena.py --formato todos --jugadores 4 --workers 2
```

### Protocolo fijo (igualdad de condiciones)

Todas las partidas se juegan con las mismas condiciones, que el árbitro guarda en `arena_resultados/protocolo.json` la primera vez:

- velocidad x20 y 300 fotogramas por segundo, como en el entrenamiento;
- 20 partidas por lado en el 1 contra 1, y 12 por posición en el 1 contra varios y en el todos contra todos;
- PPO muestrea de su política y DQN juega con épsilon 0,05;
- la huella del juego compilado (scripts, escenas y prefabs) y la de cada modelo.

Si algo de eso cambia, el árbitro **se niega a mezclar resultados** y explica por qué:

- **Si se añaden participantes nuevos** a `arena/participantes.yaml`, solo se juegan los enfrentamientos que faltan.
- **Si se recompila el juego sin cambiar nada**, hay que añadir `--aceptar-ejecutable`.
- **Si se cambia el modelo de un participante**, hay que darle otro nombre.

Las tablas cuentan exactamente las mismas partidas de cada enfrentamiento.

### Formatos

| Formato | Qué hace |
|---|---|
| **1v1** | Todos contra todos, cada pareja en los dos lados del mapa |
| **1vN** | Cada protagonista contra 2 copias de cada rival (`--copias`), rotando de posición |
| **todos** | Partidas de 3-4 jugadores, **uno por familia**: PPO_s1 y PPO_s2 nunca coinciden |

La familia se deduce del nombre: es lo que va antes de `_s<semilla>`.

### Resultados

- `arena_resultados/tablas.md`: matriz, ranking Elo, resumen por familia y tablas de 1 contra varios y de todos contra todos.
- `matriz_1v1.png`: el mapa de calor.
- `ranking_*.csv`: los datos de las tablas.
- `<formato>/*.csv`: una fila por partida.
- Si se corta: relanza el mismo comando y continúa.
- `--solo-planificar` muestra la lista de enfrentamientos sin jugarlos.
