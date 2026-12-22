"""
TABLAS DEL TORNEO
=================
Lee los CSV que escribe Unity durante la arena (una fila por partida) y genera:

  1v1    Matriz de enfrentamientos (puntuación de cada fila contra cada
         columna: victoria 1, empate 0,5, derrota 0), ranking Elo calculado con
         el modelo de Bradley-Terry e intervalos de confianza por bootstrap.
  1vN    Resultado de cada protagonista jugando solo contra varios rivales.
  todos  Posición media, porcentaje de victorias y Elo por pares (quién
         sobrevivió a quién) en las partidas de 3-4 jugadores.

Uso:  python arena/tabla_torneo.py [carpeta_resultados]
Salida en la misma carpeta: tabla_<formato>.md, ranking_<formato>.csv,
matriz_1v1.csv y, si está instalado matplotlib, matriz_1v1.png.
"""
import csv
import glob
import math
import os
import re
import sys
from collections import defaultdict

import numpy as np


# ---------------------------------------------------------------------------
# Lectura
# ---------------------------------------------------------------------------
def leer_partidas(carpeta_formato, limite=None):
    """Lee las partidas de cada CSV. Con 'limite', solo las primeras de cada
    enfrentamiento: las cuatro áreas del ejecutable juegan a la vez y a veces
    terminan alguna partida de más; así todos cuentan exactamente las mismas."""
    partidas = []
    for ruta in sorted(glob.glob(os.path.join(carpeta_formato, "*.csv"))):
        with open(ruta, encoding="utf-8-sig", newline="") as f:
            for i, fila in enumerate(csv.DictReader(f, delimiter=";")):
                if limite is not None and i >= limite:
                    break
                try:
                    etiquetas = fila["etiquetas"].split(",")
                    ganador = int(fila["ganador"])
                    eliminados = []
                    for trozo in fila["eliminados"].split("|"):
                        if not trozo:
                            continue
                        equipo, resto = trozo.split("@", 1)
                        tiempo, motivo = resto.split(":", 1)
                        eliminados.append((int(equipo), float(tiempo), motivo))
                    partidas.append({
                        "etiquetas": etiquetas,
                        "ganador": ganador,
                        "eliminados": eliminados,
                        "duracion": float(fila["duracion"]),
                        "archivo": os.path.basename(ruta),
                    })
                except (KeyError, ValueError):
                    continue  # fila incompleta (p. ej. el ejecutable se cerró a medias)
    return partidas


def posiciones(partida):
    """Posición final de cada bando (1 = ganador). Los supervivientes de un
    empate comparten la mejor posición (media de los puestos empatados)."""
    n = len(partida["etiquetas"])
    orden_caida = [e for e, _, _ in partida["eliminados"]]
    puesto = {}
    # El primero en caer queda último
    for i, equipo in enumerate(orden_caida):
        puesto[equipo] = n - i
    vivos = [k for k in range(n) if k not in puesto]
    if partida["ganador"] >= 0:
        for k in vivos:
            puesto[k] = 1 if k == partida["ganador"] else 2  # no debería haber más vivos
    else:
        media = (1 + len(vivos)) / 2.0
        for k in vivos:
            puesto[k] = media
    return puesto


def encuentros_por_pares(partidas):
    """Cada partida se descompone en enfrentamientos por pares: (a, b, puntos de a).
    En 1v1 es la propia partida; en todos contra todos, quién quedó por delante."""
    pares = []
    for p in partidas:
        puesto = posiciones(p)
        n = len(p["etiquetas"])
        for i in range(n):
            for j in range(i + 1, n):
                a, b = p["etiquetas"][i], p["etiquetas"][j]
                if a == b:
                    continue
                if puesto[i] < puesto[j]:
                    s = 1.0
                elif puesto[i] > puesto[j]:
                    s = 0.0
                else:
                    s = 0.5
                pares.append((a, b, s))
    return pares


# ---------------------------------------------------------------------------
# Bradley-Terry (Elo) con empates como medio punto
# ---------------------------------------------------------------------------
def bradley_terry(pares, nombres, iteraciones=2000):
    """Fuerzas por máxima verosimilitud (algoritmo MM de Hunter, 2004). Cada
    jugador juega además una partida ficticia de medio punto contra un rival de
    fuerza 1: evita fuerzas infinitas cuando alguien lo gana o lo pierde todo."""
    idx = {n: i for i, n in enumerate(nombres)}
    k = len(nombres)
    victorias = np.full(k, 0.5)              # medio punto contra el ficticio
    partidas = np.zeros((k, k))
    for a, b, s in pares:
        i, j = idx[a], idx[b]
        victorias[i] += s
        victorias[j] += 1 - s
        partidas[i, j] += 1
        partidas[j, i] += 1

    fuerza = np.ones(k)
    for _ in range(iteraciones):
        denom = (partidas / (fuerza[:, None] + fuerza[None, :])).sum(axis=1) + 1.0 / (fuerza + 1.0)
        nueva = victorias / denom
        nueva /= np.exp(np.mean(np.log(nueva)))  # escala libre: media geométrica 1
        if np.max(np.abs(nueva - fuerza)) < 1e-10:
            fuerza = nueva
            break
        fuerza = nueva
    elo = 400 * np.log10(fuerza)
    return elo - elo.mean() + 1500


def elo_con_intervalos(pares, nombres, repeticiones=300, semilla=0):
    elo = bradley_terry(pares, nombres)
    rng = np.random.default_rng(semilla)
    muestras = []
    n = len(pares)
    if n > 0:
        for _ in range(repeticiones):
            idx = rng.integers(0, n, n)
            muestras.append(bradley_terry([pares[i] for i in idx], nombres, iteraciones=500))
    if muestras:
        m = np.array(muestras)
        bajo, alto = np.percentile(m, 2.5, axis=0), np.percentile(m, 97.5, axis=0)
    else:
        bajo = alto = elo
    return elo, bajo, alto


# ---------------------------------------------------------------------------
# Tablas
# ---------------------------------------------------------------------------
def pct(x):
    return f"{100 * x:.0f} %"


def tabla_1v1(partidas, carpeta):
    pares = encuentros_por_pares(partidas)
    nombres = sorted({e for p in partidas for e in p["etiquetas"]})
    if not nombres:
        return ""

    puntos = defaultdict(float)
    jugadas = defaultdict(int)
    vic, emp, der = defaultdict(int), defaultdict(int), defaultdict(int)
    for a, b, s in pares:
        puntos[(a, b)] += s
        puntos[(b, a)] += 1 - s
        jugadas[(a, b)] += 1
        jugadas[(b, a)] += 1
        for x, sx in ((a, s), (b, 1 - s)):
            if sx == 1:
                vic[x] += 1
            elif sx == 0:
                der[x] += 1
            else:
                emp[x] += 1

    elo, bajo, alto = elo_con_intervalos(pares, nombres)
    orden = sorted(range(len(nombres)), key=lambda i: -elo[i])
    ordenados = [nombres[i] for i in orden]

    # Ranking
    filas_rank = []
    for pos, i in enumerate(orden, 1):
        n = nombres[i]
        total = vic[n] + emp[n] + der[n]
        filas_rank.append([pos, n, round(elo[i]), round(bajo[i]), round(alto[i]), total,
                           vic[n] / total if total else 0, emp[n] / total if total else 0,
                           der[n] / total if total else 0])
    with open(os.path.join(carpeta, "ranking_1v1.csv"), "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["puesto", "jugador", "elo", "elo_ic95_bajo", "elo_ic95_alto", "partidas",
                    "victorias", "empates", "derrotas"])
        w.writerows(filas_rank)

    # Matriz (puntuación de la fila contra la columna)
    with open(os.path.join(carpeta, "matriz_1v1.csv"), "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["jugador"] + ordenados)
        for a in ordenados:
            w.writerow([a] + ["" if a == b or jugadas[(a, b)] == 0
                              else f"{puntos[(a, b)] / jugadas[(a, b)]:.3f}" for b in ordenados])

    md = ["## 1 contra 1", "",
          f"{len(partidas)} partidas. Elo de Bradley-Terry (media 1500) con intervalo de confianza del 95 % "
          "por bootstrap.", "",
          "| Puesto | Jugador | Elo [IC 95 %] | Partidas | Victorias | Empates | Derrotas |",
          "|---|---|---|---|---|---|---|"]
    for r in filas_rank:
        md.append(f"| {r[0]} | {r[1]} | {r[2]} [{r[3]}–{r[4]}] | {r[5]} | {pct(r[6])} | {pct(r[7])} | {pct(r[8])} |")

    md += ["", "Puntuación de la fila contra la columna (victoria 1, empate ½, derrota 0) y partidas jugadas:", "",
           "| | " + " | ".join(ordenados) + " |", "|---" * (len(ordenados) + 1) + "|"]
    for a in ordenados:
        celdas = []
        for b in ordenados:
            if a == b:
                celdas.append("—")
            elif jugadas[(a, b)] == 0:
                celdas.append("")
            else:
                celdas.append(f"{100 * puntos[(a, b)] / jugadas[(a, b)]:.0f} % ({jugadas[(a, b)]})")
        md.append(f"| **{a}** | " + " | ".join(celdas) + " |")

    md += ["", tabla_familias(pares)]

    dibujar_matriz(ordenados, puntos, jugadas, os.path.join(carpeta, "matriz_1v1.png"))
    return "\n".join(md)


def familia(nombre):
    """PPO_s1 -> PPO, nDQN_s3 -> nDQN, IA -> IA (lo que va antes de '_s<número>')."""
    m = re.match(r"(.+?)_s\d+$", nombre)
    return m.group(1) if m else nombre


def tabla_familias(pares):
    """Resumen por algoritmo: suma los cruces de todas las semillas de cada familia.
    Los enfrentamientos entre semillas de la misma familia no cuentan aquí."""
    puntos, jugadas = defaultdict(float), defaultdict(int)
    for a, b, s in pares:
        fa, fb = familia(a), familia(b)
        if fa == fb:
            continue
        puntos[(fa, fb)] += s
        puntos[(fb, fa)] += 1 - s
        jugadas[(fa, fb)] += 1
        jugadas[(fb, fa)] += 1
    familias = sorted({f for par in jugadas for f in par})
    if len(familias) < 2:
        return ""
    total = {f: sum(puntos[(f, g)] for g in familias if g != f) /
                max(1, sum(jugadas[(f, g)] for g in familias if g != f)) for f in familias}
    familias.sort(key=lambda f: -total[f])
    md = ["Resumen por familia (suma de todas las semillas; fila contra columna):", "",
          "| | " + " | ".join(familias) + " | Total |", "|---" * (len(familias) + 2) + "|"]
    for f in familias:
        celdas = []
        for g in familias:
            if f == g or jugadas[(f, g)] == 0:
                celdas.append("—")
            else:
                celdas.append(f"{100 * puntos[(f, g)] / jugadas[(f, g)]:.0f} % ({jugadas[(f, g)]})")
        md.append(f"| **{f}** | " + " | ".join(celdas) + f" | {100 * total[f]:.0f} % |")
    return "\n".join(md)


def tabla_multijugador(partidas, carpeta, formato, titulo):
    if not partidas:
        return ""
    stats = defaultdict(lambda: {"partidas": 0, "victorias": 0, "empates": 0, "puestos": []})
    for p in partidas:
        puesto = posiciones(p)
        for k, nombre in enumerate(p["etiquetas"]):
            s = stats[nombre]
            s["partidas"] += 1
            s["puestos"].append(puesto[k])
            if p["ganador"] == k:
                s["victorias"] += 1
            elif p["ganador"] < 0 and puesto[k] < len(p["etiquetas"]) and k not in [e for e, _, _ in p["eliminados"]]:
                s["empates"] += 1

    pares = encuentros_por_pares(partidas)
    nombres = sorted(stats)
    elo, bajo, alto = elo_con_intervalos(pares, nombres)
    orden = sorted(range(len(nombres)), key=lambda i: -elo[i])

    with open(os.path.join(carpeta, f"ranking_{formato}.csv"), "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["puesto", "jugador", "elo", "elo_ic95_bajo", "elo_ic95_alto", "partidas",
                    "victorias", "empates", "posicion_media"])
        for pos, i in enumerate(orden, 1):
            n = nombres[i]
            s = stats[n]
            w.writerow([pos, n, round(elo[i]), round(bajo[i]), round(alto[i]), s["partidas"],
                        s["victorias"] / s["partidas"], s["empates"] / s["partidas"], np.mean(s["puestos"])])

    md = [f"## {titulo}", "",
          f"{len(partidas)} partidas. Elo calculado por pares (quién quedó por delante de quién en cada partida).", "",
          "| Puesto | Jugador | Elo [IC 95 %] | Partidas | Victorias | Empates | Posición media |",
          "|---|---|---|---|---|---|---|"]
    for pos, i in enumerate(orden, 1):
        n = nombres[i]
        s = stats[n]
        md.append(f"| {pos} | {n} | {round(elo[i])} [{round(bajo[i])}–{round(alto[i])}] | {s['partidas']} | "
                  f"{pct(s['victorias'] / s['partidas'])} | {pct(s['empates'] / s['partidas'])} | "
                  f"{np.mean(s['puestos']):.2f} |")
    return "\n".join(md)


def tabla_1vN(partidas, carpeta):
    """Protagonista (el único nombre no repetido) contra varias copias de un rival."""
    if not partidas:
        return ""
    por_par = defaultdict(lambda: {"partidas": 0, "victorias": 0, "empates": 0, "duracion": []})
    for p in partidas:
        cuenta = defaultdict(int)
        for e in p["etiquetas"]:
            cuenta[e] += 1
        unicos = [e for e in p["etiquetas"] if cuenta[e] == 1]
        if len(unicos) != 1:
            continue
        prota = unicos[0]
        k = p["etiquetas"].index(prota)
        rival = next(e for e in p["etiquetas"] if e != prota)
        s = por_par[(prota, f"{cuenta[rival]} x {rival}")]
        s["partidas"] += 1
        eliminado = k in [e for e, _, _ in p["eliminados"]]
        if p["ganador"] == k:
            s["victorias"] += 1
            s["duracion"].append(p["duracion"])
        elif p["ganador"] < 0 and not eliminado:
            s["empates"] += 1

    md = ["## 1 contra varios", "",
          "| Protagonista | Rivales | Partidas | Victorias | Empates | Duración mediana de la victoria |",
          "|---|---|---|---|---|---|"]
    with open(os.path.join(carpeta, "ranking_1vN.csv"), "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, delimiter=";")
        w.writerow(["protagonista", "rivales", "partidas", "victorias", "empates", "duracion_mediana_victoria"])
        for (prota, riv), s in sorted(por_par.items(), key=lambda kv: (kv[0][0], -kv[1]["victorias"] / kv[1]["partidas"])):
            med = np.median(s["duracion"]) if s["duracion"] else float("nan")
            w.writerow([prota, riv, s["partidas"], s["victorias"] / s["partidas"], s["empates"] / s["partidas"], med])
            md.append(f"| {prota} | {riv} | {s['partidas']} | {pct(s['victorias'] / s['partidas'])} | "
                      f"{pct(s['empates'] / s['partidas'])} | {'—' if math.isnan(med) else f'{med:.0f} s'} |")
    return "\n".join(md)


def dibujar_matriz(nombres, puntos, jugadas, ruta):
    try:
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
    except ImportError:
        return
    n = len(nombres)
    m = np.full((n, n), np.nan)
    for i, a in enumerate(nombres):
        for j, b in enumerate(nombres):
            if a != b and jugadas[(a, b)] > 0:
                m[i, j] = puntos[(a, b)] / jugadas[(a, b)]
    fig, ax = plt.subplots(figsize=(1.0 + 0.75 * n, 0.8 + 0.6 * n))
    cmap = matplotlib.colormaps["RdBu"].copy()
    cmap.set_bad("#eeeeee")
    im = ax.imshow(m, cmap=cmap, vmin=0, vmax=1)
    for i in range(n):
        for j in range(n):
            if not np.isnan(m[i, j]):
                ax.text(j, i, f"{100 * m[i, j]:.0f}", ha="center", va="center", fontsize=8,
                        color="white" if abs(m[i, j] - 0.5) > 0.3 else "black")
    ax.set_xticks(range(n), nombres, rotation=45, ha="right", fontsize=8)
    ax.set_yticks(range(n), nombres, fontsize=8)
    ax.set_xlabel("Rival")
    ax.set_ylabel("Jugador")
    fig.colorbar(im, ax=ax, fraction=0.046, pad=0.04, label="Puntuación de la fila (1 = gana siempre)")
    fig.tight_layout()
    fig.savefig(ruta, dpi=150)
    plt.close(fig)


def generar(carpeta):
    # Partidas que cuenta cada enfrentamiento, según el protocolo del torneo
    limites = {}
    ruta_protocolo = os.path.join(carpeta, "protocolo.json")
    if os.path.exists(ruta_protocolo):
        import json
        with open(ruta_protocolo, encoding="utf-8") as f:
            limites = json.load(f).get("partidas", {})

    secciones = []
    p1 = leer_partidas(os.path.join(carpeta, "1v1"), limites.get("1v1"))
    if p1:
        secciones.append(tabla_1v1(p1, carpeta))
    pn = leer_partidas(os.path.join(carpeta, "1vN"), limites.get("1vN"))
    if pn:
        secciones.append(tabla_1vN(pn, carpeta))
    pt = leer_partidas(os.path.join(carpeta, "todos"), limites.get("todos"))
    if pt:
        secciones.append(tabla_multijugador(pt, carpeta, "todos", "Todos contra todos"))
    if not secciones:
        print(f"No hay partidas en {carpeta}")
        return
    texto = "# Resultados de la arena\n\n" + "\n\n".join(s for s in secciones if s) + "\n"
    with open(os.path.join(carpeta, "tablas.md"), "w", encoding="utf-8") as f:
        f.write(texto)
    print(texto)


if __name__ == "__main__":
    generar(sys.argv[1] if len(sys.argv) > 1 else "arena_resultados")
