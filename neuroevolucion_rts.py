"""
NEUROEVOLUCIÓN PARA EL RTS (TFG)
================================
Entrena la red de un agente sin gradientes de aprendizaje por refuerzo, con
estrategias evolutivas: OpenAI-ES (Salimans et al., 2017, "Evolution
Strategies as a Scalable Alternative to Reinforcement Learning").

Mismas condiciones que el resto de algoritmos: el mismo ejecutable v9, las
mismas 22 observaciones y 20 acciones con máscara, la misma recompensa, la IA
programada como rival y el mismo presupuesto de 500.000 decisiones (cuentan
TODAS las decisiones jugadas, también las de partidas que se descartan).

Cómo funciona
-------------
  - La política es la misma red que el actor de PPO y A2C (22 -> 128 -> 128 -> 20,
    Swish, normalización de observaciones). Juega de forma determinista: en cada
    decisión elige la acción válida con mayor puntuación.
  - En cada generación se crean 32 variantes de la red actual sumándole ruido
    gaussiano (sigma 0,02) a todos sus pesos, por parejas simétricas (+e y -e).
  - Cada variante juega partidas completas en alguna de las 16 áreas (4 ejecutables
    x 4 áreas); su "aptitud" es la recompensa total de la partida (media si juega
    más de una). Mientras falten variantes por jugar, las áreas libres repiten
    variantes ya jugadas para reducir el ruido.
  - Con las aptitudes ordenadas por rango se estima hacia dónde mejorar los pesos y
    se da un paso con Adam (lr 0,01, decaimiento de pesos 0,005). Es la regla de
    OpenAI-ES; no se usan gradientes de la red ni función de valor.
  - En cada generación también juega la red central sin ruido (no cuenta para el
    paso), para medir cómo va la política de verdad.
  - Las partidas que siguen en marcha al cerrar una generación terminan con su
    variante y se descartan (sus decisiones sí cuentan en el presupuesto).

Uso (desde la carpeta del proyecto, con el entorno activado):
  Probar:    python neuroevolucion_rts.py --run-id es_prueba --pasos 5000 --num-envs 1 --force
  Entrenar:  python neuroevolucion_rts.py --run-id es_v9_seed1 --seed 1
  Reanudar:  python neuroevolucion_rts.py --run-id es_v9_seed1 --seed 1 --resume

Resultados en results/<run-id>/: TensorBoard en AgenteRTS/ (mismos nombres de
métricas que PPO más las propias de ES/), puntos de control al cerrar la primera
generación tras cada 50.000 pasos, y el modelo final en AgenteRTS.onnx con el
formato de ML-Agents (sus dos salidas eligen la acción más probable, porque la
política se ha evolucionado jugando así).
"""
import argparse
import glob
import os
import random
import shutil
import sys
import time
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import torch
import torch.nn as nn
from torch.utils.tensorboard import SummaryWriter

from a2c_rts import Normalizador, mlp, abrir_entornos, mascara_valida


# ---------------------------------------------------------------------------
# Configuración
# ---------------------------------------------------------------------------
def leer_argumentos():
    p = argparse.ArgumentParser(description="Neuroevolución (OpenAI-ES) para el RTS del TFG")
    p.add_argument("--env", default="Builds/Entrenamiento/Estrategia-TFG")
    p.add_argument("--run-id", required=True)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--num-envs", type=int, default=4, help="ejecutables en paralelo (4 agentes cada uno)")
    p.add_argument("--base-port", type=int, default=5005)
    p.add_argument("--time-scale", type=float, default=20.0)
    p.add_argument("--capture-frame-rate", type=int, default=300)
    p.add_argument("--force", action="store_true", help="borra results/<run-id> si ya existe")
    p.add_argument("--resume", action="store_true", help="continúa desde el último punto de control")

    p.add_argument("--pasos", type=int, default=500_000, help="decisiones totales de todos los agentes")
    p.add_argument("--summary-freq", type=int, default=10_000)
    p.add_argument("--guardar-cada", type=int, default=50_000)

    p.add_argument("--hidden", type=int, default=128, help="igual que PPO: 2 capas de 128")
    p.add_argument("--poblacion", type=int, default=32, help="variantes por generación (par)")
    p.add_argument("--sigma", type=float, default=0.02, help="desviación del ruido en los pesos")
    p.add_argument("--lr", type=float, default=0.01, help="paso de Adam")
    p.add_argument("--decaimiento", type=float, default=0.005, help="decaimiento de pesos (L2)")
    return p.parse_args()


# ---------------------------------------------------------------------------
# Política como vector de pesos (para poder sumarle ruido)
# ---------------------------------------------------------------------------
class Politica(nn.Module):
    def __init__(self, n_obs, n_acc, hidden):
        super().__init__()
        self.norm = Normalizador(n_obs)
        self.actor = mlp(n_obs, hidden, n_acc)


def a_vector(actor):
    return torch.nn.utils.parameters_to_vector(actor.parameters()).detach().numpy().astype(np.float64)


def desde_vector(actor, theta):
    torch.nn.utils.vector_to_parameters(torch.from_numpy(theta.astype(np.float32)), actor.parameters())


def capas_numpy(actor, theta):
    """Separa el vector en las matrices de las 3 capas (para jugar rápido con numpy)."""
    capas, i = [], 0
    for capa in [m for m in actor if isinstance(m, nn.Linear)]:
        w_n, b_n = capa.weight.numel(), capa.bias.numel()
        w = theta[i:i + w_n].reshape(capa.weight.shape).T.astype(np.float32)
        i += w_n
        b = theta[i:i + b_n].astype(np.float32)
        i += b_n
        capas.append((w, b))
    return capas


def silu(x):
    return x / (1.0 + np.exp(-x))


def actuar(capas, media, desv, obs, validas):
    x = np.clip((obs - media) / desv, -5.0, 5.0)
    for k, (w, b) in enumerate(capas):
        x = x @ w + b
        if k < len(capas) - 1:
            x = silu(x)
    x[~validas] = -np.inf
    return int(np.argmax(x))


class PoliticaDeterminista(nn.Module):
    """Formato de ML-Agents (obs_0, action_masks -> discrete_actions,
    deterministic_discrete_actions). Las dos salidas son la acción más probable."""

    def __init__(self, modelo):
        super().__init__()
        self.norm, self.actor = modelo.norm, modelo.actor

    def forward(self, obs_0, action_masks):
        logits = self.actor(self.norm(obs_0))
        logits = torch.where(action_masks > 0.5, logits, torch.full_like(logits, -1e8))
        a = torch.argmax(logits, dim=1, keepdim=True)
        return a, a


def exportar_onnx(modelo, ruta, n_obs, n_acc):
    import inspect
    extra = {"dynamo": False} if "dynamo" in inspect.signature(torch.onnx.export).parameters else {}
    torch.onnx.export(
        PoliticaDeterminista(modelo).eval(), (torch.zeros(1, n_obs), torch.ones(1, n_acc)), ruta,
        input_names=["obs_0", "action_masks"],
        output_names=["discrete_actions", "deterministic_discrete_actions"],
        dynamic_axes={"obs_0": {0: "batch"}, "action_masks": {0: "batch"},
                      "discrete_actions": {0: "batch"}, "deterministic_discrete_actions": {0: "batch"}},
        opset_version=15, **extra,
    )


def utilidades_por_rango(n):
    """Transformación por rangos de OpenAI-ES: valores de -0,5 a 0,5 según el puesto."""
    return np.arange(n, dtype=np.float64) / (n - 1) - 0.5


# ---------------------------------------------------------------------------
# Bucle principal
# ---------------------------------------------------------------------------
def main():
    args = leer_argumentos()
    from mlagents_envs.base_env import ActionTuple
    if args.poblacion % 2:
        sys.exit("--poblacion tiene que ser par (variantes por parejas +e/-e)")

    carpeta = os.path.join("results", args.run_id)
    carpeta_tb = os.path.join(carpeta, "AgenteRTS")
    if os.path.exists(carpeta) and not args.resume:
        if not args.force:
            sys.exit(f"Ya existe {carpeta}. Usa --resume para continuar, otro --run-id o --force para borrarlo.")
        shutil.rmtree(carpeta)
    os.makedirs(carpeta_tb, exist_ok=True)

    random.seed(args.seed)
    torch.manual_seed(args.seed)
    rng = np.random.default_rng(args.seed)

    entornos, canales_stats, nombre, n_obs, n_acc = abrir_entornos(args)
    pool = ThreadPoolExecutor(max_workers=len(entornos))

    modelo = Politica(n_obs, n_acc, args.hidden)
    theta = a_vector(modelo.actor)
    adam_m, adam_v, adam_t = np.zeros_like(theta), np.zeros_like(theta), 0
    pasos, generacion = 0, 0

    if args.resume:
        puntos = [r for r in glob.glob(os.path.join(carpeta, "es_*.pt"))
                  if os.path.basename(r)[3:-3].isdigit() and os.path.getsize(r) > 0]
        puntos.sort(key=lambda r: int(os.path.basename(r)[3:-3]))
        if puntos:
            estado = torch.load(puntos[-1], map_location="cpu", weights_only=False)  # archivo propio
            modelo.load_state_dict(estado["modelo"])
            theta = estado["theta"]
            adam_m, adam_v, adam_t = estado["adam_m"], estado["adam_v"], estado["adam_t"]
            pasos, generacion = estado["pasos"], estado["generacion"]
            rng = estado["rng"]
            print(f"Reanudando desde {puntos[-1]} (paso {pasos}, generación {generacion})", flush=True)
        else:
            print("No hay puntos de control: empieza desde cero.", flush=True)

    writer = SummaryWriter(carpeta_tb, purge_step=pasos if pasos > 0 else None)
    with open(os.path.join(carpeta, "configuracion.txt"), "a", encoding="utf-8") as f:
        f.write(f"--- {time.strftime('%d/%m/%Y %H:%M')} (paso {pasos}, generación {generacion})\n")
        for k, v in sorted(vars(args).items()):
            f.write(f"{k}: {v}\n")
        f.write(f"parametros_red: {theta.size}\n")

    # ---------------- generación ----------------
    CENTRO = -1
    gen = {}

    def nueva_generacion():
        mitad = args.poblacion // 2
        ruido = rng.standard_normal((mitad, theta.size))
        ruidos = np.concatenate([ruido, -ruido])            # parejas simétricas
        media = modelo.norm.media.numpy().copy()
        desv = np.sqrt(modelo.norm.var.numpy() + 1e-8)
        gen.clear()
        gen.update({
            "id": generacion, "ruidos": ruidos, "media": media, "desv": desv,
            "capas": {CENTRO: capas_numpy(modelo.actor, theta)},
            "cola": list(range(args.poblacion)) + [CENTRO],
            "aptitud": defaultdict(list), "obs": [],
        })
        rng.shuffle(gen["cola"])

    def capas_de(idx):
        if idx not in gen["capas"]:
            gen["capas"][idx] = capas_numpy(modelo.actor, theta + args.sigma * gen["ruidos"][idx])
        return gen["capas"][idx]

    def siguiente_variante():
        if gen["cola"]:
            return gen["cola"].pop()
        # Todas ya tienen partida en marcha o jugada: repetir la que menos ha jugado
        cuentas = [(len(gen["aptitud"][i]) + en_juego[i], rng.random(), i) for i in range(args.poblacion)]
        return min(cuentas)[2]

    def generacion_completa():
        return all(len(gen["aptitud"][i]) > 0 for i in list(range(args.poblacion)) + [CENTRO])

    def actualizar():
        nonlocal theta, adam_m, adam_v, adam_t, generacion
        apt = np.array([np.mean(gen["aptitud"][i]) for i in range(args.poblacion)])
        orden = np.argsort(np.argsort(apt))                       # rango de cada variante
        u = utilidades_por_rango(args.poblacion)[orden]
        grad = (u @ gen["ruidos"]) / (args.poblacion * args.sigma)  # dirección de mejora
        grad = grad - args.decaimiento * theta
        adam_t += 1
        adam_m = 0.9 * adam_m + 0.1 * grad
        adam_v = 0.999 * adam_v + 0.001 * grad ** 2
        m_hat, v_hat = adam_m / (1 - 0.9 ** adam_t), adam_v / (1 - 0.999 ** adam_t)
        theta = theta + args.lr * m_hat / (np.sqrt(v_hat) + 1e-8)
        desde_vector(modelo.actor, theta)
        if gen["obs"]:
            modelo.norm.actualizar(np.concatenate(gen["obs"]))   # como en Salimans et al.
        centro = float(np.mean(gen["aptitud"][CENTRO]))
        reg["ES/Aptitud media"].append(float(apt.mean()))
        reg["ES/Aptitud maxima"].append(float(apt.max()))
        reg["ES/Aptitud centro"].append(centro)
        reg["ES/Partidas por variante"].append(float(np.mean([len(gen["aptitud"][i]) for i in range(args.poblacion)])))
        reg["ES/Norma pesos"].append(float(np.linalg.norm(theta)))
        print(f"Generación {generacion:3d} | paso {pasos:7d} | aptitud media {apt.mean():6.3f} "
              f"máx {apt.max():6.3f} | centro {centro:6.3f}", flush=True)
        generacion += 1
        nueva_generacion()

    def guardar_punto():
        ruta = os.path.join(carpeta, f"es_{pasos}.pt")
        torch.save({"modelo": modelo.state_dict(), "theta": theta, "adam_m": adam_m, "adam_v": adam_v,
                    "adam_t": adam_t, "pasos": pasos, "generacion": generacion, "rng": rng,
                    "args": vars(args)}, ruta)
        exportar_onnx(modelo, os.path.join(carpeta_tb, f"AgenteRTS-{pasos}.onnx"), n_obs, n_acc)
        print(f"Punto de control guardado: {ruta}", flush=True)

    # ---------------- estado de las áreas ----------------
    asignacion = {}                 # clave (entorno, agent_id) -> (generación, variante, capas, media, desv)
    en_juego = defaultdict(int)     # variante -> partidas en marcha de la generación actual
    recompensa_ep, pasos_ep = defaultdict(float), defaultdict(int)
    ep_recompensas, ep_longitudes = [], []
    reg = defaultdict(list)
    stats_acumuladas = defaultdict(list)
    descartadas = 0

    nueva_generacion()
    siguiente_resumen = (pasos // args.summary_freq + 1) * args.summary_freq
    siguiente_guardado = (pasos // args.guardar_cada + 1) * args.guardar_cada
    inicio = time.time()
    terminado = pasos >= args.pasos

    try:
        while not terminado:
            for e, env in enumerate(entornos):
                decision, terminal = env.get_steps(nombre)

                # 1) Partidas terminadas: aptitud de la variante que las jugó
                for k, aid in enumerate(terminal.agent_id):
                    clave = (e, int(aid))
                    recompensa_ep[clave] += float(terminal.reward[k])
                    total = recompensa_ep.pop(clave, 0.0)
                    ep_recompensas.append(total)
                    ep_longitudes.append(pasos_ep.pop(clave, 0))
                    if clave in asignacion:
                        g_id, idx = asignacion.pop(clave)[:2]
                        if g_id == gen["id"]:
                            en_juego[idx] -= 1
                            if not bool(terminal.interrupted[k]):
                                gen["aptitud"][idx].append(total)
                        else:
                            descartadas += 1

                if len(decision) == 0:
                    continue

                # 2) Decisiones: cada área juega con su variante
                obs = decision.obs[0].astype(np.float32)
                validas = mascara_valida(decision, n_acc)
                acciones = np.zeros(len(obs), np.int32)
                for k, aid in enumerate(decision.agent_id):
                    clave = (e, int(aid))
                    recompensa_ep[clave] += float(decision.reward[k])
                    if clave not in asignacion:          # empieza una partida nueva
                        idx = siguiente_variante()
                        if idx != CENTRO:
                            en_juego[idx] += 1
                        asignacion[clave] = (gen["id"], idx, capas_de(idx), gen["media"], gen["desv"])
                    _, _, capas, media, desv = asignacion[clave]
                    acciones[k] = actuar(capas, media, desv, obs[k], validas[k])
                    pasos_ep[clave] += 1
                gen["obs"].append(obs)
                env.set_actions(nombre, ActionTuple(discrete=acciones.reshape(-1, 1)))
                pasos += len(acciones)

            if generacion_completa():
                # Las partidas que siguen en marcha son de esta generación: se descartarán
                en_juego.clear()
                actualizar()
                if pasos >= siguiente_guardado:
                    siguiente_guardado = (pasos // args.guardar_cada + 1) * args.guardar_cada
                    guardar_punto()

            list(pool.map(lambda en: en.step(), entornos))

            for canal in canales_stats:
                for clave_s, valores in canal.get_and_reset_stats().items():
                    stats_acumuladas[clave_s].extend(v for v, _ in valores)

            if pasos >= siguiente_resumen:
                siguiente_resumen += args.summary_freq
                media = lambda x: float(np.mean(x)) if x else float("nan")
                writer.add_scalar("Environment/Cumulative Reward", media(ep_recompensas), pasos)
                writer.add_scalar("Environment/Episode Length", media(ep_longitudes), pasos)
                writer.add_scalar("ES/Generacion", generacion, pasos)
                writer.add_scalar("ES/Partidas descartadas", descartadas, pasos)
                for clave_s, vals in list(reg.items()) + list(stats_acumuladas.items()):
                    if vals:
                        writer.add_scalar(clave_s, float(np.mean(vals)), pasos)
                writer.flush()
                vic = media(stats_acumuladas.get("Juego/TasaVictoria", []))
                centro = media(reg.get("ES/Aptitud centro", []))
                print(f"[INFO] AgenteRTS. Step: {pasos}. Time Elapsed: {time.time() - inicio:.1f} s. "
                      f"Mean Reward: {media(ep_recompensas):.3f}. Victorias (población): {vic:.0%}. "
                      f"Generacion: {generacion}. Recompensa del centro: {centro:.3f}.", flush=True)
                ep_recompensas, ep_longitudes, descartadas = [], [], 0
                reg.clear()
                stats_acumuladas.clear()

            terminado = pasos >= args.pasos

    except KeyboardInterrupt:
        print("Interrumpido por el usuario: guardando punto de control...", flush=True)
    finally:
        guardar_punto()
        ruta_final = os.path.join(carpeta, "AgenteRTS.onnx")
        exportar_onnx(modelo, ruta_final, n_obs, n_acc)
        torch.save(modelo.state_dict(), os.path.join(carpeta, "es_final.pt"))
        writer.close()
        print(f"Modelo exportado en {ruta_final} (paso {pasos}, generación {generacion})", flush=True)
        for env in entornos:
            env.close()
        pool.shutdown()


if __name__ == "__main__":
    main()
