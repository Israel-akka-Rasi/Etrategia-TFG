"""
ARENA DEL TORNEO (TFG) — versión definitiva
===========================================
Enfrenta entre sí a los agentes entrenados y a la IA programada en el MISMO
ejecutable de Unity que los entrenamientos y guarda una fila por partida.

PROTOCOLO FIJO (igualdad de condiciones)
  Todas las partidas de una carpeta de resultados se juegan con las mismas
  condiciones, que se anotan en <salida>/protocolo.json la primera vez:
    - velocidad x20 y 300 fotogramas por segundo de captura (como al entrenar),
    - mismas partidas por enfrentamiento en cada formato (PARTIDAS, abajo),
    - mismas reglas de decisión: PPO/SAC muestrean de su política; DQN elige
      la mejor acción con un 5 % de acciones al azar (Mnih et al., 2015),
    - el mismo juego compilado (huella del Assembly-CSharp.dll del ejecutable),
    - el mismo modelo para cada participante (huella de su archivo).
  Si al relanzar algo de eso ha cambiado, el árbitro se niega a mezclar
  resultados y lo explica. Los participantes NUEVOS sí se pueden añadir: solo
  se juegan los enfrentamientos que faltan. Las tablas cuentan exactamente
  PARTIDAS[formato] partidas de cada enfrentamiento.

FORMATOS
  1v1    Todos contra todos por parejas, en los dos lados del mapa.
  1vN    Cada protagonista contra N copias de cada rival (por defecto 2), con
         el protagonista rotando por todas las posiciones.
  todos  Partidas de 3-4 jugadores de familias distintas (PPO_s1 y PPO_s2
         nunca coinciden), rotando las posiciones.
  La familia es lo que va antes de "_s<semilla>" en el nombre (PPO_s2 -> PPO).

USO (desde la carpeta del proyecto, con el entorno virtual activado)
  python arena/arena.py --formato 1v1 --workers 2
  python arena/arena.py --formato 1vN --protagonistas PPO_s2,nDQN_s1 --workers 2
  python arena/arena.py --formato todos --jugadores 4 --workers 2
  python arena/arena.py --formato 1v1 --solo-planificar      (lista sin jugar)
  python arena/arena.py --formato 1v1 --prueba               (4 partidas, en arena_prueba)
  python arena/tabla_torneo.py arena_resultados              (rehace las tablas)
Se puede interrumpir y relanzar: lo ya jugado se conserva.
"""
import argparse
import ctypes
import hashlib
import itertools
import json
import os
import queue
import random
import re
import sys
import threading
import time
import zlib

import numpy as np
import yaml

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from jugadores import crear_jugador  # noqa: E402

# ---------------------------------------------------------------------------
# PROTOCOLO (no cambiar una vez empezado el torneo)
# ---------------------------------------------------------------------------
VERSION_PROTOCOLO = 1
TIME_SCALE = 20.0
CAPTURE_FRAME_RATE = 300
PARTIDAS = {"1v1": 20, "1vN": 12, "todos": 12}   # por enfrentamiento (y por posición)
EPSILON_DQN = 0.05
PPO_DETERMINISTA = False


# ---------------------------------------------------------------------------
# Argumentos
# ---------------------------------------------------------------------------
def leer_argumentos(argv=None):
    p = argparse.ArgumentParser(description="Arena de enfrentamientos entre agentes del RTS")
    p.add_argument("--env", default="Builds/Entrenamiento/Estrategia-TFG")
    p.add_argument("--participantes", default=os.path.join(os.path.dirname(os.path.abspath(__file__)),
                                                            "participantes.yaml"))
    p.add_argument("--incluir", default="", help="solo estos participantes (nombres separados por comas)")
    p.add_argument("--formato", choices=["1v1", "1vN", "todos"], default="1v1")

    p.add_argument("--protagonistas", default="", help="1vN: quiénes juegan solos (por defecto, todos los agentes)")
    p.add_argument("--rivales", default="", help="1vN: contra quiénes (por defecto, todos los demás, IA incluida)")
    p.add_argument("--copias", type=int, default=2, help="1vN: copias del rival en cada partida (1-3)")
    p.add_argument("--jugadores", type=int, default=4, help="todos: jugadores por partida (3 o 4)")
    p.add_argument("--max-combinaciones", type=int, default=0,
                   help="todos: máximo de grupos distintos (0 = todos los posibles)")

    p.add_argument("--workers", type=int, default=2, help="ejecutables en paralelo")
    p.add_argument("--base-port", type=int, default=5100)
    p.add_argument("--timeout-minutos", type=float, default=40.0, help="tiempo máximo por enfrentamiento")
    p.add_argument("--salida", default=None, help="carpeta de resultados (por defecto arena_resultados)")
    p.add_argument("--solo-planificar", action="store_true")
    p.add_argument("--prueba", action="store_true", help="4 partidas por enfrentamiento en la carpeta arena_prueba")
    p.add_argument("--aceptar-ejecutable", action="store_true",
                   help="acepta un ejecutable recompilado SIN cambios en el juego (actualiza su huella)")
    args = p.parse_args(argv)

    args.partidas = 4 if args.prueba else PARTIDAS[args.formato]
    if args.salida is None:
        args.salida = "arena_prueba" if args.prueba else "arena_resultados"
    return args


def mantener_despierto():
    """Evita que Windows suspenda el equipo durante el torneo."""
    if os.name == "nt":
        try:
            ctypes.windll.kernel32.SetThreadExecutionState(0x80000000 | 0x00000001)
        except Exception:
            pass


# ---------------------------------------------------------------------------
# Participantes
# ---------------------------------------------------------------------------
def familia(nombre):
    m = re.match(r"(.+?)_s\d+$", nombre)
    return m.group(1) if m else nombre


def cargar_participantes(ruta, incluir=""):
    with open(ruta, encoding="utf-8") as f:
        datos = yaml.safe_load(f)
    lista = datos["participantes"]
    nombres = [d["nombre"] for d in lista]
    for n in nombres:
        if not re.fullmatch(r"[A-Za-z0-9_\-]+", n):
            sys.exit(f"Nombre de participante no válido: '{n}' (solo letras, números, _ y -)")
    if len(set(nombres)) != len(nombres):
        sys.exit("Hay nombres de participantes repetidos")
    if incluir:
        elegidos = [n.strip() for n in incluir.split(",") if n.strip()]
        desconocidos = [n for n in elegidos if n not in nombres]
        if desconocidos:
            sys.exit(f"Participantes desconocidos en --incluir: {desconocidos}")
        lista = [d for d in lista if d["nombre"] in elegidos]

    # El protocolo manda sobre el archivo: misma regla de decisión para todos
    for d in lista:
        tipo = d["tipo"].lower()
        if tipo in ("dqn", "ddqn", "ndqn"):
            if d.get("epsilon", EPSILON_DQN) != EPSILON_DQN:
                print(f"Aviso: {d['nombre']} pide epsilon {d['epsilon']}; el protocolo usa {EPSILON_DQN}")
            d["epsilon"] = EPSILON_DQN
        if tipo in ("ppo", "sac", "onnx"):
            if d.get("determinista", PPO_DETERMINISTA) != PPO_DETERMINISTA:
                print(f"Aviso: {d['nombre']} pide determinista={d['determinista']}; el protocolo usa {PPO_DETERMINISTA}")
            d["determinista"] = PPO_DETERMINISTA
    return {d["nombre"]: d for d in lista}


def es_ia(participantes, nombre):
    return participantes[nombre]["tipo"].lower() == "ia"


def huella_juego(env):
    """Huella del juego compilado: el código (Assembly-CSharp.dll) y los datos
    de escenas y prefabs (costes, estadísticas, pesos...), que viven en los
    archivos de primer nivel de la carpeta _Data."""
    carpeta = os.path.join(os.path.dirname(env) or ".", os.path.basename(env) + "_Data")
    archivos = [os.path.join(carpeta, "Managed", "Assembly-CSharp.dll")]
    if os.path.isdir(carpeta):
        for nombre in sorted(os.listdir(carpeta)):
            ruta = os.path.join(carpeta, nombre)
            if os.path.isfile(ruta) and (nombre.startswith("level") or nombre.endswith((".assets", ".resource"))
                                         or nombre == "globalgamemanagers"):
                archivos.append(ruta)
    if not os.path.exists(archivos[0]):
        return None, carpeta
    h = hashlib.md5()
    for ruta in archivos:
        h.update(os.path.basename(ruta).encode("utf-8"))
        h.update((huella(ruta) or "").encode("utf-8"))
    return h.hexdigest(), carpeta


def huella(ruta):
    if not ruta or not os.path.exists(ruta):
        return None
    h = hashlib.md5()
    with open(ruta, "rb") as f:
        for bloque in iter(lambda: f.read(1 << 20), b""):
            h.update(bloque)
    return h.hexdigest()


# ---------------------------------------------------------------------------
# Protocolo congelado por carpeta de resultados
# ---------------------------------------------------------------------------
def comprobar_protocolo(args, participantes, carpeta_proyecto):
    ruta = os.path.join(args.salida, "protocolo.json")
    huella_ejecutable, carpeta_datos = huella_juego(args.env)
    actual = {
        "version": VERSION_PROTOCOLO,
        "time_scale": TIME_SCALE,
        "capture_frame_rate": CAPTURE_FRAME_RATE,
        "partidas": PARTIDAS if not args.prueba else {k: 4 for k in PARTIDAS},
        "epsilon_dqn": EPSILON_DQN,
        "ppo_determinista": PPO_DETERMINISTA,
        "ejecutable": huella_ejecutable,
        "participantes": {},
    }
    for n, d in participantes.items():
        modelo = d.get("modelo")
        ruta_modelo = os.path.join(carpeta_proyecto, modelo) if modelo else None
        if modelo and not os.path.exists(ruta_modelo):
            sys.exit(f"No encuentro el modelo de {n}: {ruta_modelo}")
        actual["participantes"][n] = {"tipo": d["tipo"], "modelo": modelo, "huella": huella(ruta_modelo)}

    if actual["ejecutable"] is None:
        print(f"Aviso: no encuentro el juego compilado en {carpeta_datos}; no puedo comprobar que no haya cambiado.")

    os.makedirs(args.salida, exist_ok=True)
    if not os.path.exists(ruta):
        with open(ruta, "w", encoding="utf-8") as f:
            json.dump(actual, f, indent=2, ensure_ascii=False)
        print(f"Protocolo anotado en {ruta}")
        return

    with open(ruta, encoding="utf-8") as f:
        guardado = json.load(f)

    problemas = []
    for clave in ("version", "time_scale", "capture_frame_rate", "partidas", "epsilon_dqn", "ppo_determinista"):
        if guardado.get(clave) != actual[clave]:
            problemas.append(f"{clave}: antes {guardado.get(clave)}, ahora {actual[clave]}")

    if guardado.get("ejecutable") and actual["ejecutable"] and guardado["ejecutable"] != actual["ejecutable"]:
        if args.aceptar_ejecutable:
            print("Aviso: ejecutable recompilado aceptado (--aceptar-ejecutable). "
                  "Úsalo solo si el juego no ha cambiado.")
            guardado["ejecutable"] = actual["ejecutable"]
        else:
            problemas.append("el ejecutable del juego ha cambiado desde que empezó el torneo. Si has cambiado "
                             "reglas, scripts del juego o el prefab, los resultados no son comparables: usa otra "
                             "--salida. Si solo has recompilado sin cambios, añade --aceptar-ejecutable")

    for n, info in actual["participantes"].items():
        antes = guardado["participantes"].get(n)
        if antes is None:
            guardado["participantes"][n] = info  # participante nuevo
        elif antes["huella"] != info["huella"] or antes["tipo"] != info["tipo"]:
            problemas.append(f"el participante {n} ha cambiado de modelo; ponle otro nombre (p. ej. {n}b)")

    if problemas:
        sys.exit("No se pueden mezclar resultados en " + args.salida + ":\n  - " + "\n  - ".join(problemas))

    with open(ruta, "w", encoding="utf-8") as f:
        json.dump(guardado, f, indent=2, ensure_ascii=False)


# ---------------------------------------------------------------------------
# Planificación
# ---------------------------------------------------------------------------
def lista_nombres(texto, participantes, defecto):
    if not texto:
        return defecto
    nombres = [n.strip() for n in texto.split(",") if n.strip()]
    for n in nombres:
        if n not in participantes:
            sys.exit(f"Participante desconocido: {n}")
    return nombres


def planificar(args, participantes):
    """Lista de enfrentamientos: cada uno es la lista de jugadores por bando."""
    nombres = list(participantes)
    agentes = [n for n in nombres if not es_ia(participantes, n)]
    planes = []

    if args.formato == "1v1":
        for a, b in itertools.permutations(nombres, 2):
            if es_ia(participantes, a) and es_ia(participantes, b):
                continue
            planes.append([a, b])

    elif args.formato == "1vN":
        copias = max(1, min(3, args.copias))
        protas = lista_nombres(args.protagonistas, participantes, agentes)
        rivales = lista_nombres(args.rivales, participantes, nombres)
        for p in protas:
            if es_ia(participantes, p):
                continue
            for r in rivales:
                if r == p:
                    continue
                for pos in range(copias + 1):
                    asientos = [r] * copias
                    asientos.insert(pos, p)
                    planes.append(asientos)

    else:  # todos
        k = max(3, min(4, args.jugadores))
        grupos = []
        for g in itertools.combinations(nombres, k):
            if len({familia(n) for n in g}) < k:
                continue  # dos semillas de la misma familia
            if all(es_ia(participantes, n) for n in g):
                continue
            grupos.append(list(g))
        if args.max_combinaciones and len(grupos) > args.max_combinaciones:
            grupos = random.Random(1).sample(grupos, args.max_combinaciones)
        for g in grupos:
            for r in range(k):
                planes.append(g[r:] + g[:r])

    # El identificador depende solo de quién juega y en qué posición: al añadir
    # participantes, lo ya jugado conserva su CSV y solo se juega lo que falta.
    trabajos, vistos = [], set()
    for plan in planes:
        ident = f"{args.formato}_" + "_vs_".join(plan)
        if ident not in vistos:
            vistos.add(ident)
            trabajos.append({"id": ident, "jugadores": plan})
    return trabajos


def partidas_registradas(ruta_csv):
    if not os.path.exists(ruta_csv):
        return 0
    with open(ruta_csv, encoding="utf-8-sig") as f:
        return max(0, sum(1 for linea in f if linea.strip()) - 1)


# ---------------------------------------------------------------------------
# Un enfrentamiento
# ---------------------------------------------------------------------------
def jugar(trabajo, worker, args, participantes, carpeta_proyecto, imprimir):
    from mlagents_envs.environment import UnityEnvironment
    from mlagents_envs.base_env import ActionTuple
    from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
    from mlagents_envs.side_channel.stats_side_channel import StatsSideChannel

    carpeta = os.path.join(args.salida, args.formato)
    ruta_csv = os.path.abspath(os.path.join(carpeta, trabajo["id"] + ".csv"))
    ya = partidas_registradas(ruta_csv)
    if ya >= args.partidas:
        imprimir(f"  [w{worker}] {trabajo['id']}: ya tiene {ya} partidas, lo salto")
        return

    nombres = trabajo["jugadores"]
    bandos = ["ia" if es_ia(participantes, n) else "agente" for n in nombres]

    # Semilla fija por enfrentamiento: el mismo enfrentamiento se juega igual
    # aunque cambie el orden o el número de ejecutables en paralelo
    semilla = zlib.crc32(trabajo["id"].encode("utf-8")) % 100000

    jugadores = {}
    for equipo, (nombre, bando) in enumerate(zip(nombres, bandos)):
        if bando == "agente":
            jugadores[equipo] = crear_jugador(participantes[nombre], carpeta_proyecto,
                                              semilla=semilla * 10 + equipo)

    motor = EngineConfigurationChannel()
    carpeta_logs = os.path.abspath(os.path.join(args.salida, "logs", trabajo["id"]))
    os.makedirs(carpeta_logs, exist_ok=True)
    extra = ["-bandos", ",".join(bandos), "-etiquetas", ",".join(nombres), "-salidaArena", ruta_csv]

    env = UnityEnvironment(file_name=args.env, worker_id=worker, base_port=args.base_port,
                           seed=semilla, no_graphics=True,
                           side_channels=[motor, StatsSideChannel()], timeout_wait=180,
                           additional_args=extra, log_folder=carpeta_logs)
    try:
        motor.set_configuration_parameters(time_scale=TIME_SCALE, capture_frame_rate=CAPTURE_FRAME_RATE)
        env.reset()

        # Comportamiento de cada bando de agente: "AgenteRTS?team=k"
        equipo_de = {}
        for nombre_comp in env.behavior_specs:
            m = re.search(r"team=(\d+)", nombre_comp)
            equipo_de[nombre_comp] = int(m.group(1)) if m else 0
        faltan = set(jugadores) - set(equipo_de.values())
        if faltan:
            raise RuntimeError(f"Unity no ha creado agentes para los bandos {sorted(faltan)} "
                               f"(comportamientos: {list(env.behavior_specs)}). Lo más probable es que el "
                               f"ejecutable sea anterior a los scripts de la arena: vuelve a compilarlo.")
        principal = min(equipo_de, key=equipo_de.get)  # cuenta las partidas terminadas

        objetivo = args.partidas - ya
        hechas = 0
        inicio = time.time()
        while hechas < objetivo:
            for nombre_comp, equipo in equipo_de.items():
                decision, terminal = env.get_steps(nombre_comp)
                if nombre_comp == principal and len(terminal) > 0:
                    hechas += len(terminal)
                    imprimir(f"  [w{worker}] {trabajo['id']}: {min(hechas, objetivo) + ya}/{args.partidas}")
                if len(decision) == 0:
                    continue
                obs = decision.obs[0]
                if decision.action_mask is not None:
                    validas = ~decision.action_mask[0].astype(bool)
                else:
                    validas = np.ones((len(decision), 20), bool)
                acciones = jugadores[equipo].elegir(obs, validas)
                env.set_actions(nombre_comp, ActionTuple(discrete=acciones.reshape(-1, 1).astype(np.int32)))
            env.step()

            if time.time() - inicio > args.timeout_minutos * 60:
                imprimir(f"  [w{worker}] {trabajo['id']}: tiempo máximo agotado con {hechas} partidas")
                break
    finally:
        env.close()


# ---------------------------------------------------------------------------
# Principal
# ---------------------------------------------------------------------------
def main(argv=None):
    args = leer_argumentos(argv)
    participantes = cargar_participantes(args.participantes, args.incluir)
    carpeta_proyecto = os.getcwd()
    trabajos = planificar(args, participantes)

    print(f"Formato {args.formato}: {len(participantes)} participantes, {len(trabajos)} enfrentamientos "
          f"x {args.partidas} partidas (carpeta {args.salida})", flush=True)
    if args.solo_planificar:
        for t in trabajos:
            print("  " + t["id"])
        return

    comprobar_protocolo(args, participantes, carpeta_proyecto)
    os.makedirs(os.path.join(args.salida, args.formato), exist_ok=True)
    mantener_despierto()

    cola = queue.Queue()
    for t in trabajos:
        cola.put(t)
    cerrojo = threading.Lock()

    def imprimir(texto):
        with cerrojo:
            print(texto, flush=True)

    errores = []

    def trabajador(worker):
        while True:
            try:
                t = cola.get_nowait()
            except queue.Empty:
                return
            imprimir(f"[w{worker}] Empieza {t['id']}")
            try:
                jugar(t, worker, args, participantes, carpeta_proyecto, imprimir)
            except Exception as e:  # un enfrentamiento roto no para el torneo
                errores.append((t["id"], repr(e)))
                imprimir(f"[w{worker}] ERROR en {t['id']}: {e!r}")

    hilos = [threading.Thread(target=trabajador, args=(w,)) for w in range(args.workers)]
    for h in hilos:
        h.start()
        time.sleep(5)  # escalonar el arranque de los ejecutables
    for h in hilos:
        h.join()

    if errores:
        print(f"\n{len(errores)} enfrentamientos con error (vuelve a lanzar el mismo comando para reintentarlos):")
        for ident, e in errores:
            print(f"  {ident}: {e}")

    import tabla_torneo
    tabla_torneo.generar(args.salida)


if __name__ == "__main__":
    main()
